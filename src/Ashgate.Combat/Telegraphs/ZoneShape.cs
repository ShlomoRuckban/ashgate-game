using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Telegraphs;

/// <summary>The footprint of a telegraph zone on the floor.</summary>
public enum ZoneShapeKind
{
    /// <summary>A disc of <see cref="ZoneShape.Radius"/> around the zone's origin.</summary>
    Circle,

    /// <summary>The band between <see cref="ZoneShape.InnerRadius"/> and <see cref="ZoneShape.Radius"/> around the origin; the hole is safe.</summary>
    Ring,

    /// <summary><see cref="ZoneShape.Width"/> wide, centred on the zone's forward line, from the origin <see cref="ZoneShape.Length"/> forward.</summary>
    Rectangle,

    /// <summary>A sector of <see cref="ZoneShape.Radius"/> with its tip on the origin, <see cref="ZoneShape.AngleDegrees"/> wide, centred on the zone's forward.</summary>
    Cone,
}

/// <summary>
/// A telegraph zone's shape, sizes in metres. It is placed relative to its anchor (the caster, or a
/// world point it chose): <see cref="Offset"/> is (right, forward) in the anchor's frame and
/// <see cref="Yaw"/> turns the zone from the anchor's facing (radians, the <see cref="BodyPose"/>
/// convention). A target whose feet are more than <see cref="Height"/> above the floor is out of the zone.
/// A shape with no area (<see cref="IsEmpty"/>) contains nothing. Give <see cref="PlacedZone"/> a sanitized shape.
/// </summary>
public sealed record ZoneShape(ZoneShapeKind Kind)
{
    /// <summary>Above the player's highest jump, so a jump never escapes a floor zone.</summary>
    public const float DefaultHeight = 4f;

    /// <summary>The lowest height data may set: above the player's 1.3 m jump peak, so a jump never escapes a zone.</summary>
    public const float MinHeight = 2f;

    /// <summary>Circle and cone radius; the ring's outer radius.</summary>
    public float Radius { get; init; }

    /// <summary>The ring's inner radius (the safe hole).</summary>
    public float InnerRadius { get; init; }

    /// <summary>The rectangle's width, across its forward line.</summary>
    public float Width { get; init; }

    /// <summary>The rectangle's length, forward from the origin.</summary>
    public float Length { get; init; }

    /// <summary>The cone's full width, 0 to 360 degrees.</summary>
    public float AngleDegrees { get; init; }

    public Vector2 Offset { get; init; }

    public float Yaw { get; init; }

    public float Height { get; init; } = DefaultHeight;

    public static ZoneShape Circle(float radius) => new(ZoneShapeKind.Circle) { Radius = radius };

    public static ZoneShape Ring(float innerRadius, float outerRadius) =>
        new(ZoneShapeKind.Ring) { InnerRadius = innerRadius, Radius = outerRadius };

    public static ZoneShape Rectangle(float width, float length) => new(ZoneShapeKind.Rectangle) { Width = width, Length = length };

    public static ZoneShape Cone(float radius, float angleDegrees) => new(ZoneShapeKind.Cone) { Radius = radius, AngleDegrees = angleDegrees };

    /// <summary>Whether the footprint has no area (a zero radius, width, length or cone angle, or a ring with no band), so it contains nothing.</summary>
    public bool IsEmpty => Kind switch
    {
        ZoneShapeKind.Ring => !(Radius > InnerRadius),
        ZoneShapeKind.Rectangle => !(Width > 0f && Length > 0f),
        ZoneShapeKind.Cone => !(Radius > 0f && AngleDegrees > 0f),
        _ => !(Radius > 0f),
    };

