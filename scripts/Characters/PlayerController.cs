using System;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Dev;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The player's body. Each gameplay tick (<see cref="PlayerInput.Clock"/>) it reads
/// the <see cref="PlayerInput"/> frame (never raw keys), runs the engine-free
/// <see cref="CharacterMotor"/>, moves with <c>MoveAndSlide</c> and turns to the
/// motor's facing. While the clock is paused the body stays where it is.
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

    /// <summary>Least horizontal speed off an enemy the player landed on: enemies are never floor.</summary>
    [ExportGroup("Enemies")]
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float SlideOffEnemySpeed { get; set; } = 3f;

    private PlayerInput? _input;
    private Node3D? _visual;
    private CharacterMotor _motor = new(new MovementTuning());
    private BufferedMotorActions? _actions;
    private long _lastStepTick = long.MinValue;

    /// <summary>The floor flag the motor got this tick: on the floor, and not resting on an enemy.</summary>
    public bool StandsOnFloor { get; private set; }

    /// <summary>The movement state; read-only for other nodes.</summary>
    public CharacterMotor Motor => _motor;

    /// <summary>Events of the latest physics tick (none while the gameplay clock is paused).</summary>
    public MotorEvents LastEvents { get; private set; }

    /// <summary>Dev cheat: hits are ignored (<see cref="HitRules"/>). Only the dev console sets it.</summary>
    public bool GodMode { get; set; }

    /// <summary>In the dodge's invulnerable window, as of the latest physics tick.</summary>
    public bool IsInvulnerable => _motor.IsInvulnerable;

    /// <summary>Total damage from hits that landed. There is no health yet (M3), so nothing else happens.</summary>
    public int DamageTaken { get; private set; }

    public int HitsTaken { get; private set; }

    /// <summary>Hits ignored because of the invulnerable window or god mode.</summary>
    public int HitsAvoided { get; private set; }

    /// <summary>World (physics) tick of the latest resolved hit (taken or avoided), or -1.</summary>
    public long LastHitTick { get; private set; } = -1;

    public HitOutcome? LastHitOutcome { get; private set; }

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
        }
        _visual = GetNodeOrNull<Node3D>(VisualPath);

        var tuning = ReadTuning().Sanitized(out var problems);
        if (DodgeFrames is null) GD.PushWarning($"[player] {Name}: no DodgeFrames resource; using the default dodge frame data");
        var dodge = (DodgeFrames?.ToTuning() ?? new DodgeTuning()).Sanitized(out var dodgeProblems);
        foreach (var p in problems) GD.PushWarning($"[player] {Name}: {p}");
        foreach (var p in dodgeProblems) GD.PushWarning($"[player] {Name}: dodge {p}");
        _motor = new CharacterMotor(tuning, Rotation.Y, dodge);
    }

    public override void _ExitTree()
    {
        if (Local == this) Local = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        var input = _input!;
        // One motor step per gameplay tick: none while the clock is paused.
        if (input.Tick == _lastStepTick)
        {
            LastEvents = MotorEvents.None;
            return;
        }
        _lastStepTick = input.Tick;
        var frame = input.Frame;
        // PlayerInput builds its buffer in _Ready, which may run after ours.
        _actions ??= new BufferedMotorActions(input.Buffer, _motor.Tuning.JumpBufferTicks, _motor.Dodge.BufferTicks);
        _actions.Now = input.Tick;
        StandsOnFloor = BodyContacts.StandsOnFloor(this, TrainingDummy.EnemiesLayer);
        LastEvents = _motor.Step(
            new MotorInput(frame.Move, frame.CameraYaw, frame.IsHeld(HeldButtons.Jump)),
            StandsOnFloor,
            _actions,
            (float)delta);

        Velocity = ToGodot(_motor.Velocity);
        MoveAndSlide();
        BodyContacts.SlideOff(this, TrainingDummy.EnemiesLayer, SlideOffEnemySpeed);
        _motor.SyncVelocity(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z));
        Rotation = new Vector3(0, _motor.Yaw, 0);
        UpdateVisual();
    }

    public void ApplyHit(HitEvent hit)
    {
        if (hit.Outcome == HitOutcome.Hit)
        {
            HitsTaken++;
            DamageTaken += hit.Damage;
        }
        else
        {
            HitsAvoided++;
        }
        LastHitTick = hit.Tick;
        LastHitOutcome = hit.Outcome;
        HitReceived?.Invoke(hit.Outcome, hit.Damage);
    }

    /// <summary>Moves the player to <paramref name="position"/> at rest, facing <paramref name="yaw"/> (radians).</summary>
    public void Teleport(Vector3 position, float yaw = 0f)
    {
        _motor.Reset(yaw);
        Velocity = Vector3.Zero;
        GlobalPosition = position;
        Rotation = new Vector3(0, _motor.Yaw, 0);
        UpdateVisual();
        ResetPhysicsInterpolation();
        Teleported?.Invoke();
    }

    /// <summary>Dev console teleport: keeps the current facing.</summary>
    public void TeleportTo(Vector3 position) => Teleport(position, _motor.Yaw);

    private void UpdateVisual()
    {
        if (_visual is null) return;
        var t = _motor.Tuning.LandingTicks > 0 ? (float)_motor.LandingTicksLeft / _motor.Tuning.LandingTicks : 0f;
        var squash = LandingSquash * t;
        _visual.Scale = new Vector3(1 + squash * 0.5f, 1 - squash, 1 + squash * 0.5f);
    }

    private MovementTuning ReadTuning() => new()
    {
        RunSpeed = RunSpeed,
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
}
