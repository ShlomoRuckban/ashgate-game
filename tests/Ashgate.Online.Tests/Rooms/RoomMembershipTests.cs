using System.Numerics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Rooms;

namespace Ashgate.Online.Tests.Rooms;

public class RoomMembershipTests
{
    // Three rooms along +Z with corridors between them: room r spans z 20r+5 to 20r+15, its entry at z 20r+6. The dungeon's
    // entry is at z 0, outside every room.
    private static readonly PresencePose DungeonEntry = Pose(0);

    private static DungeonLayout Layout(params RoomPlace[] rooms)
    {
        var layout = DungeonLayout.Create(rooms.Length > 0 ? rooms : [Room(0), Room(1), Room(2)], DungeonEntry, out var problems);
        Assert.Empty(problems);
        return layout;
    }

    private static RoomPlace Room(int index) =>
        new(new RoomBox(new Vector3(0, 0, 20 * index + 10), new Vector3(5, 3, 5), 0), Pose(20 * index + 6, PoseState.Idle));

    private static PresencePose Pose(float z, PoseState state = PoseState.Moving) => new(0, 0, z, 0, state, PoseFlags.None);

    private static PresencePose In(int room) => Pose(20 * room + 12);

    private static PresencePose EntryOf(int room) => Pose(20 * room + 6, PoseState.Idle);

    // Between room r and room r + 1.
    private static PresencePose CorridorAfter(int room) => Pose(20 * room + 18);

    private const long A = 1, B = 2, C = 3;

    private static RoomMembership Members(params long[] ids)
    {
        var m = new RoomMembership(Layout());
        foreach (var id in ids) Assert.Null(m.Join(id, DungeonEntry));
        return m;
    }

    // Rooms read only living connected players (assumptions 5 and 15).

    [Fact]
    public void A_connected_living_player_inside_counts_and_a_dropped_one_inside_does_not()
    {
        var m = Members(A, B);
        m.Report(A, In(0));
        m.Report(B, In(1));
        Assert.True(m.AnyCountedInside(0));
        Assert.True(m.AnyCountedInside(1));
        m.Dropped(B);
        Assert.False(m.Counts(B));
        Assert.False(m.CountedInside(B, 1));
        Assert.False(m.AnyCountedInside(1));
        Assert.True(m.Counts(A));
    }

    [Fact]
    public void A_dead_player_inside_does_not_count_until_revived()
    {
        var m = Members(A);
        m.Report(A, In(0));
        m.Died(A);
        Assert.False(m.Counts(A));
        Assert.False(m.AnyCountedInside(0));
        Assert.Null(m.Revived(A, In(0)));
        Assert.True(m.AnyCountedInside(0));
    }

    [Fact]
    public void An_unknown_player_never_counts_and_its_calls_change_nothing()
    {
        var m = Members(A);
        Assert.False(m.Counts(99));
        Assert.Null(m.Report(99, In(0)));
        Assert.Null(m.Reconnect(99, In(0), hasFloor: false));
        Assert.Null(m.Revived(99, In(0)));
        Assert.False(m.Knows(99));
        Assert.False(m.AnyCountedInside(0));
    }

    [Fact]
    public void A_dropped_players_reports_are_ignored()
    {
        var m = Members(A);
        m.Report(A, In(0));
        m.Dropped(A);
        Assert.Null(m.Report(A, In(1)));
        Assert.Equal(0, m.OwnRoom(A));
    }

    // The sealing rule (assumption 9).

    [Fact]
    public void A_seal_moves_every_living_connected_player_outside_to_the_entry_and_leaves_the_rest()
    {
        var m = Members(A, B, C, 4);
        m.Report(A, In(0));
        m.Report(B, Pose(2));
        m.Report(C, CorridorAfter(0));
        m.Report(4, Pose(1));
        m.Died(C);
        m.Dropped(4);
        var moves = m.Seal(0);
        Assert.Equal([new RoomMove(B, EntryOf(0), 0, RoomMoveReason.OutsideSealedRoom)], moves);
        Assert.Equal(0, m.SealedRoom);
        Assert.True(m.CountedInside(B, 0));
        Assert.Equal(0, m.OwnRoom(B));
    }

    [Fact]
    public void A_seals_moves_come_in_player_id_order()
    {
        var m = new RoomMembership(Layout());
        m.Join(C, DungeonEntry);
        m.Join(A, DungeonEntry);
        m.Join(B, DungeonEntry);
        Assert.Equal([A, B, C], m.Seal(1).Select(move => move.PlayerId));
    }

