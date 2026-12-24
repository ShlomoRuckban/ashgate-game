using Ashgate.Combat.Run;

namespace Ashgate.Combat.Players;

/// <summary>Whether a player is in the fight.</summary>
public enum LifeState
{
    Living,

    /// <summary>At 0 HP with a revive to come: falls, can't act, isn't targeted, attacks pass over.</summary>
    Dead,

    /// <summary>Died with no revive left in the run. Final for the run.</summary>
    Out,
}

/// <summary>What a <see cref="PlayerLife"/> call changed.</summary>
[Flags]
public enum LifeEvents
{
    None = 0,

    /// <summary>HP went down (<see cref="PlayerLife.LastDamageTaken"/> says by how much).</summary>
    DamageTaken = 1 << 0,

    /// <summary>HP reached 0: the player is dead or, with no revive left, out (then <see cref="Out"/> comes too).</summary>
    Died = 1 << 1,

    /// <summary>The death used the last revive of the run: the player stays out.</summary>
    Out = 1 << 2,

    Revived = 1 << 3,
}

/// <summary>
/// A player's HP, death and revives, without an engine (working assumption 1). Damage lowers HP to no less than 0,
/// and the player dies on the world tick of the damage that took it there. A dead player can be revived in place with full
/// HP and an invulnerable window (<see cref="PlayerLifeTuning.ReviveInvulnerableTicks"/> world ticks, counted by <see cref="Step"/>,
/// ended early by an attack, guard or dodge).
/// Inside a run the revives are counted by the run's <see cref="RunTracker"/>, the one owner of run counts: a death with no
/// revive left there makes the player <see cref="LifeState.Out"/>. Outside a run (no tracker, a run that is over, or a run
/// the player isn't in) revives are unlimited.
/// </summary>
public sealed class PlayerLife
{
    /// <param name="playerId">The id the run tracker knows this player by.</param>
    /// <param name="tuning">Sanitized here; <see cref="Problems"/> lists what was replaced.</param>
    public PlayerLife(ulong playerId, PlayerLifeTuning tuning)
    {
        PlayerId = playerId;
        Tuning = tuning.Sanitized(out var problems);
        Problems = problems;
        Hp = Tuning.MaxHp;
    }

    public ulong PlayerId { get; private set; }

    /// <summary>Names this life by another id from now on (its body took over its player id, or lost it); HP and state stay.</summary>
    public void UseId(ulong playerId) => PlayerId = playerId;

    public PlayerLifeTuning Tuning { get; }

    /// <summary>What sanitizing the tuning replaced, for the caller to log.</summary>
    public IReadOnlyList<string> Problems { get; }

    public int Hp { get; private set; }

    /// <summary>
    /// The tuning's max HP plus <see cref="MaxHpBonus"/> (level) and <see cref="PassiveMaxHp"/> (passives), the two bonuses
    /// together at most <see cref="PlayerLifeTuning.MaxMaxHp"/>.
    /// </summary>
    public int MaxHp => Tuning.MaxHp + Math.Min(MaxHpBonus + PassiveMaxHp, PlayerLifeTuning.MaxMaxHp);

    /// <summary>Max HP added on top of the tuning's (the player's level).</summary>
    public int MaxHpBonus { get; private set; }

    /// <summary>
    /// Sets the max HP added to the tuning's (negative counts as 0). A living player's HP moves by the same amount as the max,
    /// kept to 1 to the new max; a dead or out player's stays at 0 (a revive fills the new max).
    /// </summary>
    public void SetMaxHpBonus(int bonus)
    {
        var before = MaxHp;
        MaxHpBonus = Math.Clamp(bonus, 0, PlayerLifeTuning.MaxMaxHp);
        if (State == LifeState.Living) Hp = Math.Clamp(Hp + MaxHp - before, 1, MaxHp);
    }

    /// <summary>Max HP added on top of the tuning's by learned passive skills, beside the level's <see cref="MaxHpBonus"/>.</summary>
    public int PassiveMaxHp { get; private set; }

    /// <summary>
    /// Sets <see cref="PassiveMaxHp"/> (0 to <see cref="PlayerLifeTuning.MaxMaxHp"/>). A living player's HP rises by what the
    /// max rises and stays within the new max when it falls (a skill reset); a dead player stays at 0.
    /// </summary>
    public void SetPassiveMaxHp(int bonus)
    {
        var before = MaxHp;
        PassiveMaxHp = Math.Clamp(bonus, 0, PlayerLifeTuning.MaxMaxHp);
        if (State != LifeState.Living) return;
        Hp = Math.Clamp(Hp + Math.Max(0, MaxHp - before), 1, MaxHp);
    }

    /// <summary>
    /// The millionths of a point the player's damage resistance left over from earlier hits, which the hit resolver adds
    /// to the next resisted hit (<see cref="Damage.DamageBonus.Resisted(int, int, int, int, out int, int)"/>). A new life and a revive start at 0.
    /// </summary>
    public int DamageCarry { get; private set; }

    /// <summary>Keeps the carry a resolved hit left (<see cref="Damage.HitEvent.DamageCarry"/>), kept to 0 to <see cref="Damage.DamageBonus.CarryScale"/> - 1.</summary>
    public void KeepDamageCarry(int carry) => DamageCarry = Math.Clamp(carry, 0, Damage.DamageBonus.CarryScale - 1);

    public LifeState State { get; private set; } = LifeState.Living;

    /// <summary>The flag targeting, room sealing and the run outcome read.</summary>
    public bool IsLiving => State == LifeState.Living;

