using System;
using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Timing;
using Ashgate.Hits;
using Ashgate.UI;
using Ashgate.World;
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
/// Its hurtbox lies down and gets up with the model (<see cref="UpdateHurtboxPose"/>).
/// Enemy bodies collide with each other, and one that lands on another (or on the player) slides off.
/// A <see cref="BossKindData"/> kind makes it a boss: its life is a <see cref="Ashgate.Combat.Bosses.Boss"/>'s (super armor,
/// break gauge, phase floors), hits go through the boss, and it shows a <see cref="BossBar"/> instead of the HP bar over it.
/// </summary>
public partial class Enemy : CharacterBody3D, IHittable
{
    public const uint EnemiesLayer = TrainingDummy.EnemiesLayer;
    public const uint PlayerLayer = TrainingDummy.PlayerLayer;

    /// <summary>Layer 6, "spawning_enemies": an enemy spawning in. Other enemies collide with it; players don't.</summary>
    public const uint SpawningLayer = 1u << 5;

    /// <summary>"world", "player", "player_blockers", "enemies" and "spawning_enemies".</summary>
    public const uint BodyMask = (1u << 0) | PlayerLayer | (1u << 2) | EnemiesLayer | SpawningLayer;

    /// <summary>While spawning in it doesn't collide with players, nor block them.</summary>
    public const uint SpawningMask = BodyMask & ~PlayerLayer;

    /// <summary>A dead body only lands on the room ("world"): nothing collides with it and it rests on nobody.</summary>
    public const uint DeadBodyMask = 1u << 0;

    /// <summary>What an enemy never stands on: it slides off players and other enemies.</summary>
    public const uint NotFloor = PlayerLayer | EnemiesLayer | SpawningLayer;

    /// <summary>How far the meshes tip over while downed or dead (placeholder pose).</summary>
    public const float LyingTiltDegrees = 80f;

    /// <summary>
    /// The enemy kind's data. When set, its life numbers win over this scene's exports: <see cref="EnemyKindData.MaxHp"/>
    /// replaces <see cref="MaxHp"/>, its flinch and stagger ticks replace <see cref="FlinchTicks"/> and the default stagger,
    /// and its poise numbers and launch rule replace the defaults.
    /// </summary>
    [Export] public EnemyKindData? Kind { get; set; }

    /// <summary>Ignored when <see cref="Kind"/> is set (the kind's max HP is used).</summary>
    [ExportGroup("Life")]
    [Export(PropertyHint.Range, "1,100000,1")] public int MaxHp { get; set; } = new EnemyTuning().MaxHp;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int SpawnInTicks { get; set; } = new EnemyTuning().SpawnInTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int DespawnTicks { get; set; } = new EnemyTuning().DespawnTicks;
    [Export(PropertyHint.Range, "0,3,0.05")] public float DeathKnockbackMultiplier { get; set; } = new EnemyTuning().DeathKnockbackMultiplier;

    /// <summary>Own ticks after standing in which hits deal damage but don't flinch, launch or knock it back (no spawn camping).</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int SpawnGraceTicks { get; set; } = 20;

    /// <summary>A dead body that never comes to rest on the floor (wedged) fades anyway this many own ticks after its despawn time.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int WedgedFadeAfterTicks { get; set; } = 120;

    [ExportGroup("Body")]
    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int FlinchTicks { get; set; } = new TargetTuning().FlinchTicks;
    [Export(PropertyHint.Range, "1,100,0.5,suffix:m/s²")] public float Gravity { get; set; } = new TargetTuning().Gravity;
    [Export(PropertyHint.Range, "1,100,1,suffix:m/s")] public float MaxFallSpeed { get; set; } = new TargetTuning().MaxFallSpeed;
    [Export(PropertyHint.Range, "0.1,5,0.05,suffix:m")] public float LaunchHeight { get; set; } = new TargetTuning().LaunchHeight;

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
    private Transform3D _hurtboxRest = Transform3D.Identity;
    private float _hurtboxTilt;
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

