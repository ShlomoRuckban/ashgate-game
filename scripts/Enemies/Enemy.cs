using System;
using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Timing;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// The body every enemy builds on: a <see cref="CharacterBody3D"/> on the enemies layer with a
/// <see cref="Hurtbox"/>, driven by the engine-free <see cref="EnemyLife"/> (health that dies at 0 and
/// the target-state machine). Once per physics tick it steps the machine on its own clock (a landed
/// hit's hit-stop pauses it) and moves by the machine's velocity, with gravity, knockback and launches
/// as the training dummy has them. It spawns in (attacks pass over it; the model rises out of a glowing
/// ring), and on the tick a hit kills it, it raises <see cref="Died"/> once and leaves every collision
/// layer. The body still falls to the floor, then fades and is removed after the despawn time.
/// Enemy bodies collide with each other, and one that lands on another (or on the player) slides off.
/// </summary>
public partial class Enemy : CharacterBody3D, IHittable
{
    public const uint EnemiesLayer = TrainingDummy.EnemiesLayer;
    public const uint PlayerLayer = TrainingDummy.PlayerLayer;

    /// <summary>"world", "player", "player_blockers" and "enemies" (set in the scene).</summary>
    public const uint BodyMask = (1u << 0) | PlayerLayer | (1u << 2) | EnemiesLayer;

    /// <summary>A dead body only lands on the room ("world"): nothing collides with it and it rests on nobody.</summary>
    public const uint DeadBodyMask = 1u << 0;

    /// <summary>What an enemy never stands on: it slides off players and other enemies.</summary>
    public const uint NotFloor = PlayerLayer | EnemiesLayer;

    /// <summary>How far the meshes tip over while downed or dead (placeholder pose).</summary>
    public const float LyingTiltDegrees = 80f;

    [ExportGroup("Life")]
    [Export(PropertyHint.Range, "1,100000,1")] public int MaxHp { get; set; } = new EnemyTuning().MaxHp;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int SpawnInTicks { get; set; } = new EnemyTuning().SpawnInTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int DespawnTicks { get; set; } = new EnemyTuning().DespawnTicks;
    [Export(PropertyHint.Range, "0,3,0.05")] public float DeathKnockbackMultiplier { get; set; } = new EnemyTuning().DeathKnockbackMultiplier;

    [ExportGroup("Body")]
    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int FlinchTicks { get; set; } = new TargetTuning().FlinchTicks;
    [Export(PropertyHint.Range, "1,100,0.5,suffix:m/s²")] public float Gravity { get; set; } = new TargetTuning().Gravity;
    [Export(PropertyHint.Range, "1,100,1,suffix:m/s")] public float MaxFallSpeed { get; set; } = new TargetTuning().MaxFallSpeed;

    /// <summary>Least horizontal speed off a player or another enemy it lands on.</summary>
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float SlideOffSpeed { get; set; } = 3f;

    /// <summary>Below this height a living enemy is put back at its spawn point and a dead body is removed.</summary>
    [Export(PropertyHint.Range, "-1000,0,1,suffix:m")] public float KillPlaneY { get; set; } = -20f;

    /// <summary>How deep under the floor the model starts its spawn-in rise.</summary>
    [ExportGroup("Presentation")]
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float SpawnSinkDepth { get; set; } = 1.9f;

    /// <summary>The last ticks of the despawn time over which the body fades out; it fades only once it lies on the floor.</summary>
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int FadeTicks { get; set; } = 40;

    /// <summary>Height of the HP bar's centre above the feet.</summary>
    [Export(PropertyHint.Range, "0,10,0.05,suffix:m")] public float HpBarHeight { get; set; } = 2.2f;

    private EnemyLife _life = new(new EnemyTuning());
    private readonly HitStop _hitStop = new();
    private Hurtbox? _hurtbox;
    private Node3D? _model;
    private Node3D? _spawnRing;
    private MeshInstance3D? _hpBar;
    private readonly List<GeometryInstance3D> _meshes = [];
    private Vector3 _spawnPoint;
    private float _shownTilt = float.NaN;
    private float _shownSink = float.NaN;
    private float _shownFade = float.NaN;
    private float _shownFill = float.NaN;
    private int _fadeTicks;
    private bool _removed;