    /// <summary>The world tick of the latest death (-1 before any).</summary>
    public long DiedTick { get; private set; } = -1;

    /// <summary>HP the latest <see cref="TakeDamage"/> took (overkill not counted).</summary>
    public int LastDamageTaken { get; private set; }

    public int ReviveInvulnerableTicksLeft { get; private set; }

    /// <summary>In the window after a revive.</summary>
    public bool IsInvulnerable => ReviveInvulnerableTicksLeft > 0;

    /// <summary>Dead (not out): the revive panel offers a revive.</summary>
    public bool CanRevive => State == LifeState.Dead;

    /// <summary>Revives left in <paramref name="run"/>, or null when revives are unlimited (outside a run).</summary>
    public int? RevivesLeft(RunTracker? run) => InRun(run) is { } stats ? stats.RevivesLeft : null;

    /// <summary>
    /// A landed hit's damage on <paramref name="worldTick"/>. Ignored unless living and above 0. Takes at most the HP left,
    /// reports the HP lost to <paramref name="run"/>, and at 0 HP the player dies on this tick (out, in a run with no revive left).
    /// </summary>
    public LifeEvents TakeDamage(int damage, long worldTick, RunTracker? run)
    {
        LastDamageTaken = 0;
        if (State != LifeState.Living || damage <= 0) return LifeEvents.None;
        var lost = Math.Min(damage, Hp);
        Hp -= lost;
        LastDamageTaken = lost;
        run?.RecordDamage(PlayerId, lost, MaxHp, worldTick);
        var events = LifeEvents.DamageTaken;
        if (Hp > 0) return events;

        DiedTick = worldTick;
        ReviveInvulnerableTicksLeft = 0;
        _reviveStepPending = false;
        var stats = InRun(run);
        if (stats is not null && !run!.RecordDied(PlayerId, worldTick))
            Warn?.Invoke($"the run refused player {PlayerId}'s death on tick {worldTick}");
        if (stats is { IsOut: true })
        {
            State = LifeState.Out;
            return events | LifeEvents.Died | LifeEvents.Out;
        }
        State = LifeState.Dead;
        return events | LifeEvents.Died;
    }

    /// <summary>Brings a dead player back where they fell with full HP and the invulnerable window. Refused unless dead.</summary>
    public LifeEvents Revive(long worldTick, RunTracker? run)
    {
        if (State != LifeState.Dead) return LifeEvents.None;
        run?.RecordRevive(PlayerId, worldTick);
        State = LifeState.Living;
        Hp = MaxHp;
        DamageCarry = 0;
        ReviveInvulnerableTicksLeft = Tuning.ReviveInvulnerableTicks;
        _reviveStepPending = ReviveInvulnerableTicksLeft > 0;
        return LifeEvents.Revived;
    }

    /// <summary>
    /// The player started an attack, a guard or a dodge: the revive invulnerability ends there, like the get-up's.
    /// Returns whether a window was running.
    /// </summary>
    public bool EndInvulnerabilityOnAction()
    {
        var running = ReviveInvulnerableTicksLeft > 0;
        ReviveInvulnerableTicksLeft = 0;
        _reviveStepPending = false;
        return running;
    }

    /// <summary>
    /// One world tick, before the tick's hits: counts the revive invulnerability down. Called on every world tick, hit-stop
    /// included, so freezes can't stretch the window. The first step after a revive doesn't count, so the hits of exactly
    /// <see cref="PlayerLifeTuning.ReviveInvulnerableTicks"/> ticks find the player invulnerable.
    /// </summary>
    public void Step()
    {
        if (_reviveStepPending)
        {
            _reviveStepPending = false;
            return;
        }
        if (ReviveInvulnerableTicksLeft > 0) ReviveInvulnerableTicksLeft--;
    }

    private bool _reviveStepPending;

    /// <summary>Entering a boss room: a living player's HP goes back to full when <see cref="PlayerLifeTuning.RefillOnBossRoom"/> is on. Returns whether it did.</summary>
    public bool RefillForBossRoom()
    {
        if (!Tuning.RefillOnBossRoom || State != LifeState.Living) return false;
        Hp = MaxHp;
        return true;
    }

    /// <summary>
    /// Lines this life up with what a running <paramref name="run"/> counts for its id (a new body for a run player): dead at
    /// 0 HP if the run counts the player dead, out if out. Never brings a player back, and leaves an out player out.
    /// </summary>
    public LifeEvents MatchRun(RunTracker? run)
    {
        if (run is not { Outcome: RunOutcome.Running } || run.StatsOf(PlayerId) is not { } stats || State == LifeState.Out) return LifeEvents.None;
        var state = stats.IsOut ? LifeState.Out : stats.IsDead ? LifeState.Dead : LifeState.Living;
        if (state == LifeState.Living || state == State) return LifeEvents.None;
        State = state;
        Hp = 0;
        ReviveInvulnerableTicksLeft = 0;
        _reviveStepPending = false;
        return state == LifeState.Out ? LifeEvents.Died | LifeEvents.Out : LifeEvents.Died;
    }

    /// <summary>This player's stats in a run that is still running, or null (no run, a run that is over, or not in it).</summary>
    private PlayerRunStats? InRun(RunTracker? run)
    {
        if (run is not { Outcome: RunOutcome.Running }) return null;
        var stats = run.StatsOf(PlayerId);
        if (stats is null) Warn?.Invoke($"a running run doesn't know player {PlayerId}; revives count as unlimited");
        return stats;
    }

    /// <summary>Where unexpected run states are reported (the player logs them as warnings); null drops them.</summary>
    public Action<string>? Warn { get; set; }
}
