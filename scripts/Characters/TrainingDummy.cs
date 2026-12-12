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
/// hit-stop can pause it) and moves by the machine's velocity. Landed hits
/// lower its <see cref="Health"/>, shown over it; at 0 it refills after a
/// while on the same clock instead of dying. The player never counts as floor for it,
/// and below <see cref="KillPlaneY"/> it goes back to its spawn point.
/// </summary>
public partial class TrainingDummy : CharacterBody3D, IHittable
{
    /// <summary>Layer 5, "enemies". The player collides with it; the camera doesn't.</summary>
    public const uint EnemiesLayer = 1u << 4;

    /// <summary>Layer 2, "player".</summary>
    public const uint PlayerLayer = 1u << 1;

    /// <summary>
    /// What the dummy's body collides with (set in its scene): "world" (layer 1),
    /// "player" (layer 2) and "player_blockers" (layer 3), so a drive stops at the player as at a wall.
    /// </summary>
    public const uint BodyMask = (1u << 0) | PlayerLayer | (1u << 2);

    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int FlinchTicks { get; set; } = 12;
    [Export(PropertyHint.Range, "1,100,0.5,suffix:m/s²")] public float Gravity { get; set; } = 28f;
    [Export(PropertyHint.Range, "1,100,1,suffix:m/s")] public float MaxFallSpeed { get; set; } = 30f;

    /// <summary>Least horizontal speed off the player if the dummy lands on them.</summary>
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float SlideOffPlayerSpeed { get; set; } = 3f;

    /// <summary>Below this height the dummy is put back at its spawn point (it fell out of the room).</summary>
    [Export(PropertyHint.Range, "-1000,0,1,suffix:m")] public float KillPlaneY { get; set; } = -20f;

    private Vector3 _spawnPoint;

    [Export(PropertyHint.Range, "1,100000,1")] public int MaxHp { get; set; } = 500;

    /// <summary>Dummy ticks it stays at 0 HP before refilling.</summary>
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int HpRefillTicks { get; set; } = 90;

    private TargetStateMachine _state = new(new TargetTuning());

    public TargetStateMachine State => _state;

    public TargetHealth Health { get; private set; } = new(new HealthTuning());

    private Label3D? _hpLabel;
    private int _shownHp = -1;

    public bool IsInvulnerable => false;

    public bool GodMode => false;

    public Team Team => Team.Enemies;

    public int HitsTaken { get; private set; }

    public int DamageTaken { get; private set; }

    public HitEvent? LastHit { get; private set; }

    /// <summary>The dummy's own tick when <see cref="LastHit"/> was applied.</summary>
    public long LastHitOwnTick { get; private set; } = -1;

    /// <summary>Times the dummy fell below <see cref="KillPlaneY"/> and was put back.</summary>
    public int Respawns { get; private set; }

    /// <summary>Where the dummy goes back to after falling out: where it was at <c>_Ready</c> or last <see cref="Teleport"/>.</summary>
    public Vector3 SpawnPoint => _spawnPoint;

    /// <summary>Raised for every resolved hit on this dummy.</summary>
    public event Action<HitEvent>? HitReceived;

    public override void _Ready()
    {
        _spawnPoint = GlobalPosition;
        var tuning = new TargetTuning { FlinchTicks = FlinchTicks, Gravity = Gravity, MaxFallSpeed = MaxFallSpeed }
            .Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[dummy] {Name}: {p}");
        _state = new TargetStateMachine(tuning);
        Health = new TargetHealth(new HealthTuning { MaxHp = MaxHp, RefillTicks = HpRefillTicks }.Sanitized(out var hpProblems));
        foreach (var p in hpProblems) GD.PushWarning($"[dummy] {Name}: {p}");
        _hpLabel = GetNodeOrNull<Label3D>("HpLabel");
    }

    public override void _PhysicsProcess(double delta)
    {
        var tick = _state.Tick;
        _state.Step((float)delta);
        if (_state.Tick != tick) Health.Step();
        if (_state.Frozen) return;
        var v = _state.Velocity;
        Velocity = new Vector3(v.X, v.Y, v.Z);
        MoveAndSlide();
        _state.SyncAfterMove(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z),
            BodyContacts.StandsOnFloor(this, PlayerLayer));
        // Through the machine, so the push survives to the next tick; it replaces a running drive.
        if (BodyContacts.RestsOn(this, PlayerLayer, out var away))
            _state.Drive(new System.Numerics.Vector3(away.X, 0f, away.Z) * SlideOffPlayerSpeed, 1);
        if (GlobalPosition.Y < KillPlaneY)
        {
            Respawns++;
            Teleport(_spawnPoint);
        }
    }

    /// <summary>Puts the dummy at <paramref name="position"/> at rest (it falls if that is in the air) and makes it the spawn point.</summary>
    public void Teleport(Vector3 position)
    {
        _spawnPoint = position;
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        _state.Stop();
        ResetPhysicsInterpolation();
    }

    public override void _Process(double delta)
    {
        if (_hpLabel is null || _shownHp == Health.Hp) return;
        _shownHp = Health.Hp;
        _hpLabel.Text = HpText(Health);
    }

    /// <summary>The text over the dummy (placeholder, see PROVENANCE.md).</summary>
    public static string HpText(TargetHealth health) => $"HP {health.Hp} / {health.MaxHp}";

    public void ApplyHit(HitEvent hit)
    {
        if (hit.Outcome == HitOutcome.Hit)
        {
            HitsTaken++;
            DamageTaken += hit.Damage;
            Health.TakeDamage(hit.Damage);
        }
        LastHit = hit;
        LastHitOwnTick = _state.Tick;
        _state.TakeHit(hit.Outcome);
        HitReceived?.Invoke(hit);
    }
}
