using Ashgate.Combat.Damage;
using Ashgate.Combat.Diagnostics;
using Ashgate.World;
using Godot;

namespace Ashgate.Hits;

/// <summary>
/// An attack's hit volume. It only detects: on each tick it is live it finds
/// the <see cref="Hurtbox"/>es inside its box and submits a hit claim per
/// target to the <see cref="HitPipeline"/>, which decides what happens.
///
/// Its lifetime counts its owner's ticks: the owner calls <see cref="Activate"/>
/// and then <see cref="Step"/> once per owner tick, from a physics priority
/// below <see cref="PhysicsPriority"/>. The query runs at that priority, after
/// bodies have moved, on the ticks the owner stepped it while active. With
/// <see cref="StepsItself"/> the hitbox is its own owner and steps every
/// physics tick. While off, its shape is disabled.
/// </summary>
public partial class Hitbox : Area3D
{
    /// <summary>After the bodies (priority 0) have moved, before the <see cref="HitPipeline"/>.</summary>
    public const int PhysicsPriority = 100;

    /// <summary>Names the attack's data in the resolver (<see cref="AttackSpec"/>).</summary>
    [Export] public string AttackId { get; set; } = "test_hitbox";

    [Export(PropertyHint.Range, "0,1000,1")] public int Damage { get; set; } = 10;

    /// <summary>The attack goes through a guard (<see cref="AttackSpec.GuardBreak"/>).</summary>
    [Export] public bool GuardBreak { get; set; }

    /// <summary>How a target reacts when it lands (<see cref="AttackSpec.Kind"/>): a launcher launches it.</summary>
    [Export] public AttackKind Kind { get; set; } = AttackKind.Basic;

    /// <summary>World ticks a landed hit freezes the attacker and the target (<see cref="HitReaction"/>; 0 = none).</summary>
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int HitStopTicks { get; set; }

    /// <summary>How far a landed hit pushes the target away from the attacker (0 = none).</summary>
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float KnockbackDistance { get; set; }

    /// <summary>Ticks of the target's clock the push takes.</summary>
    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int KnockbackTicks { get; set; } = HitReaction.DefaultKnockbackTicks;

    /// <summary>A landed hit floors a player instead of flinching them (<see cref="HitReaction.KnocksDown"/>).</summary>
    [Export] public bool KnocksDown { get; set; }

    /// <summary>What a landed hit takes off the target's poise (<see cref="AttackSpec.PoiseDamage"/>); below 0 means the attack's damage.</summary>
    [Export(PropertyHint.Range, "-1,1000,1")] public int PoiseDamage { get; set; } = -1;

    [Export] public Vector3 Size { get; set; } = new(1.6f, 1.8f, 1.6f);

    /// <summary>Where the bottom centre of the box sits, relative to this node.</summary>
    [Export] public Vector3 Offset { get; set; } = Vector3.Zero;

    /// <summary>Physics layers it detects. Hurtboxes only (<see cref="HitLayers.Hurtboxes"/>).</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint HurtboxMask { get; set; } = HitLayers.Hurtboxes;

    /// <summary>Steps itself once per physics tick (scripted test hitboxes); otherwise its owner steps it.</summary>
    [Export] public bool StepsItself { get; set; }

    /// <summary>Draws the box, dim while off and bright while live (test hitboxes).</summary>
    [Export] public bool ShowVolume { get; set; }

    /// <summary>The attack's team when <see cref="Attacker"/> isn't an <see cref="IHittable"/> (hazards, scripted hitboxes).</summary>
    [Export] public Team Team { get; set; } = Team.Enemies;

    /// <summary>
    /// The full spec to register instead of the one the exports above make (skill hits carry pull-ins, launch height and
    /// break damage). Set before the hitbox enters the tree, with its <see cref="AttackSpec.Id"/> equal to <see cref="AttackId"/>.
    /// </summary>
    public AttackSpec? Spec { get; set; }

    /// <summary>
    /// The numbers the next activations open with instead of the registered spec's (a skill hit's use snapshot, set with
    /// <see cref="SetUse"/>); null: the registered spec's.
    /// </summary>
    public AttackSpec? UseSpec { get; private set; }

