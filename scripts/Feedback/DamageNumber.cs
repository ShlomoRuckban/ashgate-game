using System.Globalization;
using Godot;

namespace Ashgate.Feedback;

/// <summary>
/// Placeholder floating damage number over a struck target: rises by
/// <see cref="Rise"/> and fades out over <see cref="Seconds"/>, then frees itself.
/// Always drawn on top so the target's body can't hide it.
/// </summary>
public partial class DamageNumber : Label3D
{
    public const string Group = "damage_number";

    private static readonly Color TextColor = new(1f, 0.93f, 0.62f);
    private const float FadeFrom = 0.6f;

    public int Damage { get; set; }

    /// <summary>The struck target's instance id.</summary>
    public ulong TargetId { get; set; }

    /// <summary>How many numbers on the same target were showing when it appeared.</summary>
    public int StackIndex { get; set; }

    /// <summary>Where it appeared (world space); it only rises from here.</summary>
    public Vector3 Start => _start;

    public float Seconds { get; set; } = 0.8f;

    public float Rise { get; set; } = 0.7f;

    private float _age;
    private Vector3 _start;

    public override void _Ready()
    {
        AddToGroup(Group);
        Text = Damage.ToString(CultureInfo.InvariantCulture);
        Billboard = BaseMaterial3D.BillboardModeEnum.Enabled;
        NoDepthTest = true;
        FixedSize = false;
        PixelSize = 0.005f;
        FontSize = 56;
        OutlineSize = 14;
        Modulate = TextColor;
        OutlineModulate = new Color(0.1f, 0.03f, 0f);
        RenderPriority = 10;
        OutlineRenderPriority = 9;
        CastShadow = ShadowCastingSetting.Off;
        _start = Position;
    }

    public override void _Process(double delta)
    {
        _age += (float)delta;
        var t = Mathf.Clamp(_age / Seconds, 0f, 1f);
        var eased = 1f - (1f - t) * (1f - t);
        Position = _start + Vector3.Up * (Rise * eased);
        var alpha = t <= FadeFrom ? 1f : 1f - (t - FadeFrom) / (1f - FadeFrom);
        Modulate = TextColor with { A = alpha };
        OutlineModulate = OutlineModulate with { A = alpha };
        if (_age >= Seconds) QueueFree();
    }
}