    /// <summary>
    /// A copy with bad values fixed, one problem line each: an unknown kind becomes a circle, negative or
    /// non-finite sizes 0, an inner radius above the outer one the outer one, a cone angle outside 0 to 360
    /// the nearest end, a non-finite offset or yaw 0, a non-finite height <see cref="DefaultHeight"/> and a
    /// height below <see cref="MinHeight"/> that minimum. A shape left with no area is reported too.
    /// </summary>
    public ZoneShape Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var kind = Kind;
        if (!Enum.IsDefined(kind))
        {
            found.Add($"{nameof(Kind)} {(int)kind} is unknown; using {ZoneShapeKind.Circle}");
            kind = ZoneShapeKind.Circle;
        }
        float Size(float value, string name)
        {
            if (float.IsFinite(value) && value >= 0f) return value;
            found.Add($"{name} {value} must be a finite 0 or more; using 0");
            return 0f;
        }
        var radius = Size(Radius, nameof(Radius));
        var inner = Size(InnerRadius, nameof(InnerRadius));
        if (kind == ZoneShapeKind.Ring && inner > radius)
        {
            found.Add($"{nameof(InnerRadius)} {inner} is above the outer {nameof(Radius)} {radius}; using {radius}");
            inner = radius;
        }
        var width = Size(Width, nameof(Width));
        var length = Size(Length, nameof(Length));
        var angle = AngleDegrees;
        if (!float.IsFinite(angle) || angle < 0f || angle > 360f)
        {
            var fixedAngle = float.IsFinite(angle) ? Math.Clamp(angle, 0f, 360f) : 0f;
            found.Add($"{nameof(AngleDegrees)} {angle} must be 0 to 360; using {fixedAngle}");
            angle = fixedAngle;
        }
        var offset = Offset;
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y))
        {
            found.Add($"{nameof(Offset)} {offset} must be finite; using (0, 0)");
            offset = Vector2.Zero;
        }
        var yaw = Yaw;
        if (!float.IsFinite(yaw))
        {
            found.Add($"{nameof(Yaw)} {yaw} must be finite; using 0");
            yaw = 0f;
        }
        var height = Height;
        if (!float.IsFinite(height))
        {
            found.Add($"{nameof(Height)} {height} must be finite; using {DefaultHeight}");
            height = DefaultHeight;
        }
        else if (height < MinHeight)
        {
            found.Add($"{nameof(Height)} {height} is below the minimum {MinHeight} m (a jump would escape it); using {MinHeight}");
            height = MinHeight;
        }
        var result = this with
        {
            Kind = kind, Radius = radius, InnerRadius = inner, Width = width, Length = length,
            AngleDegrees = angle, Offset = offset, Yaw = yaw, Height = height,
        };
        if (result.IsEmpty) found.Add($"the {kind} zone has no area, so it hits nothing");
        problems = found;
        return result;
    }
}

