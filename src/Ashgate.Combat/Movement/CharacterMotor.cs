using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Movement;

public enum MotorState
{
    Grounded,
    Airborne,

    /// <summary>Short recovery after a hard landing: slower run, jumping allowed.</summary>
    Landing,

    /// <summary>Committed to a dodge (see <see cref="CharacterMotor.DodgePhase"/>): no run, turn or jump input.</summary>
    Dodging,

    /// <summary>In an attack (see <see cref="CharacterMotor.Chain"/>): no jump; run and turn input per the attack's data.</summary>
    Attacking,

    /// <summary>Guard held (Q) on the ground: slow movement, facing the camera's forward, no jump or attack. A dodge cancels it.</summary>
    Guarding,

    /// <summary>A landed hit's flinch (<see cref="ReactionTuning.FlinchTicks"/>, or the hit's knockback ticks if longer): no action, presses stay buffered, the knockback moves the body.</summary>
    Flinching,

    /// <summary>Floored by a <c>KnocksDown</c> hit (<see cref="ReactionTuning.KnockdownTicks"/>): no input; presses made now are dropped.</summary>
    KnockedDown,

    /// <summary>Getting up after a knockdown (<see cref="ReactionTuning.GetUpTicks"/>): attacks pass over; presses stay buffered.</summary>
    GettingUp,

    /// <summary>Dead (<see cref="CharacterMotor.Die"/>) until <see cref="CharacterMotor.Revive"/>: no input, presses are dropped, attacks pass over.</summary>
    Dead,
}

[Flags]
public enum MotorEvents
{
    None = 0,
    Jumped = 1 << 0,
    LeftGround = 1 << 1,
    Landed = 1 << 2,
    DodgeStarted = 1 << 3,
    DodgeEnded = 1 << 4,

    /// <summary>An attack started: the first of a chain or the next chain step.</summary>
    AttackStarted = 1 << 5,

    /// <summary>The attack state ended: the last attack ran out or a dodge cancelled it.</summary>
    AttackEnded = 1 << 6,

    /// <summary>The launch skill started (always with <see cref="AttackStarted"/> and <see cref="SkillStarted"/>).</summary>
    LauncherStarted = 1 << 7,

    /// <summary>The guard went up (from free, or out of an attack's cancel window).</summary>
    GuardStarted = 1 << 8,

    /// <summary>The guard came down: Q released, a dodge, or the floor lost.</summary>
    GuardEnded = 1 << 9,

    /// <summary>
    /// Q was pressed this tick after at least <see cref="GuardTuning.FreshPressTicks"/> ticks
    /// released: the press opens the perfect-guard window (whether or not the guard can go up yet).
    /// </summary>
    FreshGuardPress = 1 << 10,

    /// <summary>The down attack started (always with <see cref="AttackStarted"/>).</summary>
    DownAttackStarted = 1 << 11,

    /// <summary>The air slam started (always with <see cref="AttackStarted"/>).</summary>
    SlamStarted = 1 << 12,

    /// <summary>A landed hit started a flinch (from <see cref="CharacterMotor.TakeHit"/>).</summary>
    Flinched = 1 << 13,

    /// <summary>A landed <c>KnocksDown</c> hit floored the character (from <see cref="CharacterMotor.TakeHit"/>).</summary>
    KnockedDown = 1 << 14,

    /// <summary>The get-up started (the floored ticks ran out).</summary>
    GetUpStarted = 1 << 15,

    /// <summary>A flinch or a get-up ended: the character is free again on this tick.</summary>
    ReactionEnded = 1 << 16,

    /// <summary>A skill started (always with <see cref="AttackStarted"/>); <see cref="AttackChain.Skill"/> says which.</summary>
    SkillStarted = 1 << 17,
}

/// <summary>
/// One tick of movement intent: camera-relative <paramref name="Move"/>
/// (X right, Y forward, length at most 1), the camera yaw it is relative to,
/// whether Jump is held (releasing early makes a shorter jump), whether Guard
/// is held, whether Guard was pressed this tick (a tap shorter than a tick
/// is pressed but not held), and how far the feet are above the floor below
/// (<paramref name="FloorDistance"/>, metres; infinity when there is none), which
/// the air slam's minimum height reads, and whether the body rests on an enemy
/// (<paramref name="OnEnemy"/>: never floor, but it ends the slam's drop like a landing), with the
/// horizontal push off it (<paramref name="EnemyPush"/>, m/s, zero when not on one), the only sideways
/// speed the slam keeps. <paramref name="AttackHeld"/> (LMB) and <paramref name="DodgeHeld"/> (Shift) held, for long presses;
/// <paramref name="HeldSkillSlots"/> the skillbar keys held (<see cref="RawInput.SkillBit"/> bits), for the movement skill's run.
/// </summary>
public readonly record struct MotorInput(Vector2 Move, float CameraYaw, bool JumpHeld, bool GuardHeld = false, bool GuardPressed = false, float FloorDistance = 0f,
    bool OnEnemy = false, Vector2 EnemyPush = default, bool AttackHeld = false, bool DodgeHeld = false, int HeldSkillSlots = 0);

/// <summary>
/// Run, turn, jump, land, dodge, basic and aerial attacks, skills (the launcher among them), the down attack, the air slam, guard, holstering
/// and reactions to landed hits (flinch, knockback, knockdown and get-up), without an engine. Each physics tick the
/// client calls <see cref="Step"/> with the floor contact from its last
/// physics move, moves the body by <see cref="Velocity"/>, and hands back the
/// velocity the collision response left with <see cref="SyncVelocity"/>.
/// Velocity is world space (Y up); <see cref="Yaw"/> is the facing.
/// </summary>
public sealed class CharacterMotor
{
    private int _airTicks;
    private bool _coyote;
    private bool _onFloor;
    private float _lastVerticalSpeed;

    // Motor steps since the current floor contact began (0 on the landing tick), -1 while off the floor.
    private int _floorTicks = -1;
    private const int MaxFloorTicks = 1 << 20;

    // Run momentum carried into an attack, braked toward what its MoveSpeedFactor allows; the lunge adds to it.
    private Vector2 _attackDrift;

    // The guard's own walking velocity (like _attackDrift), so the pushback doesn't bleed into it.
    private Vector2 _guardMove;
    private Vector2 _pushPerTick;
    private int _pushTicksLeft;

    // Pushback directions reported since the last step, summed so two blocks on one tick don't depend on event order.
    private Vector2 _pendingPush;
    private int _blockStunTicks;
    private int _attackLockTicks;
    private const int ManyTicks = int.MaxValue / 2;

    // Steps into the current flinch, knockdown or get-up (-1 between the hit and the first step after it).
    private int _reactionTick = -1;
    private Vector2 _knockbackVelocity;
    private int _knockbackTicksLeft;
    private int _flinchTicks;

    // The skill actions of the last Step, which the launcher's cooldown is read from between steps.
    private BufferedSkillActions? _skills;
    private readonly Func<ResolvedSkill, bool> _mayEnterSkill;

    // A long press in progress: the skill the L1 or dodge that started it may become, and the steps since that action's first tick.
    private LongPressFrom _longPressFrom;
    private LongPressCandidate _longPress;
    private int _longPressAge;

    // The camera-relative direction the current dodge was given (on its press, or within the direction lenience).
    private Direction _dodgeHeld;

    // The direction held on the press that started the running skill.
    private Direction _skillPressDirection;

    // The running skill was halted (HaltSkillMoves); cleared when the next skill starts.
    private bool _skillMovesHalted;

    // The halt came inside the skill's super armor window, which then lasts until the skill ends.
    private bool _haltedInSuperArmor;

    // Ticks into the movement skill's run (-1: none), and the skillbar slot that fired the skill (0: a long dodge, held on W and Shift).
    private int _runTick = -1;
    private int _runSlot;

    // A run that ended after a step (a halt) holds the recovery's first tick once more, so the whole recovery still plays.
    private bool _holdRecoveryStart;

    // Run ticks in a row that covered too little ground (SkillData.RunStallTicks).
    private int _runStalledTicks;

    private enum LongPressFrom
    {
        None,
        Attack,
        Dodge,
    }

    public CharacterMotor(MovementTuning tuning, float yaw = 0f, DodgeTuning? dodge = null, AttackChainTuning? attacks = null, GuardTuning? guard = null,
        ReactionTuning? reactions = null)
    {
        Tuning = tuning;
        Dodge = dodge ?? new DodgeTuning();
        Guard = guard ?? new GuardTuning();
        Reactions = reactions ?? new ReactionTuning();
        Chain = new AttackChain(attacks ?? new AttackChainTuning());
        Yaw = MoveMath.WrapAngle(yaw);
        _mayEnterSkill = s => MayEnterSkill(s.Id);
    }

    public ReactionTuning Reactions { get; }

    /// <summary>Flinching, floored or getting up, as of the last <see cref="Step"/> or <see cref="TakeHit"/>.</summary>
    public bool IsReacting => State is MotorState.Flinching or MotorState.KnockedDown or MotorState.GettingUp;

    /// <summary>Ticks left of the get-up's invulnerable window; starting an attack, guard or dodge ends it.</summary>
    public int GetUpInvulnerableTicksLeft { get; private set; }

    /// <summary>Ticks left of the knockdown-loop guard: while above 0, a <c>KnocksDown</c> hit only flinches.</summary>
    public int KnockdownGuardTicksLeft { get; private set; }