    /// <summary>EXP each player in the run gets when it dies during a run (its kind's, sanitized; 0 without a kind).</summary>
    public int KillExp => _life.Tuning.KillExp;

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

    /// <summary>The hurtbox's tilt from upright, in degrees: <see cref="LyingTiltDegrees"/> while downed or dead, 0 standing.</summary>
    public float HurtboxTiltDegrees => _hurtboxTilt;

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

    /// <summary>Raised for any enemy's death, right after its own <see cref="Died"/> (ground drops listen here).</summary>
    public static event Action<Enemy, long>? AnyDied;

    private int FadeLength => Math.Clamp(FadeTicks, 1, _life.Tuning.DespawnTicks);

    /// <summary>Raised when a living enemy fell below <see cref="KillPlaneY"/> and was put back at its spawn point.</summary>
    public event Action<Enemy>? FellOut;

    /// <summary>Own ticks of spawn grace left (<see cref="SpawnGraceTicks"/>).</summary>
    public int SpawnGraceTicksLeft { get; private set; }

    /// <summary>
    /// Set each physics tick, before this body's, by whatever drives it (<see cref="EnemyAI"/>: a windup that can't be
    /// interrupted). With the spawn grace it makes this tick's hits not flinch (<see cref="TargetStateMachine.Unflinchable"/>).
    /// </summary>
    public bool WindupArmor { get; set; }

    public override void _Ready()
    {
        _spawnPoint = GlobalPosition;
        // Only the room carries it as a moving floor: two overlapping enemies inheriting each other's upward speed fly off.
        PlatformFloorLayers = DeadBodyMask;
        PlatformOnLeave = PlatformOnLeaveEnum.DoNothing;
        if (Kind is BossKindData) EnsureBoss();
        else _life = new EnemyLife(ReadTuning());
        foreach (var p in _life.Problems) GD.PushWarning($"[enemy] {Name}: {p}");
        _hurtbox = GetNodeOrNull<Hurtbox>("Hurtbox");
        if (_hurtbox is null) GD.PushError($"[enemy] {Name}: no Hurtbox child; nothing can hit it");
        else _hurtboxRest = _hurtbox.Transform;
        _model = GetNodeOrNull<Node3D>("Model");
        _spawnRing = GetNodeOrNull<Node3D>("SpawnRing");
        if (_model is not null) CollectMeshes(_model);
        // A boss shows its HP on the boss bar instead of a bar over its head.
        if (_boss is null)
        {
            _hpBar = BuildHpBar();
            AddChild(_hpBar);
        }
        else
        {
            AddChild(new BossBar { Name = "BossBar" });
        }
        UpdateCollision();
        UpdatePose();
    }

    /// <summary>
    /// Its life numbers: this scene's exports with its kind's (max HP, flinch and stagger, poise, launch rule). Reads only
    /// exports, so a scene that isn't in the tree can be asked (rooms check a boss's tuning when they load).
    /// </summary>
    public EnemyTuning ReadTuning()
    {
        var target = new TargetTuning { FlinchTicks = FlinchTicks, Gravity = Gravity, MaxFallSpeed = MaxFallSpeed, LaunchHeight = LaunchHeight };
        // Bad kind values (below 0) fall back to the defaults with a warning when the tuning is sanitized.
        if (Kind is { } kind)
            target = target with
            {
                FlinchTicks = kind.FlinchTicks,
                StaggerTicks = kind.StaggerTicks,
                Poise = kind.ToPoiseTuning(),
                Launch = kind.Launch,
            };
        return new EnemyTuning
        {
            MaxHp = Kind?.MaxHp ?? MaxHp,
            KillExp = Kind?.KillExp ?? 0,
            SpawnInTicks = SpawnInTicks,
            DespawnTicks = DespawnTicks,
            DeathKnockbackMultiplier = DeathKnockbackMultiplier,
            Target = target,
        };
    }

    private Boss? _boss;

