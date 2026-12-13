using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Bosses;

/// <summary>
/// A boss, engine-free: its life (<see cref="Life"/>), its break gauge (<see cref="Gauge"/>) and an
/// <see cref="EnemyBrain"/> whose tactics step through the current phase's pattern instead of choosing.
/// <list type="bullet">
/// <item>Super armor: while the gauge isn't broken, landed hits deal damage but never flinch it or knock it back,
/// launchers don't launch it, and it takes no hit-stop (<see cref="TargetStateMachine.ReceivesHitStop"/>), so its own
/// tick stays the world tick.</item>
/// <item>Each landed hit lowers the gauge by its break value (<see cref="HitEvent.BreakDamageDealt"/>), except while it is
/// held at a phase floor. A perfect
/// guard (<see cref="PerfectGuarded"/>) staggers it for <see cref="BossTuning.StaggerTicks"/> and lowers the gauge by
/// <see cref="BossTuning.PerfectGuardBreak"/>. When the gauge empties it is broken for <see cref="BossTuning.BrokenTicks"/>:
/// it staggers, its pattern stops (a windup is cancelled), it takes hit-stop, and hits flinch, launch and juggle it.
/// Once that time is over, hits are absorbed (no flinch, no launch, no pop), so it lands, gets up and stands within one
/// airtime plus its downed and get-up time; the gauge stays broken until it stands, then refills and the pattern
/// resumes from its next attack.</item>
/// <item>Phases: HP can't drop below the next phase's threshold (<see cref="TargetHealth.MinHp"/>). Once HP is there
/// and the current phase has started an attack, the next phase starts when the current attack is over (never mid-attack),
/// from its first step, with no wait.</item>
/// </list>
/// Each physics tick the owner calls <see cref="Step"/> (before stepping the attack's zones, as for any enemy brain),
/// then steps <see cref="TargetStateMachine"/> (<c>Life.State</c>); hits go through <see cref="ApplyHit(in HitEvent, Vector3, float)"/>.
/// </summary>
public sealed class Boss
{
    private readonly int[] _thresholdHp;
    private readonly Dictionary<string, int> _attackIndex = [];
    private int _attacksInPhase;
    private BossPatternStep? _chosen;

    /// <param name="id">The boss's id (in <paramref name="slots"/>, which a boss never takes).</param>
    /// <param name="tuning">Sanitized and checked here; <see cref="Problems"/> lists what was replaced.</param>
    /// <param name="slots">The room's slots; a boss uses <see cref="SlotClass.None"/>.</param>
    /// <param name="rules">The player numbers the avoidability check uses (null: the defaults).</param>
    public Boss(ulong id, BossTuning tuning, AttackSlots slots, BossAvoidabilityRules? rules = null)
        : this(id, new CheckedBossTuning(tuning, rules), slots)
    {
    }

    /// <summary>A boss from tuning that was sanitized and checked once (<see cref="CheckedBossTuning"/>), so the check doesn't run again.</summary>
    public Boss(ulong id, CheckedBossTuning tuning, AttackSlots slots)
    {
        Tuning = tuning.Tuning;
        Problems = tuning.Problems;
        Life = new EnemyLife(Tuning.Body);
        Gauge = new BreakGauge(Tuning.BreakGauge, Tuning.BrokenTicks);
        Brain = new EnemyBrain(id, Tuning.Brain, slots, new BossTactics(this));
        for (var i = 0; i < Brain.Tuning.Attacks.Count; i++) _attackIndex[Brain.Tuning.Attacks[i].Id] = i;
        _thresholdHp = Tuning.Phases.Select(p => p.ThresholdHp(Life.Health.MaxHp)).ToArray();
        Life.State.Unflinchable = true;
        EnterPhase(0);
    }

    public ulong Id => Brain.Id;

    public BossTuning Tuning { get; }

    /// <summary>What sanitizing the tuning replaced, for the caller to log.</summary>
    public IReadOnlyList<string> Problems { get; }

    public EnemyLife Life { get; }

    public EnemyBrain Brain { get; }

    public BreakGauge Gauge { get; }

    /// <summary>The current phase's index in <see cref="BossTuning.Phases"/>.</summary>
    public int PhaseIndex { get; private set; }

    /// <summary>The index of the step in the current phase's pattern that starts next.</summary>
    public int StepIndex { get; private set; }

    /// <summary>Ticks of its clock it still waits (while ready to attack) before the next step may start.</summary>
    public int WaitLeft { get; private set; }

    /// <summary>Hits can't move it: its gauge isn't broken.</summary>
    public bool SuperArmor => !Gauge.IsBroken;

    /// <summary>HP is at the next phase's threshold and the current phase has started an attack: the next phase starts once the current attack is over.</summary>
    public bool PhaseChangePending =>
        PhaseIndex + 1 < _thresholdHp.Length && _attacksInPhase > 0 && Life.Health.Hp <= _thresholdHp[PhaseIndex + 1];

