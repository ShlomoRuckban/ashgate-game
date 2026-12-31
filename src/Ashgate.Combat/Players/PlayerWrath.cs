using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Players;

/// <summary>What one <see cref="PlayerWrath.Step"/> did.</summary>
[Flags]
public enum WrathEvents
{
    None = 0,

    /// <summary>An ultimate reached its first active tick with a full gauge: the gauge emptied.</summary>
    UltimateFired = 1 << 0,

    /// <summary>The ultimate's buff started (always with <see cref="UltimateFired"/>).</summary>
    BuffStarted = 1 << 1,

    /// <summary>The running buff ran out.</summary>
    BuffEnded = 1 << 2,

    /// <summary>The player's own action (an attack, skill, dodge, guard or jump) cut the ultimate's startup short: the gauge emptied.</summary>
    StartupCancelled = 1 << 3,

    /// <summary>An ultimate reached its first active tick without a full gauge (it emptied during the startup): the owner stops it.</summary>
    UltimateRefused = 1 << 4,
}

/// <summary>
/// One player's Wrath (design.md, Combat: resources): the <see cref="WrathGauge"/>, the perfect-guard roll, the ultimate's use
/// of the gauge and the ultimate's timed <see cref="Buff"/>. Locked until the advanced branch is chosen
/// (<see cref="SyncBranch"/>). The owner calls <see cref="Step"/> once per gameplay tick after the motor's step, with the
/// skill the motor runs; the gauge empties on an ultimate's first active tick and the buff counts down on that clock.
/// The rolls come from the authority's seeded random source, so a replay rolls the same.
/// </summary>
public sealed class PlayerWrath
{
    private readonly Func<int, int, int> _roll;
    private ResolvedSkill? _startup;
    private ResolvedSkill? _fired;

    /// <param name="tuning">Sanitized by the gauge; the fixes are in <see cref="WrathGauge.Problems"/>.</param>
    /// <param name="roll">A random whole number from the first argument to the second, both included (the seeded game RNG).</param>
    public PlayerWrath(WrathTuning tuning, Func<int, int, int> roll)
    {
        ArgumentNullException.ThrowIfNull(roll);
        Gauge = new WrathGauge(tuning);
        _roll = roll;
    }

    public WrathGauge Gauge { get; }

    /// <summary>The running ultimate buff, or null.</summary>
    public UltimateBuff? Buff { get; private set; }

    /// <summary>The ultimate whose buff runs, or null.</summary>
    public string? BuffSkillId { get; private set; }

    /// <summary>Gameplay ticks the buff still runs (0 without one).</summary>
    public int BuffTicksLeft { get; private set; }

    /// <summary>The running buff's damage percent (0 without one).</summary>
    public int DamagePercent => Buff?.DamagePercent ?? 0;

    /// <summary>The running buff's damage resistance percent (0 without one).</summary>
    public int DamageResistancePercent => Buff?.DamageResistancePercent ?? 0;

    /// <summary>The latest perfect-guard roll, in gauge points (0 before the first).</summary>
    public int LastRoll { get; private set; }

    /// <summary>Perfect-guard rolls made since the record was made.</summary>
    public int Rolls { get; private set; }

    /// <summary>
    /// Unlocks the gauge, empty, once a branch is chosen; nothing before the choice counts. Without a branch (the dev console
    /// cleared it) the gauge locks again, empty, and a running buff ends.
    /// </summary>
    public void SyncBranch(bool branchChosen)
    {
        if (branchChosen)
        {
            Gauge.Unlock();
            return;
        }
        if (!Gauge.IsUnlocked) return;
        Gauge.Lock();
        EndBuff();
        _startup = null;
    }

    /// <summary>A player's hit removed <paramref name="hpRemoved"/> HP (<see cref="WrathGauge.OnHitDealt"/>).</summary>
    public bool OnHitDealt(int hpRemoved, bool fills) => Gauge.OnHitDealt(hpRemoved, fills);

    /// <summary>
    /// A hit on the player (<see cref="WrathGauge.OnHitTaken"/>). A perfect guard rolls once in the range
    /// <see cref="WrathTuning.PerfectGuardRoll(PassiveEffects)"/> gives with <paramref name="passives"/>; nothing is rolled while
    /// the gauge is locked or the hit can't fill it. A killing blow ends the buff too.
    /// </summary>
    public bool OnHitTaken(HitOutcome outcome, int hp, bool killed, bool duringOwnUltimate, PassiveEffects? passives = null)
    {
        var roll = RollsFor(outcome, killed, duringOwnUltimate) ? Roll(Gauge.Tuning.PerfectGuardRoll(passives ?? PassiveEffects.None)) : 0;
        return Taken(outcome, hp, killed, duringOwnUltimate, roll);
    }

    /// <summary>
    /// A hit on the player, with a perfect guard rolling in the range <see cref="ItemTuning.PerfectGuardRoll"/> gives with the
    /// learned <paramref name="passives"/> and the equipped <paramref name="items"/> (capped totals), under both of
    /// <paramref name="itemTuning"/>'s end caps. Otherwise as the overload without items.
    /// </summary>
    public bool OnHitTaken(HitOutcome outcome, int hp, bool killed, bool duringOwnUltimate, PassiveEffects passives, ItemStats items, ItemTuning itemTuning)
    {
        ArgumentNullException.ThrowIfNull(passives);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(itemTuning);
        var roll = RollsFor(outcome, killed, duringOwnUltimate) ? Roll(itemTuning.PerfectGuardRoll(Gauge.Tuning, passives, items)) : 0;
        return Taken(outcome, hp, killed, duringOwnUltimate, roll);
    }