    public EnemyLife Life => _life;

    public TargetStateMachine State => _life.State;

    public TargetHealth Health => _life.Health;

    /// <summary>The enemy's hit-stop, on the physics tick; it sets <see cref="TargetStateMachine.Frozen"/> each tick.</summary>
    public HitStop HitStop => _hitStop;

    public bool IsDead => _life.IsDead;

    public bool IsSpawning => State.State == TargetState.Spawning;

    public bool IsInvulnerable => State.IsInvulnerable;

    public bool GodMode => false;

    public Team Team => Team.Enemies;

    /// <summary>The resolver's view: posture (attacks pass over it while spawning, down or dead) and HP left.</summary>
    public TargetSnapshot HitState => _life.HitState(Team);

    public int HitsTaken { get; private set; }

    public int DamageTaken { get; private set; }

    public HitEvent? LastHit { get; private set; }

    /// <summary>The enemy's own tick when <see cref="LastHit"/> was applied.</summary>
    public long LastHitOwnTick { get; private set; } = -1;

    /// <summary>The world tick of the hit that killed it, or null while alive.</summary>
    public long? DiedAtTick => Health.DiedAtTick;

    /// <summary>The enemy's own tick when it died (-1 while alive).</summary>
    public long DiedAtOwnTick { get; private set; } = -1;

    /// <summary>How far the body has faded out, 0 to 1.</summary>
    public float Fade => Mathf.Clamp((float)_fadeTicks / FadeLength, 0f, 1f);

    /// <summary>Times it fell below <see cref="KillPlaneY"/> alive and was put back.</summary>
    public int Respawns { get; private set; }

    /// <summary>Where it goes back to after falling out: where it was at <c>_Ready</c> or last <see cref="Teleport"/>.</summary>
    public Vector3 SpawnPoint => _spawnPoint;

    /// <summary>The hurtbox hitboxes find it by (null if the scene has none).</summary>
    public Hurtbox? Hurtbox => _hurtbox;

    /// <summary>The placeholder spawn effect (shown while spawning in).</summary>
    public Node3D? SpawnEffect => _spawnRing;

    /// <summary>The meshes' parent, which the placeholder pose moves and turns.</summary>
    public Node3D? Model => _model;

    /// <summary>The placeholder HP bar over it.</summary>
    public MeshInstance3D? HpBar => _hpBar;

    /// <summary>The HP bar's fill as last drawn, 0 to 1.</summary>
    public float HpBarFill => float.IsNaN(_shownFill) ? 1f : _shownFill;

    /// <summary>Raised for every resolved hit on this enemy, after it is applied.</summary>
    public event Action<HitEvent>? HitReceived;

    /// <summary>Raised once, on the world tick the enemy died (the tick passed along), after the killing hit is applied.</summary>
    public event Action<Enemy, long>? Died;

    private int FadeLength => Math.Clamp(FadeTicks, 1, _life.Tuning.DespawnTicks);