    /// <summary>Steps into the current flinch, knockdown or get-up (0 on its first step; -1 before it, or when not reacting).</summary>
    public int ReactionTick => _reactionTick;

    /// <summary>Ticks of knockback left (the push runs only while reacting).</summary>
    public int KnockbackTicksLeft => _knockbackTicksLeft;

    /// <summary>How the body lies, as far as hits care: every attack, the down attack included, passes over a floored, getting-up or dead player.</summary>
    public TargetPosture Posture => State switch
    {
        MotorState.KnockedDown => TargetPosture.Floored,
        MotorState.GettingUp => TargetPosture.GettingUp,
        MotorState.Dead => TargetPosture.Dead,
        _ => TargetPosture.Upright,
    };

    public MovementTuning Tuning { get; }

    public DodgeTuning Dodge { get; }

    public GuardTuning Guard { get; }

    /// <summary>Guard up, as of the last <see cref="Step"/>.</summary>
    public bool IsGuarding => State == MotorState.Guarding;

    /// <summary>
    /// Ticks in a row with Q released, as of the last <see cref="Step"/> (0 while held; large before any press). Starting a skill
    /// with a perfect-guard window sets it to 0 like a Q press.
    /// </summary>
    public int GuardReleasedTicks { get; private set; } = ManyTicks;

    /// <summary>
    /// The latest perfect-guard skill use started with Q released for at least <see cref="GuardTuning.FreshPressTicks"/>, so it
    /// gets its perfect-guard window; otherwise that use's guard window only blocks.
    /// </summary>
    public bool SkillPerfectGuard { get; private set; }

    /// <summary>Ticks of pushback left.</summary>
    public int PushbackTicksLeft => _pushTicksLeft;

    /// <summary>Ticks left in which a block holds the guard up (no release, dodge or attack), as of the last <see cref="Step"/>.</summary>
    public int BlockStunTicksLeft => _blockStunTicks;

    /// <summary>Ticks left before an attack can start after the guard came down (<see cref="GuardTuning.GuardReleaseTicks"/>).</summary>
    public int GuardReleaseTicksLeft => _attackLockTicks;

    /// <summary>The pushback part of this tick's <see cref="Velocity"/> (X, Z), zero when there is none.</summary>
    public Vector2 PushbackVelocity { get; private set; }

    /// <summary>The current attack, its phase and chain step, as of the last <see cref="Step"/>.</summary>
    public AttackChain Chain { get; }

    /// <summary>Starts airborne; the first floor contact grounds it without a hard landing.</summary>
    public MotorState State { get; private set; } = MotorState.Airborne;

    public Vector3 Velocity { get; private set; }

    /// <summary>Facing yaw in radians (see <see cref="MoveMath"/>).</summary>
    public float Yaw { get; private set; }

    /// <summary>Ticks left in <see cref="MotorState.Landing"/>, else 0.</summary>
    public int LandingTicksLeft { get; private set; }

    /// <summary>Tick of the current dodge (0 = the tick it started), or -1 when not dodging.</summary>
    public int DodgeTick { get; private set; } = -1;

    public DodgePhase DodgePhase => State == MotorState.Dodging ? Dodge.PhaseAt(DodgeTick) : DodgePhase.None;

    /// <summary>In the dodge's, the get-up's or a skill's invulnerable window, as of the last <see cref="Step"/>.</summary>
    public bool IsInvulnerable => DodgePhase == DodgePhase.Invulnerable || GetUpInvulnerableTicksLeft > 0 || InSkillWindow(s => s.InvulnerableWindow);

    /// <summary>
    /// In a running skill's guard window, as of the last <see cref="Step"/>: frontal hits are blocked like the Guard's, orange ones
    /// too, with the skill's own perfect-guard window (<see cref="GuardFor"/>).
    /// </summary>
    public bool InSkillGuard => InSkillWindow(s => s.GuardWindow);

    /// <summary>
    /// In a running skill's super armor window, as of the last <see cref="Step"/>: a landed hit has no effect here
    /// (<see cref="TakeHit"/>), from any attack. A skill with <see cref="SkillData.KeepsSuperArmorWhenHalted"/> halted inside
    /// that window (<see cref="HaltSkillMoves"/>) keeps it through the recovery it skipped to, until it ends.
    /// </summary>
    public bool HasSuperArmor => InSkillWindow(s => s.SuperArmorWindow) || (_haltedInSuperArmor && SkillMovesHalted);

    /// <summary>The resolver's <see cref="TargetSnapshot.SuperArmor"/>: the running skill's damage resistance in its super armor window, else null.</summary>
    public int? SuperArmorResistance => HasSuperArmor ? Chain.Skill!.Data.SuperArmorResistance : null;

    /// <summary>
    /// The side (<see cref="Direction.Left"/> or <see cref="Direction.Right"/>) the running skill goes toward when its long-press
    /// step names A or D (the side swing), from the A or D held on its press; <see cref="Direction.None"/> otherwise.
    /// </summary>
    public Direction SkillSide => State == MotorState.Attacking && Chain.Skill is { } skill ? SkillInput.SideOf(skill.Data, _skillPressDirection) : Direction.None;

    /// <summary>
    /// In the air in the active ticks of a running skill that hovers (<see cref="SkillData.HoversInAir"/>): no gravity, the
    /// height holds.
    /// </summary>
    public bool IsHovering => !_onFloor && State == MotorState.Attacking && Chain.Skill is { Data.HoversInAir: true } && Chain.Phase == AttackPhase.Active;

    private bool InSkillWindow(Func<SkillData, TickWindow> window) =>
        State == MotorState.Attacking && Chain.Skill is { } skill && window(skill.Data).Contains(Chain.Tick);

    /// <summary>
    /// In the movement skill's run (<see cref="SkillData.RunBlast"/>), as of the last <see cref="Step"/>: past its last active tick
    /// with its keys still held (from a long dodge W and Shift, from a skillbar key that key or W), on the ground, going on at
    /// <see cref="SkillData.RunPerTick"/> with no super armor. The chain holds on the skill's first recovery tick meanwhile.
    /// From its tick <see cref="AttackData.RecoveryTicks"/> on (<see cref="RunExitOpen"/>) an attack, a skill, the down attack, a dodge,
    /// the guard or a jump ends it and starts at once, so holding never skips the recovery. Releasing the keys, or a ledge
    /// (<see cref="HaltAtLedge"/>), ends it into what is left of the recovery after the run's ticks so far (none from that tick on);
    /// a halt (<see cref="HaltSkillMoves"/>, also from a wall or a blocking body: <see cref="TrackRunProgress"/>) or losing the floor
    /// ends it into the skill's whole recovery; a landed hit ends it with its reaction.
    /// </summary>
    public bool IsRunning => _runTick >= 0 && State == MotorState.Attacking && Chain.Skill is { Data.HasRun: true };

    /// <summary>Ticks into the run (0 on its first), or -1 when not running; the run blasts count from it.</summary>
    public int RunTick => IsRunning ? _runTick : -1;

    /// <summary>
    /// The run's exits (an attack, a skill, the down attack, a dodge, the guard, a jump) start at once: in the run from its tick
    /// <see cref="AttackData.RecoveryTicks"/> on, where the skill's recovery would have ended without the run; a press before then waits.
    /// </summary>
    private bool RunExitOpen => IsRunning && _runTick >= Chain.Skill!.Frames.RecoveryTicks;
    /// <summary>
    /// Whether a run blast (<see cref="ResolvedSkill.RunBlast"/>) is live this tick: its window, counted from each blast's start
    /// every <see cref="SkillData.RunBlastIntervalTicks"/> run ticks, holds <see cref="RunTick"/>. False when not running.
    /// </summary>
    public bool IsRunBlastLive => RunBlastAt is { } at && Chain.Skill!.RunBlast!.Hit.Window.Contains(at);

    /// <summary>A run blast starts this tick (a new activation): live, on its window's first tick.</summary>
    public bool RunBlastStartsNow => IsRunBlastLive && RunBlastAt == Chain.Skill!.RunBlast!.Hit.Window.Start;

    private int? RunBlastAt => IsRunning && Chain.Skill!.RunBlast is not null ? _runTick % Math.Max(1, Chain.Skill.Data.RunBlastIntervalTicks) : null;

    private bool RunKeysHeld(MotorInput input)
    {
        var forward = Directions.FromMove(input.Move) == Direction.Forward;
        if (_runSlot is < 1 or > CommandTranslator.SkillSlots) return forward && input.DodgeHeld;
        return forward || (input.HeldSkillSlots & RawInput.SkillBit(_runSlot)) != 0;
    }

    /// <summary>
    /// The guard the hit resolver sees (<see cref="TargetSnapshot.Guard"/>): the raised Guard with its perfect-guard window
    /// from <paramref name="freshPressTick"/>; a skill's guard window, which holds orange attacks, with the skill's perfect-guard
    /// window (this use's, passives included) from <paramref name="skillStartTick"/> (the world tick the running skill started, -1 for none; none for a use that
    /// started without a fresh guard budget, <see cref="SkillPerfectGuard"/>); or null when
    /// neither is up. Both ticks are on the claims' clock.
    /// </summary>
    public GuardSnapshot? GuardFor(long freshPressTick, long skillStartTick = -1) =>
        IsGuarding ? new GuardSnapshot(freshPressTick, Guard.PerfectGuardTicks, Guard.ArcDegrees)
        : InSkillGuard ? new GuardSnapshot(skillStartTick, SkillPerfectGuard ? Chain.Skill!.PerfectGuardTicks : 0, Guard.ArcDegrees, HoldsGuardBreak: true)
        : null;

