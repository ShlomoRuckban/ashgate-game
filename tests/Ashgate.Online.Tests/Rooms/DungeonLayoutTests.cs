using System.Numerics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Rooms;

namespace Ashgate.Online.Tests.Rooms;

public class DungeonLayoutTests
{
    private static PresencePose At(float x, float z) => new(x, 0, z, 0.5f, PoseState.Idle, PoseFlags.None);

    private static readonly RoomBox Box = new(new Vector3(0, 0, 10), new Vector3(5, 3, 2), 0);

    [Fact]
    public void A_box_contains_its_edges_and_nothing_past_them()
    {
        Assert.True(Box.Contains(new Vector3(5, 3, 12)));
        Assert.True(Box.Contains(new Vector3(-5, -3, 8)));
        Assert.False(Box.Contains(new Vector3(5.01f, 0, 10)));
        Assert.False(Box.Contains(new Vector3(0, 3.01f, 10)));
        Assert.False(Box.Contains(new Vector3(0, 0, 12.01f)));
    }

    [Fact]
    public void A_turned_box_contains_points_along_its_own_axes()
    {
        // Turned a quarter: its long side (X, half 5) now runs along Z.
        var turned = Box with { Yaw = MathF.PI / 2 };
        Assert.True(turned.Contains(new Vector3(0, 0, 14.9f)));
        Assert.False(turned.Contains(new Vector3(4, 0, 10)));
        Assert.True(turned.Contains(new Vector3(1.9f, 0, 10)));
        // Turned a twelfth (Godot's sense: local +X goes to world (cos, 0, -sin)): local (4, 0, 0) is inside, its mirror isn't.
        var twelfth = Box with { Yaw = MathF.PI / 6 };
        Assert.True(twelfth.Contains(new Vector3(4 * MathF.Cos(MathF.PI / 6), 0, 10 - 4 * MathF.Sin(MathF.PI / 6))));
        Assert.False(twelfth.Contains(new Vector3(4 * MathF.Cos(MathF.PI / 6), 0, 10 + 4 * MathF.Sin(MathF.PI / 6))));
    }

    [Fact]
    public void A_box_with_no_size_or_a_non_finite_value_contains_nothing()
    {
        Assert.False(new RoomBox(Vector3.Zero, new Vector3(1, 0, 1), 0).Contains(Vector3.Zero));
        Assert.False(new RoomBox(Vector3.Zero, new Vector3(1, float.PositiveInfinity, 1), 0).Contains(Vector3.Zero));
        Assert.False(new RoomBox(new Vector3(float.NaN, 0, 0), Vector3.One, 0).Contains(Vector3.Zero));
        Assert.False(new RoomBox(Vector3.Zero, Vector3.One, float.NaN).Contains(Vector3.Zero));
    }

    [Fact]
    public void A_good_layout_is_kept_in_order_with_no_problem()
    {
        var rooms = new RoomPlace?[] { new RoomPlace(Box, At(0, 9)), new RoomPlace(Box with { Center = new Vector3(0, 0, 30) }, At(0, 29)) };
        var layout = DungeonLayout.Create(rooms, At(0, 0), out var problems);
        Assert.Empty(problems);
        Assert.Equal(rooms.Select(r => r!), layout.Rooms);
        Assert.Equal(At(0, 0), layout.Entry);
    }

    [Fact]
    public void An_entry_outside_its_rooms_bounds_is_put_at_the_bounds_centre_keeping_its_yaw()
    {
        var layout = DungeonLayout.Create([new RoomPlace(Box, At(0, 20))], At(0, 0), out var problems);
        Assert.Single(problems);
        Assert.Equal(new PresencePose(0, 0, 10, 0.5f, PoseState.Idle, PoseFlags.None), layout.Rooms[0].Entry);
        Assert.True(layout.Rooms[0].Bounds.Contains(layout.Rooms[0].Entry));
    }

    [Fact]
    public void A_missing_room_or_a_bad_box_becomes_a_room_that_contains_nothing()
    {
        var bad = new RoomPlace(Box with { Half = new Vector3(-1, 1, 1) }, At(0, 10));
        var layout = DungeonLayout.Create([null, bad, new RoomPlace(Box, At(0, 10))], At(0, 0), out var problems);
        Assert.Equal(2, problems.Count);
        Assert.Equal(3, layout.Rooms.Count);
        Assert.False(layout.Rooms[0].Bounds.IsValid);
        Assert.False(layout.Rooms[1].Bounds.IsValid);
        Assert.True(layout.Rooms[2].Bounds.IsValid);
    }

    [Fact]
    public void No_room_list_or_too_many_rooms_or_an_entry_out_of_range_is_fixed_with_a_problem_line()
    {
        var none = DungeonLayout.Create(null, At(0, 0), out var problems);
        Assert.Empty(none.Rooms);
        Assert.Single(problems);

        var many = Enumerable.Repeat<RoomPlace?>(new RoomPlace(Box, At(0, 10)), DungeonLayout.MaxRooms + 3).ToList();
        Assert.Equal(DungeonLayout.MaxRooms, DungeonLayout.Create(many, At(0, 0), out problems).Rooms.Count);
        Assert.Single(problems);

        var far = DungeonLayout.Create([], new PresencePose(PresencePose.MaxCoordinate * 2, 0, 0, 0, PoseState.Idle, PoseFlags.None), out problems);
        Assert.True(far.Entry.IsInRange);
        Assert.Single(problems);
    }

    [Fact]
    public void Every_room_index_of_a_layout_fits_the_wire()
    {
        Assert.Equal(DungeonLayout.MaxRooms - 1, RoomWire.MaxRoom);
    }
}
