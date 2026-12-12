using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Enemies;

/// <summary>What an <see cref="EnemyBrain"/> is doing.</summary>
public enum BrainPhase
{
    /// <summary>No living player to go after, or still spawning in.</summary>
    Idle,

    /// <summary>Going after its target: to attack range with a slot, to the hold distance without one.</summary>
    Chase,

    /// <summary>The attack's zones show; facing and zones are locked.</summary>
    Windup,

    /// <summary>The attack's active ticks: its zones hit.</summary>
    Attack,

    /// <summary>After the active ticks, before it can act again.</summary>
    Recover,

    /// <summary>Its body isn't standing (flinch, stagger, airborne, downed, getting up) or its poise is broken.</summary>
    Interrupted,

    /// <summary>Dead: final.</summary>
    Dead,
}

/// <summary>A player as an enemy sees it. <see cref="Living"/> false players are never targeted; <see cref="LineOfSight"/> false ones aren't swung at.</summary>
public readonly record struct BrainPlayer(ulong Id, Vector2 Position, bool Living = true, bool LineOfSight = true);

/// <summary>
/// One tick's inputs: the enemy's ground pose, its body's state and whether its poise is broken, whether its own
/// clock advanced on this physics tick (false while frozen by hit-stop), and the players it can go after.
/// </summary>
public readonly record struct EnemyBrainInput(BodyPose Self, TargetState State, bool PoiseBroken, bool Ticked, IReadOnlyList<BrainPlayer> Players)
{
    /// <summary>The inputs read from an enemy's state machine: its state, its poise and whether it is frozen.</summary>
    public static EnemyBrainInput From(TargetStateMachine body, BodyPose self, IReadOnlyList<BrainPlayer> players) =>
        new(self, body.State, body.Poise.State == PoiseState.Broken, !body.Frozen, players);
}

/// <summary>One zone of a started attack, locked: its data (the windup as its lead) and the pose it is placed from.</summary>
public readonly record struct EnemyZoneStart(TelegraphZone Zone, BodyPose Anchor);

/// <summary>
/// An attack the brain started on this tick (the windup's first tick, which is also the zones' first lead tick): the
/// attack, its target, the caster's locked pose (its guard source) and each zone with its locked anchor.
/// </summary>
public sealed record EnemyAttackStart(EnemyAttack Attack, ulong TargetId, BodyPose CasterPose, IReadOnlyList<EnemyZoneStart> Zones);

/// <summary>
/// One tick's decisions. <see cref="MoveTarget"/> is where to walk (null: stand still). <see cref="Facing"/> is the yaw
/// to face. <see cref="Started"/> is the attack started on this tick. <see cref="CancelZones"/> means the windup was cut
/// short on this tick: its zones end without hitting (<see cref="TelegraphRun.CancelLead"/>). <see cref="Uninterruptible"/>
/// is true in the windup's tail: the owner makes the body <see cref="TargetStateMachine.Unflinchable"/> for this tick's
/// hits, combined with anything else that sets that flag (its spawn grace), not written separately.
/// </summary>
public readonly record struct EnemyBrainOutput(Vector2? MoveTarget, float Facing, EnemyAttackStart? Started, bool CancelZones, bool Uninterruptible);

/// <summary>
/// The decisions one enemy makes, engine-free, so the dungeon server can run the same brain. Step it once per physics
/// tick (<see cref="Step"/>); its timers advance only on ticks where the enemy's own clock does, so hit-stop pauses
/// the windup together with its zones' lead. It goes Idle, Chase, Windup, Attack, Recover, then Chase again.
/// Any body state but standing, or broken poise, interrupts it on the tick it shows, frozen or not: a windup is
/// cancelled (its zones end without hitting) and its slot is given back. Its target is the nearest living player,
/// re-checked every <see cref="EnemyBrainTuning.RetargetTicks"/> while it isn't attacking, and at once when the target
/// is gone or no longer living. It attacks only while holding a slot from the shared <see cref="AttackSlots"/>, and
/// gives the slot back after its recovery, on an interrupt, on death, on a retarget and when it held it too long.
/// </summary>
public sealed class EnemyBrain
{
    private readonly AttackSlots _slots;
    private readonly int[] _cooldownLeft;
    private int _retargetLeft;
    private int _phaseTicks;
    private int _slotHeldTicks;
    private int _currentIndex = -1;

    /// <param name="id">The enemy's id in <paramref name="slots"/>.</param>
    /// <param name="tuning">Sanitized here; <see cref="Problems"/> lists what was replaced.</param>
    /// <param name="slots">Shared by every enemy that can reach the same players.</param>
    public EnemyBrain(ulong id, EnemyBrainTuning tuning, AttackSlots slots)
    {
        Id = id;
        Tuning = tuning.Sanitized(out var problems);
        Problems = problems;
        _slots = slots;
        _cooldownLeft = new int[Tuning.Attacks.Count];
    }