    /// <summary>World ground direction (X, Z) of the current or last dodge, unit length.</summary>
    public Vector2 DodgeDirection { get; private set; }

    /// <summary>The current or last dodge is a backstep (no direction held).</summary>
    public bool DodgeIsBackstep { get; private set; }

    /// <summary>
    /// On the ground, landing, or within coyote time after walking off an edge,
    /// as of the floor contact <see cref="Step"/> last applied. Never while dodging.
    /// </summary>
    public bool CanJump => State switch
    {
        MotorState.Grounded or MotorState.Landing => true,
        MotorState.Airborne => _coyote && _airTicks <= Tuning.CoyoteTicks,
        _ => false,
    };

    /// <summary>
    /// On the ground (or landing) and not already dodging, guarding outside a block's stun,
    /// or on the ground inside an attack's dodge cancel window or the movement skill's run.
    /// </summary>
    public bool CanDodge => State is MotorState.Grounded or MotorState.Landing
        || (State == MotorState.Guarding && _blockStunTicks == 0)
        || (State == MotorState.Attacking && _onFloor && (Chain.CanCancel(AttackCancels.Dodge) || RunExitOpen));

    /// <summary>On the ground (or landing) and free, on the ground inside an attack's guard cancel window, or in the movement skill's run.</summary>
    public bool CanGuard => State is MotorState.Grounded or MotorState.Landing
        || (State == MotorState.Attacking && _onFloor && (Chain.CanCancel(AttackCancels.Guard) || RunExitOpen));

    /// <summary>
    /// On the ground (or landing) and free, and not within <see cref="GuardTuning.GuardReleaseTicks"/>
    /// of the guard coming down: a click starts a new chain.
    /// </summary>
    public bool CanAttack => (State is MotorState.Grounded or MotorState.Landing) && _attackLockTicks == 0;

    /// <summary>The aerial chain already ran in this airtime; it resets on the next floor contact.</summary>
    public bool AirChainSpent { get; private set; }

    /// <summary>The slam already ran in this airtime; it resets on the next floor contact (an enemy is no floor).</summary>
    public bool SlamSpent { get; private set; }

    /// <summary>
    /// Free in the air with this airtime's aerial chain unused, and not within <see cref="GuardTuning.GuardReleaseTicks"/>
    /// of the guard coming down (also when it came down because the floor was lost): an LMB click starts it.
    /// </summary>
    public bool CanAirAttack => State == MotorState.Airborne && !AirChainSpent && _attackLockTicks == 0;

    /// <summary>
    /// Gameplay ticks until the launch skill may start again (0 = ready, also without one), read from the skill actions of
    /// the last <see cref="Step"/> (<see cref="BufferedSkillActions.LaunchSkillId"/>'s cooldown).
    /// </summary>
    public int LauncherCooldownLeft => _skills is { LaunchSkillId: { } id } skills ? skills.User.Cooldowns.TicksLeft(id) : 0;

    /// <summary>
    /// The last <see cref="Step"/> had a launch skill, it is off cooldown, and the character is on the ground and free (not within
    /// <see cref="GuardTuning.GuardReleaseTicks"/> of the guard coming down) or where a skill may cut its attack short (<see cref="MayEnterSkill"/>).
    /// MP and the rest of <see cref="SkillUser.CanFire"/> aren't checked.
    /// </summary>
    public bool CanLaunch => _skills?.LaunchSkillId is { } id && LauncherCooldownLeft == 0 && _onFloor && MayEnterSkill(id);

    /// <summary>
    /// Whether the motor lets skill <paramref name="skillId"/> start now, apart from <see cref="SkillUser.CanFire"/>: free on the
    /// ground or in the air outside the guard-release lock; inside a basic attack's skill cancel window (<see cref="AttackCancels.Skill"/>);
    /// or inside a running skill's cancel window when it lists <paramref name="skillId"/> in <see cref="SkillData.CancelInto"/>, never itself;
    /// or in the movement skill's run (<see cref="IsRunning"/>), any other skill.
    /// </summary>
    public bool MayEnterSkill(string skillId) => State switch
    {
        MotorState.Grounded or MotorState.Landing or MotorState.Airborne => _attackLockTicks == 0,
        MotorState.Attacking => Chain.Skill is { } running
            ? running.Id != skillId && (RunExitOpen || (Chain.InSkillCancelWindow && running.Data.CancelInto.Contains(skillId)))
            : Chain.CanCancel(AttackCancels.Skill),
        _ => false,
    };

    /// <summary>
    /// The slam hasn't run in this airtime, the feet are at least <see cref="AttackChainTuning.SlamMinHeight"/> above the floor below, and the
    /// character is free in the air (outside the guard-release lock) or in the air inside an attack's slam cancel window.
    /// </summary>
    public bool CanSlam(float floorDistance) => !_onFloor && !SlamSpent
        && floorDistance >= Chain.Tuning.SlamMinHeight
        && ((State == MotorState.Airborne && _attackLockTicks == 0) || (State == MotorState.Attacking && Chain.CanCancel(AttackCancels.Slam)));

    /// <summary>
    /// Free on the ground (not within <see cref="GuardTuning.GuardReleaseTicks"/> of the guard coming down),
    /// or on the ground inside an attack's down attack cancel window or the movement skill's run.
    /// </summary>
    public bool CanDownAttack => (State is MotorState.Grounded or MotorState.Landing && _attackLockTicks == 0)
        || (State == MotorState.Attacking && _onFloor && (Chain.CanCancel(AttackCancels.DownAttack) || RunExitOpen));

    /// <summary>
    /// Weapons stowed: moving is an automatic sprint at <see cref="MovementTuning.SprintSpeed"/>.
    /// Jumps and dodges keep it; starting an attack draws on the same tick.
    /// </summary>
    public bool Holstered { get; private set; }

    /// <summary>On the ground (or landing) and free: a holster press toggles <see cref="Holstered"/>. Never in the air, so it can't change a jump in flight.</summary>
    public bool CanHolster => State is MotorState.Grounded or MotorState.Landing;

    /// <summary>
    /// Advances one tick. <paramref name="onFloor"/> is the floor contact after
    /// the previous move. <paramref name="actions"/> is asked for a Dodge, then
    /// a held Guard is applied, then <paramref name="actions"/> is asked for a Jump,
    /// <paramref name="skills"/> for a skill (a sequence first, then a skillbar key; the launcher is the
    /// <c>S+LMB</c> skill on the ground), <paramref name="downAttacks"/> for an F press
    /// (ground only), <paramref name="launches"/> for the <c>S+LMB</c> sequence in the air (the slam),
    /// and <paramref name="attacks"/> for a click
    /// (a ground or an aerial step), then <paramref name="actions"/>
    /// for a Holster unless an attack or jump started, only when the character
    /// is free to do each, after the floor contact is applied. Without
    /// <paramref name="attacks"/> the character never attacks, without
    /// <paramref name="skills"/> it never starts a skill, without
    /// <paramref name="launches"/> it never slams, and without
    /// <paramref name="downAttacks"/> it never down-attacks. <paramref name="skills"/>' <see cref="SkillUser"/>
    /// gets <see cref="SkillUser.Tick"/> on every step (the gameplay tick, so hit-stop pauses MP and cooldowns) and
    /// <see cref="SkillUser.Land"/> on every step on the floor.
    /// </summary>
    public MotorEvents Step(MotorInput input, bool onFloor, IMotorActions actions, float delta, IAttackActions? attacks = null, ILaunchActions? launches = null,
        IDownAttackActions? downAttacks = null, BufferedSkillActions? skills = null)
    {
        _skills = skills;
        var events = StepOnce(input, onFloor, actions, delta, attacks, launches, downAttacks, skills);
        // The get-up's invulnerability is for standing up, not for acting under.
        if ((events & (MotorEvents.AttackStarted | MotorEvents.GuardStarted | MotorEvents.DodgeStarted)) != 0) GetUpInvulnerableTicksLeft = 0;
        return events;
    }