    /// <summary>
    /// Its <see cref="Ashgate.Combat.Bosses.Boss"/> when its kind is a <see cref="BossKindData"/> (null otherwise): built
    /// on first use once it is in the tree (its AI asks first), and its life is the boss's.
    /// </summary>
    public Boss? Boss => EnsureBoss();

    public bool IsBoss => Kind is BossKindData;

    private Boss? EnsureBoss()
    {
        if (_boss is not null || Kind is not BossKindData kind || !IsInsideTree()) return _boss;
        var tuning = CheckBoss(kind, ReadTuning(), GetTree());
        _boss = new Boss(Entities.Of(this), tuning, EnemySlots.For(this));
        _life = _boss.Life;
        foreach (var p in _boss.Problems) GD.PushWarning($"[boss] {Name}: {p}");
        return _boss;
    }

    /// <summary>
    /// <paramref name="kind"/>'s boss tuning for <paramref name="body"/>, checked against the first player's numbers in
    /// <paramref name="tree"/> (the defaults with no player). Kept by the kind, so only the first call per body and
    /// player data runs the check.
    /// </summary>
    /// <summary>The player with the lowest entity id, leaving out any that hasn't entered the tree yet (id 0).</summary>
    internal static PlayerController? FirstPlayer(System.Collections.Generic.IEnumerable<Node> players)
    {
        PlayerController? first = null;
        foreach (var node in players)
            if (node is PlayerController { EntityId: not 0 } p && (first is null || p.EntityId < first.EntityId)) first = p;
        return first;
    }

    public static CheckedBossTuning CheckBoss(BossKindData kind, EnemyTuning body, SceneTree? tree)
    {
        var radius = kind.BodyRadius;
        var first = tree is null ? null : FirstPlayer(tree.GetNodesInGroup(PlayerController.Group));
        var rules = first?.AvoidabilityRules(radius) ?? new BossAvoidabilityRules { CasterBodyRadius = radius };
        var result = kind.Checked(body, rules, out var ran);
        if (ran) GD.Print($"[boss] {kind.ResourcePath}: avoidability check took {kind.LastCheckMilliseconds:0} ms");
        return result;
    }

    /// <summary>
    /// Runs the boss check for the enemy scene at <paramref name="scenePath"/> now, if it is a boss, so the boss spawned
    /// from it later doesn't (rooms call it when they load).
    /// </summary>
    public static void PrepareBoss(string scenePath, SceneTree tree)
    {
        if (SceneCache.Load(scenePath)?.Instantiate() is not { } node) return;
        if (node is Enemy { Kind: BossKindData kind } enemy)
        {
            CheckBoss(kind, enemy.ReadTuning(), tree);
            // Held, so the loader hands the spawned boss this same instance (and its kept result) instead of a reload.
            PreparedKinds.Add(kind);
        }
        node.Free();
    }

    private static readonly HashSet<BossKindData> PreparedKinds = [];

