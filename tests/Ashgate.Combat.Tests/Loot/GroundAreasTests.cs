using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Tests.Loot;

/// <summary>The floor areas drops can lie in, and the scatter area's margin (M6.2b).</summary>
public class GroundAreasTests
{
    private static readonly GroundBounds Room = new(-10, -10, 10, 10);
    private static readonly GroundBounds DoorSouth = new(-1.5f, 10f, 1.5f, 10.4f);
    private static readonly GroundBounds CorridorSouth = new(-1.5f, 10.4f, 1.5f, 18.4f);

    [Fact]
    public void A_point_in_a_room_names_the_room_and_one_in_a_corridor_names_the_corridor()
    {
        var areas = new GroundAreas([Room], [DoorSouth, CorridorSouth]);

        Assert.Equal(Room, areas.AreaAt(0, 9.9f, out var inRoom));
        Assert.True(inRoom);
        Assert.Equal(DoorSouth, areas.AreaAt(0, 10.2f, out var inDoor));
        Assert.False(inDoor);
        Assert.Equal(CorridorSouth, areas.AreaAt(0, 10.6f, out _));
        Assert.Null(areas.AreaAt(5, 12, out _));
    }

    [Fact]
    public void Where_a_room_and_another_area_overlap_the_room_wins()
    {
        // The shared edge z = 10 lies in both; listed corridor first would win without the rooms-first rule.
        var areas = new GroundAreas([Room], [DoorSouth]);

        Assert.Equal(Room, areas.AreaAt(0, 10f, out var isRoom));
        Assert.True(isRoom);
    }

    [Fact]
    public void The_floor_rectangle_is_used_only_where_no_room_or_other_area_holds_the_point()
    {
        var floor = new GroundBounds(-15, -15, 15, 15);
        var areas = new GroundAreas([], [CorridorSouth], floor);

        Assert.Equal(CorridorSouth, areas.AreaAt(0, 12, out _));
        Assert.Equal(floor, areas.AreaAt(-14, -14, out var isRoom));
        Assert.False(isRoom);
        Assert.Null(areas.AreaAt(16, 0, out _));
    }

    [Fact]
    public void The_same_room_gives_the_same_value_on_every_call()
    {
        var areas = new GroundAreas([Room], []);

        Assert.Equal(areas.AreaAt(1, 1, out _), areas.AreaAt(-9, 9, out _));
    }

    [Fact]
    public void An_invalid_area_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new GroundAreas([new GroundBounds(1, 0, 0, 1)], []));
        Assert.Throws<ArgumentException>(() => new GroundAreas([], [new GroundBounds(0, 0, float.NaN, 1)]));
        Assert.Throws<ArgumentException>(() => new GroundAreas([], [], new GroundBounds(0, 0, -1, 1)));
    }

    [Fact]
    public void Inset_moves_every_side_in_and_a_negative_margin_moves_it_out()
    {
        Assert.Equal(new GroundBounds(-9.75f, -9.75f, 9.75f, 9.75f), Room.Inset(0.25f));
        Assert.Equal(new GroundBounds(-5.5f, 0.5f, -4.5f, 1.5f).Inset(-0.25f), new GroundBounds(-5.75f, 0.25f, -4.25f, 1.75f));
    }

    [Fact]
    public void An_inset_wider_than_the_rectangle_shrinks_that_axis_to_its_middle()
    {
        var inset = DoorSouth.Inset(0.25f);

        Assert.True(inset.IsValid);
        Assert.Equal(new GroundBounds(-1.25f, 10.2f, 1.25f, 10.2f), inset);
    }
}
