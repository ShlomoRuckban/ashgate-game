using Ashgate.Combat.Damage;
using Godot;

namespace Ashgate.Hits;

/// <summary>
/// A stand-in attack for testing the dodge until real attacks exist (M3): a
/// box that, while active, hits every <see cref="IHittable"/> body inside it,
/// at most once per activation (<see cref="HitActivation"/>). Active either
/// when <see cref="Activate"/> is called or, with <see cref="CycleTicks"/> set,
/// for <see cref="ActiveTicks"/> at the start of every cycle. The origin is
/// on the floor at the centre of the box. Runs after the player in each
/// physics tick, so it sees the player's position and state for that tick.
/// </summary>
public partial class TestHitbox : Area3D
{
    [Export] public Vector3 Size { get; set; } = new(1.6f, 1.8f, 1.6f);
    [Export(PropertyHint.Range, "0,1000,1")] public int Damage { get; set; } = 10;

    /// <summary>0 = active only when <see cref="Activate"/> is called.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int CycleTicks { get; set; }

    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int ActiveTicks { get; set; } = 6;

    /// <summary>With <see cref="CycleTicks"/> set, the box brightens over this many ticks before each activation.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int TelegraphTicks { get; set; } = 40;

    /// <summary>Physics layers it hits (2 = player).</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint HitMask { get; set; } = 2;

    private static readonly Color IdleColor = new(0.8f, 0.1f, 0.05f, 0.12f);
    private static readonly Color WarnColor = new(1f, 0.45f, 0.05f, 0.3f);
    private static readonly Color ActiveColor = new(1f, 0.15f, 0.05f, 0.4f);

    private readonly HitActivation _activation = new();
    private readonly PhysicsShapeQueryParameters3D _query = new() { CollideWithAreas = false, CollideWithBodies = true };
    private CollisionShape3D? _shapeNode;
    private StandardMaterial3D? _material;
    private int _activeLeft;
    private int _cycleTick;

    /// <summary>Will hit on the next physics tick it processes.</summary>
    public bool IsActive => _activeLeft > 0;

    public override void _Ready()
    {
        ProcessPhysicsPriority = 100;
        Monitoring = false;
        Monitorable = false;
        CollisionLayer = 0;
        CollisionMask = 0;

        var shape = new BoxShape3D { Size = Size };
        _shapeNode = new CollisionShape3D { Name = "Shape", Shape = shape, Position = new Vector3(0, Size.Y / 2, 0) };
        AddChild(_shapeNode);
        _query.Shape = shape;
        _query.CollisionMask = HitMask;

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

    /// <summary>Starts a new activation for <paramref name="ticks"/> ticks, from this physics tick on.</summary>
    public void Activate(int ticks)
    {
        _activation.Reset();
        _activeLeft = Mathf.Max(ticks, 1);
    }

    /// <summary>With <see cref="CycleTicks"/> set: the next physics tick starts a cycle (and an activation).</summary>
    public void RestartCycle() => _cycleTick = 0;

    public override void _PhysicsProcess(double delta)
    {
        if (CycleTicks > 0 && _cycleTick++ % CycleTicks == 0) Activate(ActiveTicks);
        var activeNow = _activeLeft > 0;
        if (activeNow)
        {
            HitOverlapping();
            _activeLeft--;
        }
        if (_material is not null) _material.AlbedoColor = activeNow ? ActiveColor : IdleColor.Lerp(WarnColor, Telegraph());
    }

    /// <summary>0 when idle, rising to 1 on the tick before a cycled activation.</summary>
    private float Telegraph()
    {
        if (CycleTicks <= 0 || TelegraphTicks <= 0) return 0f;
        var until = (CycleTicks - _cycleTick % CycleTicks) % CycleTicks;
        return until > TelegraphTicks ? 0f : 1f - (float)until / TelegraphTicks;
    }

    private void HitOverlapping()
    {
        _query.Transform = _shapeNode!.GlobalTransform;
        var tick = (long)Engine.GetPhysicsFrames();
        foreach (var hit in GetWorld3D().DirectSpaceState.IntersectShape(_query, 16))
        {
            if (hit["collider"].AsGodotObject() is not (IHittable target and GodotObject body)) continue;
            var outcome = _activation.Touch(body.GetInstanceId(), target.IsInvulnerable, target.GodMode);
            if (outcome is { } o) target.ApplyHit(o, Damage, tick);
        }
    }
}