    public override void _PhysicsProcess(double delta)
    {
        if (_removed) return;
        State.Frozen = _hitStop.Holds(WorldClock.Tick);
        var wasSpawning = IsSpawning;
        var tick = State.Tick;
        State.Step((float)delta);
        if (State.Tick != tick) StepSpawnGrace(wasSpawning);
        // A boss sets its own super armor each tick (Boss.Step, from its AI).
        if (_boss is null)
        {
            // Hits still deal damage and poise damage, but don't flinch, launch or knock it back (M4.1d's super armor).
            State.Unflinchable = !IsDead && (SpawnGraceTicksLeft > 0 || WindupArmor);
            // The windup armor also holds poise at 1; the spawn grace doesn't, so a break during it is still earned.
            State.HoldsPoise = !IsDead && WindupArmor;
        }
        UpdateTells();
        UpdateCollision();
        UpdatePose();
        UpdateHurtboxPose();
        if (State.Frozen) return;
        var v = State.Velocity;
        Velocity = new Vector3(v.X, v.Y, v.Z);
        // Added on top of the machine's velocity, so whatever drives the enemy can't hold it on a head.
        if (!IsDead) BodyContacts.SlideOff(this, NotFloor, SlideOffSpeed);
        MoveAndSlide();
        State.SyncAfterMove(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z),
            IsDead ? IsOnFloor() : BodyContacts.StandsOnFloor(this, NotFloor), GlobalPosition.Y);
        // Again after the move, so the hurtbox lies down on the tick it lands downed, before hitboxes query.
        UpdateHurtboxPose();
        if (IsDead) StepDeath();
        if (_removed || GlobalPosition.Y >= KillPlaneY) return;
        if (IsDead)
        {
            Remove();
            return;
        }
        Respawns++;
        Reposition(_spawnPoint);
        FellOut?.Invoke(this);
    }

    /// <summary>One own tick of the spawn grace, which starts on the tick the enemy stands.</summary>
    private void StepSpawnGrace(bool wasSpawning)
    {
        if (wasSpawning && !IsSpawning && !IsDead) SpawnGraceTicksLeft = Math.Max(SpawnGraceTicks, 0);
        else if (SpawnGraceTicksLeft > 0) SpawnGraceTicksLeft--;
        if (IsDead) SpawnGraceTicksLeft = 0;
    }

    /// <summary>Spawning in: players pass through it. Standing: solid. Dead: only lands on the room.</summary>
    private void UpdateCollision()
    {
        var (layer, mask) = IsDead ? (0u, DeadBodyMask) : IsSpawning ? (SpawningLayer, SpawningMask) : (EnemiesLayer, BodyMask);
        if (CollisionLayer != layer) CollisionLayer = layer;
        if (CollisionMask != mask) CollisionMask = mask;
    }

    /// <summary>
    /// One tick of the dead body's own clock: it lies until the last <see cref="FadeTicks"/> of the despawn
    /// time, then fades and is removed. A body still in the air waits to land before it fades, but one that
    /// never comes to rest (wedged) fades anyway <see cref="WedgedFadeAfterTicks"/> after the despawn time.
    /// </summary>
    private void StepDeath()
    {
        var dead = State.Tick - DiedAtOwnTick;
        var despawn = _life.Tuning.DespawnTicks;
        var due = State.OnFloor ? dead > despawn - FadeLength : dead > despawn + Math.Max(WedgedFadeAfterTicks, 0);
        if (_fadeTicks == 0 && !due) return;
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

    /// <summary>
    /// Puts the enemy at <paramref name="position"/> at rest (it falls if that is in the air) and makes it the spawn
    /// point. A dead body isn't moved (returns false): it lies where it fell until it is removed.
    /// </summary>
    public bool Teleport(Vector3 position)
    {
        if (!Reposition(position)) return false;
        _spawnPoint = position;
        return true;
    }

    /// <summary>Like <see cref="Teleport"/>, but keeps the spawn point.</summary>
    public bool Reposition(Vector3 position)
    {
        if (IsDead) return false;
        GlobalPosition = OffCentres(position);
        Velocity = Vector3.Zero;
        State.Stop();
        _hitStop.Clear();
        State.Frozen = false;
        UpdatePose();
        UpdateHurtboxPose();
        ResetPhysicsInterpolation();
        return true;
    }

    /// <summary>Id of the attack <see cref="Kill"/> reports in its event.</summary>
    public const string ScriptedKillAttackId = "scripted_kill";

    /// <summary>
    /// Kills it now, for room and wave tests: a landed hit of all its HP left from no attacker, with no
    /// reaction, so <see cref="Died"/> fires as for any death. Returns false if it was already dead.
    /// </summary>
    public bool Kill(long worldTick)
    {
        if (IsDead || _removed) return false;
        // A boss's phase floor would stop it; a scripted kill also leaves its break gauge alone.
        if (_boss is not null) Health.MinHp = 0;
        ApplyHit(new HitEvent(0, Entities.Of(this), ScriptedKillAttackId, Health.Hp, HitOutcome.Hit, worldTick, new HitReaction(0, 0f, 1), BreakDamage: 0));
        return IsDead;
    }

    /// <summary>
    /// The HP the latest applied hit took off while a boss's phase floor held (less than its damage when the floor
    /// stopped it), so the hit pipeline reports that as the hit's damage; null when no floor held.
    /// </summary>
    public int? LastHitHpLost { get; private set; }

    public void ApplyHit(HitEvent hit)
    {
        LastHitHpLost = null;
        if (_removed) return;
        var hpBefore = Health.Hp;
        var floorHeld = Health.MinHp > 0;
        if (hit.Outcome.Lands() && !IsDead) HitsTaken++;
        LastHit = hit;
        LastHitOwnTick = State.Tick;
        // A received hit: its freeze counts against the freeze budget (M4.1d).
        if (hit.Outcome == HitOutcome.Hit && State.TakesHitStop && !IsDead) _hitStop.StartReceived(hit.Tick, hit.Reaction.HitStopTicks);
        // The resolver's direction (ADR 0004); worked out here only when the event carries none.
        var away = hit.Push != System.Numerics.Vector2.Zero ? new System.Numerics.Vector3(hit.Push.X, 0f, hit.Push.Y) : AwayFrom(hit.AttackerId);
        var tickSeconds = 1f / GameTime.BaseTicksPerSecond;
        var killed = (_boss is { } boss ? boss.ApplyHit(hit, away, tickSeconds) : _life.ApplyHit(hit, away, tickSeconds)).Killed;
        var lost = hpBefore - Health.Hp;
        LastHitHpLost = floorHeld ? lost : null;
        DamageTaken += lost;
        // Now, not on the next body tick, so the broken tell shows from the tick the hit breaks the poise.
        UpdateTells();
        HitReceived?.Invoke(hit);
        if (killed) OnDied(hit.Tick);
    }

    private void OnDied(long worldTick)
    {
        DiedAtOwnTick = State.Tick;
        SpawnGraceTicksLeft = 0;
        UpdateCollision();
        if (_hurtbox is not null) _hurtbox.CollisionLayer = 0;
        // A swing still live when it dies must not land its remaining active ticks.
        CancelHitboxes(this);
        if (_hpBar is not null) _hpBar.Visible = false;
        UpdatePose();
        UpdateHurtboxPose();
        Died?.Invoke(this, worldTick);
        AnyDied?.Invoke(this, worldTick);
    }

    /// <summary>The pose's tilt: flat while downed or dead (so a body killed while down never snaps upright), rising back while getting up.</summary>
    private float PoseTilt()
    {
        var getUp = State.Tuning.GetUpTicks;
        return State.State switch
        {
            TargetState.Downed or TargetState.Dead => LyingTiltDegrees,
            TargetState.GettingUp when getUp > 0 => LyingTiltDegrees * State.StateTicksLeft / getUp,
            _ => 0f,
        };
    }

    /// <summary>
    /// Tips the hurtbox about the feet (the node origin) like the model, without the spawn-in sink, so a downed
    /// enemy is hit along its lying body. <see cref="Hurtbox.SyncTransforms"/> pushes it before hitboxes query,
    /// which needs this body's physics priority below <see cref="Hitbox.PhysicsPriority"/>.
    /// </summary>
    private void UpdateHurtboxPose()
    {
        var tilt = PoseTilt();
        if (_hurtbox is null || Mathf.IsEqualApprox(tilt, _hurtboxTilt)) return;
        _hurtboxTilt = tilt;
        _hurtbox.Transform = new Transform3D(new Basis(Vector3.Right, -Mathf.DegToRad(tilt)), Vector3.Zero) * _hurtboxRest;
    }

    /// <summary>
    /// Placeholder pose on the model (the body doesn't move; the hurtbox follows the tilt in <see cref="UpdateHurtboxPose"/>):
    /// it rises out of the floor while spawning in, tips over toward its -Z about the feet while downed or dead and
    /// rises back while getting up, and fades out at the end of the despawn time.
    /// </summary>
    private void UpdatePose()
    {
        var spawning = State.State == TargetState.Spawning;
        if (_spawnRing is not null && _spawnRing.Visible != spawning) _spawnRing.Visible = spawning;
        if (_model is null) return;
        var spawnTicks = _life.Tuning.SpawnInTicks;
        var sink = spawning && spawnTicks > 0 ? Mathf.Max(SpawnSinkDepth, 0f) * State.StateTicksLeft / spawnTicks : 0f;
        var tilt = PoseTilt();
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

    /// <summary>
    /// Whether the armored-windup tell (a glow over the body) is shown: while <see cref="WindupArmor"/> is on and it is
    /// alive, unless the broken tell is shown.
    /// </summary>
    public bool ArmorTellShown { get; private set; }

    /// <summary>Whether the broken-poise tell (a cold tint over the body) is shown: exactly while its poise (a boss: its break gauge) is broken and it is alive.</summary>
    public bool BrokenTellShown { get; private set; }

    /// <summary>Puts the broken tell's or the armor tell's glow over every mesh of the model (broken first), or takes it off.</summary>
    private void UpdateTells()
    {
        var broken = !IsDead && (_boss is { } boss ? boss.Gauge.IsBroken : State.Poise.State == PoiseState.Broken);
        var armor = !broken && WindupArmor && !IsDead;
        if (broken == BrokenTellShown && armor == ArmorTellShown) return;
        BrokenTellShown = broken;
        ArmorTellShown = armor;
        var overlay = broken ? BrokenTellMaterial : armor ? ArmorTellMaterial : null;
        foreach (var mesh in _meshes) mesh.MaterialOverlay = overlay;
    }

    // Placeholder: an unlit, additive cold tint over the body while its poise is broken, so the opening reads at a glance.
    private static readonly StandardMaterial3D BrokenTellMaterial = new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BlendMode = BaseMaterial3D.BlendModeEnum.Add,
        AlbedoColor = new Color(0.35f, 0.6f, 1f, 0.5f),
        CullMode = BaseMaterial3D.CullModeEnum.Back,
    };

    // Placeholder: an unlit, additive warm glow over the body, so a windup that can't be interrupted reads at a glance.
    private static readonly StandardMaterial3D ArmorTellMaterial = new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BlendMode = BaseMaterial3D.BlendModeEnum.Add,
        AlbedoColor = new Color(1f, 0.75f, 0.3f, 0.45f),
        CullMode = BaseMaterial3D.CullModeEnum.Back,
    };

    /// <summary>Living enemies in the tree, for <see cref="OffCentres"/>.</summary>
    private static readonly List<Enemy> InTree = [];

    /// <summary>How close two enemy centres may be placed before the new one is moved aside.</summary>
    public const float CoincidentCentreDistance = 0.01f;

    /// <summary>How far aside a placement that coincides with another enemy's centre is moved.</summary>
    public const float CoincidentNudge = 0.05f;

    public override void _EnterTree() => InTree.Add(this);

    public override void _ExitTree() => InTree.Remove(this);

    /// <summary>
    /// <paramref name="position"/>, moved aside if it lies on another living enemy's centre. Measured: two enemies on
    /// exactly the same centre each push out of the other straight up, every tick, and climb without end; any
    /// sideways offset makes the push sideways.
    /// </summary>
    private Vector3 OffCentres(Vector3 position)
    {
        for (var i = 0; i < InTree.Count; i++)
        {
            var other = InTree[i];
            var o = other.GlobalPosition;
            if (other == this || other.IsDead || FlatDistance(o, position) >= CoincidentCentreDistance
                || Mathf.Abs(o.Y - position.Y) >= CoincidentHeight) continue;
            position.X += CoincidentNudge;
            i = -1;
        }
        return position;
    }

    /// <summary>Feet closer than this in height count as overlapping (the basic enemy's body is 1.9 m tall).</summary>
    private const float CoincidentHeight = 1.9f;

    private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    private static void CancelHitboxes(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Hitbox hitbox) hitbox.Cancel();
            CancelHitboxes(child);
        }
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
        if (Entities.Find(attackerId) is not Node3D attacker) return default;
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
