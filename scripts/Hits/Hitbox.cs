using Ashgate.Combat.Damage;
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

    [Export] public Vector3 Size { get; set; } = new(1.6f, 1.8f, 1.6f);

    /// <summary>Where the bottom centre of the box sits, relative to this node.</summary>
    [Export] public Vector3 Offset { get; set; } = Vector3.Zero;

    /// <summary>Physics layers it detects. Hurtboxes only (<see cref="HitLayers.Hurtboxes"/>).</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint HurtboxMask { get; set; } = HitLayers.Hurtboxes;

    /// <summary>Steps itself once per physics tick (scripted test hitboxes); otherwise its owner steps it.</summary>
    [Export] public bool StepsItself { get; set; }

    /// <summary>Draws the box, dim while off and bright while live (test hitboxes).</summary>
    [Export] public bool ShowVolume { get; set; }

    /// <summary>Whose attack this is; claims carry its id. Defaults to the hitbox itself.</summary>
    public Node? Attacker { get; set; }

    private static readonly Color IdleColor = new(0.8f, 0.1f, 0.05f, 0.12f);
    private static readonly Color LiveColor = new(1f, 0.15f, 0.05f, 0.4f);

    private readonly HitboxLifetime _lifetime = new();
    private readonly PhysicsShapeQueryParameters3D _query = new() { CollideWithAreas = true, CollideWithBodies = false };
    private CollisionShape3D? _shapeNode;
    private StandardMaterial3D? _material;
    private HitPipeline? _pipeline;
    private long _openActivation = -1;
    private ulong _openAttacker;
    private bool _queryPending;

    /// <summary>Has live ticks left.</summary>
    public bool IsActive => _lifetime.IsActive;

    /// <summary>Was live on the owner's latest step (its shape is enabled).</summary>
    public bool IsLive { get; private set; }

    public long ActivationId => _lifetime.ActivationId;

    private ulong AttackerId => (Attacker ?? this).GetInstanceId();

    public override void _Ready()
    {
        ProcessPhysicsPriority = PhysicsPriority;
        Monitoring = false;
        Monitorable = false;
        CollisionLayer = 0;
        CollisionMask = 0;

        var shape = new BoxShape3D { Size = Size };
        _shapeNode = new CollisionShape3D { Name = "Shape", Shape = shape, Position = Offset + new Vector3(0, Size.Y / 2, 0), Disabled = true };
        AddChild(_shapeNode);
        _query.Shape = shape;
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
            AddChild(new MeshInstance3D
            {
                Name = "Visual",
                Mesh = new BoxMesh { Size = Size },
                Position = _shapeNode.Position,
                MaterialOverride = _material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
        }

        _pipeline = HitPipeline.Instance;
        if (_pipeline is null)
        {
            GD.PushError($"[hits] {Name}: no HitPipeline autoload; this hitbox can't hit");
            SetPhysicsProcess(false);
            return;
        }
        _pipeline.RegisterAttack(new AttackSpec(AttackId, Damage));
    }

    public override void _ExitTree() => EndOpenActivation();

    /// <summary>Starts a new activation, live for the next <paramref name="ticks"/> steps of its owner.</summary>
    public void Activate(int ticks)
    {
        if (_pipeline is null) return;
        EndOpenActivation();
        _openActivation = _pipeline.NewActivationId();
        _openAttacker = AttackerId;
        _lifetime.Activate(ticks, _openActivation);
    }

    /// <summary>One tick of the owner's clock. Call before this hitbox's physics priority.</summary>
    public void Step()
    {
        var live = _lifetime.Step();
        _queryPending = live;
        SetLive(live);
        if (!live) EndOpenActivation();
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
        if (StepsItself) Step();
        if (!_queryPending) return;
        _queryPending = false;
        Query();
    }

    private void Query()
    {
        _query.Transform = _shapeNode!.GlobalTransform;
        var tick = (long)Engine.GetPhysicsFrames();
        var attacker = _openAttacker;
        foreach (var hit in GetWorld3D().DirectSpaceState.IntersectShape(_query, 32))
        {
            if (hit["collider"].AsGodotObject() is not Hurtbox { Target: { } target } hurtbox) continue;
            if (hurtbox.TargetId == attacker) continue;
            _pipeline!.Submit(new HitClaim(attacker, hurtbox.TargetId, AttackId, _lifetime.ActivationId, tick, target.HitState));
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