/// <summary>
/// A zone locked in the world: its shape, its origin on the ground (X, Z), its facing (yaw, the
/// <see cref="BodyPose"/> convention) and the height of its floor (Y). The zone never moves after it is placed.
/// The authority decides whom it hits with <see cref="Contains"/>, and presentation draws the same footprint,
/// so what is drawn is what hits.
/// </summary>
public readonly record struct PlacedZone(ZoneShape Shape, Vector2 Origin, float Yaw, float FloorY)
{
    // Float tolerance so a body exactly touching the edge counts as inside.
    private const float Epsilon = 1e-4f;

    /// <summary>How far below the zone's floor feet may be and still count (floor contact jitter).</summary>
    public const float BelowFloorTolerance = 0.05f;

    /// <summary>Places a sanitized <paramref name="shape"/> relative to <paramref name="anchor"/>, on a floor at <paramref name="floorY"/>.</summary>
    public static PlacedZone At(ZoneShape shape, BodyPose anchor, float floorY = 0f)
    {
        var right = new Vector2(MathF.Cos(anchor.Yaw), -MathF.Sin(anchor.Yaw));
        var origin = anchor.Position + right * shape.Offset.X + anchor.Forward * shape.Offset.Y;
        return new PlacedZone(shape, origin, anchor.Yaw + shape.Yaw, floorY);
    }

    /// <summary>The zone's forward on the ground, unit length.</summary>
    public Vector2 Forward => new(-MathF.Sin(Yaw), -MathF.Cos(Yaw));

    /// <summary>The zone's right on the ground, unit length.</summary>
    public Vector2 Right => new(MathF.Cos(Yaw), -MathF.Sin(Yaw));

    /// <summary>
    /// Whether a target is in the zone: its feet at <paramref name="feet"/> (X, Z) and height
    /// <paramref name="feetY"/>, from the zone's floor up to <see cref="ZoneShape.Height"/> above it, with a
    /// round body of <paramref name="bodyRadius"/> that touches the footprint (edges included). An empty shape contains nothing.
    /// </summary>
    public bool Contains(Vector2 feet, float feetY, float bodyRadius)
    {
        var above = feetY - FloorY;
        if (!(above >= -BelowFloorTolerance && above <= Shape.Height)) return false;
        return SignedDistance(feet, bodyRadius) <= Epsilon;
    }

    /// <summary>
    /// Signed ground distance from a round body at <paramref name="point"/> to the zone's outside: positive while
    /// the body is clear (the gap to the footprint), 0 or less while it touches. Inside, its size is the distance to
    /// the nearest footprint edge plus the body radius, which is how far the body must move to get out unless the
    /// nearest way out is a gap narrower than the body (a ring's hole or a wide cone's back wedge).
    /// An empty shape is +infinity everywhere.
    /// </summary>
    public float SignedDistance(Vector2 point, float bodyRadius)
    {
        if (Shape.IsEmpty) return float.PositiveInfinity;
        var radius = float.IsFinite(bodyRadius) ? MathF.Max(bodyRadius, 0f) : 0f;
        var outside = GroundDistance(point);
        return (outside > 0f ? outside : -InsideDepth(point)) - radius;
    }

    /// <summary>The ground distance from <paramref name="point"/> to the footprint, 0 inside it.</summary>
    public float GroundDistance(Vector2 point)
    {
        var local = Local(point);
        var s = Shape;
        switch (s.Kind)
        {
            case ZoneShapeKind.Ring:
            {
                var len = local.Length();
                return len > s.Radius ? len - s.Radius : len < s.InnerRadius ? s.InnerRadius - len : 0f;
            }
            case ZoneShapeKind.Rectangle:
            {
                var dx = MathF.Max(MathF.Abs(local.X) - s.Width / 2f, 0f);
                var dy = MathF.Max(MathF.Max(-local.Y, local.Y - s.Length), 0f);
                return MathF.Sqrt(dx * dx + dy * dy);
            }
            case ZoneShapeKind.Cone:
                return ConeDistance(local, s.Radius, s.AngleDegrees);
            default:
                return MathF.Max(local.Length() - s.Radius, 0f);
        }
    }

    private Vector2 Local(Vector2 point)
    {
        var d = point - Origin;
        return new Vector2(Vector2.Dot(d, Right), Vector2.Dot(d, Forward));
    }

    /// <summary>Distance from a point inside the footprint to its nearest edge.</summary>
    private float InsideDepth(Vector2 point)
    {
        var local = Local(point);
        var s = Shape;
        var len = local.Length();
        switch (s.Kind)
        {
            case ZoneShapeKind.Ring:
                return MathF.Min(len - s.InnerRadius, s.Radius - len);
            case ZoneShapeKind.Rectangle:
                return MathF.Min(s.Width / 2f - MathF.Abs(local.X), MathF.Min(local.Y, s.Length - local.Y));
            case ZoneShapeKind.Cone:
            {
                var depth = s.Radius - len;
                if (s.AngleDegrees >= 360f) return depth;
                var edge = ConeEdge(s.Radius, s.AngleDegrees);
                return MathF.Min(depth, MathF.Min(SegmentDistance(local, edge), SegmentDistance(local, new Vector2(-edge.X, edge.Y))));
            }
            default:
                return s.Radius - len;
        }
    }

    private static Vector2 ConeEdge(float radius, float angleDegrees)
    {
        var half = angleDegrees * MathF.PI / 360f;
        return new Vector2(MathF.Sin(half), MathF.Cos(half)) * radius;
    }

    private static float ConeDistance(Vector2 local, float radius, float angleDegrees)
    {
        var len = local.Length();
        if (angleDegrees >= 360f) return MathF.Max(len - radius, 0f);
        var half = angleDegrees * MathF.PI / 360f;
        // Angle off the forward line, 0 to pi.
        var off = MathF.Abs(MathF.Atan2(local.X, local.Y));
        var withinAngle = off <= half + Epsilon;
        if (withinAngle && len <= radius) return 0f;
        // Outside: the nearest of the two straight edges and, within the angle, the arc.
        var edge = ConeEdge(radius, angleDegrees);
        var best = MathF.Min(SegmentDistance(local, edge), SegmentDistance(local, new Vector2(-edge.X, edge.Y)));
        if (withinAngle) best = MathF.Min(best, len - radius);
        return best;
    }

    /// <summary>Distance from <paramref name="p"/> to the segment from the origin to <paramref name="end"/>.</summary>
    private static float SegmentDistance(Vector2 p, Vector2 end)
    {
        var lengthSquared = end.LengthSquared();
        if (lengthSquared < 1e-12f) return p.Length();
        var t = Math.Clamp(Vector2.Dot(p, end) / lengthSquared, 0f, 1f);
        return Vector2.Distance(p, end * t);
    }
}
