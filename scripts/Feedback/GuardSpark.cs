using Godot;

namespace Ashgate.Feedback;

/// <summary>
/// Placeholder guard flash at the shield: a cold flash and a few sparks for a block,
/// a larger, brighter one for a perfect guard. Built from engine primitives; frees itself after <see cref="Seconds"/>.
/// </summary>
public partial class GuardSpark : Node3D
{
    public const string Group = "guard_spark";

    private static readonly Color BlockColor = new(0.7f, 0.85f, 1f, 0.8f);
    private static readonly Color PerfectColor = new(1f, 1f, 0.85f, 1f);

    public bool Perfect { get; set; }

    /// <summary>World direction the sparks fly (out from the shield face).</summary>
    public Vector3 Direction { get; set; } = Vector3.Forward;

    public float Seconds { get; set; } = 0.3f;

    public float FlashRadius => Perfect ? 0.3f : 0.16f;

    private float _age;
    private MeshInstance3D? _flash;

    public override void _Ready()
    {
        AddToGroup(Group);
        var color = Perfect ? PerfectColor : BlockColor;
        var particles = new CpuParticles3D
        {
            Name = "Sparks",
            Mesh = new QuadMesh
            {
                Size = new Vector2(0.06f, 0.06f),
                Material = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
                    AlbedoColor = color,
                },
            },
            Amount = Perfect ? 20 : 8,
            Lifetime = Seconds,
            OneShot = true,
            Explosiveness = 1f,
            LocalCoords = false,
            Direction = Direction.LengthSquared() > 1e-6f ? Direction.Normalized() : Vector3.Forward,
            Spread = 70f,
            InitialVelocityMin = 1.5f,
            InitialVelocityMax = Perfect ? 5f : 3f,
            Gravity = new Vector3(0, -6f, 0),
            Color = color,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(particles);
        particles.Emitting = true;

        _flash = new MeshInstance3D
        {
            Name = "Flash",
            Mesh = new SphereMesh { Radius = FlashRadius, Height = FlashRadius * 2, RadialSegments = 12, Rings = 6 },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                AlbedoColor = color,
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_flash);
    }

    public override void _Process(double delta)
    {
        _age += (float)delta;
        if (_flash is not null)
        {
            var k = 1f - _age / (Seconds * 0.5f);
            _flash.Visible = k > 0f;
            if (k > 0f) _flash.Scale = Vector3.One * k;
        }
        if (_age >= Seconds) QueueFree();
    }
}