    private bool RollsFor(HitOutcome outcome, bool killed, bool duringOwnUltimate) =>
        outcome == HitOutcome.PerfectGuard && Gauge.IsUnlocked && !killed && !duringOwnUltimate;

    private int Roll((int Min, int Max) range)
    {
        var roll = Math.Clamp(_roll(range.Min, range.Max), range.Min, range.Max);
        LastRoll = roll;
        Rolls++;
        return roll;
    }

    private bool Taken(HitOutcome outcome, int hp, bool killed, bool duringOwnUltimate, int roll)
    {
        var full = Gauge.OnHitTaken(outcome, hp, killed, duringOwnUltimate, roll);
        if (killed) OnDeath();
        return full;
    }

    /// <summary>
    /// One gameplay tick, after the motor's step. <paramref name="running"/> is the skill the motor runs now (null when none)
    /// on its tick <paramref name="skillTick"/>; <paramref name="ownAction"/> is true when the player's own press started an
    /// attack, skill, dodge, guard or jump on this step, and <paramref name="started"/> true when the motor started
    /// <paramref name="running"/> on this step (a new use, even of the same resolved skill). The buff counts down. An ultimate reaching its first active tick
    /// empties a full gauge and starts its buff. An ultimate that stopped in its startup because of <paramref name="ownAction"/>
    /// empties the gauge; one a hit or death stopped keeps it. One that reaches its first active tick without a full gauge
    /// reports <see cref="WrathEvents.UltimateRefused"/> and fires nothing.
    /// </summary>
    public WrathEvents Step(ResolvedSkill? running, int skillTick, bool ownAction, bool started = false)
    {
        var events = WrathEvents.None;
        if (Buff is not null && --BuffTicksLeft <= 0)
        {
            EndBuff();
            events |= WrathEvents.BuffEnded;
        }
        // The tree caches resolved skills, so a new use can be the same object: the start, not the reference, makes it new.
        if (started || !ReferenceEquals(running, _fired)) _fired = null;
        if (_startup is not null && !ReferenceEquals(running, _startup))
        {
            if (ownAction)
            {
                Gauge.Empty();
                events |= WrathEvents.StartupCancelled;
            }
            _startup = null;
        }
        if (running is not { Data.Role: SkillRole.Ultimate } ultimate || ReferenceEquals(ultimate, _fired)) return events;
        if (skillTick < ultimate.Data.ActiveTicks.Start)
        {
            _startup = ultimate;
            return events;
        }
        return events | Fire(ultimate);
    }

    /// <summary>
    /// The authority learned late that <paramref name="ultimate"/> reached its first active tick (a use that also ended before its
    /// next step): as <see cref="Step"/> on that tick, without the buff's countdown. Not an ultimate: nothing.
    /// </summary>
    public WrathEvents Fire(ResolvedSkill ultimate)
    {
        ArgumentNullException.ThrowIfNull(ultimate);
        if (ultimate.Data.Role != SkillRole.Ultimate) return WrathEvents.None;
        _startup = null;
        _fired = ultimate;
        if (!Gauge.TryUse()) return WrathEvents.UltimateRefused;
        var events = WrathEvents.UltimateFired;
        if (ultimate.Data.Buff is { } buff)
        {
            Buff = buff;
            BuffSkillId = ultimate.Id;
            BuffTicksLeft = buff.DurationTicks;
            events |= WrathEvents.BuffStarted;
        }
        return events;
    }

    /// <summary>
    /// The authority ended an ultimate in its startup, on the use's own ticks rather than at a step: the player's own action
    /// (<paramref name="ownAction"/>) empties the gauge (<see cref="WrathEvents.StartupCancelled"/>); anything else (a hit, a forced
    /// state, a use given back) keeps it. Either way no later step treats it as still in its startup.
    /// </summary>
    public WrathEvents EndStartup(bool ownAction)
    {
        _startup = null;
        if (!ownAction || !Gauge.IsUnlocked) return WrathEvents.None;
        Gauge.Empty();
        return WrathEvents.StartupCancelled;
    }

    /// <summary>Death: the gauge empties and the buff ends.</summary>
    public void OnDeath()
    {
        Gauge.Empty();
        EndBuff();
        _startup = null;
    }

    /// <summary>
    /// The player got a new body (a scene change): the ultimate the old body ran is gone, so nothing carries over to the new
    /// body's first steps. The gauge and the buff stay.
    /// </summary>
    public void OnNewBody()
    {
        _startup = null;
        _fired = null;
    }

    /// <summary>
    /// The authority undid an ultimate use whose first active tick already fired (a hit held for the player's lag landed
    /// before it, so it never ran): the gauge is full again and its buff ends. The gauge emptied at the fire, so whatever
    /// filled it since doesn't add up past full. The undone use doesn't fire again if it is still stepped. False (nothing changes)
    /// while the gauge is locked.
    /// </summary>
    public bool UndoUltimate()
    {
        if (!Gauge.Refill()) return false;
        EndBuff();
        _startup = null;
        return true;
    }

    /// <summary>A run starts: the gauge starts empty and any buff ends.</summary>
    public void OnRunStart() => OnDeath();

    private void EndBuff()
    {
        Buff = null;
        BuffSkillId = null;
        BuffTicksLeft = 0;
    }
}