    private MotorEvents StepOnce(MotorInput input, bool onFloor, IMotorActions actions, float delta, IAttackActions? attacks, ILaunchActions? launches,
        IDownAttackActions? downAttacks, BufferedSkillActions? skills)
    {
        if (_attackLockTicks > 0) _attackLockTicks--;
        skills?.User.Tick();
        PushbackVelocity = Vector2.Zero;
        var wasGuarding = State == MotorState.Guarding;
        var events = UpdateGround(onFloor);
        if (_onFloor) skills?.User.Land();
        events |= AdvanceReaction();
        events |= AdvanceDodge();
        events |= AdvanceAttack(input);
        events |= TrackGuardInput(input);
        var longPress = TrackLongPress(input, skills, out var candidate);
        attacks?.ExpireAttacks();
        StartPendingPushback();

        if (State == MotorState.Dead)
        {
            DropPresses(actions, attacks, downAttacks, skills);
            StepReaction(input, delta);
            return events;
        }

        if (IsReacting)
        {
            // Floored, nothing the player presses counts; flinching or getting up, presses wait in the buffer.
            if (State == MotorState.KnockedDown) DropPresses(actions, attacks, downAttacks, skills);
            StepReaction(input, delta);
            return events;
        }

        // A block's stun holds the guard up even with Q released.
        if (State == MotorState.Guarding && !input.GuardHeld && _blockStunTicks == 0)
            State = LandingTicksLeft > 0 ? MotorState.Landing : MotorState.Grounded;
        if (wasGuarding && State != MotorState.Guarding) events |= EndGuard();

        if (CanDodge && actions.TryTakeDodge(out var press))
        {
            var dodgeFromRun = IsRunning;
            if (State == MotorState.Attacking)
            {
                Chain.Stop();
                events |= MotorEvents.AttackEnded;
            }
            if (State == MotorState.Guarding) events |= EndGuard();
            // The dodge wins over a click, a skill key or F waiting on the same tick, and they don't fire after it.
            attacks?.DropAttacks();
            skills?.DropKeys();
            downAttacks?.DropDownAttacks();
            actions.DropHolster();
            StartDodge(input, press);
            if (dodgeFromRun)
            {
                // Out of a run, at most run speed into the dodge's startup, as the guard and an attack.
                var carried = ClampLength(new Vector2(Velocity.X, Velocity.Z), Tuning.RunSpeed);
                Velocity = new Vector3(carried.X, Velocity.Y, carried.Y);
            }
            events |= MotorEvents.DodgeStarted;
            // Holstered, a long W+Shift stays a plain dodge: the charge fires holstered only from its key.
            if (_onFloor && !Holstered && input.DodgeHeld && skills is not null && skills.TryFindMovementLongPress(press, out var charge))
                BeginLongPress(LongPressFrom.Dodge, charge);
        }

        if (State == MotorState.Dodging)
        {
            if (longPress == LongPressFrom.Dodge && TryLongPress(longPress, candidate, input, actions, attacks, skills!, out var chargeEvents))
            {
                DodgeTick = -1;
                StepAttack(input, delta);
                return events | MotorEvents.DodgeEnded | chargeEvents;
            }
            StepDodge(input, delta);
            return events;
        }

        if (input.GuardHeld && State != MotorState.Guarding && CanGuard)
        {
            var fromRun = IsRunning;
            if (State == MotorState.Attacking)
            {
                Chain.Stop();
                events |= MotorEvents.AttackEnded;
            }
            StartGuard();
            // Out of a run, at most run speed, as an attack out of it.
            if (fromRun) _guardMove = ClampLength(_guardMove, Tuning.RunSpeed);
            events |= MotorEvents.GuardStarted;
        }

        if (State == MotorState.Guarding)
        {
            // No attacking or holstering while guarding: a click, skill key, F or H made now doesn't fire once Q is released.
            attacks?.DropAttacks();
            skills?.DropKeys();
            downAttacks?.DropDownAttacks();
            actions.DropHolster();
            StepGuard(input, delta);
            return events;
        }

        // A jump ends the movement skill's run and goes up as from a run (dodge and guard came first, skills and attacks come after).
        var runJump = RunExitOpen && actions.TryTakeJump();
        if (runJump)
        {
            Chain.Stop();
            _runTick = -1;
            State = MotorState.Grounded;
            events |= MotorEvents.AttackEnded;
            // It carries at most the holstered sprint's speed, so it never jumps further than a sprint jump.
            var carried = ClampLength(new Vector2(Velocity.X, Velocity.Z), Tuning.SprintSpeed);
            Velocity = new Vector3(carried.X, Velocity.Y, carried.Y);
        }

        if (State == MotorState.Attacking)
        {
            // Off a ledge a ground step finishes, but the ground chain needs the floor to go on; the aerial chain goes on in the air.
            if (longPress == LongPressFrom.Attack && TryLongPress(longPress, candidate, input, actions, attacks, skills!, out var longEvents))
            {
                events |= longEvents;
            }
            else if (TrySkill(input, actions, attacks, skills, out var skillEvents))
            {
                events |= skillEvents;
            }
            else if (TryDownAttack(input, actions, downAttacks))
            {
                events |= MotorEvents.AttackStarted | MotorEvents.DownAttackStarted;
            }
            else if (TrySlam(input, actions, launches))
            {
                events |= MotorEvents.AttackStarted | MotorEvents.SlamStarted;
            }
            else if ((_onFloor || Chain.IsAerial) && attacks is not null && TryTakeAttack(attacks, input, actions, skills))
            {
                events |= MotorEvents.AttackStarted;
            }
            StepAttack(input, delta);
            return events;
        }

        var t = Tuning;
        var jumped = runJump || (CanJump && actions.TryTakeJump());
        // A jump wins over a skill, an F press, the slam and a click on the same tick, and they stay waiting.
        if (!jumped && TrySkill(input, actions, attacks, skills, out var freeSkillEvents))
        {
            StepAttack(input, delta);
            return events | freeSkillEvents;
        }
        if (!jumped && TryDownAttack(input, actions, downAttacks))
        {
            StepAttack(input, delta);
            return events | MotorEvents.AttackStarted | MotorEvents.DownAttackStarted;
        }
        if (!jumped && TrySlam(input, actions, launches))
        {
            StepAttack(input, delta);
            return events | MotorEvents.AttackStarted | MotorEvents.SlamStarted;
        }
        if (!jumped && (CanAttack || CanAirAttack) && attacks is not null && TryTakeAttack(attacks, input, actions, skills))
        {
            StepAttack(input, delta);
            return events | MotorEvents.AttackStarted;
        }

        if (!jumped && CanHolster && actions.TryTakeHolster()) Holstered = !Holstered;
        // An H pressed in the air (or on the take-off tick) is gone, not kept for the landing.
        else if (jumped || State == MotorState.Airborne) actions.DropHolster();

        var vy = Velocity.Y;
        if (jumped)
        {
            // Half a gravity step on the launch tick, so the per-tick peak matches JumpHeight.
            vy = MoveMath.JumpSpeed(t.Gravity, t.JumpHeight) - t.Gravity * delta / 2f;
            if (State != MotorState.Airborne) events |= MotorEvents.LeftGround;
            State = MotorState.Airborne;
            LandingTicksLeft = 0;
            _coyote = false;
            events |= MotorEvents.Jumped;
        }

        var wish = WorldWish(input);
        var hasInput = wish.LengthSquared() > 1e-6f;
        var grounded = State != MotorState.Airborne;
        var speed = (Holstered ? t.SprintSpeed : t.RunSpeed) * (State == MotorState.Landing ? t.LandingSpeedFactor : 1f);
        var rate = grounded
            ? hasInput ? t.GroundAcceleration : t.GroundDeceleration
            : hasInput ? t.AirAcceleration : t.AirDeceleration;
        var horizontal = MoveMath.MoveToward(new Vector2(Velocity.X, Velocity.Z), wish * speed, rate * delta);

        if (hasInput) Yaw = MoveMath.TurnToward(Yaw, MoveMath.YawOf(wish), t.TurnSpeedDegrees * MathF.PI / 180f * delta);

        if (!jumped) vy = grounded ? 0f : Fall(vy, input.JumpHeld, delta);

        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
        return events;
    }

    /// <summary>
    /// Cancels this tick's horizontal attack motion (lunge and drift) and the
    /// carried drift, for example because there is no floor ahead. Call after
    /// <see cref="Step"/> and before moving; does nothing unless attacking.
    /// </summary>
    public void StopAttackMotion()
    {
        if (State != MotorState.Attacking) return;
        _attackDrift = Vector2.Zero;
        Velocity = new Vector3(0f, Velocity.Y, 0f);
    }

    /// <summary>
    /// Ends the running skill on this tick as if it had run out, standing or falling (the owner refused it: an ultimate that
    /// reaches its first active tick without the full Wrath gauge it spends). Call after <see cref="Step"/>; returns
    /// <see cref="MotorEvents.AttackEnded"/>, or nothing when no skill runs.
    /// </summary>
    public MotorEvents EndSkill()
    {
        if (State != MotorState.Attacking || !Chain.IsSkill) return MotorEvents.None;
        Chain.Stop();
        _runTick = -1;
        _attackDrift = Vector2.Zero;
        Velocity = new Vector3(0f, Velocity.Y, 0f);
        State = _onFloor ? MotorState.Grounded : MotorState.Airborne;
        _coyote = false;
        return MotorEvents.AttackEnded;
    }

    /// <summary>
    /// The running skill moves no more and skips to its recovery (<see cref="AttackChain.SkipToRecovery"/>): its lunge, its
    /// <see cref="SkillData.Moves"/> and the carried drift stop from this tick, and its windows end with this tick, except super
    /// armor for a skill with <see cref="SkillData.KeepsSuperArmorWhenHalted"/>, which a halt inside it keeps until the skill ends
    /// (the shield charge meeting a target that doesn't move, which may be winding up a swing). A halt in the run (<see cref="IsRunning"/>)
    /// ends it, and the whole recovery follows. Call after <see cref="Step"/>; does nothing unless a skill runs. The next skill moves again.
    /// </summary>
    public void HaltSkillMoves()
    {
        _runStalledTicks = 0;
        if (State != MotorState.Attacking || !Chain.IsSkill) return;
        if (IsRunning)
        {
            _runTick = -1;
            _holdRecoveryStart = true;
        }
        _haltedInSuperArmor = HasSuperArmor && Chain.Skill!.Data.KeepsSuperArmorWhenHalted;
        _skillMovesHalted = true;
        StopAttackMotion();
        Chain.SkipToRecovery();
    }

