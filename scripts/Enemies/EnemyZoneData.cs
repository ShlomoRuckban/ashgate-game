using Ashgate.Combat.Enemies;
using Ashgate.Combat.Telegraphs;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// One telegraph zone of an enemy attack, as a text sub-resource: its shape (<see cref="ZoneShape"/>, sizes in metres),
/// where it sits relative to its anchor, and what it is placed from. Sanitized by <see cref="EnemyAttack.Sanitized"/>.
/// </summary>
public partial class EnemyZoneData : Resource
{
    [Export] public ZoneShapeKind Kind { get; set; } = ZoneShapeKind.Rectangle;

    /// <summary>Circle and cone radius; the ring's outer radius.</summary>
    [Export(PropertyHint.Range, "0,50,0.05,suffix:m")] public float Radius { get; set; } = 1f;

    /// <summary>The ring's inner radius (the safe hole).</summary>
    [Export(PropertyHint.Range, "0,50,0.05,suffix:m")] public float InnerRadius { get; set; }

    /// <summary>The rectangle's width.</summary>
    [Export(PropertyHint.Range, "0,50,0.05,suffix:m")] public float Width { get; set; } = 1f;

    /// <summary>The rectangle's length, forward from its origin.</summary>
    [Export(PropertyHint.Range, "0,50,0.05,suffix:m")] public float Length { get; set; } = 1f;

    /// <summary>The cone's full width.</summary>
    [Export(PropertyHint.Range, "0,360,1,suffix:°")] public float AngleDegrees { get; set; } = 90f;

    /// <summary>(right, forward) from the anchor, in the anchor's frame.</summary>
    [Export] public Vector2 Offset { get; set; }

    /// <summary>Turn from the anchor's facing.</summary>
    [Export(PropertyHint.Range, "-180,180,1,suffix:°")] public float YawDegrees { get; set; }

    [Export(PropertyHint.Range, "2,20,0.1,suffix:m")] public float Height { get; set; } = ZoneShape.DefaultHeight;

    [Export] public ZoneAnchor Anchor { get; set; } = ZoneAnchor.Caster;

    public EnemyAttackZone ToZone() => new(new ZoneShape(Kind)
    {
        Radius = Radius,
        InnerRadius = InnerRadius,
        Width = Width,
        Length = Length,
        AngleDegrees = AngleDegrees,
        Offset = new System.Numerics.Vector2(Offset.X, Offset.Y),
        Yaw = Mathf.DegToRad(YawDegrees),
        Height = Height,
    }, Anchor);
}
