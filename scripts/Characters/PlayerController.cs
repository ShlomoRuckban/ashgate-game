using System;
using System.Collections.Generic;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Dev;
using Ashgate.Hits;
using Ashgate.Run;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The player's body. Each gameplay tick (<see cref="PlayerInput.Clock"/>) it reads
/// the <see cref="PlayerInput"/> frame (never raw keys), runs the engine-free
/// <see cref="CharacterMotor"/>, moves with <c>MoveAndSlide</c> and turns to the
/// motor's facing. While the clock is paused the body stays where it is.
/// Basic attacks come from the same motor step: during an attack's active
/// ticks its <see cref="Hitbox"/> is live, stepped on the gameplay tick, and
/// hits go through the <see cref="HitPipeline"/>. A landed hit's hit-stop,
/// dealt or taken, holds the gameplay clock (motor, hitboxes and swing pose freeze).
/// Tunables are the exported properties below.
/// </summary>
public partial class PlayerController : CharacterBody3D, IDevCheatTarget, IHittable
{
    /// <summary>Group the player is in, so tools (camera, dev console) can find it from any scene.</summary>
    public const string Group = IDevCheatTarget.PlayerGroup;

    [Export] public NodePath PlayerInputPath { get; set; } = "../PlayerInput";

    /// <summary>Visual root, squashed during the landing state.</summary>
    [Export] public NodePath VisualPath { get; set; } = "Character";

    [ExportGroup("Run")]
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float RunSpeed { get; set; } = 6f;

    /// <summary>Move speed while holstered; keep it above chained dodges (about 10 m/s with <c>config/dodge.tres</c>).</summary>
    [Export(PropertyHint.Range, "0.5,30,0.1,suffix:m/s")] public float SprintSpeed { get; set; } = 12f;
    [Export(PropertyHint.Range, "1,200,1,suffix:m/s²")] public float GroundAcceleration { get; set; } = 45f;
    [Export(PropertyHint.Range, "1,200,1,suffix:m/s²")] public float GroundDeceleration { get; set; } = 60f;
    [Export(PropertyHint.Range, "30,3600,10,suffix:°/s")] public float TurnSpeedDegrees { get; set; } = 900f;

    [ExportGroup("Jump and air")]
    [Export(PropertyHint.Range, "0.1,5,0.05,suffix:m")] public float JumpHeight { get; set; } = 1.3f;
    [Export(PropertyHint.Range, "1,100,0.5,suffix:m/s²")] public float Gravity { get; set; } = 28f;
    [Export(PropertyHint.Range, "1,5,0.05")] public float FallGravityMultiplier { get; set; } = 1.5f;
    [Export(PropertyHint.Range, "1,5,0.05")] public float JumpReleaseGravityMultiplier { get; set; } = 2f;
    [Export(PropertyHint.Range, "1,100,1,suffix:m/s")] public float MaxFallSpeed { get; set; } = 30f;
    [Export(PropertyHint.Range, "0,200,1,suffix:m/s²")] public float AirAcceleration { get; set; } = 20f;
    [Export(PropertyHint.Range, "0,200,1,suffix:m/s²")] public float AirDeceleration { get; set; } = 4f;
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int CoyoteTicks { get; set; } = 6;
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int JumpBufferTicks { get; set; } = 6;

    [ExportGroup("Landing")]
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int LandingTicks { get; set; } = 6;
    [Export(PropertyHint.Range, "0,30,0.5,suffix:m/s")] public float LandingMinFallSpeed { get; set; } = 11f;
    [Export(PropertyHint.Range, "0,1,0.05")] public float LandingSpeedFactor { get; set; } = 0.5f;

    /// <summary>How much the visual squashes at the start of the landing state (0 = none).</summary>
    [Export(PropertyHint.Range, "0,0.5,0.01")] public float LandingSquash { get; set; } = 0.12f;

    /// <summary>Dodge frame data (<c>config/dodge.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Dodge")]
    [Export] public DodgeData? DodgeFrames { get; set; }

    /// <summary>Basic chain frame data (<c>config/warrior_attacks.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Attacks")]
    [Export] public AttackChainData? Attacks { get; set; }

    /// <summary>Prefix of the attack ids the resolver knows this character's attacks by (<c>warrior.L1</c>).</summary>
    [Export] public string AttackIdPrefix { get; set; } = "warrior";

    /// <summary>How far past this tick's attack motion the ledge probe looks for floor.</summary>
    [Export(PropertyHint.Range, "0,1,0.01,suffix:m")] public float LedgeProbeMargin { get; set; } = 0.1f;

    /// <summary>How far above and below the feet the ledge probe looks for floor.</summary>
    [Export(PropertyHint.Range, "0.05,2,0.05,suffix:m")] public float LedgeProbeDepth { get; set; } = 0.3f;

    /// <summary>Layers that count as floor for the ledge probe (<c>world</c>).</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint LedgeProbeMask { get; set; } = 1;

    /// <summary>How far below the feet the air slam's height probe looks for floor (on <see cref="LedgeProbeMask"/>); beyond it counts as high enough.</summary>
    [Export(PropertyHint.Range, "1,200,1,suffix:m")] public float FloorProbeRange { get; set; } = 50f;