    /// <summary>
    /// <see cref="HaltSkillMoves"/> because there is no floor ahead. In the run it ends like a release: this tick counts as the
    /// run's last, and only what is left of the recovery follows, so the skill ends where its recovery would have without the
    /// run (on the next tick after a run that long). Call after <see cref="Step"/>.
    /// </summary>
    public void HaltAtLedge()
    {
        var ranTicks = IsRunning ? _runTick : -1;
        HaltSkillMoves();
        if (ranTicks < 0) return;
        _holdRecoveryStart = false;
        // Short of the recovery's last tick, so the skill ends on the next step at the earliest.
        var skip = Math.Min(ranTicks, Chain.Skill!.Frames.RecoveryTicks - 1);
        for (var i = 0; i < skip; i++) Chain.Advance();
    }

    /// <summary>
    /// Ground the body covered this tick along its facing (<paramref name="movedAlong"/>, metres), after it moved, and whether the
    /// move was stopped by something the blasts won't clear (<paramref name="blocked"/>: static world geometry, or a body a blast has already
    /// reached without moving it since). In the run, <see cref="SkillData.RunStallTicks"/> such ticks in a row under <see cref="SkillData.RunStallShare"/> of
    /// <see cref="SkillData.RunPerTick"/> (pressing into a wall or such a body) halt it (<see cref="HaltSkillMoves"/>). A body no blast
    /// has reached yet doesn't count: the next blast pushes it. Does nothing outside the run.
    /// </summary>
    public void TrackRunProgress(float movedAlong, bool blocked)
    {
        if (!IsRunning)
        {
            _runStalledTicks = 0;
            return;
        }
        var data = Chain.Skill!.Data;
        if (!blocked || movedAlong >= data.RunPerTick * data.RunStallShare)
        {
            _runStalledTicks = 0;
            return;
        }
        if (++_runStalledTicks >= data.RunStallTicks) HaltSkillMoves();
    }

    /// <summary>The running skill was halted (<see cref="HaltSkillMoves"/>) and moves no more until it ends.</summary>
    public bool SkillMovesHalted => _skillMovesHalted && State == MotorState.Attacking && Chain.IsSkill;

    /// <summary>
    /// A block: from the next <see cref="Step"/>, pushes the raised guard back along
    /// <paramref name="away"/> (a ground direction, X and Z) by
    /// <see cref="GuardTuning.PushbackDistance"/> over <see cref="GuardTuning.PushbackTicks"/>
    /// steps, and holds the guard up for those steps (block stun: no release,
    /// dodge or attack). Calls before the same step add up, clamped to one full
    /// pushback. Replaces a running pushback. Does nothing unless guarding.
    /// </summary>
    public void Pushback(Vector2 away)
    {
        if (State != MotorState.Guarding || away.LengthSquared() < 1e-8f) return;
        _pendingPush += Vector2.Normalize(away);
    }

    /// <summary>
    /// Cancels the rest of the pushback and its part of this tick's velocity (for example,
    /// no floor behind the guard). The block stun keeps running. Call after <see cref="Step"/>, before moving.
    /// </summary>
    public void CancelPushback()
    {
        if (PushbackVelocity == Vector2.Zero && _pushTicksLeft == 0) return;
        Velocity -= new Vector3(PushbackVelocity.X, 0f, PushbackVelocity.Y);
        PushbackVelocity = Vector2.Zero;
        _pushTicksLeft = 0;
    }

    /// <summary>
    /// A resolved hit on this character. Only a hit that lands (<see cref="HitOutcomes.Lands"/>) does anything: a block,
    /// a perfect guard or an avoided hit causes no flinch, knockback or knockdown. A landed hit cancels an attack, a raised guard,
    /// a dodge (in its startup or recovery: its invulnerable ticks avoid hits)
    /// or a holstered sprint (the weapons stay stowed; the sprint picks up again after) into a flinch, or with
    /// <see cref="HitReaction.KnocksDown"/> into a knockdown, unless the knockdown-loop guard is running, which makes it a flinch.
    /// From the next <see cref="Step"/> the body is pushed along <paramref name="away"/> (ground X, Z) by the reaction's
    /// knockback over its ticks, which run on this motor's steps, so after any hit-stop; the flinch lasts at least that long.
    /// A hit on a floored or getting-up character changes nothing. A hit during a flinch replaces the push but doesn't restart the
    /// flinch, so hits in a row can't keep the player flinching (a <c>KnocksDown</c> one still floors them).
    /// In a skill's super armor window (<see cref="HasSuperArmor"/>) a landed hit changes nothing here, from any attack, orange and
    /// <c>KnocksDown</c> ones included (no flinch, knockdown or knockback; the damage is the caller's).
    /// Returns what ended and what started.
    /// </summary>
    public MotorEvents TakeHit(HitOutcome outcome, Vector2 away, HitReaction reaction, float tickSeconds)
    {
        if (!outcome.Lands() || State is MotorState.KnockedDown or MotorState.GettingUp or MotorState.Dead) return MotorEvents.None;
        if (HasSuperArmor) return MotorEvents.None;
        var events = MotorEvents.None;
        // Only the dodge's invulnerable ticks protect: a hit landing in its startup or recovery cancels it.
        if (State == MotorState.Dodging)
        {
            DodgeTick = -1;
            events |= MotorEvents.DodgeEnded;
        }
        else if (State == MotorState.Attacking)
        {
            Chain.Stop();
            events |= MotorEvents.AttackEnded;
        }
        else if (State == MotorState.Guarding)
        {
            _pushTicksLeft = 0;
            _blockStunTicks = 0;
            _pendingPush = Vector2.Zero;
            PushbackVelocity = Vector2.Zero;
            events |= MotorEvents.GuardEnded;
        }
        // The flinch replaces the guard's release lock: the player is free to act once it ends.
        _attackLockTicks = 0;
        LandingTicksLeft = 0;
        _attackDrift = Vector2.Zero;
        _guardMove = Vector2.Zero;
        Velocity = new Vector3(0f, Velocity.Y, 0f);

        _knockbackVelocity = Vector2.Zero;
        _knockbackTicksLeft = 0;
        var r = reaction.Clamped();
        if (r.HasKnockback && away.LengthSquared() > 1e-8f && tickSeconds > 0f && float.IsFinite(tickSeconds))
        {
            _knockbackVelocity = Vector2.Normalize(away) * (r.KnockbackDistance / (r.KnockbackTicks * tickSeconds));
            _knockbackTicksLeft = r.KnockbackTicks;
        }

        var knocksDown = reaction.KnocksDown && KnockdownGuardTicksLeft == 0;
        if (knocksDown || State != MotorState.Flinching)
        {
            State = knocksDown ? MotorState.KnockedDown : MotorState.Flinching;
            _reactionTick = -1;
            // A push longer than the flinch isn't cut short by it.
            _flinchTicks = Math.Max(Reactions.FlinchTicks, _knockbackTicksLeft);
            events |= knocksDown ? MotorEvents.KnockedDown : MotorEvents.Flinched;
        }
        return events;
    }

    /// <summary>
    /// The character died: an attack, dodge, guard or reaction in progress ends, and it is <see cref="MotorState.Dead"/>
    /// until <see cref="Revive"/>. A running knockback (the killing blow's) carries on; then it stops on the floor, or falls.
    /// Returns what ended; nothing when already dead.
    /// </summary>
    public MotorEvents Die()
    {
        if (State == MotorState.Dead) return MotorEvents.None;
        var events = State switch
        {
            MotorState.Dodging => MotorEvents.DodgeEnded,
            MotorState.Attacking => MotorEvents.AttackEnded,
            MotorState.Guarding => MotorEvents.GuardEnded,
            _ => MotorEvents.None,
        };
        DodgeTick = -1;
        Chain.Stop();
        _pushTicksLeft = 0;
        _blockStunTicks = 0;
        _pendingPush = Vector2.Zero;
        PushbackVelocity = Vector2.Zero;
        _attackLockTicks = 0;
        LandingTicksLeft = 0;
        _attackDrift = Vector2.Zero;
        _guardMove = Vector2.Zero;
        _reactionTick = -1;
        GetUpInvulnerableTicksLeft = 0;
        KnockdownGuardTicksLeft = 0;
        if (_knockbackTicksLeft == 0) Velocity = new Vector3(0f, Velocity.Y, 0f);
        State = MotorState.Dead;
        return events;
    }

    /// <summary>Back on its feet where it lies, free to act on the next <see cref="Step"/>. Returns false unless dead.</summary>
    public bool Revive()
    {
        if (State != MotorState.Dead) return false;
        State = _onFloor ? MotorState.Grounded : MotorState.Airborne;
        _knockbackVelocity = Vector2.Zero;
        _knockbackTicksLeft = 0;
        _coyote = false;
        Velocity = new Vector3(0f, Velocity.Y, 0f);
        return true;
    }