    [Fact]
    public void A_report_outside_the_sealed_room_is_moved_to_its_entry_and_one_inside_is_not()
    {
        var m = Members(A);
        m.Report(A, In(1));
        Assert.Empty(m.Seal(1));
        Assert.Null(m.Report(A, Pose(32)));
        // A dodge past the closing gate.
        Assert.Equal(new RoomMove(A, EntryOf(1), 1, RoomMoveReason.OutsideSealedRoom), m.Report(A, CorridorAfter(0)));
        // Its next report at the entry is inside: no second move.
        Assert.Null(m.Report(A, EntryOf(1)));
    }

    [Fact]
    public void A_dead_players_body_outside_the_sealed_room_is_not_moved()
    {
        var m = Members(A, B);
        m.Report(A, In(0));
        m.Report(B, Pose(2));
        m.Died(B);
        Assert.Empty(m.Seal(0));
        Assert.Null(m.Report(B, Pose(2)));
    }

    [Fact]
    public void A_first_join_after_the_seal_is_moved_to_the_sealed_rooms_entry()
    {
        var m = Members(A);
        m.Report(A, In(0));
        m.Seal(0);
        Assert.Equal(new RoomMove(B, EntryOf(0), 0, RoomMoveReason.OutsideSealedRoom), m.Join(B, DungeonEntry));
        Assert.True(m.CountedInside(B, 0));
    }

    [Fact]
    public void A_first_join_with_no_room_sealed_keeps_its_pose()
    {
        var m = Members(A);
        m.Report(A, In(1));
        Assert.Null(m.Join(B, DungeonEntry));
        Assert.Null(m.OwnRoom(B));
    }

