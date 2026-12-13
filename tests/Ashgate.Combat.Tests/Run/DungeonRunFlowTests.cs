using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Run;

public class DungeonRunFlowTests
{
    /// <summary>The greybox dungeon: combat, combat, mid-boss, combat, final boss.</summary>
    private static DungeonRunFlow Greybox() => new(new DungeonRunData { RoomCount = 5, BossRooms = [2, 4] });

    private static DungeonRunFlow Started(List<RunEvent> events, long tick = 10)
    {
        var run = Greybox();
        run.PlayerPassedStart(playerLiving: true, tick, events);
        return run;
    }

    [Fact]
    public void A_new_run_has_not_started()
    {
        var run = Greybox();
        Assert.False(run.Started);
        Assert.False(run.Running);
        Assert.False(run.Ended);
        Assert.Equal(-1, run.StartTick);
        Assert.Equal(-1, run.EndTick);
    }

    [Fact]
    public void It_starts_once_on_the_first_living_player_at_the_start()
    {
        var events = new List<RunEvent>();
        var run = Greybox();
        run.PlayerPassedStart(playerLiving: true, 10, events);
        run.PlayerPassedStart(playerLiving: true, 11, events);
        Assert.Equal([new RunEvent(RunEventKind.Started, 10)], events);
        Assert.True(run.Running);
        Assert.Equal(10, run.StartTick);
    }

    [Fact]
    public void A_dead_player_at_the_start_does_not_start_it()
    {
        var events = new List<RunEvent>();
        var run = Greybox();
        run.PlayerPassedStart(playerLiving: false, 10, events);
        Assert.Empty(events);
        Assert.False(run.Started);
        run.PlayerPassedStart(playerLiving: true, 12, events);
        Assert.Equal([new RunEvent(RunEventKind.Started, 12)], events);
    }

