using Godot;

namespace Ashgate.Feedback;

/// <summary>
/// Placeholder hit spark: a short burst of glowing particles thrown out along
/// <see cref="Direction"/> and a bright flash that shrinks away. Built from
/// engine primitives; frees itself after <see cref="Seconds"/>.
/// </summary>
public partial class HitSpark : Node3D
{
    public const string Group = "hit_spark";

    private static readonly Color SparkColor = new(1f, 0.78f, 0.35f);
    private static readonly Color FlashColor = new(1f, 0.92f, 0.7f, 0.9f);
    private const float FlashSeconds = 0.08f;
    private const float FlashRadius = 0.16f;

    /// <summary>World direction the sparks fly (away from the struck surface).</summary>
    public Vector3 Direction { get; set; } = Vector3.Up;

    public float Seconds { get; set; } = 0.3f;

    private float _age;
    private MeshInstance3D? _flash;

    public override void _Ready()
    {
        AddToGroup(Group);
        var particleMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            VertexColorUseAsAlbedo = true,
            AlbedoColor = SparkColor,
        };
        var particles = new CpuParticles3D
        {
            Name = "Sparks",
            Mesh = new QuadMesh { Size = new Vector2(0.08f, 0.08f), Material = particleMaterial },
            Amount = 14,
            Lifetime = Seconds,
            OneShot = true,
            Explosiveness = 1f,
            LocalCoords = false,
            Direction = Direction.LengthSquared() > 1e-6f ? Direction.Normalized() : Vector3.Up,
            Spread = 55f,
            InitialVelocityMin = 2.5f,
            InitialVelocityMax = 5.5f,
            Gravity = new Vector3(0, -9.8f, 0),
            ScaleAmountCurve = ShrinkCurve(),
            Color = SparkColor,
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
                AlbedoColor = FlashColor,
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
            var k = 1f - _age / FlashSeconds;
            _flash.Visible = k > 0f;
            if (k > 0f) _flash.Scale = Vector3.One * k;
        }
        if (_age >= Seconds) QueueFree();
    }

    private static Curve ShrinkCurve()
    {
        var curve = new Curve();
        curve.AddPoint(new Vector2(0, 1));
        curve.AddPoint(new Vector2(1, 0));
        return curve;
    }
}