    [Export] public NodePath WeaponSocketPath { get; set; } = "Character/WeaponSocket";
    [Export] public NodePath ShieldSocketPath { get; set; } = "Character/ShieldSocket";

    /// <summary>Guard data (<c>config/guard.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Guard")]
    [Export] public GuardData? GuardFrames { get; set; }

    /// <summary>Flinch, knockdown and get-up data (<c>config/player_reactions.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Hit reactions")]
    [Export] public ReactionData? Reactions { get; set; }

    /// <summary>The cap on freezes from hits the player takes (<c>config/freeze_budget.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [Export] public FreezeBudgetData? ReceivedFreezeBudget { get; set; }

    /// <summary>How far the visual tips back during a flinch (placeholder pose).</summary>
    [Export(PropertyHint.Range, "0,45,0.5,suffix:°")] public float FlinchLeanDegrees { get; set; } = 12f;

    /// <summary>How far the visual tips over while floored (placeholder pose).</summary>
    [Export(PropertyHint.Range, "0,90,0.5,suffix:°")] public float KnockdownTiltDegrees { get; set; } = 80f;

    /// <summary>HP and revive data (<c>config/player_life.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Life")]
    [Export] public PlayerLifeData? LifeData { get; set; }

    /// <summary>How far the visual tips over while dead (placeholder pose).</summary>
    [Export(PropertyHint.Range, "0,90,0.5,suffix:°")] public float DeadTiltDegrees { get; set; } = 90f;

    /// <summary>Frames the body stays solid, then see-through, while the revive invulnerability runs (placeholder cue).</summary>
    [Export(PropertyHint.Range, "1,30,1,suffix:frames")] public int ReviveBlinkFrames { get; set; } = 4;

    /// <summary>How see-through the body is on the cue's faded frames (0 solid, 1 invisible).</summary>
    [Export(PropertyHint.Range, "0,1,0.05")] public float ReviveBlinkTransparency { get; set; } = 0.7f;

    /// <summary>The revive invulnerability cue is running (set each physics frame).</summary>
    public bool ReviveCueRunning { get; private set; }

    /// <summary>The body is see-through this frame (one of the cue's faded frames).</summary>
    public bool BodyFaded { get; private set; }

    /// <summary>Least horizontal speed off an enemy the player landed on: enemies are never floor.</summary>
    [ExportGroup("Enemies")]
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float SlideOffEnemySpeed { get; set; } = 3f;

    private PlayerInput? _input;
    private Node3D? _visual;
    private CharacterMotor _motor = new(new MovementTuning());
    private BufferedMotorActions? _actions;
    private BufferedAttackActions? _attackActions;
    private BufferedLaunchActions? _launchActions;
    private BufferedSkillActions? _skillActions;
    private BufferedDownAttackActions? _downAttackActions;
    private readonly Dictionary<ChainStep, Hitbox> _hitboxes = [];
    private Hitbox? _launcherHitbox;
    private Hitbox? _downAttackHitbox;
    private readonly List<Hitbox> _airHitboxes = [];
    private Hitbox? _slamHitbox;
    private AttackSwing? _swing;
    private GuardPose? _guardPose;
    private HolsterPose? _holsterPose;
    private long _lastStepTick = long.MinValue;
    private long _pendingGuardPressTick = -1;

    /// <summary>The floor flag the motor got this tick: on the floor, and not resting on an enemy.</summary>
    public bool StandsOnFloor { get; private set; }

    /// <summary>The feet's height above the floor below that the motor got this tick (0 on the floor).</summary>
    public float FloorDistance { get; private set; }

    /// <summary>The movement state; read-only for other nodes.</summary>
    public CharacterMotor Motor => _motor;

    /// <summary>Events of the latest physics tick (none while the gameplay clock is paused).</summary>
    public MotorEvents LastEvents { get; private set; }

    /// <summary>Dev cheat: hits are ignored (<see cref="HitRules"/>). Only the dev console sets it.</summary>
    public bool GodMode { get; set; }

    /// <summary>
    /// Set when the dungeon run ends (cleared or failed): hits are ignored like god mode, so a zone or shot still in flight
    /// can't hurt or kill the player behind the results screen. A new scene makes a new player without it.
    /// </summary>
    public bool ImmuneAfterRun { get; set; }

    /// <summary>In the dodge's, the get-up's or the revive's invulnerable window, as of the latest physics tick.</summary>
    public bool IsInvulnerable => _motor.IsInvulnerable || Life.IsInvulnerable;

    public Team Team => Team.Players;

    /// <summary>HP, death and revives. Replaced when the motor is built (the data is read then).</summary>
    public PlayerLife Life { get; private set; } = new(0, new PlayerLifeTuning());

    /// <summary>Not dead and not out: enemies target only living players, and only a living player seals a room.</summary>
    public bool IsLiving => Life.IsLiving;

    /// <summary>Whether <paramref name="node"/> (a node in the player group) counts as a living player; nodes that aren't a <see cref="PlayerController"/> always do.</summary>
    public static bool IsLivingPlayer(Node node) => node is not PlayerController player || player.IsLiving;

    /// <summary>The "damage taken" event: a landed hit took HP, with the HP lost (overkill not counted).</summary>
    public event Action<int>? TookDamage;