    /// <summary>Counts the reaction's ticks: a flinch ends after its ticks, a knockdown turns into the get-up, and the get-up ends free with the loop guard running.</summary>
    private MotorEvents AdvanceReaction()
    {
        if (GetUpInvulnerableTicksLeft > 0) GetUpInvulnerableTicksLeft--;
        if (KnockdownGuardTicksLeft > 0) KnockdownGuardTicksLeft--;
        if (!IsReacting) return MotorEvents.None;
        _reactionTick++;
        var r = Reactions;
        if (State == MotorState.Flinching)
            return _reactionTick >= _flinchTicks ? EndReaction() : MotorEvents.None;
        if (State == MotorState.KnockedDown)
        {
            if (_reactionTick < r.KnockdownTicks) return MotorEvents.None;
            _reactionTick = 0;
            State = MotorState.GettingUp;
            GetUpInvulnerableTicksLeft = r.GetUpInvulnerableTicks;
            var events = MotorEvents.GetUpStarted;
            if (r.GetUpTicks > 0) return events;
            KnockdownGuardTicksLeft = r.KnockdownGuardTicks;
            return events | EndReaction();
        }
        if (_reactionTick < r.GetUpTicks) return MotorEvents.None;
        KnockdownGuardTicksLeft = r.KnockdownGuardTicks;
        return EndReaction();
    }

    private MotorEvents EndReaction()
    {
        State = _onFloor ? MotorState.Grounded : MotorState.Airborne;
        _reactionTick = -1;
        _knockbackTicksLeft = 0;
        // The push ends with the reaction: on the floor it doesn't carry on as run momentum.
        if (_onFloor) Velocity = new Vector3(0f, Velocity.Y, 0f);
        _coyote = false;
        return MotorEvents.ReactionEnded;
    }

    /// <summary>The knockback while it lasts, then a stop on the floor (air braking off it); no run, turn or jump input.</summary>
    private void StepReaction(MotorInput input, float delta)
    {
        Vector2 horizontal;
        if (_knockbackTicksLeft > 0)
        {
            _knockbackTicksLeft--;
            horizontal = _knockbackVelocity;
        }
        else
        {
            var current = new Vector2(Velocity.X, Velocity.Z);
            horizontal = _onFloor ? Vector2.Zero : MoveMath.MoveToward(current, Vector2.Zero, Tuning.AirDeceleration * delta);
        }
        var vy = _onFloor ? 0f : Fall(Velocity.Y, input.JumpHeld, delta);
        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
    }

    /// <summary>Uses up every waiting press, so nothing made while floored fires after the get-up.</summary>
    private static void DropPresses(IMotorActions actions, IAttackActions? attacks, IDownAttackActions? downAttacks, BufferedSkillActions? skills)
    {
        actions.DropAll();
        attacks?.DropAttacks();
        downAttacks?.DropDownAttacks();
        skills?.DropKeys();
    }

    private void StartPendingPushback()
    {
        var push = _pendingPush;
        _pendingPush = Vector2.Zero;
        if (State != MotorState.Guarding || push.LengthSquared() < 1e-8f) return;
        if (push.LengthSquared() > 1f) push = Vector2.Normalize(push);
        _pushPerTick = push * Guard.PushbackPerTick;
        _pushTicksLeft = Guard.PushbackTicks;
        _blockStunTicks = Guard.PushbackTicks;
    }

    /// <summary>Takes the velocity left after the physics move (walls and ceilings remove parts of it).</summary>
    public void SyncVelocity(Vector3 velocity) => Velocity = velocity;

    /// <summary>Stops all motion (and any dodge) and faces <paramref name="yaw"/>, airborne until the next floor contact (teleports).</summary>
    public void Reset(float yaw)
    {
        Velocity = Vector3.Zero;
        Yaw = MoveMath.WrapAngle(yaw);
        State = MotorState.Airborne;
        LandingTicksLeft = 0;
        DodgeTick = -1;
        Chain.Stop();
        _attackDrift = Vector2.Zero;
        _guardMove = Vector2.Zero;
        _pushTicksLeft = 0;
        _pendingPush = Vector2.Zero;
        _blockStunTicks = 0;
        _attackLockTicks = 0;
        PushbackVelocity = Vector2.Zero;
        GuardReleasedTicks = ManyTicks;
        SkillPerfectGuard = false;
        _airTicks = 0;
        _coyote = false;
        _onFloor = false;
        _floorTicks = -1;
        AirChainSpent = false;
        SlamSpent = false;
        _lastVerticalSpeed = 0f;
        _reactionTick = -1;
        _knockbackVelocity = Vector2.Zero;
        _knockbackTicksLeft = 0;
        GetUpInvulnerableTicksLeft = 0;
        KnockdownGuardTicksLeft = 0;
    }

    private static Vector2 WorldWish(MotorInput input)
    {
        var move = input.Move.LengthSquared() > 1f ? Vector2.Normalize(input.Move) : input.Move;
        return MoveMath.ToWorld(move, input.CameraYaw);
    }

    private float Fall(float vy, bool jumpHeld, float delta)
    {
        var gravity = Tuning.Gravity;
        if (vy < 0f) gravity *= Tuning.FallGravityMultiplier;
        else if (!jumpHeld) gravity *= Tuning.JumpReleaseGravityMultiplier;
        return MathF.Max(vy - gravity * delta, -Tuning.MaxFallSpeed);
    }

    /// <summary>
    /// Direction: the move held now (any length, diagonals included); else the
    /// direction held when Dodge was pressed (a buffered press); else a backstep.
    /// </summary>
    private void StartDodge(MotorInput input, InputCommand press)
    {
        var wish = WorldWish(input);
        _dodgeHeld = wish.LengthSquared() > 1e-6f ? Directions.FromMove(input.Move) : press.Direction;
        if (wish.LengthSquared() <= 1e-6f) wish = MoveMath.ToWorld(Directions.ToVector(press.Direction), press.CameraYaw);
        DodgeIsBackstep = wish.LengthSquared() <= 1e-6f;
        DodgeDirection = DodgeIsBackstep ? -MoveMath.ToWorld(new Vector2(0, 1), Yaw) : Vector2.Normalize(wish);
        State = MotorState.Dodging;
        LandingTicksLeft = 0;
        DodgeTick = 0;
    }

    private MotorEvents AdvanceDodge()
    {
        if (State != MotorState.Dodging) return MotorEvents.None;
        if (++DodgeTick < Dodge.TotalTicks) return MotorEvents.None;
        DodgeTick = -1;
        State = _onFloor ? MotorState.Grounded : MotorState.Airborne;
        _coyote = false;
        return MotorEvents.DodgeEnded;
    }

    private void StepDodge(MotorInput input, float delta)
    {
        if (DodgeIsBackstep && DodgeTick >= 1 && DodgeTick <= Dodge.DirectionLenienceTicks)
        {
            var wish = WorldWish(input);
            if (wish.LengthSquared() > 1e-6f)
            {
                DodgeDirection = Vector2.Normalize(wish);
                DodgeIsBackstep = false;
                _dodgeHeld = Directions.FromMove(input.Move);
            }
        }

        var current = new Vector2(Velocity.X, Velocity.Z);
        var horizontal = DodgePhase switch
        {
            DodgePhase.Startup => MoveMath.MoveToward(current, Vector2.Zero, Tuning.GroundDeceleration * delta),
            DodgePhase.Invulnerable => DodgeDirection * (Dodge.DistancePerTick / delta),
            // Off a ledge the recovery doesn't stop dead in mid-air; momentum decays like air braking.
            _ => _onFloor ? Vector2.Zero : MoveMath.MoveToward(current, Vector2.Zero, Tuning.AirDeceleration * delta),
        };
        var vy = _onFloor ? 0f : Fall(Velocity.Y, input.JumpHeld, delta);
        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
    }

    /// <summary>
    /// Starts the step the newest waiting click starts now, if any: a ground step
    /// on the floor, an aerial step in the air (the motor state on this tick decides).
    /// Taking it uses up every waiting click and a waiting holster press. A click
    /// that starts nothing yet keeps waiting. With a direction held (now, or when
    /// the click was pressed) the attack faces the camera's forward as of now;
    /// with none it keeps the current facing.
    /// </summary>
    private bool TryTakeAttack(IAttackActions attacks, MotorInput input, IMotorActions actions, BufferedSkillActions? skills)
    {
        if (!attacks.TryPeekAttack(out var click) || AttackButtons.Of(click.Kind) is not { } button) return false;
        var air = State == MotorState.Airborne || Chain.IsAerial;
        if (air)
        {
            if (Chain.NextAirFor(button) is not { } airStep || (airStep == 1 && AirChainSpent)) return false;
            attacks.DropAttacks();
            actions.DropHolster();
            EnterAttack(input, click);
            Chain.StartAir(airStep);
            AirChainSpent = true;
            return true;
        }
        // Out of the movement skill's run a click starts a new chain, as when free.
        if ((RunExitOpen ? new ChainStep(button, 1) : Chain.NextFor(button)) is not { } step) return false;
        attacks.DropAttacks();
        actions.DropHolster();
        EnterAttack(input, click);
        Chain.Start(step);
        // Only an L1 starting a new chain can become a long-press skill (the side swing), never a later step or RMB.
        if (step == L1 && input.AttackHeld && skills is not null && skills.TryFindLongPress(click, airborne: false, out var candidate))
            BeginLongPress(LongPressFrom.Attack, candidate);
        return true;
    }

    private static readonly ChainStep L1 = new(AttackButton.Left, 1);

    private void BeginLongPress(LongPressFrom from, LongPressCandidate candidate)
    {
        _longPressFrom = from;
        _longPress = candidate;
        _longPressAge = 0;
    }