    /// <summary>Sends no claim for a hurtbox in its box this returns false for (one behind a wall, say); null: every one.</summary>
    public System.Func<Hurtbox, bool>? Reaches { get; set; }

    /// <summary>Told of each hurtbox right after a claim for it is sent; null: nobody.</summary>
    public System.Action<Hurtbox>? Claimed { get; set; }

    /// <summary>Whose attack this is; claims carry its id. Defaults to the hitbox itself.</summary>
    public Node? Attacker { get; set; }

    /// <summary>The team its activations fight for: the attacker's own team, else <see cref="Team"/>.</summary>
    public Team AttackTeam => Attacker is IHittable owner ? owner.Team : Team;

    private static readonly Color IdleColor = new(0.8f, 0.1f, 0.05f, 0.12f);
    private static readonly Color LiveColor = new(1f, 0.15f, 0.05f, 0.4f);

    private readonly HitboxLifetime _lifetime = new();
    private readonly PhysicsShapeQueryParameters3D _query = new() { CollideWithAreas = true, CollideWithBodies = false };
    private BoxShape3D? _shape;
    private CollisionShape3D? _shapeNode;
    private StandardMaterial3D? _material;
    private MeshInstance3D? _visual;
    private HitPipeline? _pipeline;
    private long _openActivation = -1;
    private ulong _openAttacker;
    private bool _queryPending;
    private bool _selfStepping;
    private bool _warnedDoubleStep;
    private readonly LogThrottle _capLog = new(HitPipeline.ProblemLogIntervalTicks);

    private const int QueryCap = 32;
    private const int MaxQueryCap = 256;

    /// <summary>Has live ticks left.</summary>
    public bool IsActive => _lifetime.IsActive;

    /// <summary>Was live on the owner's latest step (its shape is enabled).</summary>
    public bool IsLive { get; private set; }

    public long ActivationId => _lifetime.ActivationId;

    private ulong AttackerId => Entities.Of(Attacker ?? this);

#if DEBUG
    /// <summary>Dev overlay hook: the shape was live this tick, even on the last live tick, which turns it off again before the tick ends.</summary>
    public static event System.Action<CollisionShape3D>? LiveTick;
#endif

    public override void _Ready()
    {
        ProcessPhysicsPriority = PhysicsPriority;
        Monitoring = false;
        Monitorable = false;
        CollisionLayer = 0;
        CollisionMask = 0;

        _shape = new BoxShape3D { Size = Size };
        _shapeNode = new CollisionShape3D { Name = "Shape", Shape = _shape, Position = Offset + new Vector3(0, Size.Y / 2, 0), Disabled = true };
        AddChild(_shapeNode);
        _query.Shape = _shape;
        _query.CollisionMask = HurtboxMask;

        if (ShowVolume)
        {
            _material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                AlbedoColor = IdleColor,
            };
            _visual = new MeshInstance3D
            {
                Name = "Visual",
                Mesh = new BoxMesh { Size = Size },
                Position = _shapeNode.Position,
                MaterialOverride = _material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            AddChild(_visual);
        }

        _pipeline = HitPipeline.Instance;
        if (_pipeline is null)
        {
            GD.PushError($"[hits] {Name}: no HitPipeline autoload; this hitbox can't hit");
            SetPhysicsProcess(false);
            return;
        }
        var spec = Spec ?? new AttackSpec(AttackId, Damage, GuardBreak, new HitReaction(HitStopTicks, KnockbackDistance, KnockbackTicks, KnocksDown), Kind,
            PoiseDamage: PoiseDamage >= 0 ? PoiseDamage : null);
        if (!_pipeline.RegisterAttack(spec))
        {
            // The pipeline already logged the error; a hitbox with the wrong data must not hit at all.
            _pipeline = null;
            SetPhysicsProcess(false);
        }
    }

    // A hitbox taken out of the tree mid-swing comes back off, with its activation closed.
    public override void _ExitTree() => Cancel();