    /// <summary>Raised on the tick HP reaches 0 (before <see cref="WentOut"/> when it was the last revive).</summary>
    public event Action? Died;

    /// <summary>Raised when a death used the run's last revive: the player stays out.</summary>
    public event Action? WentOut;

    public event Action? Revived;

    /// <summary>Deaths since the scene started.</summary>
    public int Deaths { get; private set; }

    public int Revives { get; private set; }

    /// <summary>
    /// World (physics) tick of the latest fresh guard press, or -1. The world tick,
    /// not the gameplay tick, because claims are stamped with it (see <see cref="GuardSnapshot"/>).
    /// </summary>
    public long FreshGuardPressTick { get; private set; } = -1;

    /// <summary>
    /// The state the resolver decides hits by, with the raised guard (null when not guarding), the posture (attacks pass over a
    /// floored, getting-up or dead player) and the HP left (a hit takes at most that).
    /// </summary>
    public TargetSnapshot HitState => new(IsInvulnerable, GodMode || ImmuneAfterRun, Team, _motor.Posture,
        Guard: _motor.IsGuarding ? new GuardSnapshot(FreshGuardPressTick, _motor.Guard.PerfectGuardTicks, _motor.Guard.ArcDegrees) : null,
        HpLeft: Life.Hp);

    /// <summary>Landed hits that started a flinch.</summary>
    public int Flinches { get; private set; }

    /// <summary>Landed hits that floored the player.</summary>
    public int Knockdowns { get; private set; }

    /// <summary>World (physics) tick of the latest hit that started a flinch or a knockdown, or -1.</summary>
    public long LastReactionTick { get; private set; } = -1;

    /// <summary>Received-hit freeze ticks the latest landed hit added (after the freeze budget).</summary>
    public int LastReceivedFreezeTicks { get; private set; }

    /// <summary>Hits stopped by the guard (blocked or perfect guard).</summary>
    public int HitsGuarded { get; private set; }

    public int PerfectGuards { get; private set; }

    /// <summary>Total damage of the hits that landed (each capped at the HP left by the resolver).</summary>
    public int DamageTaken { get; private set; }

    public int HitsTaken { get; private set; }

    /// <summary>Hits ignored because of the invulnerable window or god mode, or stopped by the guard.</summary>
    public int HitsAvoided { get; private set; }

    /// <summary>World (physics) tick of the latest resolved hit (taken or avoided), or -1.</summary>
    public long LastHitTick { get; private set; } = -1;

    public HitOutcome? LastHitOutcome { get; private set; }

    /// <summary>Problems found in the attack data at start (empty when the file was fine).</summary>
    public IReadOnlyList<string> AttackDataProblems { get; private set; } = [];

    /// <summary>Resolved hits of this player's attacks that landed (outcome Hit).</summary>
    public int HitsDealt { get; private set; }

    public int DamageDealt { get; private set; }

    /// <summary>The latest resolved hit of this player's attacks (landed or avoided), or null.</summary>
    public HitEvent? LastHitDealt { get; private set; }

    /// <summary>Raised for every resolved hit of this player's attacks.</summary>
    public event Action<HitEvent>? HitDealt;

    /// <summary>Raised for every resolved hit, with the damage dealt (0 when avoided).</summary>
    public event Action<HitOutcome, int>? HitReceived;

    /// <summary>The locally controlled player (the one a <see cref="PlayerInput"/> drives), or null.</summary>
    public static PlayerController? Local { get; private set; }

    /// <summary>Raised after <see cref="Teleport"/>, so followers (the camera) can snap.</summary>
    public event Action? Teleported;

    public override void _Ready()
    {
        AddToGroup(Group);
        _input = GetNodeOrNull<PlayerInput>(PlayerInputPath);
        if (_input is null)
        {
            GD.PushError($"[player] {Name}: no PlayerInput at '{PlayerInputPath}'; the player can't move");
            SetPhysicsProcess(false);
        }
        else
        {
            Local = this;
            _input.BufferCleared += DropPendingGuardPress;
        }
        _visual = GetNodeOrNull<Node3D>(VisualPath);
        _bodyMeshes.Clear();
        if (_visual is not null) CollectMeshes(_visual);

        var sword = GetNodeOrNull<Node3D>(WeaponSocketPath);
        var shield = GetNodeOrNull<Node3D>(ShieldSocketPath);
        _swing = new AttackSwing(sword, shield);
        _guardPose = new GuardPose(shield);
        _holsterPose = new HolsterPose(sword, shield);
        if (_input is null) return;
        // The attack buffer is cut to the input buffer's window, which PlayerInput sets up in its own _Ready.
        if (_input.IsNodeReady()) BuildMotor();
        else _input.Connect(Node.SignalName.Ready, Callable.From(BuildMotor), (uint)ConnectFlags.OneShot);
    }