    /// <summary>
    /// Counts a long press in progress on every step. It ends when the action that started it is no longer running (cut short,
    /// replaced, a hit, a knockdown) or its button is released. On the step its button has been held for
    /// <see cref="SkillInputTuning.LongPressTicks"/> of the action's ticks it ends too, and returns where it came from, with
    /// its <paramref name="candidate"/>, for this step to try; <see cref="LongPressFrom.None"/> on any other step.
    /// </summary>
    private LongPressFrom TrackLongPress(MotorInput input, BufferedSkillActions? skills, out LongPressCandidate candidate)
    {
        candidate = _longPress;
        var from = _longPressFrom;
        if (from == LongPressFrom.None) return LongPressFrom.None;
        var actionTick = from == LongPressFrom.Attack
            ? State == MotorState.Attacking && Chain.Step == L1 ? Chain.Tick : -1
            : State == MotorState.Dodging ? DodgeTick : -1;
        var held = from == LongPressFrom.Attack ? input.AttackHeld : input.DodgeHeld;
        _longPressAge++;
        var going = skills is not null && actionTick == _longPressAge && held;
        if (going && _longPressAge + 1 < skills!.Input.Tuning.LongPressTicks) return LongPressFrom.None;
        _longPressFrom = LongPressFrom.None;
        _longPress = default;
        return going ? from : LongPressFrom.None;
    }

    /// <summary>
    /// At the threshold: with the direction still held (the side held on the click for the side swing; forward, and a forward
    /// dodge on the ground, for the movement skill) and the skill able to fire, the running L1 or dodge is cut short and the
    /// skill starts on this tick. Otherwise nothing changes.
    /// </summary>
    private bool TryLongPress(LongPressFrom from, LongPressCandidate candidate, MotorInput input, IMotorActions actions, IAttackActions? attacks,
        BufferedSkillActions skills, out MotorEvents started)
    {
        started = MotorEvents.None;
        var held = Directions.FromMove(input.Move);
        var directionHeld = from == LongPressFrom.Attack
            ? held == candidate.Press.Direction
            : _onFloor && _dodgeHeld == Direction.Forward && held == Direction.Forward;
        if (!directionHeld) return false;
        var airborne = !_onFloor;
        var read = skills.ReadLongPress(candidate, airborne);
        // A learned movement skill refused for its cooldown or MP shows the same cue as a refused key; the dodge goes on.
        if (from == LongPressFrom.Dodge && read.Refusal.DimsSlot()) skills.CountRefusedLongPress(read);
        if (read.Outcome != SkillPressOutcome.Fire || !TryStartSkill(input, actions, attacks, skills, read.Skill!, candidate.Press, airborne, out started)) return false;
        skills.UseKeysFor(candidate.SkillId);
        // The movement skill goes along the dodge it cut short.
        if (from == LongPressFrom.Dodge) Yaw = MoveMath.YawOf(DodgeDirection);
        return true;
    }

    /// <summary>
    /// Starts a skill when one may start now (<see cref="MayEnterSkill"/> and <see cref="SkillUser.CanFire"/>): a sequence
    /// first, then the skillbar key that decides (<see cref="SkillInput.ReadKey"/>). A sequence press made before the current
    /// floor contact began (in the air) never fires a skill on the ground. A key that may fire but can't start yet waits in the
    /// buffer; a sequence or key for a skill on cooldown or short of MP is used up and starts nothing (design.md: no fallback).
    /// </summary>
    private bool TrySkill(MotorInput input, IMotorActions actions, IAttackActions? attacks, BufferedSkillActions? skills, out MotorEvents started)
    {
        started = MotorEvents.None;
        if (skills is null) return false;
        var airborne = !_onFloor;
        if (skills.TryFireSequence(airborne, airborne ? int.MaxValue : _floorTicks, _mayEnterSkill, out var sequence))
        {
            skills.UseKeysFor(sequence.SkillId!);
            return TryStartSkill(input, actions, attacks, skills, sequence.Skill!, sequence.Press, airborne, out started);
        }
        var key = skills.ReadKey(airborne, _mayEnterSkill);
        if (key.Outcome == SkillPressOutcome.Fire && TryStartSkill(input, actions, attacks, skills, key.Skill!, key.Press, airborne, out started))
        {
            skills.UseKey(key);
            return true;
        }
        if (key.Outcome == SkillPressOutcome.Spent) skills.UseKey(key);
        return false;
    }

    /// <summary>
    /// Starts <paramref name="skill"/> on its first tick when <see cref="SkillUser.TryStart"/> pays its MP and starts its
    /// cooldown (false, and nothing changes, if it refuses), facing and drawing like any attack and using up every waiting
    /// click and a waiting holster press.
    /// </summary>
    private bool TryStartSkill(MotorInput input, IMotorActions actions, IAttackActions? attacks, BufferedSkillActions skills, ResolvedSkill skill,
        InputCommand press, bool airborne, out MotorEvents started)
    {
        started = MotorEvents.None;
        if (!skills.User.TryStart(skill, airborne, skills.WrathFull, out _)) return false;
        actions.DropHolster();
        attacks?.DropAttacks();
        EnterAttack(input, press);
        // The movement skill goes along the camera's forward, a direction held or not; from a long dodge TryLongPress turns it to the dodge's.
        // It carries no momentum either, so it covers exactly its data distance in a straight line.
        if (skill.Data.Role == SkillRole.Movement)
        {
            Yaw = MoveMath.WrapAngle(input.CameraYaw);
            _attackDrift = Vector2.Zero;
        }
        _skillMovesHalted = false;
        _haltedInSuperArmor = false;
        _runTick = -1;
        _holdRecoveryStart = false;
        _runSlot = press.Kind == CommandKind.Skill ? press.Slot : 0;
        _skillPressDirection = press.Direction;
        var launcher = skill.Id == skills.LaunchSkillId;
        Chain.StartSkill(skill, launcher);
        if (skill.Data.PerfectGuardTicks > 0)
        {
            // Q and perfect-guard skills share one fresh-press budget: the start counts as a guard press.
            SkillPerfectGuard = GuardReleasedTicks >= Guard.FreshPressTicks;
            GuardReleasedTicks = 0;
        }
        started = MotorEvents.AttackStarted | MotorEvents.SkillStarted | (launcher ? MotorEvents.LauncherStarted : MotorEvents.None);
        return true;
    }

    /// <summary>Starts the air slam when it may start (high enough) and the <c>S+LMB</c> sequence fires; it faces and draws like any attack.</summary>
    private bool TrySlam(MotorInput input, IMotorActions actions, ILaunchActions? launches)
    {
        if (launches is null || !CanSlam(input.FloorDistance) || !launches.TryTakeLaunch(int.MaxValue, out var press)) return false;
        actions.DropHolster();
        EnterAttack(input, press);
        Chain.StartSlam();
        SlamSpent = true;
        Velocity = Vector3.Zero;
        return true;
    }

    /// <summary>Starts the down attack when it may start and an F press is waiting; it faces, draws and drops a waiting holster press like any attack.</summary>
    private bool TryDownAttack(MotorInput input, IMotorActions actions, IDownAttackActions? downAttacks)
    {
        if (downAttacks is null || !CanDownAttack || !downAttacks.TryTakeDownAttack(out var press)) return false;
        actions.DropHolster();
        EnterAttack(input, press);
        Chain.StartDownAttack();
        return true;
    }

    private void EnterAttack(MotorInput input, InputCommand click)
    {
        // Out of the movement skill's run as out of a run: at most run-speed momentum.
        if (State != MotorState.Attacking || RunExitOpen) _attackDrift = ClampLength(new Vector2(Velocity.X, Velocity.Z), Tuning.RunSpeed);
        _runTick = -1;
        _holdRecoveryStart = false;
        if (Directions.FromMove(input.Move) != Direction.None || click.Direction != Direction.None)
            Yaw = MoveMath.WrapAngle(input.CameraYaw);
        State = MotorState.Attacking;
        LandingTicksLeft = 0;
        Holstered = false;
    }

    // Every attack started while free carries at most run-speed momentum, so one out of the holstered sprint reaches no further than one out of a run.
    private static Vector2 ClampLength(Vector2 v, float max) => v.LengthSquared() > max * max ? Vector2.Normalize(v) * max : v;