    /// <summary>
    /// One physics tick, before the zones step: counts the gauge down (refilling it once its time is over and the body
    /// stands), steps the brain, and sets the body's super armor for this tick's hits.
    /// </summary>
    public EnemyBrainOutput Step(BodyPose self, IReadOnlyList<BrainPlayer> players)
    {
        var body = Life.State;
        var ticked = !body.Frozen;
        if (ticked) Gauge.Step(body.State);
        // Launches and pops only during the broken time: past it no hit starts a fresh airtime, so the break stays bounded.
        body.GaugeBroken = Gauge.BrokenTimeRunning;
        body.ReceivesHitStop = Gauge.IsBroken;
        var output = Brain.Step(EnemyBrainInput.From(body, self, players) with { GaugeBroken = Gauge.IsBroken });
        if (output.Started is not null && _chosen is { } step)
        {
            _attacksInPhase++;
            WaitLeft = step.WaitTicks;
            StepIndex = (StepIndex + 1) % Tuning.Phases[PhaseIndex].Pattern.Count;
        }
        else if (ticked && Brain.Phase == BrainPhase.Chase && WaitLeft > 0)
        {
            WaitLeft--;
        }
        _chosen = null;
        // Past the broken time hits stop flinching it even before it stands: otherwise steady hits would flinch-lock it forever.
        body.Unflinchable = !Gauge.BrokenTimeRunning || output.Uninterruptible;
        return output;
    }

    /// <summary>
    /// Applies a resolved hit: a landed one first lowers the gauge (a hit that empties it breaks the boss, then reacts on
    /// the broken boss, so a launcher that breaks it launches it), then deals its damage down to the phase floor and reacts.
    /// </summary>
    public EnemyHitResult ApplyHit(in HitEvent hit, Vector3 away, float tickSeconds = TargetStateMachine.DefaultTickSeconds)
    {
        if (Life.IsDead) return new EnemyHitResult(false, TargetReaction.Ignored);
        // Held at a phase floor it loses no HP, so the hit doesn't break either.
        var heldAtFloor = Life.Health.MinHp > 0 && Life.Health.Hp <= Life.Health.MinHp;
        if (!heldAtFloor && Life.State.Posture == TargetPosture.Upright && Gauge.TakeBreak(hit.BreakDamageDealt)) Break();
        return Life.ApplyHit(hit, away, tickSeconds);
    }

    /// <summary>Applies a resolved hit, knocking back along the event's own <see cref="HitEvent.Push"/>.</summary>
    public EnemyHitResult ApplyHit(in HitEvent hit, float tickSeconds = TargetStateMachine.DefaultTickSeconds) =>
        ApplyHit(hit, new Vector3(hit.Push.X, 0f, hit.Push.Y), tickSeconds);

    /// <summary>A player perfect-guarded one of its attacks: it staggers for its stagger length and the gauge drops by the chunk.</summary>
    public void PerfectGuarded()
    {
        if (Life.IsDead || Life.State.State == TargetState.Spawning) return;
        Life.State.Stagger();
        if (Gauge.TakeBreak(Tuning.PerfectGuardBreak)) Break();
    }

    private void Break()
    {
        var body = Life.State;
        body.GaugeBroken = true;
        body.ReceivesHitStop = true;
        body.Unflinchable = false;
        body.Stagger();
    }

    private void EnterPhase(int index)
    {
        PhaseIndex = index;
        StepIndex = 0;
        WaitLeft = 0;
        _attacksInPhase = 0;
        Life.Health.MinHp = index + 1 < _thresholdHp.Length ? _thresholdHp[index + 1] : 0;
    }

    // Called by the tactics only while the brain chases, so a pending phase never starts mid-attack.
    private BossPatternStep? NextStep()
    {
        if (PhaseChangePending) EnterPhase(PhaseIndex + 1);
        if (Tuning.Phases.Count == 0) return null;
        return Tuning.Phases[PhaseIndex].Pattern[StepIndex];
    }

    private sealed class BossTactics(Boss boss) : IEnemyTactics
    {
        public int ChooseAttack(in TacticsContext context)
        {
            if (boss.NextStep() is not { } step || boss.WaitLeft > 0) return -1;
            var index = boss._attackIndex[step.AttackId];
            if (context.Distance > context.Tuning.Attacks[index].Range) return -1;
            boss._chosen = step;
            return index;
        }

        // Walks at the target until the next step's attack reaches it, then stands (facing it).
        public Vector2? MoveTarget(in TacticsContext context)
        {
            if (boss.NextStep() is not { } step) return null;
            var range = context.Tuning.Attacks[boss._attackIndex[step.AttackId]].Range;
            return context.Distance > range ? context.Target.Position : null;
        }
    }
}