    // Godot calls Dispose when the node is freed; left to the GC, a shape can still be waiting for its finalizer at exit
    // and is reported as a leaked RID.
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _query.Dispose();
            _shape?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Sets the numbers and box for the next activations: <paramref name="use"/> (its id must be <see cref="AttackId"/>) and
    /// a box of <paramref name="size"/> whose bottom centre sits at <paramref name="offset"/>. A live activation stops first.
    /// Call after the hitbox is ready.
    /// </summary>
    public void SetUse(AttackSpec use, Vector3 size, Vector3 offset)
    {
        if (IsActive) Cancel();
        UseSpec = use;
        Size = size;
        Offset = offset;
        if (_shape is not null) _shape.Size = size;
        var centre = offset + new Vector3(0, size.Y / 2, 0);
        if (_shapeNode is not null) _shapeNode.Position = centre;
        if (_visual is not null)
        {
            if (_visual.Mesh is BoxMesh mesh) mesh.Size = size;
            _visual.Position = centre;
        }
    }

    /// <summary>Starts a new activation, live for the next <paramref name="ticks"/> steps of its owner.</summary>
    public void Activate(int ticks)
    {
        if (_pipeline is null) return;
        EndOpenActivation();
        var id = _pipeline.NewActivationId();
        var attacker = AttackerId;
        if (!_pipeline.BeginActivation(attacker, AttackId, id, AttackTeam, use: UseSpec)) return;
        _openActivation = id;
        _openAttacker = attacker;
        _lifetime.Activate(ticks, id);
    }

    /// <summary>One tick of the owner's clock. Call before this hitbox's physics priority.</summary>
    public void Step()
    {
        if (StepsItself && !_selfStepping && !_warnedDoubleStep)
        {
            _warnedDoubleStep = true;
            GD.PushWarning($"[hits] {Name}: stepped by an owner although StepsItself is on; it advances twice per tick");
        }
        var live = _lifetime.Step();
        _queryPending = live;
        SetLive(live);
        // Ended now, not on the next step, so an owner that stops stepping once IsActive is false doesn't leak it.
        if (!_lifetime.IsActive) EndOpenActivation();
    }

    /// <summary>Switches it off now.</summary>
    public void Cancel()
    {
        _lifetime.Cancel();
        _queryPending = false;
        SetLive(false);
        EndOpenActivation();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (StepsItself)
        {
            _selfStepping = true;
            Step();
            _selfStepping = false;
        }
        if (!_queryPending) return;
        _queryPending = false;
        Query();
#if DEBUG
        LiveTick?.Invoke(_shapeNode!);
#endif
        if (!_lifetime.IsActive) SetLive(false);
    }

    private void Query()
    {
        Hurtbox.SyncTransforms();
        _query.Transform = _shapeNode!.GlobalTransform;
        var tick = WorldClock.Tick;
        var attacker = _openAttacker;
        var space = GetWorld3D().DirectSpaceState;
        var cap = QueryCap;
        var hits = space.IntersectShape(_query, cap);
        while (hits.Count >= cap && cap < MaxQueryCap)
        {
            cap *= 2;
            hits = space.IntersectShape(_query, cap);
        }
        if (hits.Count >= MaxQueryCap && _capLog.ShouldLog(tick, out var skipped))
            GD.Print($"[hits] {Name}: {hits.Count} overlaps reached the query cap; some targets may be missed ({skipped} more not logged since the last line)");
        foreach (var hit in hits)
        {
            if (hit["collider"].AsGodotObject() is not Hurtbox { Target: { } target } hurtbox) continue;
            if (hurtbox.TargetId == attacker || (Reaches is { } reaches && !reaches(hurtbox))) continue;
            _pipeline!.Submit(new HitClaim(attacker, hurtbox.TargetId, AttackId, _lifetime.ActivationId, tick, target.HitState));
            Claimed?.Invoke(hurtbox);
        }
    }

    private void SetLive(bool live)
    {
        IsLive = live;
        if (_shapeNode is not null) _shapeNode.Disabled = !live;
        if (_material is not null) _material.AlbedoColor = live ? LiveColor : IdleColor;
    }

    private void EndOpenActivation()
    {
        if (_openActivation < 0) return;
        _pipeline?.EndActivation(_openAttacker, _openActivation);
        _openActivation = -1;
    }
}
