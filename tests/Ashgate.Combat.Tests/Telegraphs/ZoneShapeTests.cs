using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Telegraphs;

public class ZoneShapeTests
{
    private const float Body = 0.5f;
    private const float Margin = 0.01f;

    // Every containment case runs on a zone turned and moved away from the world origin.
    private static readonly BodyPose Anchor = new(new Vector2(5f, -2f), 0.7f);
    private static readonly Vector2 Offset = new(1f, 2f);
    private const float ShapeYaw = 0.3f;

    private static PlacedZone Place(ZoneShape shape) =>
        PlacedZone.At(shape.Sanitized(out _) with { Offset = Offset, Yaw = ShapeYaw }, Anchor);

    /// <summary>A world point at (right, forward) metres in the zone's own frame.</summary>
    private static Vector2 Local(PlacedZone zone, float right, float forward) => zone.Origin + zone.Right * right + zone.Forward * forward;

    private static bool In(PlacedZone zone, float right, float forward) => zone.Contains(Local(zone, right, forward), 0f, Body);

    private static void InThenOut(PlacedZone zone, Vector2 edge, Vector2 outward)
    {
        var inside = edge + outward * (Body - Margin);
        var outside = edge + outward * (Body + Margin);
        Assert.True(In(zone, inside.X, inside.Y), $"just inside at {inside}");
        Assert.False(In(zone, outside.X, outside.Y), $"just outside at {outside}");
    }