    public override void _EnterTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved += OnHitResolved;
        // On first entry _Ready sets it (the input is found there); this restores it when the player re-enters the tree.
        if (_input is not null)
        {
            Local = this;
            _input.BufferCleared += DropPendingGuardPress;
        }
    }

    public override void _ExitTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= OnHitResolved;
        if (Local == this) Local = null;
        if (_input is not null) _input.BufferCleared -= DropPendingGuardPress;
    }

    /// <summary>A Q press kept through hit-stop is a buffered press too: clearing the input buffer drops it.</summary>
    private void DropPendingGuardPress() => _pendingGuardPressTick = -1;

    private void BuildMotor()
    {
        var input = _input!;
        var tuning = ReadTuning().Sanitized(out var problems);
        if (DodgeFrames is null) GD.PushWarning($"[player] {Name}: no DodgeFrames resource; using the default dodge frame data");
        var dodge = (DodgeFrames?.ToTuning() ?? new DodgeTuning()).Sanitized(out var dodgeProblems);
        foreach (var p in problems) GD.PushWarning($"[player] {Name}: {p}");
        foreach (var p in dodgeProblems) GD.PushWarning($"[player] {Name}: dodge {p}");
        if (GuardFrames is null) GD.PushWarning($"[player] {Name}: no GuardFrames resource; using the default guard data");
        var guard = (GuardFrames?.ToTuning() ?? new GuardTuning()).Sanitized(out var guardProblems);
        foreach (var p in guardProblems) GD.PushWarning($"[player] {Name}: guard {p}");
        if (Reactions is null) GD.PushWarning($"[player] {Name}: no Reactions resource; using the default hit reactions");
        var reactions = (Reactions?.ToTuning() ?? new ReactionTuning()).Sanitized(out var reactionProblems);
        foreach (var p in reactionProblems) GD.PushWarning($"[player] {Name}: reactions {p}");
        if (ReceivedFreezeBudget is null) GD.PushWarning($"[player] {Name}: no ReceivedFreezeBudget resource; using the default freeze budget");
        var budget = (ReceivedFreezeBudget?.ToBudget() ?? new Ashgate.Combat.Timing.FreezeBudget()).Sanitized(out var budgetProblems);
        foreach (var p in budgetProblems) GD.PushWarning($"[player] {Name}: freeze budget {p}");
        input.Clock.HitStop.Budget = budget;
        if (LifeData is null) GD.PushWarning($"[player] {Name}: no LifeData resource; using the default HP and revives");
        UseLife(LifeData?.ToTuning() ?? new PlayerLifeTuning());

        var attackProblems = new List<string>();
        if (Attacks is null) attackProblems.Add("no Attacks resource; using the default chains");
        var raw = Attacks?.ToTuning(attackProblems) ?? new AttackChainTuning();
        var attacks = raw.Sanitized(out var sanitizeProblems, input.Buffer.WindowTicks);
        attackProblems.AddRange(sanitizeProblems);
        // The launcher runs on the skill path, its skill data built from the attack data until it has a skill file.
        _skillActions = LauncherSkill.Actions(input.Buffer, attacks, out var launcherProblems);
        attackProblems.AddRange(launcherProblems.ConvertAll(p => $"launcher skill: {p}"));
        foreach (var p in attackProblems) GD.PushWarning($"[player] {Name}: attacks: {p}");
        AttackDataProblems = attackProblems;

        _motor = new CharacterMotor(tuning, Rotation.Y, dodge, attacks, guard, reactions);
        input.HoldsPressAge = () => _motor.IsReacting;
        _actions = new BufferedMotorActions(input.Buffer, tuning.JumpBufferTicks, dodge.BufferTicks);
        // A sequence's last click stays unconsumed for the skill buffer, though it waits as a basic attack only for the click buffer.
        _attackActions = new BufferedAttackActions(input.Buffer, attacks.BufferTicks, _skillActions.Input.Tuning.BufferTicks);
        _launchActions = new BufferedLaunchActions(input.Buffer, attacks.BufferTicks);
        _downAttackActions = new BufferedDownAttackActions(input.Buffer, attacks.BufferTicks);
        BuildHitboxes(attacks);
    }

    /// <summary>One hitbox per chain step (ground and aerial), one each for the launcher, the down attack and the slam; each <see cref="AttackSpec"/> comes from the attack data.</summary>
    private void BuildHitboxes(AttackChainTuning attacks)
    {
        foreach (var box in _hitboxes.Values) box.QueueFree();
        _hitboxes.Clear();
        _launcherHitbox?.QueueFree();
        _downAttackHitbox?.QueueFree();
        foreach (var box in _airHitboxes) box.QueueFree();
        _airHitboxes.Clear();
        _slamHitbox?.QueueFree();
        for (var i = 0; i < attacks.Air.Count; i++)
            _airHitboxes.Add(AddHitbox($"HitboxA{i + 1}", AirAttackId(i + 1), attacks.Air[i], AttackKind.Basic));
        _slamHitbox = AddHitbox("HitboxSlam", SlamAttackId, attacks.Slam, AttackKind.Slam);
        foreach (var button in new[] { AttackButton.Left, AttackButton.Right })
        {
            var chain = attacks.ChainOf(button);
            for (var i = 0; i < chain.Count; i++)
            {
                var step = new ChainStep(button, i + 1);
                _hitboxes[step] = AddHitbox($"Hitbox{StepName(step)}", AttackId(step), chain[i], AttackKind.Basic);
            }
        }
        _launcherHitbox = AddHitbox("HitboxLauncher", LauncherAttackId, attacks.Launcher, AttackKind.Launcher);
        _downAttackHitbox = AddHitbox("HitboxDownAttack", DownAttackId, attacks.DownAttack, AttackKind.DownAttack);
    }

    private Hitbox AddHitbox(string name, string attackId, AttackData data, AttackKind kind)
    {
        var size = ToGodot(data.HitboxSize);
        var box = new Hitbox
        {
            Name = name,
            AttackId = attackId,
            Damage = data.Damage,
            Kind = kind,
            Size = size,
            // Hitbox.Offset is the box's bottom centre; the data gives its centre.
            Offset = ToGodot(data.HitboxOffset) - new Vector3(0, size.Y / 2, 0),
            Attacker = this,
            Team = Team,
            HitStopTicks = data.HitStopTicks,
            KnockbackDistance = data.KnockbackDistance,
            KnockbackTicks = data.KnockbackTicks,
        };
        AddChild(box);
        return box;
    }

    public override void _PhysicsProcess(double delta)
    {
        var input = _input!;
        var frame = input.Frame;
        // A Q press made while the clock is paused (hit-stop) is kept for the next step, with the world tick it was made on.
        if (GuardPressed(frame) && _pendingGuardPressTick < 0) _pendingGuardPressTick = (long)Engine.GetPhysicsFrames();
        // Every world tick, hit-stop included: a freeze can't stretch the revive window.
        Life.Step();
        UpdateReviveCue();
        // One motor step per gameplay tick: none while the clock is paused.
        if (input.Tick == _lastStepTick)
        {
            LastEvents = MotorEvents.None;
            return;
        }
        _lastStepTick = input.Tick;
        var guardPressTick = _pendingGuardPressTick;
        _pendingGuardPressTick = -1;
        var actions = _actions!;
        var attacks = _attackActions!;
        var launches = _launchActions!;
        var downAttacks = _downAttackActions!;
        var skills = _skillActions!;
        actions.Now = input.BufferTick;
        attacks.Now = input.BufferTick;
        launches.Now = input.BufferTick;
        downAttacks.Now = input.BufferTick;
        skills.Now = input.BufferTick;
        // A click, skill key, F or H buffered just before the menu or console opened must not fire behind it or after it closes.
        if (!input.Active)
        {
            attacks.DropAttacks();
            skills.DropKeys();
            downAttacks.DropDownAttacks();
            actions.DropHolster();
        }
        StandsOnFloor = BodyContacts.StandsOnFloor(this, TrainingDummy.EnemiesLayer);
        FloorDistance = StandsOnFloor ? 0f : MeasureFloorDistance();
        var onEnemy = BodyContacts.RestsOn(this, TrainingDummy.EnemiesLayer, out var away);
        var enemyPush = onEnemy ? new System.Numerics.Vector2(away.X, away.Z) * SlideOffEnemySpeed : System.Numerics.Vector2.Zero;
        LastEvents = _motor.Step(
            new MotorInput(frame.Move, frame.CameraYaw, frame.IsHeld(HeldButtons.Jump), frame.IsHeld(HeldButtons.Guard), guardPressTick >= 0, FloorDistance,
                onEnemy, enemyPush, frame.IsHeld(HeldButtons.AttackLeft), frame.IsHeld(HeldButtons.Dodge)),
            StandsOnFloor,
            actions,
            (float)delta,
            attacks,
            launches,
            downAttacks,
            skills);
        if ((LastEvents & MotorEvents.FreshGuardPress) != 0) FreshGuardPressTick = guardPressTick;
        if ((LastEvents & (MotorEvents.AttackStarted | MotorEvents.GuardStarted | MotorEvents.DodgeStarted)) != 0
            && Life.EndInvulnerabilityOnAction()) UpdateReviveCue();
        if (StandsOnFloor && _motor.State == MotorState.Attacking && !FloorAhead(_motor.Velocity, (float)delta)) _motor.StopAttackMotion();
        // A block's pushback never carries the guard off a ledge.
        var push = _motor.PushbackVelocity;
        if (StandsOnFloor && push != System.Numerics.Vector2.Zero && !FloorAhead(new System.Numerics.Vector3(push.X, 0, push.Y), (float)delta))
            _motor.CancelPushback();

        Velocity = ToGodot(_motor.Velocity);
        MoveAndSlide();
        BodyContacts.SlideOff(this, TrainingDummy.EnemiesLayer, SlideOffEnemySpeed);
        _motor.SyncVelocity(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z));
        Rotation = new Vector3(0, _motor.Yaw, 0);
        StepHitboxes();
        UpdateVisual();
    }

    private static bool GuardPressed(InputFrame frame)
    {
        foreach (var press in frame.Presses)
            if (press.Kind == CommandKind.Guard) return true;
        return false;
    }

    /// <summary>
    /// Whether there is floor just past where <paramref name="velocity"/> takes the
    /// body this tick, so an attack's lunge or drift and a block's pushback stop at
    /// a ledge. Dodges and runs don't ask (they may leave ledges).
    /// </summary>
    private bool FloorAhead(System.Numerics.Vector3 velocity, float delta)
    {
        var step = new Vector3(velocity.X, 0, velocity.Z) * delta;
        var length = step.Length();
        if (length < 1e-5f) return true;
        var ahead = GlobalPosition + step / length * (length + LedgeProbeMargin);
        using var query = PhysicsRayQueryParameters3D.Create(ahead + Vector3.Up * LedgeProbeDepth, ahead + Vector3.Down * LedgeProbeDepth, LedgeProbeMask);
        return GetWorld3D().DirectSpaceState.IntersectRay(query).Count > 0;
    }

    /// <summary>
    /// Height of the feet above the floor (<see cref="LedgeProbeMask"/>) or an enemy straight below, infinity when
    /// neither is within <see cref="FloorProbeRange"/>. Enemies count, so a slam can't start from on top of one.
    /// </summary>
    private float MeasureFloorDistance()
    {
        // From a little above the feet, so a body resting on a surface still finds it.
        var from = GlobalPosition + Vector3.Up * 0.05f;
        using var query = PhysicsRayQueryParameters3D.Create(from, from + Vector3.Down * FloorProbeRange, LedgeProbeMask | TrainingDummy.EnemiesLayer);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count > 0 ? MathF.Max(0f, GlobalPosition.Y - hit["position"].AsVector3().Y) : float.PositiveInfinity;
    }

    /// <summary>The attack id the resolver knows aerial step <paramref name="step"/> (1-based) by, for example <c>warrior.A1</c>.</summary>
    public string AirAttackId(int step) => $"{AttackIdPrefix}.A{step}";

    /// <summary>The hitbox of aerial step <paramref name="step"/> (1-based), or null when there is no such step.</summary>
    public Hitbox? AirHitboxOf(int step) => step >= 1 && step <= _airHitboxes.Count ? _airHitboxes[step - 1] : null;

    /// <summary>The attack id the resolver knows the air slam by (<c>warrior.slam</c>).</summary>
    public string SlamAttackId => $"{AttackIdPrefix}.slam";

    /// <summary>The air slam's hitbox (null before the motor is built).</summary>
    public Hitbox? SlamHitbox => _slamHitbox;

    /// <summary>The attack id the resolver knows <paramref name="step"/> by, for example <c>warrior.L1</c>.</summary>
    public string AttackId(ChainStep step) => $"{AttackIdPrefix}.{StepName(step)}";

    /// <summary>The hitbox of <paramref name="step"/>, or null when the chain has no such step.</summary>
    public Hitbox? HitboxOf(ChainStep step) => _hitboxes.GetValueOrDefault(step);

    /// <summary>The attack id the resolver knows the launcher by (<c>warrior.launcher</c>).</summary>
    public string LauncherAttackId => $"{AttackIdPrefix}.launcher";

    /// <summary>The launcher's hitbox (null before the motor is built).</summary>
    public Hitbox? LauncherHitbox => _launcherHitbox;

    /// <summary>The attack id the resolver knows the down attack by (<c>warrior.down_attack</c>).</summary>
    public string DownAttackId => $"{AttackIdPrefix}.down_attack";

    public static string StepName(ChainStep step) => $"{(step.Button == AttackButton.Left ? "L" : "R")}{step.Step}";

    /// <summary>
    /// Live during the current attack's active ticks: switched on on its first
    /// active tick and stepped once per gameplay tick, so a paused clock keeps
    /// it live for its remaining ticks. Any other live hitbox is switched off.
    /// </summary>
    private void StepHitboxes()
    {
        var chain = _motor.Chain;
        foreach (var (step, box) in _hitboxes) StepHitbox(box, chain.Step == step);
        if (_launcherHitbox is { } launcher) StepHitbox(launcher, chain.IsLauncher);
        if (_downAttackHitbox is { } down) StepHitbox(down, chain.IsDownAttack);
        for (var i = 0; i < _airHitboxes.Count; i++) StepHitbox(_airHitboxes[i], chain.AirStep == i + 1);
        if (_slamHitbox is { } slam) StepHitbox(slam, chain.IsSlam);
    }

    private void StepHitbox(Hitbox box, bool current)
    {
        var chain = _motor.Chain;
        var live = current && chain.Phase == AttackPhase.Active;
        if (live && chain.Tick == chain.Attack!.StartupTicks) box.Activate(chain.Attack.ActiveTicks);
        if (!box.IsActive) return;
        if (live) box.Step();
        else box.Cancel();
    }

    private void CancelHitboxes()
    {
        foreach (var box in _hitboxes.Values) box.Cancel();
        _launcherHitbox?.Cancel();
        _downAttackHitbox?.Cancel();
        foreach (var box in _airHitboxes) box.Cancel();
        _slamHitbox?.Cancel();
    }

    private void OnHitResolved(HitEvent hit)
    {
        if (hit.AttackerId != GetInstanceId()) return;
        if (hit.Outcome.Lands())
        {
            HitsDealt++;
            DamageDealt += hit.Damage;
        }
        LastHitDealt = hit;
        // One swing freezes its attacker once, on its first landed hit; later targets only freeze themselves.
        if (hit.StopsAttacker) StartHitStop(hit);
        HitDealt?.Invoke(hit);
    }

    /// <summary>Freezes the player's gameplay clock for a landed hit's hit-stop (dealt or taken; overlaps take the max).</summary>
    private void StartHitStop(HitEvent hit)
    {
        if (!hit.Outcome.Lands() || hit.Reaction.HitStopTicks <= 0 || _input is null) return;
        _input.Clock.HitStop.Start(hit.Tick, hit.Reaction.HitStopTicks);
    }

    /// <summary>Whether the gameplay clock is frozen by hit-stop on the current physics tick.</summary>
    public bool InHitStop => _input is { } input && input.Clock.HitStop.Holds((long)Engine.GetPhysicsFrames());

    /// <summary>
    /// A resolved hit on the player. A landed one freezes the clock for its hit-stop under the freeze budget, then
    /// flinches or floors the player and pushes them along the event's <see cref="HitEvent.Push"/> (the motor decides).
    /// </summary>
    public void ApplyHit(HitEvent hit)
    {
        if (hit.Outcome.Lands())
        {
            HitsTaken++;
            DamageTaken += hit.Damage;
            LastReceivedFreezeTicks = hit.Reaction.HitStopTicks > 0 && _input is not null
                ? _input.Clock.HitStop.StartReceived(hit.Tick, hit.Reaction.HitStopTicks)
                : 0;
            var reaction = _motor.TakeHit(hit.Outcome, hit.Push, hit.Reaction, 1f / GameTime.BaseTicksPerSecond);
            if ((reaction & (MotorEvents.Flinched | MotorEvents.KnockedDown)) != 0)
            {
                if ((reaction & MotorEvents.Flinched) != 0) Flinches++;
                else Knockdowns++;
                LastReactionTick = hit.Tick;
                // The cancelled swing stops hitting at once, and an earlier guard press can't make the next guard perfect.
                CancelHitboxes();
                FreshGuardPressTick = -1;
                UpdateVisual();
            }
            var life = Life.TakeDamage(hit.Damage, hit.Tick, RunState.Current);
            if ((life & LifeEvents.DamageTaken) != 0) TookDamage?.Invoke(Life.LastDamageTaken);
            if ((life & LifeEvents.Died) != 0) OnDied((life & LifeEvents.Out) != 0);
        }
        else
        {
            HitsAvoided++;
        }
        if (hit.Outcome is HitOutcome.Blocked or HitOutcome.PerfectGuard) HitsGuarded++;
        if (hit.Outcome == HitOutcome.PerfectGuard) PerfectGuards++;
        // A perfect guard isn't pushed back: the player stays in reach to punish the staggered attacker.
        if (hit.Outcome == HitOutcome.Blocked) _motor.Pushback(hit.Away);
        LastHitTick = hit.Tick;
        LastHitOutcome = hit.Outcome;
        HitReceived?.Invoke(hit.Outcome, hit.Damage);
    }

    /// <summary>
    /// HP reached 0 on this tick: the player falls and can't act (the motor's dead state), the swing in progress stops,
    /// and every buffered press is dropped. Then "died" and, with no revive left, "out".
    /// </summary>
    private void OnDied(bool outOfRevives)
    {
        _motor.Die();
        Deaths++;
        CancelHitboxes();
        FreshGuardPressTick = -1;
        _input?.ClearBuffer();
        UpdateVisual();
        Died?.Invoke();
        if (outOfRevives) WentOut?.Invoke();
    }

    /// <summary>
    /// Revives a dead player where they lie, with full HP and the revive's invulnerable window, and drops every buffered
    /// press again. Returns false (nothing changes) unless dead with a revive offered.
    /// </summary>
    public bool Revive()
    {
        if (!Life.CanRevive) return false;
        Life.Revive((long)Engine.GetPhysicsFrames(), RunState.Current);
        _motor.Revive();
        Revives++;
        FreshGuardPressTick = -1;
        _input?.ClearBuffer();
        UpdateVisual();
        Revived?.Invoke();
        return true;
    }

    /// <summary>Replaces the life data of a living player, who starts again at full HP (scenarios). Ignored while dead or out.</summary>
    public void UseLifeTuning(PlayerLifeTuning tuning)
    {
        if (!Life.IsLiving) return;
        UseLife(tuning);
    }

    private void UseLife(PlayerLifeTuning tuning)
    {
        var name = Name;
        Life = new PlayerLife(GetInstanceId(), tuning) { Warn = message => GD.PushWarning($"[player] {name}: {message}") };
        foreach (var p in Life.Problems) GD.PushWarning($"[player] {Name}: life {p}");
    }

    /// <summary>The "entered boss room" hook: refills a living player's HP when the life data says so. Returns whether it did.</summary>
    public bool EnterBossRoom() => Life.RefillForBossRoom();

    /// <summary>Moves the player to <paramref name="position"/> at rest, facing <paramref name="yaw"/> (radians). A dead player stays dead.</summary>
    public void Teleport(Vector3 position, float yaw = 0f)
    {
        _motor.Reset(yaw);
        if (!Life.IsLiving) _motor.Die();
        FreshGuardPressTick = -1;
        _pendingGuardPressTick = -1;
        _input?.Clock.HitStop.Clear();
        CancelHitboxes();
        Velocity = Vector3.Zero;
        GlobalPosition = position;
        Rotation = new Vector3(0, _motor.Yaw, 0);
        UpdateVisual();
        ResetPhysicsInterpolation();
        Teleported?.Invoke();
    }

    /// <summary>Dev console teleport: keeps the current facing.</summary>
    public void TeleportTo(Vector3 position) => Teleport(position, _motor.Yaw);

    /// <summary>
    /// Placeholder cue: the body blinks see-through while the revive invulnerability runs (PROVENANCE.md). Mesh transparency,
    /// not <c>Visible</c>: the camera owns the body's visibility (it hides it when the arm is short).
    /// </summary>
    private void UpdateReviveCue()
    {
        ReviveCueRunning = Life.IsInvulnerable;
        var blink = Math.Max(1, ReviveBlinkFrames);
        var faded = ReviveCueRunning && (long)Engine.GetPhysicsFrames() / blink % 2 == 1;
        if (faded == BodyFaded) return;
        BodyFaded = faded;
        foreach (var mesh in _bodyMeshes)
            if (IsInstanceValid(mesh)) mesh.Transparency = faded ? ReviveBlinkTransparency : 0f;
    }

    private void CollectMeshes(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is GeometryInstance3D mesh) _bodyMeshes.Add(mesh);
            CollectMeshes(child);
        }
    }

    private readonly List<GeometryInstance3D> _bodyMeshes = [];

    private void UpdateVisual()
    {
        // Stow first: on the tick an attack press draws, the swing's pose must win.
        // On the tick an attack ends the swing puts the sockets to rest, so the stowed pose is written again after it.
        _holsterPose?.Apply(_motor.Holstered);
        if (_swing?.Apply(_motor.Chain) == true) _holsterPose?.Reapply();
        _guardPose?.Apply(_motor.IsGuarding, _motor.Chain.IsAttacking);
        if (_visual is null) return;
        var t = _motor.Tuning.LandingTicks > 0 ? (float)_motor.LandingTicksLeft / _motor.Tuning.LandingTicks : 0f;
        var squash = LandingSquash * t;
        _visual.Scale = new Vector3(1 + squash * 0.5f, 1 - squash, 1 + squash * 0.5f);
        _visual.Rotation = new Vector3(Mathf.DegToRad(ReactionTilt()), 0, 0);
    }

    /// <summary>Placeholder pose, tipping back (+X turns the top toward +Z, the back): a small lean while flinching, lying while floored or dead, rising while getting up.</summary>
    private float ReactionTilt()
    {
        var r = _motor.Reactions;
        return _motor.State switch
        {
            MotorState.Flinching => FlinchLeanDegrees,
            MotorState.KnockedDown => KnockdownTiltDegrees,
            MotorState.Dead => DeadTiltDegrees,
            MotorState.GettingUp when r.GetUpTicks > 0 => KnockdownTiltDegrees * (1f - (float)_motor.ReactionTick / r.GetUpTicks),
            _ => 0f,
        };
    }

    private MovementTuning ReadTuning() => new()
    {
        RunSpeed = RunSpeed,
        SprintSpeed = SprintSpeed,
        GroundAcceleration = GroundAcceleration,
        GroundDeceleration = GroundDeceleration,
        AirAcceleration = AirAcceleration,
        AirDeceleration = AirDeceleration,
        TurnSpeedDegrees = TurnSpeedDegrees,
        JumpHeight = JumpHeight,
        Gravity = Gravity,
        FallGravityMultiplier = FallGravityMultiplier,
        JumpReleaseGravityMultiplier = JumpReleaseGravityMultiplier,
        MaxFallSpeed = MaxFallSpeed,
        CoyoteTicks = CoyoteTicks,
        JumpBufferTicks = JumpBufferTicks,
        LandingTicks = LandingTicks,
        LandingMinFallSpeed = LandingMinFallSpeed,
        LandingSpeedFactor = LandingSpeedFactor,
    };

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Hurtbox radius used when the hurtbox shape can't be read (the shipped capsule's).</summary>
    public const float DefaultHurtboxRadius = 0.35f;

    /// <summary>
    /// The boss avoidability check's player numbers from this player's data (dodge, run, reactions, attack hit-stops,
    /// hurtbox radius) and a boss body of <paramref name="bossBodyRadius"/>. Reads only exports and resources, so it
    /// works before the player is ready.
    /// </summary>
    public Ashgate.Combat.Bosses.BossAvoidabilityRules AvoidabilityRules(float bossBodyRadius)
    {
        var dodge = (DodgeFrames?.ToTuning() ?? new DodgeTuning()).Sanitized(out _);
        var reactions = (Reactions?.ToTuning() ?? new ReactionTuning()).Sanitized(out _);
        var attacks = Attacks?.ToTuning([]) ?? new AttackChainTuning();
        var radius = GetNodeOrNull<CollisionShape3D>("Hurtbox/Shape")?.Shape switch
        {
            CapsuleShape3D capsule => capsule.Radius,
            CylinderShape3D cylinder => cylinder.Radius,
            _ => DefaultHurtboxRadius,
        };
        return Ashgate.Combat.Bosses.BossAvoidabilityRules.FromPlayer(dodge, ReadTuning().Sanitized(out _), reactions, attacks, radius, bossBodyRadius);
    }
}
