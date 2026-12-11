using System;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Dev;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The player's body. Each physics tick it reads the <see cref="PlayerInput"/>
/// frame (never raw keys), runs the engine-free <see cref="CharacterMotor"/>,
/// moves with <c>MoveAndSlide</c> and turns to the motor's facing.
/// Tunables are the exported properties below.
/// </summary>
public partial class PlayerController : CharacterBody3D, IDevCheatTarget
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

    private PlayerInput? _input;
    private Node3D? _visual;
    private CharacterMotor _motor = new(new MovementTuning());
    private Func<bool>? _consumeJump;

    /// <summary>The movement state; read-only for other nodes.</summary>
    public CharacterMotor Motor => _motor;

    /// <summary>Events of the latest physics tick.</summary>
    public MotorEvents LastEvents { get; private set; }

    /// <summary>Dev cheat: takes no damage once damage exists (M3). Only the dev console sets it.</summary>
    public bool GodMode { get; set; }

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
        _visual = GetNodeOrNull<Node3D>(VisualPath);

        var tuning = ReadTuning().Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[player] {Name}: {p}");
        _motor = new CharacterMotor(tuning, Rotation.Y);
        _consumeJump = ConsumeJump;
    }

    public override void _PhysicsProcess(double delta)
    {
        var frame = _input!.Frame;
        LastEvents = _motor.Step(
            new MotorInput(frame.Move, frame.CameraYaw, frame.IsHeld(HeldButtons.Jump)),
            IsOnFloor(),
            _consumeJump!,
            (float)delta);

        Velocity = ToGodot(_motor.Velocity);
        MoveAndSlide();
        _motor.SyncVelocity(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z));
        Rotation = new Vector3(0, _motor.Yaw, 0);
        UpdateVisual();
    }

    /// <summary>Uses up a Jump press at most <see cref="MovementTuning.JumpBufferTicks"/> old.</summary>
    private bool ConsumeJump()
    {
        var input = _input!;
        var now = input.Tick;
        var window = _motor.Tuning.JumpBufferTicks;
        return input.Buffer.TryConsume(now, c => c.Kind == CommandKind.Jump && now - c.Tick <= window, out _);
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