    public override void _Ready()
    {
        _spawnPoint = GlobalPosition;
        var target = new TargetTuning { FlinchTicks = FlinchTicks, Gravity = Gravity, MaxFallSpeed = MaxFallSpeed };
        _life = new EnemyLife(new EnemyTuning
        {
            MaxHp = MaxHp,
            SpawnInTicks = SpawnInTicks,
            DespawnTicks = DespawnTicks,
            DeathKnockbackMultiplier = DeathKnockbackMultiplier,
            Target = target,
        });
        foreach (var p in _life.Problems) GD.PushWarning($"[enemy] {Name}: {p}");
        _hurtbox = GetNodeOrNull<Hurtbox>("Hurtbox");
        if (_hurtbox is null) GD.PushError($"[enemy] {Name}: no Hurtbox child; nothing can hit it");
        _model = GetNodeOrNull<Node3D>("Model");
        _spawnRing = GetNodeOrNull<Node3D>("SpawnRing");
        if (_model is not null) CollectMeshes(_model);
        _hpBar = BuildHpBar();
        AddChild(_hpBar);
        UpdatePose();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_removed) return;
        State.Frozen = _hitStop.Holds((long)Engine.GetPhysicsFrames());
        State.Step((float)delta);
        UpdatePose();
        if (State.Frozen) return;
        var v = State.Velocity;
        Velocity = new Vector3(v.X, v.Y, v.Z);
        MoveAndSlide();
        State.SyncAfterMove(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z),
            IsDead ? IsOnFloor() : BodyContacts.StandsOnFloor(this, NotFloor), GlobalPosition.Y);
        // Through the machine, so the push survives to the next tick; it replaces a running drive.
        if (!IsDead && BodyContacts.RestsOn(this, NotFloor, out var away))
            State.Drive(new System.Numerics.Vector3(away.X, 0f, away.Z) * SlideOffSpeed, 1);
        if (IsDead) StepDeath();
        if (_removed || GlobalPosition.Y >= KillPlaneY) return;
        if (IsDead)
        {
            Remove();
            return;
        }
        Respawns++;
        Teleport(_spawnPoint);
    }

    /// <summary>
    /// One tick of the dead body's own clock: it lies until the last <see cref="FadeTicks"/> of the despawn
    /// time, then fades and is removed. A body still in the air waits to land before it fades.
    /// </summary>
    private void StepDeath()
    {
        var dead = State.Tick - DiedAtOwnTick;
        if (_fadeTicks == 0 && !(State.OnFloor && dead > _life.Tuning.DespawnTicks - FadeLength)) return;
        _fadeTicks++;
        UpdatePose();
        if (_fadeTicks >= FadeLength) Remove();
    }

    private void Remove()
    {
        if (_removed) return;
        _removed = true;
        QueueFree();
    }

    public override void _Process(double delta)
    {
        if (_hpBar is null) return;
        var shown = !IsDead && HitsTaken > 0;
        if (_hpBar.Visible != shown) _hpBar.Visible = shown;
        if (!shown) return;
        var fill = Health.MaxHp > 0 ? Mathf.Clamp((float)Health.Hp / Health.MaxHp, 0f, 1f) : 0f;
        if (fill == _shownFill) return;
        _shownFill = fill;
        _hpBar.SetInstanceShaderParameter("fill", fill);
    }

    /// <summary>Puts the enemy at <paramref name="position"/> at rest (it falls if that is in the air) and makes it the spawn point.</summary>
    public void Teleport(Vector3 position)
    {
        _spawnPoint = position;
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        State.Stop();
        _hitStop.Clear();
        State.Frozen = false;
        UpdatePose();
        ResetPhysicsInterpolation();
    }

    public void ApplyHit(HitEvent hit)
    {
        if (_removed) return;
        if (hit.Outcome.Lands() && !IsDead)
        {
            HitsTaken++;
            DamageTaken += Math.Min(hit.Damage, Health.Hp);
        }
        LastHit = hit;
        LastHitOwnTick = State.Tick;
        if (hit.Outcome == HitOutcome.Hit && State.TakesHitStop && !IsDead) _hitStop.Start(hit.Tick, hit.Reaction.HitStopTicks);
        // The resolver's direction (ADR 0004); worked out here only when the event carries none.
        var away = hit.Away != System.Numerics.Vector2.Zero ? new System.Numerics.Vector3(hit.Away.X, 0f, hit.Away.Y) : AwayFrom(hit.AttackerId);
        var killed = _life.ApplyHit(hit, away, 1f / GameTime.BaseTicksPerSecond);
        HitReceived?.Invoke(hit);
        if (killed) OnDied(hit.Tick);
    }

    private void OnDied(long worldTick)
    {
        DiedAtOwnTick = State.Tick;
        CollisionLayer = 0;
        CollisionMask = DeadBodyMask;
        if (_hurtbox is not null) _hurtbox.CollisionLayer = 0;
        if (_hpBar is not null) _hpBar.Visible = false;
        UpdatePose();
        Died?.Invoke(this, worldTick);
    }

    /// <summary>
    /// Placeholder pose on the model only (the body and hurtbox don't move): it rises out of the floor while
    /// spawning in, tips over toward its -Z about the feet while downed or dead and rises back while getting
    /// up, and fades out at the end of the despawn time.
    /// </summary>
    private void UpdatePose()
    {
        var spawning = State.State == TargetState.Spawning;
        if (_spawnRing is not null && _spawnRing.Visible != spawning) _spawnRing.Visible = spawning;
        if (_model is null) return;
        var spawnTicks = _life.Tuning.SpawnInTicks;
        var sink = spawning && spawnTicks > 0 ? Mathf.Max(SpawnSinkDepth, 0f) * State.StateTicksLeft / spawnTicks : 0f;
        var getUp = State.Tuning.GetUpTicks;
        var tilt = State.State switch
        {
            TargetState.Downed or TargetState.Dead => LyingTiltDegrees,
            TargetState.GettingUp when getUp > 0 => LyingTiltDegrees * State.StateTicksLeft / getUp,
            _ => 0f,
        };
        if (sink != _shownSink || tilt != _shownTilt)
        {
            _shownSink = sink;
            _shownTilt = tilt;
            _model.Transform = new Transform3D(new Basis(Vector3.Right, -Mathf.DegToRad(tilt)), new Vector3(0f, -sink, 0f));
        }
        var fade = Fade;
        if (fade == _shownFade) return;
        _shownFade = fade;
        foreach (var mesh in _meshes) mesh.Transparency = fade;
    }

    private void CollectMeshes(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is GeometryInstance3D mesh) _meshes.Add(mesh);
            CollectMeshes(child);
        }
    }

    /// <summary>The placeholder HP bar: one camera-facing quad whose shader draws the fill (a per-instance value) over a dark back.</summary>
    private MeshInstance3D BuildHpBar()
    {
        var bar = new MeshInstance3D
        {
            Name = "HpBar",
            Mesh = new QuadMesh { Size = new Vector2(0.8f, 0.09f) },
            Position = new Vector3(0f, HpBarHeight, 0f),
            MaterialOverride = new ShaderMaterial { Shader = HpBarShader },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        };
        bar.SetInstanceShaderParameter("fill", 1f);
        return bar;
    }

    /// <summary>The horizontal direction from the attacker to the enemy; the attacker's facing when they share a spot, zero when the attacker is gone.</summary>
    private System.Numerics.Vector3 AwayFrom(ulong attackerId)
    {
        if (!IsInstanceIdValid(attackerId) || InstanceFromId(attackerId) is not Node3D attacker) return default;
        var away = GlobalPosition - attacker.GlobalPosition;
        away.Y = 0;
        if (away.LengthSquared() < 1e-6f) away = -attacker.GlobalBasis.Z with { Y = 0 };
        return new System.Numerics.Vector3(away.X, 0f, away.Z);
    }

    private static readonly Shader HpBarShader = new()
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_test_disabled, depth_draw_never, shadows_disabled;

            instance uniform float fill : hint_range(0.0, 1.0) = 1.0;
            uniform vec4 fill_colour : source_color = vec4(0.85, 0.12, 0.08, 1.0);
            uniform vec4 back_colour : source_color = vec4(0.05, 0.04, 0.04, 0.75);
            uniform float border = 0.08;

            void vertex() {
                // Face the camera, keeping only the node's position.
                MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0], INV_VIEW_MATRIX[1], INV_VIEW_MATRIX[2], MODEL_MATRIX[3]);
                MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
            }

            void fragment() {
                bool edge = UV.y < border || UV.y > 1.0 - border;
                bool filled = !edge && UV.x <= fill;
                vec4 c = filled ? fill_colour : back_colour;
                ALBEDO = c.rgb;
                ALPHA = c.a;
            }
            """,
    };
}