    public ulong Id { get; }

    public EnemyBrainTuning Tuning { get; }

    /// <summary>What sanitizing the tuning replaced, for the caller to log.</summary>
    public IReadOnlyList<string> Problems { get; }

    public BrainPhase Phase { get; private set; } = BrainPhase.Idle;

    /// <summary>The player it goes after, or null.</summary>
    public ulong? TargetId { get; private set; }

    /// <summary>The attack in its windup, attack or recovery, or null.</summary>
    public EnemyAttack? CurrentAttack { get; private set; }

    /// <summary>The attack in progress as it started (locked pose and zones), or null.</summary>
    public EnemyAttackStart? CurrentStart { get; private set; }

    /// <summary>Windup ticks counted so far, the starting tick included (0 outside the windup).</summary>
    public int WindupElapsed => Phase == BrainPhase.Windup ? _phaseTicks : 0;

    /// <summary>Whether it holds an attack slot.</summary>
    public bool HoldsSlot => _slots.HoldsAny(Id);

    /// <summary>Whether the windup is in its uninterruptible tail on this tick.</summary>
    public bool InUninterruptibleTail =>
        Phase == BrainPhase.Windup && CurrentAttack is { } a && _phaseTicks > a.WindupTicks - Math.Min(Tuning.UninterruptibleTailTicks, a.WindupTicks);

    /// <summary>Ticks of its own clock until attack <paramref name="index"/> of <see cref="EnemyBrainTuning.Attacks"/> may start again.</summary>
    public int CooldownLeft(int index) => _cooldownLeft[index];

    /// <summary>Gives back its slot and leaves any line (the enemy is removed).</summary>
    public void Leave() => _slots.Release(Id);

    public EnemyBrainOutput Step(in EnemyBrainInput input)
    {
        if (input.State == TargetState.Dead)
        {
            var wasWindup = Phase == BrainPhase.Windup;
            if (Phase != BrainPhase.Dead) EndAttack(BrainPhase.Dead);
            return new EnemyBrainOutput(null, input.Self.Yaw, null, wasWindup, false);
        }
        if (Phase == BrainPhase.Dead) return new EnemyBrainOutput(null, input.Self.Yaw, null, false, false);
        if (input.State == TargetState.Spawning)
        {
            Phase = BrainPhase.Idle;
            return new EnemyBrainOutput(null, input.Self.Yaw, null, false, false);
        }
        if (input.State != TargetState.Standing || input.PoiseBroken)
        {
            var wasWindup = Phase == BrainPhase.Windup;
            if (Phase != BrainPhase.Interrupted) EndAttack(BrainPhase.Interrupted);
            return new EnemyBrainOutput(null, input.Self.Yaw, null, wasWindup, false);
        }
        if (Phase == BrainPhase.Interrupted) Phase = BrainPhase.Chase;

        if (!input.Ticked) return Hold(input);
        for (var i = 0; i < _cooldownLeft.Length; i++)
            if (_cooldownLeft[i] > 0) _cooldownLeft[i]--;
        if (_retargetLeft > 0) _retargetLeft--;

        switch (Phase)
        {
            case BrainPhase.Windup:
                if (++_phaseTicks > CurrentAttack!.WindupTicks)
                {
                    Phase = BrainPhase.Attack;
                    _phaseTicks = CurrentAttack.ActiveTicks;
                }
                return Hold(input);
            case BrainPhase.Attack:
                if (--_phaseTicks > 0) return Hold(input);
                Phase = BrainPhase.Recover;
                _phaseTicks = CurrentAttack!.RecoveryTicks;
                if (_phaseTicks > 0) return Hold(input);
                FinishAttack();
                break;
            case BrainPhase.Recover:
                if (--_phaseTicks > 0) return Hold(input);
                FinishAttack();
                break;
        }
        return Decide(input);
    }

    // Standing still on a frozen tick or during an attack, with the locked facing while attacking.
    private EnemyBrainOutput Hold(in EnemyBrainInput input) =>
        new(null, CurrentStart?.CasterPose.Yaw ?? input.Self.Yaw, null, false, InUninterruptibleTail);