    [Fact]
    public void Placement_offsets_in_the_anchors_frame_and_adds_the_yaws()
    {
        // Anchor facing -X (yaw pi/2): its forward is (-1, 0), its right (0, -1).
        var zone = PlacedZone.At(ZoneShape.Circle(1f) with { Offset = new Vector2(1f, 2f), Yaw = 0.25f }, new BodyPose(new Vector2(10f, 10f), MathF.PI / 2));
        Assert.Equal(8f, zone.Origin.X, 4);
        Assert.Equal(9f, zone.Origin.Y, 4);
        Assert.Equal(MathF.PI / 2 + 0.25f, zone.Yaw, 4);
        Assert.Equal(-1f, PlacedZone.At(ZoneShape.Circle(1f), new BodyPose(Vector2.Zero, MathF.PI / 2)).Forward.X, 4);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1.1f)]
    [InlineData(-2.5f)]
    public void Circle_edge_counts_the_body_radius(float direction)
    {
        var zone = Place(ZoneShape.Circle(2f));
        var outward = new Vector2(MathF.Sin(direction), MathF.Cos(direction));
        InThenOut(zone, outward * 2f, outward);
        Assert.True(In(zone, 0f, 0f));
    }

    [Fact]
    public void Ring_has_an_outer_edge_and_a_safe_hole()
    {
        var zone = Place(ZoneShape.Ring(2f, 4f));
        var dir = Vector2.Normalize(new Vector2(1f, 1f));
        InThenOut(zone, dir * 4f, dir);
        InThenOut(zone, dir * 2f, -dir);
        Assert.True(In(zone, 0f, 3f));
        Assert.False(In(zone, 0f, 0f));
    }

    [Fact]
    public void Rectangle_runs_forward_from_its_origin()
    {
        var zone = Place(ZoneShape.Rectangle(2f, 5f));
        InThenOut(zone, new Vector2(1f, 2.5f), Vector2.UnitX);
        InThenOut(zone, new Vector2(-1f, 2.5f), -Vector2.UnitX);
        InThenOut(zone, new Vector2(0f, 5f), Vector2.UnitY);
        InThenOut(zone, new Vector2(0f, 0f), -Vector2.UnitY);
        InThenOut(zone, new Vector2(1f, 5f), Vector2.Normalize(Vector2.One));
    }

    [Fact]
    public void Cone_has_an_arc_two_straight_edges_and_a_tip()
    {
        var zone = Place(ZoneShape.Cone(3f, 90f));
        InThenOut(zone, new Vector2(0f, 3f), Vector2.UnitY);
        var half = MathF.PI / 4;
        var edge = new Vector2(MathF.Sin(half), MathF.Cos(half));
        var outward = new Vector2(MathF.Cos(half), -MathF.Sin(half));
        InThenOut(zone, edge * 1.5f, outward);
        InThenOut(zone, new Vector2(-edge.X, edge.Y) * 1.5f, new Vector2(-outward.X, outward.Y));
        InThenOut(zone, Vector2.Zero, -Vector2.UnitY);
        // Within the angle, past the tip but off the edges: the arc's corner.
        InThenOut(zone, edge * 3f, edge);
    }

    [Fact]
    public void A_cone_wider_than_a_half_circle_leaves_only_its_back_wedge_safe()
    {
        var zone = Place(ZoneShape.Cone(3f, 270f));
        Assert.True(In(zone, 2.5f, -0.5f));
        Assert.False(In(zone, 0f, -2f)); // 1.41 m from both edges
        Assert.True(In(zone, 0f, -0.6f)); // 0.42 m from both edges
    }

    [Fact]
    public void A_full_cone_is_a_circle()
    {
        var zone = Place(ZoneShape.Cone(2f, 360f));
        InThenOut(zone, new Vector2(0f, -2f), -Vector2.UnitY);
    }

    [Theory]
    [InlineData(0f, true)]
    [InlineData(3.99f, true)]
    [InlineData(4f, true)]
    [InlineData(4.01f, false)]
    public void A_target_above_the_zones_height_is_out(float height, bool inside)
    {
        var zone = Place(ZoneShape.Circle(2f));
        Assert.Equal(inside, zone.Contains(Local(zone, 0f, 0f), height, Body));
    }

    [Fact]
    public void The_height_is_data()
    {
        var zone = PlacedZone.At(ZoneShape.Circle(2f) with { Height = 2.5f }, Anchor);
        Assert.True(zone.Contains(zone.Origin, 2.49f, Body));
        Assert.False(zone.Contains(zone.Origin, 2.51f, Body));
        Assert.Equal(4f, ZoneShape.DefaultHeight);
    }

    [Theory]
    [InlineData(1f, true)]
    [InlineData(0.96f, true)]
    [InlineData(0.94f, false)]
    [InlineData(4.99f, true)]
    [InlineData(5.01f, false)]
    public void The_zone_spans_its_floor_up_to_its_height(float feetY, bool inside)
    {
        // A floor at 1 m: feet a little below it still count (contact jitter), feet clearly below don't.
        var zone = PlacedZone.At(ZoneShape.Circle(2f), Anchor, floorY: 1f);
        Assert.Equal(1f, zone.FloorY);
        Assert.Equal(inside, zone.Contains(zone.Origin, feetY, Body));
    }

    [Fact]
    public void Shapes_with_no_area_contain_nothing_and_are_reported()
    {
        ZoneShape[] empties = [ZoneShape.Circle(0f), ZoneShape.Cone(3f, 0f), ZoneShape.Cone(0f, 90f), ZoneShape.Ring(2f, 2f), ZoneShape.Ring(0f, 0f),
            ZoneShape.Rectangle(0f, 5f), ZoneShape.Rectangle(2f, 0f)];
        foreach (var shape in empties)
        {
            var s = shape.Sanitized(out var problems);
            Assert.True(s.IsEmpty, $"{shape.Kind} is empty");
            Assert.Contains(problems, p => p.Contains("no area"));
            var zone = PlacedZone.At(s, Anchor);
            Assert.False(zone.Contains(zone.Origin, 0f, Body), $"{shape.Kind} contains nothing");
            Assert.False(zone.Contains(Local(zone, 0f, 1f), 0f, Body), $"{shape.Kind} contains nothing");
            Assert.Equal(float.PositiveInfinity, zone.SignedDistance(zone.Origin, Body));
        }
    }

    [Theory]
    [InlineData(0f, 0f, -2.5f)] // the centre: 2 m to the edge plus the body
    [InlineData(0f, 1.5f, -1f)]
    [InlineData(0f, 2f, -0.5f)] // on the edge: the body still overlaps by its radius
    [InlineData(0f, 3f, 0.5f)] // clear by 0.5 m
    public void Signed_distance_of_a_circle_counts_the_body(float right, float forward, float expected)
    {
        var zone = Place(ZoneShape.Circle(2f));
        Assert.Equal(expected, zone.SignedDistance(Local(zone, right, forward), Body), 3);
    }

    [Fact]
    public void Signed_distance_inside_each_shape_is_the_nearest_edge_plus_the_body()
    {
        var ring = Place(ZoneShape.Ring(2f, 4f));
        Assert.Equal(-1.2f, ring.SignedDistance(Local(ring, 0f, 2.7f), Body), 3); // 0.7 m to the hole's edge
        Assert.Equal(-0.5f - 0.5f, ring.SignedDistance(Local(ring, 0f, 3.5f), Body), 3); // 0.5 m to the outer edge
        Assert.Equal(1f, ring.SignedDistance(Local(ring, 0f, 0.5f), Body), 3); // in the hole, 1.5 m from the band

        var rect = Place(ZoneShape.Rectangle(2f, 5f));
        Assert.Equal(-0.8f, rect.SignedDistance(Local(rect, 0.7f, 2.5f), Body), 3);
        Assert.Equal(-0.9f, rect.SignedDistance(Local(rect, 0f, 0.4f), Body), 3);
        Assert.Equal(0.5f, rect.SignedDistance(Local(rect, 0f, 6f), Body), 3);

        var cone = Place(ZoneShape.Cone(3f, 90f));
        var half = MathF.PI / 4;
        var edge = new Vector2(MathF.Sin(half), MathF.Cos(half));
        var inward = new Vector2(-MathF.Cos(half), MathF.Sin(half));
        var p = edge * 1.5f + inward * 0.3f;
        Assert.Equal(-0.8f, cone.SignedDistance(Local(cone, p.X, p.Y), Body), 3);
        Assert.Equal(-0.7f, cone.SignedDistance(Local(cone, 0f, 2.8f), Body), 3); // 0.2 m to the arc
    }

    [Fact]
    public void Signed_distance_agrees_with_the_ground_distance()
    {
        ZoneShape[] shapes = [ZoneShape.Circle(2f), ZoneShape.Ring(1f, 3f), ZoneShape.Rectangle(2f, 5f), ZoneShape.Cone(3f, 90f), ZoneShape.Cone(3f, 270f)];
        foreach (var shape in shapes)
        {
            var zone = Place(shape);
            for (var x = -5f; x <= 5f; x += 0.37f)
            for (var y = -5f; y <= 5f; y += 0.41f)
            {
                var point = Local(zone, x, y);
                var signed = zone.SignedDistance(point, Body);
                Assert.Equal(zone.GroundDistance(point) <= Body + 1e-4f, signed <= 1e-4f);
                if (zone.GroundDistance(point) > 0f) Assert.Equal(zone.GroundDistance(point) - Body, signed, 4);
            }
        }
    }

    [Fact]
    public void Bad_target_inputs_are_never_inside()
    {
        var zone = Place(ZoneShape.Circle(2f));
        Assert.False(zone.Contains(zone.Origin, float.NaN, Body));
        Assert.False(zone.Contains(new Vector2(float.NaN, 0f), 0f, Body));
        // A bad body radius counts as a point.
        Assert.True(zone.Contains(zone.Origin, 0f, float.NaN));
        Assert.False(zone.Contains(Local(zone, 0f, 2.1f), 0f, -1f));
    }

    [Fact]
    public void Negative_and_non_finite_sizes_become_zero()
    {
        var s = new ZoneShape(ZoneShapeKind.Rectangle) { Radius = -1f, InnerRadius = float.NaN, Width = -2f, Length = float.PositiveInfinity }
            .Sanitized(out var problems);
        Assert.Equal((0f, 0f, 0f, 0f), (s.Radius, s.InnerRadius, s.Width, s.Length));
        Assert.Equal(5, problems.Count); // four sizes, and the rectangle is left with no area
    }

    [Theory]
    [InlineData(-10f, 0f)]
    [InlineData(400f, 360f)]
    [InlineData(float.NaN, 0f)]
    public void A_cone_angle_outside_0_to_360_is_clamped(float angle, float expected)
    {
        var s = ZoneShape.Cone(3f, angle).Sanitized(out var problems);
        Assert.Equal(expected, s.AngleDegrees);
        Assert.Contains(problems, p => p.Contains(nameof(ZoneShape.AngleDegrees)));
    }

    [Fact]
    public void A_ring_inner_radius_above_the_outer_is_lowered_to_it()
    {
        var s = ZoneShape.Ring(5f, 3f).Sanitized(out var problems);
        Assert.Equal(3f, s.InnerRadius);
        Assert.Equal(2, problems.Count); // lowered, and the ring is left with no band
    }

    [Theory]
    [InlineData(float.NaN, ZoneShape.DefaultHeight)]
    [InlineData(float.PositiveInfinity, ZoneShape.DefaultHeight)]
    [InlineData(-1f, ZoneShape.MinHeight)]
    [InlineData(1f, ZoneShape.MinHeight)]
    [InlineData(1.99f, ZoneShape.MinHeight)]
    public void A_bad_or_too_low_height_is_fixed(float height, float expected)
    {
        var s = (ZoneShape.Circle(1f) with { Height = height }).Sanitized(out var problems);
        Assert.Equal(expected, s.Height);
        Assert.Contains(nameof(ZoneShape.Height), Assert.Single(problems));
    }

    [Fact]
    public void The_minimum_height_is_above_the_players_jump()
    {
        Assert.True(ZoneShape.MinHeight > new Ashgate.Combat.Movement.MovementTuning().JumpHeight);
        (ZoneShape.Circle(1f) with { Height = 2f }).Sanitized(out var problems);
        Assert.Empty(problems);
    }

    [Fact]
    public void Bad_kind_offset_and_yaw_are_fixed()
    {
        var s = (new ZoneShape((ZoneShapeKind)42) { Offset = new Vector2(float.NaN, 1f), Yaw = float.PositiveInfinity, Radius = 1f })
            .Sanitized(out var problems);
        Assert.Equal(ZoneShapeKind.Circle, s.Kind);
        Assert.Equal(Vector2.Zero, s.Offset);
        Assert.Equal(0f, s.Yaw);
        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void Good_shapes_have_no_problems()
    {
        ZoneShape.Circle(2f).Sanitized(out var a);
        ZoneShape.Ring(1f, 3f).Sanitized(out var b);
        ZoneShape.Rectangle(2f, 6f).Sanitized(out var c);
        ZoneShape.Cone(4f, 120f).Sanitized(out var d);
        Assert.Empty(a.Concat(b).Concat(c).Concat(d));
    }
}