    [Fact]
    public void Clearing_every_room_in_order_ends_it_once_on_the_final_clear()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        events.Clear();
        for (var room = 0; room < 4; room++)
        {
            run.RoomSealed(room, 100 + room * 10, events);
            run.RoomCleared(room, 105 + room * 10, events);
            Assert.False(run.Ended);
        }
        run.RoomSealed(4, 200, events);
        run.RoomCleared(4, 250, events);
        run.RoomCleared(4, 251, events);
        Assert.Equal(
            [
                new RunEvent(RunEventKind.EnteredBossRoom, 120, 2),
                new RunEvent(RunEventKind.EnteredBossRoom, 200, 4),
                new RunEvent(RunEventKind.Ended, 250, 4),
            ],
            events);
        Assert.True(run.Ended);
        Assert.False(run.Running);
        Assert.Equal(250, run.EndTick);
        Assert.Equal(5, run.RoomsCleared);
    }

    [Fact]
    public void Clearing_a_room_before_the_final_one_does_not_end_it()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        events.Clear();
        run.RoomCleared(3, 50, events);
        Assert.Empty(events);
        Assert.True(run.Running);
        Assert.True(run.IsCleared(3));
    }

    [Fact]
    public void Entering_a_boss_room_is_reported_once_and_only_for_boss_rooms()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        events.Clear();
        run.RoomSealed(0, 20, events);
        run.RoomSealed(1, 30, events);
        run.RoomSealed(2, 40, events);
        run.RoomSealed(2, 41, events);
        Assert.Equal([new RunEvent(RunEventKind.EnteredBossRoom, 40, 2)], events);
    }

    [Fact]
    public void Room_events_before_the_start_are_ignored()
    {
        var events = new List<RunEvent>();
        var run = Greybox();
        run.RoomSealed(2, 5, events);
        run.RoomCleared(4, 6, events);
        Assert.Empty(events);
        Assert.False(run.IsCleared(4));
        run.PlayerPassedStart(playerLiving: true, 10, events);
        run.RoomSealed(2, 20, events);
        run.RoomCleared(4, 30, events);
        Assert.Equal(
            [
                new RunEvent(RunEventKind.Started, 10),
                new RunEvent(RunEventKind.EnteredBossRoom, 20, 2),
                new RunEvent(RunEventKind.Ended, 30, 4),
            ],
            events);
    }

    [Fact]
    public void Room_events_after_the_end_are_ignored()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        run.RoomCleared(4, 50, events);
        events.Clear();
        run.RoomSealed(2, 60, events);
        run.RoomCleared(1, 61, events);
        run.PlayerPassedStart(playerLiving: true, 62, events);
        Assert.Empty(events);
        Assert.False(run.IsCleared(1));
    }

    [Fact]
    public void Rooms_outside_the_dungeon_are_ignored()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        events.Clear();
        run.RoomSealed(-1, 20, events);
        run.RoomSealed(5, 20, events);
        run.RoomCleared(-1, 21, events);
        run.RoomCleared(5, 21, events);
        Assert.Empty(events);
        Assert.Equal(0, run.RoomsCleared);
    }

    [Fact]
    public void A_one_room_dungeon_ends_on_that_room()
    {
        var events = new List<RunEvent>();
        var run = new DungeonRunFlow(new DungeonRunData { RoomCount = 1, BossRooms = [0] });
        run.PlayerPassedStart(true, 1, events);
        run.RoomSealed(0, 2, events);
        run.RoomCleared(0, 3, events);
        Assert.Equal(
            [
                new RunEvent(RunEventKind.Started, 1),
                new RunEvent(RunEventKind.EnteredBossRoom, 2, 0),
                new RunEvent(RunEventKind.Ended, 3, 0),
            ],
            events);
    }

    [Fact]
    public void Sanitizing_drops_bad_boss_rooms_and_reports_them()
    {
        var data = new DungeonRunData { RoomCount = 3, BossRooms = [1, 3, -1, 1] }.Sanitized(out var problems);
        Assert.Equal([1], data.BossRooms);
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("boss room 3"));
        Assert.Contains(problems, p => p.Contains("boss room -1"));
        Assert.Contains(problems, p => p.Contains("listed twice"));
    }

    [Fact]
    public void Sanitizing_reports_a_dungeon_with_no_rooms_and_its_run_never_ends()
    {
        var data = new DungeonRunData { RoomCount = 0, BossRooms = [0] }.Sanitized(out var problems);
        Assert.Equal(0, data.RoomCount);
        Assert.Empty(data.BossRooms);
        Assert.Equal(2, problems.Count);
        var events = new List<RunEvent>();
        var run = new DungeonRunFlow(new DungeonRunData { RoomCount = -2 });
        run.PlayerPassedStart(true, 1, events);
        run.RoomCleared(0, 2, events);
        run.RoomCleared(-1, 2, events);
        Assert.Equal([new RunEvent(RunEventKind.Started, 1)], events);
    }

    [Fact]
    public void Clean_data_has_no_problems()
    {
        new DungeonRunData { RoomCount = 5, BossRooms = [2, 4] }.Sanitized(out var problems);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_failure_ends_the_run_once_as_failed()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        events.Clear();
        run.RunFailed(300, events);
        run.RunFailed(301, events);
        Assert.Equal([new RunEvent(RunEventKind.Failed, 300)], events);
        Assert.True(run.Ended);
        Assert.True(run.Failed);
        Assert.False(run.Running);
        Assert.Equal(300, run.EndTick);
    }

    [Fact]
    public void A_failure_is_final_so_a_later_final_clear_does_not_end_it_again()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        run.RoomSealed(4, 200, events);
        events.Clear();
        run.RunFailed(300, events);
        run.RoomSealed(2, 310, events);
        run.RoomCleared(4, 320, events);
        Assert.Equal([new RunEvent(RunEventKind.Failed, 300)], events);
        Assert.False(run.IsCleared(4));
        Assert.Equal(300, run.EndTick);
    }

    [Fact]
    public void A_failure_before_the_start_or_after_the_clear_is_ignored()
    {
        var events = new List<RunEvent>();
        var run = Greybox();
        run.RunFailed(5, events);
        Assert.Empty(events);
        Assert.False(run.Ended);
        run.PlayerPassedStart(true, 10, events);
        run.RoomCleared(4, 100, events);
        run.RunFailed(100, events);
        Assert.Equal([new RunEvent(RunEventKind.Started, 10), new RunEvent(RunEventKind.Ended, 100, 4)], events);
        Assert.False(run.Failed);
        Assert.Equal(100, run.EndTick);
    }

    [Fact]
    public void A_cleared_run_is_not_failed()
    {
        var events = new List<RunEvent>();
        var run = Started(events);
        run.RoomCleared(4, 100, events);
        Assert.True(run.Ended);
        Assert.False(run.Failed);
    }

    [Fact]
    public void The_flow_uses_sanitized_data()
    {
        var run = new DungeonRunFlow(new DungeonRunData { RoomCount = 2, BossRooms = [7, 1] });
        Assert.Equal([1], run.Data.BossRooms);
        Assert.True(run.IsBossRoom(1));
        Assert.False(run.IsBossRoom(7));
    }
}
