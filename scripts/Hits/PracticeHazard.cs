using Godot;

namespace Ashgate.Hits;

/// <summary>
/// The test room's practice strip for dodge timing: a <see cref="Hitbox"/>
/// it owns and steps once per physics tick, live for <see cref="ActiveTicks"/>
/// at the start of every cycle of <see cref="CycleTicks"/>, brightening over
/// the <see cref="TelegraphTicks"/> before. The origin is on the floor at the
/// centre of the box. Ships until real rooms exist.
/// </summary>
public partial class PracticeHazard : Node3D
{
    [Export] public Vector3 Size { get; set; } = new(1.6f, 1.8f, 1.6f);
    [Export(PropertyHint.Range, "0,1000,1")] public int Damage { get; set; } = 10;

    /// <summary>One id = one set of attack data: a hazard with a different <see cref="Damage"/> needs its own id.</summary>
    [Export] public string AttackId { get; set; } = "practice_hazard";

    /// <summary>0 = never fires on its own.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int CycleTicks { get; set; }

    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int ActiveTicks { get; set; } = 6;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int TelegraphTicks { get; set; } = 40;

    /// <summary>World ticks a landed hit freezes the player (<see cref="Hitbox.HitStopTicks"/>).</summary>
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int HitStopTicks { get; set; } = 6;

    /// <summary>How far a landed hit pushes the player away from the hazard's centre.</summary>
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float KnockbackDistance { get; set; } = 0.5f;

    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int KnockbackTicks { get; set; } = 8;

    private static readonly Color IdleColor = new(0.8f, 0.1f, 0.05f, 0.12f);
    private static readonly Color WarnColor = new(1f, 0.45f, 0.05f, 0.3f);
    private static readonly Color ActiveColor = new(1f, 0.15f, 0.05f, 0.4f);

    private Hitbox? _hitbox;
    private StandardMaterial3D? _material;
    private int _cycleTick;

    public Hitbox? Hitbox => _hitbox;

    /// <summary>Has live ticks left.</summary>
    public bool IsActive => _hitbox?.IsActive ?? false;

    public override void _Ready()
    {
        _hitbox = new Hitbox
        {
            Name = "Hitbox", AttackId = AttackId, Damage = Damage, Size = Size, Attacker = this,
            HitStopTicks = HitStopTicks, KnockbackDistance = KnockbackDistance, KnockbackTicks = KnockbackTicks,
        };
        AddChild(_hitbox);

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
            Position = new Vector3(0, Size.Y / 2, 0),
            MaterialOverride = _material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    /// <summary>The next physics tick starts a cycle (and fires).</summary>
    public void RestartCycle() => _cycleTick = 0;

    public override void _PhysicsProcess(double delta)
    {
        if (_hitbox is null) return;
        if (CycleTicks > 0 && _cycleTick++ % CycleTicks == 0) _hitbox.Activate(ActiveTicks);
        _hitbox.Step();
        if (_material is not null) _material.AlbedoColor = _hitbox.IsLive ? ActiveColor : IdleColor.Lerp(WarnColor, Telegraph());
    }

    /// <summary>0 when idle, rising to 1 on the tick before a cycled activation.</summary>
    private float Telegraph()
    {
        if (CycleTicks <= 0 || TelegraphTicks <= 0) return 0f;
        var until = (CycleTicks - _cycleTick % CycleTicks) % CycleTicks;
        return until > TelegraphTicks ? 0f : 1f - (float)until / TelegraphTicks;
    }
}
