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

    /// <summary>Going after its target: where its tactics say (by default to attack range with a slot, to the hold distance without one).</summary>
    Chase,

    /// <summary>The attack's zones show; facing and zones are locked.</summary>
    Windup,

    /// <summary>The attack's active ticks: its zones hit.</summary>
    Attack,

    /// <summary>After the active ticks, before it can act again.</summary>
    Recover,

    /// <summary>Its body isn't standing (flinch, stagger, airborne, downed, getting up), or its poise or break gauge is broken.</summary>
    Interrupted,

    /// <summary>Dead: final.</summary>
    Dead,
}

/// <summary>A player as an enemy sees it. <see cref="Living"/> false players are never targeted; <see cref="LineOfSight"/> false ones aren't swung at.</summary>
public readonly record struct BrainPlayer(ulong Id, Vector2 Position, bool Living = true, bool LineOfSight = true);

/// <summary>
/// One tick's inputs: the enemy's ground pose, its body's state, whether its poise is broken, whether its own clock
/// advanced on this physics tick (false while frozen by hit-stop), the players it can go after, and whether its break
/// gauge is broken (bosses).
/// </summary>
public readonly record struct EnemyBrainInput(BodyPose Self, TargetState State, bool PoiseBroken, bool Ticked, IReadOnlyList<BrainPlayer> Players, bool GaugeBroken = false)
{
    /// <summary>The inputs read from an enemy's state machine: its state, its poise, its gauge and whether it is frozen.</summary>
    public static EnemyBrainInput From(TargetStateMachine body, BodyPose self, IReadOnlyList<BrainPlayer> players) =>
        new(self, body.State, body.Poise.State == PoiseState.Broken, !body.Frozen, players, body.GaugeBroken);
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
/// short on this tick, or the active part of an attack with delayed zones: its zones still in their lead end without
/// hitting (<see cref="TelegraphRun.CancelLead"/>); active ones run out. The owner steps the brain
/// and cancels before stepping that tick's zones, or a zone whose lead runs out on this tick would still hit.
/// <see cref="Uninterruptible"/> is true while the windup can't be interrupted: the owner makes the body <see cref="TargetStateMachine.Unflinchable"/> for
/// this tick's hits, combined with anything else that sets that flag (its spawn grace), not written separately, and
/// sets <see cref="TargetStateMachine.HoldsPoise"/> from it alone, so the windup can't break its poise either.
/// </summary>
public readonly record struct EnemyBrainOutput(Vector2? MoveTarget, float Facing, EnemyAttackStart? Started, bool CancelZones, bool Uninterruptible);

/// <summary>
/// The decisions one enemy makes, engine-free, so the dungeon server can run the same brain. Step it once per physics
/// tick, before stepping its zones (<see cref="Step"/>); its timers advance only on ticks where the enemy's own clock
/// does, so hit-stop pauses the windup together with its zones' lead. It goes Idle, Chase, Windup, Attack, Recover, then Chase again.
/// Any body state but standing, or broken poise or gauge, interrupts it on the tick it shows, frozen or not: a windup is
/// cancelled (its zones end without hitting), its slot is given back, and its next windup can't be interrupted at all, so
/// mashing can never keep it from attacking. Otherwise only the windup's last <see cref="EnemyBrainTuning.UninterruptibleTailTicks"/>
/// can't be. Its target is the nearest living player: re-checked every <see cref="EnemyBrainTuning.RetargetTicks"/> while
/// chasing, switching only to a player closer by <see cref="EnemyBrainTuning.RetargetMargin"/> and never while holding a
/// slot, and at once when the target is gone or no longer living. It attacks only while holding a slot of its class from
/// the shared <see cref="AttackSlots"/> (bosses use none); while waiting it takes a free slot on another living player within
/// <see cref="EnemyBrainTuning.SlotSwitchDistance"/>. It gives the slot back after its recovery, on an interrupt, on death,
/// on a retarget, on <see cref="Reset"/> and when it held it too long. An attack's cooldown runs from its first active tick.
/// Which attack to start and where to walk come from its <see cref="IEnemyTactics"/> (default <see cref="MeleeTactics"/>).
/// </summary>
public sealed class EnemyBrain
{
    private readonly AttackSlots _slots;
    private readonly IEnemyTactics _tactics;
    private readonly int[] _cooldownLeft;
    private readonly System.Collections.ObjectModel.ReadOnlyCollection<int> _cooldownView;
    private int _retargetLeft;
    private int _phaseTicks;
    private int _slotHeldTicks;
    private int _currentIndex = -1;
    private bool _mayAttack;
    private bool _armorNextWindup;

    /// <param name="id">The enemy's id in <paramref name="slots"/>.</param>
    /// <param name="tuning">Sanitized here; <see cref="Problems"/> lists what was replaced.</param>
    /// <param name="slots">Shared by every enemy that can reach the same players.</param>
    /// <param name="tactics">The archetype's choices; null for <see cref="MeleeTactics"/>.</param>
    public EnemyBrain(ulong id, EnemyBrainTuning tuning, AttackSlots slots, IEnemyTactics? tactics = null)
    {
        Id = id;
        Tuning = tuning.Sanitized(out var problems);
        Problems = problems;
        _slots = slots;
        _tactics = tactics ?? MeleeTactics.Instance;
        _cooldownLeft = new int[Tuning.Attacks.Count];
        _cooldownView = Array.AsReadOnly(_cooldownLeft);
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

    /// <summary>Whether the current windup can't be interrupted at all, because the one before was cancelled.</summary>
    public bool WindupFullyArmored { get; private set; }

    /// <summary>Whether it holds an attack slot.</summary>
    public bool HoldsSlot => _slots.HoldsAny(Id);

    /// <summary>Chasing without leave to attack: waiting for a slot, by default at the hold distance (a stuck check should ignore it).</summary>
    public bool WaitingForSlot => Phase == BrainPhase.Chase && !_mayAttack;

    /// <summary>Whether the windup can't be interrupted on this tick: its tail, or all of it after a cancelled one.</summary>
    public bool InUninterruptibleTail =>
        Phase == BrainPhase.Windup && CurrentAttack is { } a
        && (WindupFullyArmored || _phaseTicks > a.WindupTicks - Math.Min(Tuning.UninterruptibleTailTicks, a.WindupTicks));

    /// <summary>Ticks of its own clock until attack <paramref name="index"/> of <see cref="EnemyBrainTuning.Attacks"/> may start again.</summary>
    public int CooldownLeft(int index) => _cooldownLeft[index];

    /// <summary>Gives back its slot and leaves any line (the enemy is removed).</summary>
    public void Leave() => _slots.Release(Id);

    /// <summary>
    /// Ends any attack and gives back its slot, for a stuck or out-of-bounds enemy being put back at its spawn point. It
    /// re-checks its target on its next step (switching only past the retarget margin, as usual). Returns true when an
    /// attack's zones were showing or hitting: the owner ends them. Does nothing once dead.
    /// </summary>
    public bool Reset()
    {
        if (Phase == BrainPhase.Dead) return false;
        var hadZones = Phase is BrainPhase.Windup or BrainPhase.Attack;
        EndAttack(BrainPhase.Idle);
        _armorNextWindup = false;
        _retargetLeft = 0;
        return hadZones;
    }

    public EnemyBrainOutput Step(in EnemyBrainInput input)
    {
        var wasWindup = Phase == BrainPhase.Windup;
        // A delayed zone may still be in its lead during the active part, so an interrupt there cancels too.
        var cancelOnInterrupt = wasWindup || (Phase == BrainPhase.Attack && CurrentAttack!.MaxZoneDelay > 0);
        if (input.State == TargetState.Dead)
        {
            if (Phase != BrainPhase.Dead)
            {
                EndAttack(BrainPhase.Dead);
                _armorNextWindup = false;
            }
            return Still(input, cancelOnInterrupt);
        }
        if (Phase == BrainPhase.Dead) return Still(input, false);
        if (input.State == TargetState.Spawning)
        {
            EndAttack(BrainPhase.Idle);
            return Still(input, cancelOnInterrupt);
        }
        if (input.Ticked)
        {
            for (var i = 0; i < _cooldownLeft.Length; i++)
                if (_cooldownLeft[i] > 0) _cooldownLeft[i]--;
            if (_retargetLeft > 0) _retargetLeft--;
        }
        if (input.State != TargetState.Standing || input.PoiseBroken || input.GaugeBroken)
        {
            if (Phase != BrainPhase.Interrupted)
            {
                if (wasWindup) _armorNextWindup = true;
                EndAttack(BrainPhase.Interrupted);
            }
            return Still(input, cancelOnInterrupt);
        }
        if (Phase == BrainPhase.Interrupted) Phase = BrainPhase.Chase;

        if (!input.Ticked) return Hold(input);

        switch (Phase)
        {
            case BrainPhase.Windup:
                if (++_phaseTicks > CurrentAttack!.WindupTicks)
                {
                    Phase = BrainPhase.Attack;
                    _phaseTicks = CurrentAttack.ActiveSpanTicks;
                    _cooldownLeft[_currentIndex] = CurrentAttack.CooldownTicks;
                }
                return Hold(input);
            case BrainPhase.Attack:
                if (--_phaseTicks > 0) return Hold(input);
                Phase = BrainPhase.Recover;
                _phaseTicks = CurrentAttack!.RecoveryTicks;
                if (_phaseTicks > 0) return Hold(input);
                EndAttack(BrainPhase.Chase);
                break;
            case BrainPhase.Recover:
                if (--_phaseTicks > 0) return Hold(input);
                EndAttack(BrainPhase.Chase);
                break;
        }
        return Decide(input);
    }

    private static EnemyBrainOutput Still(in EnemyBrainInput input, bool cancelZones) => new(null, input.Self.Yaw, null, cancelZones, false);

    // Standing still on a frozen tick or during an attack, with the locked facing while attacking.
    private EnemyBrainOutput Hold(in EnemyBrainInput input) =>
        new(null, CurrentStart?.CasterPose.Yaw ?? input.Self.Yaw, null, false, InUninterruptibleTail);

    private EnemyBrainOutput Decide(in EnemyBrainInput input)
    {
        var self = input.Self.Position;
        var current = FindTarget(input, TargetId);
        if (current is not { Living: true } || _retargetLeft <= 0)
        {
            _retargetLeft = Tuning.RetargetTicks;
            var nearest = Nearest(input);
            var pick = current;
            if (current is not { Living: true })
                pick = nearest;
            else if (nearest is { } n && n.Id != current.Value.Id && !_slots.HoldsAny(Id)
                     && Vector2.Distance(n.Position, self) + Tuning.RetargetMargin < Vector2.Distance(current.Value.Position, self))
                pick = nearest;
            SwitchTo(pick);
            current = pick;
        }
        if (current is not { } target)
        {
            _mayAttack = false;
            Phase = BrainPhase.Idle;
            return Still(input, false);
        }

        Phase = BrainPhase.Chase;
        var slotClass = Tuning.SlotClass;
        _mayAttack = false;
        if (AnyAttackReady)
        {
            _mayAttack = _slots.Request(Id, target.Id, slotClass);
            if (!_mayAttack && FreeSlotElsewhere(input, target.Id) is { } other)
            {
                SwitchTo(other);
                target = other;
                _retargetLeft = Tuning.RetargetTicks;
                _mayAttack = _slots.Request(Id, target.Id, slotClass);
            }
        }
        else if (_slots.IsWaiting(Id))
        {
            _slots.Release(Id);
        }

        var toTarget = target.Position - self;
        var facing = toTarget.LengthSquared() > 1e-8f ? MoveMath.YawOf(toTarget) : input.Self.Yaw;
        var context = new TacticsContext(input.Self, target, toTarget.Length(), _mayAttack, Tuning, _cooldownView);
        if (_mayAttack && target.LineOfSight)
        {
            var index = _tactics.ChooseAttack(context);
            if (index >= 0 && index < _cooldownLeft.Length && _cooldownLeft[index] == 0) return StartAttack(input, target, index, facing);
        }
        if (!_mayAttack || slotClass == SlotClass.None) _slotHeldTicks = 0;
        else if (++_slotHeldTicks > Tuning.SlotTimeoutTicks)
        {
            _slots.Release(Id);
            _slotHeldTicks = 0;
        }
        return new EnemyBrainOutput(_tactics.MoveTarget(context), facing, null, false, false);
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
        WindupFullyArmored = _armorNextWindup;
        _armorNextWindup = false;
        Phase = BrainPhase.Windup;
        _phaseTicks = 1;
        _slotHeldTicks = 0;
        return new EnemyBrainOutput(null, facing, start, false, InUninterruptibleTail);
    }

    private void SwitchTo(BrainPlayer? player)
    {
        if (player?.Id == TargetId) return;
        _slots.Release(Id);
        _slotHeldTicks = 0;
        TargetId = player?.Id;
    }

    private void EndAttack(BrainPhase next)
    {
        _slots.Release(Id);
        _slotHeldTicks = 0;
        _phaseTicks = 0;
        _currentIndex = -1;
        _mayAttack = false;
        CurrentAttack = null;
        CurrentStart = null;
        WindupFullyArmored = false;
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

    private static BrainPlayer? FindTarget(in EnemyBrainInput input, ulong? id)
    {
        if (id is not { } wanted || input.Players is null) return null;
        foreach (var p in input.Players)
            if (p.Id == wanted) return Usable(p) ? p : null;
        return null;
    }

    private static bool Usable(BrainPlayer p) => p.Living && float.IsFinite(p.Position.X) && float.IsFinite(p.Position.Y);

    // The nearest usable player; on a tie the first listed.
    private static BrainPlayer? Nearest(in EnemyBrainInput input)
    {
        BrainPlayer? best = null;
        var bestDistance = float.PositiveInfinity;
        if (input.Players is null) return null;
        foreach (var p in input.Players)
        {
            if (!Usable(p)) continue;
            var d = Vector2.DistanceSquared(p.Position, input.Self.Position);
            if (d < bestDistance)
            {
                best = p;
                bestDistance = d;
            }
        }
        return best;
    }

    // The nearest other living player within SlotSwitchDistance with a free slot of its class, if any.
    private BrainPlayer? FreeSlotElsewhere(in EnemyBrainInput input, ulong targetId)
    {
        BrainPlayer? best = null;
        var bestDistance = float.PositiveInfinity;
        if (input.Players is null) return null;
        foreach (var p in input.Players)
        {
            if (!Usable(p) || p.Id == targetId || !_slots.HasFreeSlot(p.Id, Tuning.SlotClass)) continue;
            var d = Vector2.Distance(p.Position, input.Self.Position);
            if (d <= Tuning.SlotSwitchDistance && d < bestDistance)
            {
                best = p;
                bestDistance = d;
            }
        }
        return best;
    }
}