    /// <summary>
    /// Moves the attack on a tick. A floor contact ends an aerial attack on that tick (the
    /// character is free to act on it) and takes the slam from its drop into its recovery;
    /// so does resting on an enemy, so a slam onto an enemy's head ends too.
    /// </summary>
    private MotorEvents AdvanceAttack(MotorInput input)
    {
        if (_runTick >= 0 && !IsRunning) _runTick = -1;
        if (State != MotorState.Attacking) return MotorEvents.None;
        if (_holdRecoveryStart)
        {
            _holdRecoveryStart = false;
            return MotorEvents.None;
        }
        if (IsRunning)
        {
            if (_onFloor && RunKeysHeld(input))
            {
                _runTick++;
                return MotorEvents.None;
            }
            var ranTicks = _runTick + 1;
            _runTick = -1;
            // No floor: the run ends, and this tick is the first of the skill's whole recovery.
            if (!_onFloor) return MotorEvents.None;
            // Released keys: this tick stands where the next run tick would, and only the recovery the run hadn't covered is left.
            var released = false;
            for (var i = 0; i < ranTicks && !released; i++) released = Chain.Advance();
            if (!released) return MotorEvents.None;
            State = MotorState.Grounded;
            _coyote = false;
            // Free as out of a run: at most run speed.
            var carried = ClampLength(new Vector2(Velocity.X, Velocity.Z), Tuning.RunSpeed);
            Velocity = new Vector3(carried.X, Velocity.Y, carried.Y);
            return MotorEvents.AttackEnded;
        }
        var ended = false;
        if (Chain.Skill is { Data.HasRun: true } running && !SkillMovesHalted && _onFloor && Chain.Tick == running.Data.ActiveTicks.End && RunKeysHeld(input))
        {
            // The run holds the chain on the recovery's first tick; a skill with no recovery just ends.
            ended = Chain.Advance();
            if (!ended)
            {
                _runTick = 0;
                _runStalledTicks = 0;
                return MotorEvents.None;
            }
        }
        else if (_onFloor && Chain.IsAerial)
        {
            ended = true;
            Chain.Stop();
        }
        else if ((_onFloor || input.OnEnemy) && Chain.IsSlam && Chain.Phase != AttackPhase.Recovery) ended = Chain.LandSlam();
        else ended = Chain.Advance();
        if (!ended) return MotorEvents.None;
        State = _onFloor ? MotorState.Grounded : MotorState.Airborne;
        _coyote = false;
        return MotorEvents.AttackEnded;
    }

    private void StepAttack(MotorInput input, float delta)
    {
        var attack = Chain.Attack!;
        var t = Tuning;
        if (Chain.IsSlam && Chain.Phase != AttackPhase.Recovery)
        {
            // Straight down: a hang in place during startup, then the drop. Only the push off an enemy is kept
            // sideways, so what a steep contact hands back each tick never adds up into a skid.
            _attackDrift = Vector2.Zero;
            var drop = Chain.Phase == AttackPhase.Active ? -Chain.Tuning.SlamFallSpeed : 0f;
            Velocity = new Vector3(input.EnemyPush.X, drop, input.EnemyPush.Y);
            _lastVerticalSpeed = drop;
            return;
        }

        var wish = WorldWish(input);
        var hasInput = wish.LengthSquared() > 1e-6f;
        if (hasInput && attack.TurnSpeedFactor > 0f)
            Yaw = MoveMath.TurnToward(Yaw, MoveMath.YawOf(wish), t.TurnSpeedDegrees * attack.TurnSpeedFactor * MathF.PI / 180f * delta);

        // In the air the carried momentum brakes like any air movement, so an aerial attack or a skill doesn't stop a running jump dead.
        var air = (Chain.IsAerial || Chain.IsSkill) && !_onFloor;
        var target = wish * (t.RunSpeed * attack.MoveSpeedFactor);
        // In the air, a held direction the attack doesn't follow (target speed 0) must not brake harder than letting go.
        var rate = air
            ? target.LengthSquared() > 1e-6f ? t.AirAcceleration : t.AirDeceleration
            : hasInput ? t.GroundAcceleration : t.GroundDeceleration;
        _attackDrift = MoveMath.MoveToward(_attackDrift, target, rate * delta);
        if (SkillMovesHalted) _attackDrift = Vector2.Zero;
        var along = SkillMovesHalted ? 0f
            : IsRunning ? Chain.Skill!.Data.RunPerTick
            : (Chain.Phase is AttackPhase.Startup or AttackPhase.Active ? attack.LungePerTick : 0f) + SkillMovePerTick();
        var lunge = along != 0f ? MoveMath.ToWorld(new Vector2(0, 1), Yaw) * (along / delta) : Vector2.Zero;
        var horizontal = _attackDrift + lunge;
        // A slam that landed on an enemy slides off it during the recovery instead of standing there.
        if (Chain.IsSlam) horizontal += input.EnemyPush;
        var vy = _onFloor || IsHovering ? 0f : Chain.IsAerial ? AerialFall(Velocity.Y, input.JumpHeld, delta) : Fall(Velocity.Y, input.JumpHeld, delta);
        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
    }

    /// <summary>Metres along the facing the running skill's <see cref="SkillData.Moves"/> cover on this tick of it; below 0 backward.</summary>
    private float SkillMovePerTick()
    {
        if (Chain.Skill is not { } skill) return 0f;
        var sum = 0f;
        foreach (var move in skill.Data.Moves)
            if (move.Ticks.Contains(Chain.Tick)) sum += move.PerTick;
        return sum;
    }

    /// <summary>During an aerial attack: rising as usual, falling with less gravity and at most <see cref="AttackChainTuning.AirAttackMaxFallSpeed"/>.</summary>
    private float AerialFall(float vy, bool jumpHeld, float delta)
    {
        if (vy > 0f) return Fall(vy, jumpHeld, delta);
        var a = Chain.Tuning;
        return MathF.Max(vy - Tuning.Gravity * a.AirAttackGravityFactor * delta, -a.AirAttackMaxFallSpeed);
    }

    /// <summary>Counts the ticks Q stays released and flags a press that comes after enough of them.</summary>
    private MotorEvents TrackGuardInput(MotorInput input)
    {
        var fresh = input.GuardPressed && GuardReleasedTicks >= Guard.FreshPressTicks;
        GuardReleasedTicks = input.GuardHeld || input.GuardPressed ? 0 : Math.Min(GuardReleasedTicks + 1, ManyTicks);
        return fresh ? MotorEvents.FreshGuardPress : MotorEvents.None;
    }

    /// <summary>
    /// The guard faces the camera's forward from its first tick (<see cref="StepGuard"/>), whether or not a
    /// direction is held. Run momentum brakes toward the guard's walking speed.
    /// A hard landing's slow-down keeps counting and comes back if the guard drops before it ends.
    /// Like an attack, it draws the weapons on the same tick when holstered.
    /// </summary>
    private void StartGuard()
    {
        _guardMove = new Vector2(Velocity.X, Velocity.Z);
        _pushTicksLeft = 0;
        _blockStunTicks = 0;
        State = MotorState.Guarding;
        Holstered = false;
    }

    private MotorEvents EndGuard()
    {
        // Without the pushback's last tick, so it doesn't carry on as run momentum.
        Velocity = new Vector3(_guardMove.X, Velocity.Y, _guardMove.Y);
        _pushTicksLeft = 0;
        _blockStunTicks = 0;
        _attackLockTicks = Guard.GuardReleaseTicks;
        return MotorEvents.GuardEnded;
    }

    /// <summary>
    /// Faces the camera's forward on every tick, at once (also in block stun and pushback), so the frontal arc
    /// follows the mouse; slow camera-relative movement in any direction (strafing, backing off), plus the pushback.
    /// </summary>
    private void StepGuard(MotorInput input, float delta)
    {
        Yaw = MoveMath.WrapAngle(input.CameraYaw);
        var t = Tuning;
        var wish = WorldWish(input);
        var rate = wish.LengthSquared() > 1e-6f ? t.GroundAcceleration : t.GroundDeceleration;
        _guardMove = MoveMath.MoveToward(_guardMove, wish * (t.RunSpeed * Guard.MoveSpeedFactor), rate * delta);
        var push = Vector2.Zero;
        if (_pushTicksLeft > 0)
        {
            _pushTicksLeft--;
            push = _pushPerTick / delta;
        }
        if (_blockStunTicks > 0) _blockStunTicks--;
        PushbackVelocity = push;
        var horizontal = _guardMove + push;
        Velocity = new Vector3(horizontal.X, 0f, horizontal.Y);
        _lastVerticalSpeed = 0f;
    }

    private MotorEvents UpdateGround(bool onFloor)
    {
        var wasOnFloor = _onFloor;
        _onFloor = onFloor;
        _floorTicks = onFloor ? Math.Min(_floorTicks + 1, MaxFloorTicks) : -1;
        if (onFloor)
        {
            AirChainSpent = false;
            SlamSpent = false;
        }
        if (State is MotorState.Dodging or MotorState.Attacking or MotorState.Dead || IsReacting)
        {
            // Dodging, attacking, dead or reacting to a hit off a ledge falls but stays committed; the state settles when it ends.
            if (onFloor) _airTicks = 0;
            else _airTicks++;
            if (onFloor == wasOnFloor) return MotorEvents.None;
            return onFloor ? MotorEvents.Landed : MotorEvents.LeftGround;
        }

        if (onFloor)
        {
            _airTicks = 0;
            _coyote = true;
            if (State == MotorState.Airborne)
            {
                var hard = -_lastVerticalSpeed >= Tuning.LandingMinFallSpeed && Tuning.LandingTicks > 0;
                State = hard ? MotorState.Landing : MotorState.Grounded;
                LandingTicksLeft = hard ? Tuning.LandingTicks : 0;
                return MotorEvents.Landed;
            }
            if (State == MotorState.Landing && --LandingTicksLeft <= 0)
            {
                LandingTicksLeft = 0;
                State = MotorState.Grounded;
            }
            // A guard raised during a hard landing keeps the slow-down counting (it comes back if the guard drops).
            if (State == MotorState.Guarding && LandingTicksLeft > 0) LandingTicksLeft--;
            return MotorEvents.None;
        }

        _airTicks++;
        if (State == MotorState.Airborne) return MotorEvents.None;
        State = MotorState.Airborne;
        LandingTicksLeft = 0;
        return MotorEvents.LeftGround;
    }
}
