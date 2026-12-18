using System;
using System.Collections.Generic;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Timing;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The training dummy: a body on the <see cref="EnemiesLayer"/> with a
/// <see cref="Hurtbox"/>, driven by the engine-free
/// <see cref="TargetStateMachine"/>. Once per physics tick it steps the
/// machine on the dummy's own clock (<see cref="TargetStateMachine.Tick"/>;
/// a landed hit's hit-stop pauses it) and moves by the machine's velocity. A
/// landed hit flinches it and knocks it back away from the attacker once the
/// hit-stop ends. Landed hits lower its <see cref="Health"/>, shown over it; at
/// 0 it refills after a while on the same clock instead of dying. A launcher
/// sends it up (no knockback); it lands downed, gets up with a short invulnerable
/// window, and attacks other than the down attack pass over it while it is down or getting up. Its hurtbox lies
/// down and gets up with the drawn body (<see cref="UpdateHurtboxPose"/>). While downed a
/// hit's hit-stop doesn't freeze it, so down attacks can't keep it down longer. The player never counts as floor for it,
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

    /// <summary>Launch and juggle (<see cref="TargetTuning"/>). The launch stays within reach of a standing LMB (<c>LaunchReach</c>).</summary>
    [ExportGroup("Launch and juggle")]
    [Export(PropertyHint.Range, "0.1,5,0.05,suffix:m")] public float LaunchHeight { get; set; } = new TargetTuning().LaunchHeight;
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float PopHeight { get; set; } = new TargetTuning().PopHeight;
    [Export(PropertyHint.Range, "0,20,1")] public int PopCount { get; set; } = new TargetTuning().PopCount;
    [Export(PropertyHint.Range, "0.05,5,0.05,suffix:m")] public float PopPeakDrop { get; set; } = new TargetTuning().PopPeakDrop;
    [Export(PropertyHint.Range, "0,5,0.01,suffix:m")] public float MinPopLift { get; set; } = new TargetTuning().MinPopLift;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int DownedTicks { get; set; } = new TargetTuning().DownedTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int GetUpTicks { get; set; } = new TargetTuning().GetUpTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int GetUpInvulnerableTicks { get; set; } = new TargetTuning().GetUpInvulnerableTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RelaunchGuardTicks { get; set; } = new TargetTuning().RelaunchGuardTicks;

    /// <summary>Downward speed an air slam drives the airborne dummy at.</summary>
    [Export(PropertyHint.Range, "1,60,0.5,suffix:m/s")] public float SlamDriveSpeed { get; set; } = new TargetTuning().SlamDriveSpeed;

    /// <summary>Least horizontal speed off the player if the dummy lands on them.</summary>
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float SlideOffPlayerSpeed { get; set; } = 3f;

    /// <summary>Below this height the dummy is put back at its spawn point (it fell out of the room).</summary>
    [Export(PropertyHint.Range, "-1000,0,1,suffix:m")] public float KillPlaneY { get; set; } = -20f;

    /// <summary>How far the meshes tip over while downed (placeholder pose).</summary>
    public const float DownedTiltDegrees = 80f;

    /// <summary>
    /// Jolt shown when a basic hit lands on the airborne dummy without popping it, so the hit
    /// doesn't read as a whiff: the meshes tip away from the attacker and settle back. Presentation only.
    /// </summary>
    [ExportGroup("Hit jolt")]
    [Export(PropertyHint.Range, "0,45,0.5,suffix:°")] public float JoltDegrees { get; set; } = 14f;
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int JoltTicks { get; set; } = 10;

    /// <summary>Jolts started (hits on the airborne dummy that didn't pop it).</summary>
    public int Jolts { get; private set; }

    /// <summary>Physics frames left of the running jolt (it plays through hit-stop).</summary>
    public int JoltTicksLeft { get; private set; }

    private Vector3 _joltAxis = Vector3.Right;
    private Vector3 _spawnPoint;
    private readonly List<(MeshInstance3D Mesh, Transform3D RestTransform)> _meshes = [];
    private Hurtbox? _hurtbox;
    private Transform3D _hurtboxRest = Transform3D.Identity;
    private float _hurtboxTilt;
    private float? _deadTilt;

    /// <summary>The meshes the placeholder pose turns, each with its transform at rest.</summary>
    public IReadOnlyList<(MeshInstance3D Mesh, Transform3D RestTransform)> PoseMeshes => _meshes;
    private float _shownTilt;
    private float _shownJolt;

    [Export(PropertyHint.Range, "1,100000,1")] public int MaxHp { get; set; } = 500;

    /// <summary>Dummy ticks it stays at 0 HP before refilling.</summary>
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int HpRefillTicks { get; set; } = 90;

    private TargetStateMachine _state = new(new TargetTuning());
    private readonly HitStop _hitStop = new();

    public TargetStateMachine State => _state;

    /// <summary>The dummy's hit-stop, on the physics tick; it sets <see cref="TargetStateMachine.Frozen"/> each tick.</summary>
    public HitStop HitStop => _hitStop;

    public TargetHealth Health { get; private set; } = new(new HealthTuning());

    private Label3D? _hpLabel;
    private int _shownHp = -1;

    /// <summary>In the get-up invulnerable window.</summary>
    public bool IsInvulnerable => _state.IsInvulnerable;

    public bool GodMode => false;

    public Team Team => Team.Enemies;

    /// <summary>The resolver's view, with the posture: attacks pass over the dummy while it is down or getting up.</summary>
    public TargetSnapshot HitState => new(IsInvulnerable, GodMode, Team, _state.Posture);

    public int HitsTaken { get; private set; }

    /// <summary>The HP landed hits took off it (not their damage once it is empty).</summary>
    public int DamageTaken { get; private set; }

    public HitEvent? LastHit { get; private set; }

    /// <summary>The dummy's own tick when <see cref="LastHit"/> was applied.</summary>
    public long LastHitOwnTick { get; private set; } = -1;

    /// <summary>Times the dummy fell below <see cref="KillPlaneY"/> and was put back.</summary>
    public int Respawns { get; private set; }

    /// <summary>Where the dummy goes back to after falling out: where it was at <c>_Ready</c> or last <see cref="Teleport"/>.</summary>
    public Vector3 SpawnPoint => _spawnPoint;

    /// <summary>Raised for every resolved hit on this dummy, with its damage before the cut to the HP it lost (use <see cref="HitPipeline.HitResolved"/> for that).</summary>
    public event Action<HitEvent>? HitReceived;

    public override void _Ready()
    {
        _spawnPoint = GlobalPosition;
        var tuning = new TargetTuning
        {
            FlinchTicks = FlinchTicks,
            Gravity = Gravity,
            MaxFallSpeed = MaxFallSpeed,
            LaunchHeight = LaunchHeight,
            PopHeight = PopHeight,
            PopCount = PopCount,
            PopPeakDrop = PopPeakDrop,
            MinPopLift = MinPopLift,
            DownedTicks = DownedTicks,
            GetUpTicks = GetUpTicks,
            GetUpInvulnerableTicks = GetUpInvulnerableTicks,
            RelaunchGuardTicks = RelaunchGuardTicks,
            SlamDriveSpeed = SlamDriveSpeed,
        }.Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[dummy] {Name}: {p}");
        _state = new TargetStateMachine(tuning);
        Health = new TargetHealth(new HealthTuning { MaxHp = MaxHp, RefillTicks = HpRefillTicks }.Sanitized(out var hpProblems));
        foreach (var p in hpProblems) GD.PushWarning($"[dummy] {Name}: {p}");
        _hpLabel = GetNodeOrNull<Label3D>("HpLabel");
        foreach (var child in GetChildren())
            if (child is MeshInstance3D mesh) _meshes.Add((mesh, mesh.Transform));
        _hurtbox = GetNodeOrNull<Hurtbox>("Hurtbox");
        if (_hurtbox is not null) _hurtboxRest = _hurtbox.Transform;
    }

    /// <summary>The hurtbox's tilt from upright, in degrees: <see cref="DownedTiltDegrees"/> while downed, 0 once standing.</summary>
    public float HurtboxTiltDegrees => _hurtboxTilt;

    public override void _PhysicsProcess(double delta)
    {
        _state.Frozen = _hitStop.Holds((long)Engine.GetPhysicsFrames());
        var tick = _state.Tick;
        _state.Step((float)delta);
        if (_state.Tick != tick) Health.Step();
        // Set once, from the last pose it had alive.
        if (_state.State == TargetState.Dead) _deadTilt ??= _hurtboxTilt;
        UpdatePose();
        UpdateHurtboxPose();
        if (_state.Frozen) return;
        var v = _state.Velocity;
        Velocity = new Vector3(v.X, v.Y, v.Z);
        MoveAndSlide();
        _state.SyncAfterMove(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z),
            BodyContacts.StandsOnFloor(this, PlayerLayer), GlobalPosition.Y);
        // Through the machine, so the push survives to the next tick; it replaces a running drive.
        if (BodyContacts.RestsOn(this, PlayerLayer, out var away))
            _state.Drive(new System.Numerics.Vector3(away.X, 0f, away.Z) * SlideOffPlayerSpeed, 1);
        if (GlobalPosition.Y < KillPlaneY)
        {
            Respawns++;
            Teleport(_spawnPoint);
        }
        // Again after the move, so the hurtbox lies down on the tick the dummy lands downed, before hitboxes query.
        UpdateHurtboxPose();
    }

    /// <summary>
    /// Placeholder pose: the meshes tip over toward the dummy's -Z about the feet
    /// while downed and rise back while getting up. The body doesn't turn; the hurtbox follows in <see cref="UpdateHurtboxPose"/>.
    /// </summary>
    private void UpdatePose()
    {
        var tilt = PoseTilt();
        // The jolt is an airborne reaction; it must not stack on the downed tilt.
        if (_state.State != TargetState.Airborne) JoltTicksLeft = 0;
        var jolt = 0f;
        if (JoltTicksLeft > 0)
        {
            jolt = Mathf.Max(JoltDegrees, 0f) * JoltTicksLeft / Mathf.Max(JoltTicks, 1);
            JoltTicksLeft--;
        }
        if (Mathf.IsEqualApprox(tilt, _shownTilt) && Mathf.IsEqualApprox(jolt, _shownJolt)) return;
        _shownTilt = tilt;
        _shownJolt = jolt;
        var turn = new Basis(Vector3.Right, -Mathf.DegToRad(tilt));
        if (jolt > 0f) turn = new Basis(_joltAxis, Mathf.DegToRad(jolt)) * turn;
        foreach (var (mesh, rest) in _meshes) mesh.Transform = new Transform3D(turn, Vector3.Zero) * rest;
    }

    /// <summary>
    /// The placeholder pose's tilt for the current state: flat while downed, rising back while getting up.
    /// A dead target keeps the tilt it died with, so a body killed while down doesn't snap upright.
    /// </summary>
    private float PoseTilt()
    {
        var tuning = _state.Tuning;
        return _state.State switch
        {
            TargetState.Dead => _deadTilt ?? 0f,
            TargetState.Downed => DownedTiltDegrees,
            TargetState.GettingUp when tuning.GetUpTicks > 0 => DownedTiltDegrees * _state.StateTicksLeft / tuning.GetUpTicks,
            _ => 0f,
        };
    }

    /// <summary>
    /// Tips the hurtbox about the feet like the meshes (without the airborne jolt), so a downed dummy is hit
    /// along its lying body, not where it stood. <see cref="Hurtbox.SyncTransforms"/> pushes it before hitboxes query.
    /// </summary>
    private void UpdateHurtboxPose()
    {
        var tilt = PoseTilt();
        if (_hurtbox is null || Mathf.IsEqualApprox(tilt, _hurtboxTilt)) return;
        _hurtboxTilt = tilt;
        _hurtbox.Transform = new Transform3D(new Basis(Vector3.Right, -Mathf.DegToRad(tilt)), Vector3.Zero) * _hurtboxRest;
    }

    /// <summary>Starts the jolt after a hit on the airborne dummy that didn't pop it: the top tips along <paramref name="away"/> (attacker to dummy).</summary>
    private void StartJolt(System.Numerics.Vector3 away)
    {
        Jolts++;
        JoltTicksLeft = Mathf.Max(JoltTicks, 0);
        var local = GlobalBasis.Inverse() * new Vector3(away.X, 0f, away.Z);
        // Tipping the top away from the attacker turns about up × away.
        _joltAxis = local.LengthSquared() > 1e-6f ? Vector3.Up.Cross(local.Normalized()) : Vector3.Right;
    }

    /// <summary>Puts the dummy at <paramref name="position"/> at rest (it falls if that is in the air) and makes it the spawn point.</summary>
    public void Teleport(Vector3 position)
    {
        _spawnPoint = position;
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        _state.Stop();
        _hitStop.Clear();
        _state.Frozen = false;
        JoltTicksLeft = 0;
        UpdatePose();
        UpdateHurtboxPose();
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

    /// <summary>
    /// The HP the latest applied hit took off (no overkill: the HP it had left, since the dummy refills instead of dying), so
    /// the hit pipeline reports that as the hit's damage; 0 for a landed one that took none, null for one that didn't land.
    /// </summary>
    public int? LastHitHpLost { get; private set; }

    /// <summary>The latest applied hit landed while the dummy was at 0 HP, waiting to refill (it shows no number).</summary>
    public bool LastHitFoundNoHp { get; private set; }

    public void ApplyHit(HitEvent hit)
    {
        LastHitHpLost = null;
        LastHitFoundNoHp = false;
        if (hit.Outcome.Lands())
        {
            HitsTaken++;
            LastHitFoundNoHp = Health.Hp == 0;
            LastHitHpLost = Health.TakeDamage(hit.Damage, hit.Tick);
            // The HP it lost, like the attacker's DamageDealt and an enemy's DamageTaken.
            DamageTaken += LastHitHpLost.Value;
        }
        LastHit = hit;
        LastHitOwnTick = _state.Tick;
        if (hit.Outcome == HitOutcome.Hit && _state.TakesHitStop) _hitStop.Start(hit.Tick, hit.Reaction.HitStopTicks);
        // The resolver's direction (ADR 0004); worked out here only when the event carries none.
        var away = hit.Push != System.Numerics.Vector2.Zero ? new System.Numerics.Vector3(hit.Push.X, 0f, hit.Push.Y) : AwayFrom(hit.AttackerId);
        var wasAirborne = _state.State == TargetState.Airborne;
        var popsBefore = _state.PopsUsed;
        _state.TakeHit(hit.Outcome, away, hit.Reaction, 1f / GameTime.BaseTicksPerSecond, hit.Kind, launchHeightFactor: hit.LaunchHeightFactor);
        if (hit.Outcome == HitOutcome.Hit && hit.Kind == AttackKind.Basic && wasAirborne
            && _state.State == TargetState.Airborne && _state.PopsUsed == popsBefore)
            StartJolt(away);
        HitReceived?.Invoke(hit);
    }

    /// <summary>
    /// The horizontal direction from the attacker to the dummy (knockback pushes
    /// along it); the attacker's facing when they stand on the same spot, zero when the attacker is gone.
    /// </summary>
    private System.Numerics.Vector3 AwayFrom(ulong attackerId)
    {
        if (!IsInstanceIdValid(attackerId) || InstanceFromId(attackerId) is not Node3D attacker) return default;
        var away = GlobalPosition - attacker.GlobalPosition;
        away.Y = 0;
        if (away.LengthSquared() < 1e-6f) away = -attacker.GlobalBasis.Z with { Y = 0 };
        return new System.Numerics.Vector3(away.X, 0f, away.Z);
    }
}