    [Fact]
    public void A_join_of_a_dropped_player_is_its_reconnect_so_it_counts_again_and_is_kept_inside_the_sealed_room()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, CorridorAfter(0));
        m.Dropped(B);
        m.Seal(1);
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.OutsideSealedRoom), m.Join(B, CorridorAfter(0)));
        Assert.True(m.Counts(B));
        // Its reports are taken again: one outside is moved back.
        Assert.Null(m.Report(B, EntryOf(1)));
        Assert.Equal(RoomMoveReason.OutsideSealedRoom, m.Report(B, CorridorAfter(0))?.Reason);
    }

    [Fact]
    public void A_join_of_a_known_player_with_no_floor_and_no_party_room_goes_to_the_dungeons_entry()
    {
        var m = Members(A);
        m.Report(A, Pose(2));
        m.Dropped(A);
        Assert.Equal(new RoomMove(A, DungeonEntry, null, RoomMoveReason.NoFloor), m.Join(A, Pose(2), hasFloor: false));
    }

    // Entry spots.

    [Fact]
    public void A_seal_gives_each_moved_player_its_own_spot_inside_the_room()
    {
        var m = Members(A, B, C, 4);
        m.Report(A, EntryOf(1));
        var moves = m.Seal(1);
        Assert.Equal([B, C, 4], moves.Select(move => move.PlayerId));
        var room = m.Layout.Rooms[1];
        PresencePose[] spots = [EntryOf(1), .. moves.Select(move => move.To)];
        foreach (var spot in spots) Assert.True(room.Bounds.Contains(spot));
        for (var i = 0; i < spots.Length; i++)
            for (var j = i + 1; j < spots.Length; j++)
                Assert.True(MathF.Abs(spots[i].X - spots[j].X) >= m.Spots.Spacing - 1e-4f, $"spots {i} and {j} too close");
        // Spot 0 (the entry) is A's, so the others take the next: right, left, two to the right.
        Assert.Equal([1f, -1f, 2f], moves.Select(move => move.To.X));
        foreach (var move in moves) Assert.Null(m.Report(move.PlayerId, move.To));
    }

    [Fact]
    public void Spots_outside_the_bounds_are_skipped_and_with_every_spot_taken_the_entry_is_used()
    {
        var narrow = new RoomPlace(new RoomBox(new Vector3(0, 0, 10), new Vector3(1.2f, 3, 5), 0), Pose(6, PoseState.Idle));
        var m = new RoomMembership(Layout(narrow));
        foreach (var id in new long[] { A, B, C, 4 }) m.Join(id, DungeonEntry);
        m.Report(A, Pose(12));
        var moves = m.Seal(0);
        Assert.Equal([0f, 1f, -1f], moves.Select(move => move.To.X));
        Assert.Equal(Pose(6, PoseState.Idle), m.Join(5, DungeonEntry)?.To);
    }

    [Fact]
    public void Spots_run_along_the_entrys_right()
    {
        var turned = new RoomPlace(new RoomBox(new Vector3(0, 0, 10), new Vector3(5, 3, 5), 0), new PresencePose(0, 0, 10, MathF.PI / 2, PoseState.Idle, PoseFlags.None));
        var m = new RoomMembership(Layout(turned));
        m.Join(A, DungeonEntry);
        m.Join(B, DungeonEntry);
        var moves = m.Seal(0);
        // Facing yaw pi/2, the right is -Z.
        Assert.Equal(10f, moves[0].To.Z, 3);
        Assert.Equal(9f, moves[1].To.Z, 3);
        Assert.Equal(0f, moves[1].To.X, 3);
    }

    [Fact]
    public void A_move_to_the_dungeons_entry_clears_the_own_room_so_a_partner_is_not_sent_to_the_old_one()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, In(2));
        m.Dropped(A);
        m.Dropped(B);
        Assert.Equal(new RoomMove(B, DungeonEntry, null, RoomMoveReason.NoFloor), m.Reconnect(B, In(2), hasFloor: false));
        Assert.Null(m.OwnRoom(B));
        // B stands at the start now, so A in room 1 is not behind any party room.
        Assert.Null(m.Reconnect(A, In(1), hasFloor: true));
    }

    [Fact]
    public void A_reconnect_with_a_sealed_room_of_no_valid_bounds_is_never_moved_into_it()
    {
        var layout = DungeonLayout.Create([new RoomPlace(new RoomBox(Vector3.Zero, Vector3.Zero, 0), Pose(1))], DungeonEntry, out _);
        var m = new RoomMembership(layout);
        m.Join(A, Pose(1));
        m.Join(B, Pose(2));
        m.Seal(0);
        m.Dropped(B);
        Assert.Null(m.Reconnect(B, Pose(2), hasFloor: true));
        m.Dropped(B);
        Assert.Equal(new RoomMove(B, DungeonEntry, null, RoomMoveReason.NoFloor), m.Reconnect(B, Pose(2), hasFloor: false));
    }

    [Fact]
    public void Bad_entry_spot_values_fall_back_to_their_defaults()
    {
        var m = new RoomMembership(Layout(), new EntrySpots { Spacing = float.NaN, Count = 0 });
        Assert.Equal(2, m.Problems.Count);
        Assert.Equal(EntrySpots.DefaultSpacing, m.Spots.Spacing);
        Assert.Equal(EntrySpots.DefaultCount, m.Spots.Count);
        new EntrySpots { Spacing = 0.1f }.Sanitized(out var low);
        Assert.Single(low);
        Assert.Empty(new RoomMembership(Layout()).Problems);
        Assert.Equal([0f, 2f, -2f, 4f, -4f], Enumerable.Range(0, 5).Select(i => new EntrySpots { Spacing = 2f }.Offset(i)));
    }

    [Fact]
    public void A_revive_with_the_body_outside_the_sealed_room_is_at_its_entry_and_one_inside_keeps_its_pose()
    {
        var m = Members(A, B);
        m.Report(A, In(0));
        m.Report(B, CorridorAfter(0));
        m.Died(B);
        m.Report(A, In(1));
        m.Seal(1);
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.OutsideSealedRoom), m.Revived(B, CorridorAfter(0)));
        m.Died(B);
        Assert.Null(m.Revived(B, In(1)));
    }

    [Fact]
    public void A_revive_with_no_room_sealed_keeps_the_bodys_pose()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, Pose(2));
        m.Died(B);
        Assert.Null(m.Revived(B, Pose(2)));
        Assert.True(m.Counts(B));
    }

    [Fact]
    public void A_revive_of_a_dropped_player_is_not_moved_until_it_reconnects()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, Pose(2));
        m.Died(B);
        m.Dropped(B);
        m.Seal(1);
        Assert.Null(m.Revived(B, Pose(2)));
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.OutsideSealedRoom), m.Reconnect(B, Pose(2), hasFloor: true));
    }

    [Fact]
    public void A_seal_holds_while_every_player_is_dropped_and_ends_only_when_its_room_clears()
    {
        var m = Members(A, B);
        m.Report(A, In(0));
        m.Report(B, In(0));
        m.Seal(0);
        m.Dropped(A);
        m.Dropped(B);
        Assert.Equal(0, m.SealedRoom);
        Assert.Equal(0, m.PartyRoom());
        m.Unseal(1);
        Assert.Equal(0, m.SealedRoom);
        m.Unseal(0);
        Assert.Null(m.SealedRoom);
    }

    [Fact]
    public void A_second_room_cannot_seal_while_one_is_sealed()
    {
        var m = Members(A);
        m.Report(A, In(0));
        m.Seal(0);
        Assert.Empty(m.Seal(1));
        Assert.Equal(0, m.SealedRoom);
        Assert.Empty(m.Seal(7));
        Assert.Empty(m.Seal(-1));
    }

    // Own room and the party's room (assumption 5).

    [Fact]
    public void The_own_room_is_the_last_room_entered_and_a_corridor_keeps_it()
    {
        var m = Members(A);
        Assert.Null(m.OwnRoom(A));
        m.Report(A, In(0));
        Assert.Equal(0, m.OwnRoom(A));
        m.Report(A, CorridorAfter(0));
        Assert.Equal(0, m.OwnRoom(A));
        m.Report(A, In(1));
        m.Report(A, CorridorAfter(0));
        Assert.Equal(1, m.OwnRoom(A));
        // Walking back into an earlier room enters it.
        m.Report(A, In(0));
        Assert.Equal(0, m.OwnRoom(A));
    }

    [Fact]
    public void A_pose_in_two_overlapping_rooms_takes_the_one_entered_last()
    {
        var overlapping = new RoomPlace(new RoomBox(new Vector3(0, 0, 17), new Vector3(5, 3, 5), 0), Pose(18, PoseState.Idle));
        var m = new RoomMembership(Layout(Room(0), overlapping));
        m.Join(A, DungeonEntry);
        m.Report(A, Pose(10));
        Assert.Equal(0, m.OwnRoom(A));
        // Inside both now: room 1 is the one just entered.
        m.Report(A, Pose(14));
        Assert.Equal(1, m.OwnRoom(A));
        // Still inside both: nothing newly entered.
        m.Report(A, Pose(13));
        Assert.Equal(1, m.OwnRoom(A));
        // Entering both at once takes the furthest.
        m.Join(B, DungeonEntry);
        m.Report(B, Pose(14));
        Assert.Equal(1, m.OwnRoom(B));
    }

    [Fact]
    public void The_party_room_is_the_furthest_own_room_among_living_connected_players()
    {
        var m = Members(A, B, C);
        Assert.Null(m.PartyRoom());
        m.Report(A, In(0));
        m.Report(B, In(1));
        m.Report(B, CorridorAfter(1));
        m.Report(C, In(2));
        Assert.Equal(2, m.PartyRoom());
        m.Died(C);
        Assert.Equal(1, m.PartyRoom());
        m.Dropped(B);
        Assert.Equal(0, m.PartyRoom());
        Assert.Null(m.PartyRoom(without: A));
    }

    [Fact]
    public void The_party_room_is_the_sealed_room_while_one_is_sealed()
    {
        var m = Members(A);
        m.Report(A, In(1));
        m.Seal(1);
        Assert.Equal(1, m.PartyRoom(without: A));
    }

    // Reconnects (assumption 5).

    [Fact]
    public void A_reconnect_outside_the_sealed_room_is_at_its_entry()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, CorridorAfter(0));
        m.Dropped(B);
        Assert.Empty(m.Seal(1));
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.OutsideSealedRoom), m.Reconnect(B, CorridorAfter(0), hasFloor: true));
        Assert.True(m.CountedInside(B, 1));
    }

    [Fact]
    public void A_reconnect_inside_the_sealed_room_keeps_its_pose_unless_it_has_no_floor()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, Pose(32));
        m.Seal(1);
        m.Dropped(B);
        Assert.Null(m.Reconnect(B, Pose(32), hasFloor: true));
        m.Dropped(B);
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.NoFloor), m.Reconnect(B, Pose(32), hasFloor: false));
    }

    [Fact]
    public void A_reconnect_behind_the_party_room_is_at_the_party_rooms_entry()
    {
        // Corridor rooms (nothing sealed): the party moved on while the player was dropped.
        var m = Members(A, B);
        m.Report(A, In(0));
        m.Report(B, In(0));
        m.Dropped(B);
        m.Report(A, In(1));
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.PartyAhead), m.Reconnect(B, In(0), hasFloor: true));
        Assert.Equal(1, m.OwnRoom(B));
    }

    [Fact]
    public void A_reconnect_that_never_entered_a_room_goes_to_the_party_rooms_entry()
    {
        var m = Members(A, B);
        m.Dropped(B);
        m.Report(A, In(0));
        Assert.Equal(new RoomMove(B, EntryOf(0), 0, RoomMoveReason.PartyAhead), m.Reconnect(B, DungeonEntry, hasFloor: true));
    }

    [Fact]
    public void A_reconnect_ahead_of_the_party_keeps_its_pose_since_the_party_room_is_computed_without_it()
    {
        var m = Members(A, B);
        m.Report(A, In(0));
        m.Report(B, In(2));
        m.Dropped(B);
        Assert.Null(m.Reconnect(B, In(2), hasFloor: true));
        Assert.Equal(2, m.OwnRoom(B));
    }

    [Fact]
    public void A_reconnect_in_the_party_room_with_no_floor_is_at_its_entry()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, In(1));
        m.Dropped(B);
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.NoFloor), m.Reconnect(B, In(1), hasFloor: false));
    }

    [Fact]
    public void With_no_party_room_a_no_floor_reconnect_is_at_the_dungeons_entry_and_any_other_keeps_its_pose()
    {
        var m = Members(A, B);
        m.Report(B, Pose(2));
        m.Dropped(B);
        Assert.Equal(new RoomMove(B, DungeonEntry, null, RoomMoveReason.NoFloor), m.Reconnect(B, Pose(2), hasFloor: false));
        m.Dropped(B);
        Assert.Null(m.Reconnect(B, Pose(3), hasFloor: true));
    }

    [Fact]
    public void With_nobody_living_and_connected_and_no_seal_a_reconnect_keeps_its_pose()
    {
        // The other player is dead (revives left) in a room past the reconnecting one's.
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, In(0));
        m.Dropped(B);
        m.Died(A);
        Assert.Null(m.PartyRoom(without: B));
        Assert.Null(m.Reconnect(B, In(0), hasFloor: true));
    }

    [Fact]
    public void A_no_floor_reconnect_alone_in_a_room_goes_to_the_dungeons_entry_since_its_own_room_is_not_a_party_room()
    {
        var m = Members(A, B);
        m.Report(A, In(0));
        m.Report(B, In(1));
        m.Died(A);
        m.Dropped(B);
        Assert.Equal(new RoomMove(B, DungeonEntry, null, RoomMoveReason.NoFloor), m.Reconnect(B, In(1), hasFloor: false));
    }

    [Fact]
    public void A_dead_player_reconnects_dead_at_its_bodys_pose()
    {
        var m = Members(A, B);
        m.Report(A, In(1));
        m.Report(B, CorridorAfter(0));
        m.Died(B);
        m.Dropped(B);
        m.Seal(1);
        Assert.Null(m.Reconnect(B, CorridorAfter(0), hasFloor: false));
        Assert.False(m.Counts(B));
        // Connected again: its revive outside the sealed room is moved now.
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.OutsideSealedRoom), m.Revived(B, CorridorAfter(0)));
    }

    [Fact]
    public void Both_dropped_around_a_seal_the_one_outside_comes_back_at_the_entry_and_the_one_inside_keeps_its_pose()
    {
        // The bot drops outside R, the client enters R and R seals, then the client drops too: the run is paused, R stays sealed.
        var m = Members(A, B);
        m.Report(B, CorridorAfter(0));
        m.Dropped(B);
        m.Report(A, In(1));
        Assert.Empty(m.Seal(1));
        m.Dropped(A);
        Assert.Equal(1, m.SealedRoom);
        Assert.Equal(new RoomMove(B, EntryOf(1), 1, RoomMoveReason.OutsideSealedRoom), m.Reconnect(B, CorridorAfter(0), hasFloor: true));
        Assert.Null(m.Reconnect(A, In(1), hasFloor: true));
        Assert.Equal(1, m.SealedRoom);
    }

    [Fact]
    public void A_player_that_left_is_forgotten()
    {
        var m = Members(A, B);
        m.Report(A, In(2));
        m.Left(A);
        Assert.False(m.Knows(A));
        Assert.Null(m.PartyRoom());
    }

    [Fact]
    public void A_sealed_room_with_no_valid_bounds_moves_nobody_so_a_move_never_repeats()
    {
        var layout = DungeonLayout.Create([new RoomPlace(new RoomBox(Vector3.Zero, Vector3.Zero, 0), Pose(1))], DungeonEntry, out var problems);
        Assert.Single(problems);
        var m = new RoomMembership(layout);
        m.Join(A, Pose(1));
        Assert.Empty(m.Seal(0));
        Assert.Null(m.Report(A, Pose(1)));
    }
}
