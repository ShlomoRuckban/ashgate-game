using System;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The training dummy: a body on the <see cref="EnemiesLayer"/> with a
/// <see cref="Hurtbox"/>, driven by the engine-free
/// <see cref="TargetStateMachine"/>. Once per physics tick it steps the
/// machine on the dummy's own clock (<see cref="TargetStateMachine.Tick"/>;
/// hit-stop can pause it) and moves by the machine's velocity. It only
/// counts hits; HP comes later.
/// </summary>
public partial class TrainingDummy : CharacterBody3D, IHittable
{
    /// <summary>Layer 5, "enemies". The player collides with it; the camera doesn't.</summary>
    public const uint EnemiesLayer = 1u << 4;

    /// <summary>What the dummy's body collides with: "world" (layer 1) and "player_blockers" (layer 3).</summary>
    public const uint BodyMask = (1u << 0) | (1u << 2);

    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int FlinchTicks { get; set; } = 12;
    [Export(PropertyHint.Range, "1,100,0.5,suffix:m/s²")] public float Gravity { get; set; } = 28f;
    [Export(PropertyHint.Range, "1,100,1,suffix:m/s")] public float MaxFallSpeed { get; set; } = 30f;

    private TargetStateMachine _state = new(new TargetTuning());

    public TargetStateMachine State => _state;

    public bool IsInvulnerable => false;

    public bool GodMode => false;

    public int HitsTaken { get; private set; }

    public int DamageTaken { get; private set; }

    public HitEvent? LastHit { get; private set; }

    /// <summary>The dummy's own tick when <see cref="LastHit"/> was applied.</summary>
    public long LastHitOwnTick { get; private set; } = -1;

    /// <summary>Raised for every resolved hit on this dummy.</summary>
    public event Action<HitEvent>? HitReceived;

    public override void _Ready()
    {
        CollisionLayer = EnemiesLayer;
        CollisionMask = BodyMask;
        var tuning = new TargetTuning { FlinchTicks = FlinchTicks, Gravity = Gravity, MaxFallSpeed = MaxFallSpeed }
            .Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[dummy] {Name}: {p}");
        _state = new TargetStateMachine(tuning);
    }

    public override void _PhysicsProcess(double delta)
    {
        _state.Step((float)delta);
        if (_state.Frozen) return;
        var v = _state.Velocity;
        Velocity = new Vector3(v.X, v.Y, v.Z);
        MoveAndSlide();
        _state.SyncAfterMove(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z), IsOnFloor());
    }

    /// <summary>Puts the dummy at <paramref name="position"/> at rest (it falls if that is in the air).</summary>
    public void Teleport(Vector3 position)
    {
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        _state.Stop();
        ResetPhysicsInterpolation();
    }

    public void ApplyHit(HitEvent hit)
    {
        if (hit.Outcome == HitOutcome.Hit)
        {
            HitsTaken++;
            DamageTaken += hit.Damage;
        }
        LastHit = hit;
        LastHitOwnTick = _state.Tick;
        _state.TakeHit(hit.Outcome);
        HitReceived?.Invoke(hit);
    }
}