    private EnemyBrainOutput Decide(in EnemyBrainInput input)
    {
        var current = FindTarget(input);
        if (current is null || !current.Value.Living || _retargetLeft <= 0)
        {
            var nearest = Nearest(input, current);
            _retargetLeft = Tuning.RetargetTicks;
            if (nearest?.Id != TargetId)
            {
                _slots.Release(Id);
                _slotHeldTicks = 0;
                TargetId = nearest?.Id;
            }
            current = nearest;
        }
        if (current is not { } target)
        {
            Phase = BrainPhase.Idle;
            return new EnemyBrainOutput(null, input.Self.Yaw, null, false, false);
        }

        Phase = BrainPhase.Chase;
        var self = input.Self.Position;
        var toTarget = target.Position - self;
        var distance = toTarget.Length();
        var facing = toTarget.LengthSquared() > 1e-8f ? MoveMath.YawOf(toTarget) : input.Self.Yaw;

        var holds = false;
        if (AnyAttackReady)
        {
            holds = _slots.Request(Id, target.Id);
        }
        else if (_slots.IsWaiting(Id))
        {
            _slots.Release(Id);
        }
        if (!holds)
        {
            _slotHeldTicks = 0;
            return new EnemyBrainOutput(HoldPoint(self, target.Position, input.Self.Yaw), facing, null, false, false);
        }

        var attack = ReadyAttackInRange(distance);
        if (attack >= 0 && target.LineOfSight) return StartAttack(input, target, attack, facing);
        if (++_slotHeldTicks > Tuning.SlotTimeoutTicks)
        {
            _slots.Release(Id);
            _slotHeldTicks = 0;
        }
        return new EnemyBrainOutput(target.Position, facing, null, false, false);
    }

    private EnemyBrainOutput StartAttack(in EnemyBrainInput input, BrainPlayer target, int index, float facing)
    {
        var attack = Tuning.Attacks[index];
        var caster = new BodyPose(input.Self.Position, facing);
        var zones = new List<EnemyZoneStart>(attack.Zones.Count);
        foreach (var zone in attack.Zones)
        {
            var anchor = zone.Anchor == ZoneAnchor.Target ? new BodyPose(target.Position, facing) : caster;
            zones.Add(new EnemyZoneStart(attack.ZoneData(zone), anchor));
        }
        var start = new EnemyAttackStart(attack, target.Id, caster, zones);
        CurrentAttack = attack;
        CurrentStart = start;
        _currentIndex = index;
        Phase = BrainPhase.Windup;
        _phaseTicks = 1;
        _slotHeldTicks = 0;
        return new EnemyBrainOutput(null, facing, start, false, InUninterruptibleTail);
    }

    private void FinishAttack()
    {
        if (_currentIndex >= 0) _cooldownLeft[_currentIndex] = CurrentAttack!.CooldownTicks;
        EndAttack(BrainPhase.Chase);
    }

    private void EndAttack(BrainPhase next)
    {
        _slots.Release(Id);
        _slotHeldTicks = 0;
        _phaseTicks = 0;
        _currentIndex = -1;
        CurrentAttack = null;
        CurrentStart = null;
        Phase = next;
    }

    private bool AnyAttackReady
    {
        get
        {
            foreach (var left in _cooldownLeft)
                if (left == 0) return true;
            return false;
        }
    }

    private int ReadyAttackInRange(float distance)
    {
        for (var i = 0; i < _cooldownLeft.Length; i++)
            if (_cooldownLeft[i] == 0 && distance <= Tuning.Attacks[i].Range) return i;
        return -1;
    }

    private BrainPlayer? FindTarget(in EnemyBrainInput input)
    {
        if (TargetId is not { } id || input.Players is null) return null;
        foreach (var p in input.Players)
            if (p.Id == id) return p;
        return null;
    }

    // The nearest living player; on a tie the current target stays, else the first listed.
    private static BrainPlayer? Nearest(in EnemyBrainInput input, BrainPlayer? current)
    {
        BrainPlayer? best = null;
        var bestDistance = float.PositiveInfinity;
        if (input.Players is null) return null;
        foreach (var p in input.Players)
        {
            if (!p.Living || !float.IsFinite(p.Position.X) || !float.IsFinite(p.Position.Y)) continue;
            var d = Vector2.DistanceSquared(p.Position, input.Self.Position);
            if (d < bestDistance || (d == bestDistance && current is { Living: true } c && c.Id == p.Id))
            {
                best = p;
                bestDistance = d;
            }
        }
        return best;
    }

    // The spot HoldDistance from the target on the enemy's side of it.
    private Vector2 HoldPoint(Vector2 self, Vector2 target, float selfYaw)
    {
        var fromTarget = self - target;
        var away = fromTarget.LengthSquared() > 1e-8f ? Vector2.Normalize(fromTarget) : -new BodyPose(self, selfYaw).Forward;
        return target + away * Tuning.HoldDistance;
    }
}
