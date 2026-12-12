using Ashgate.Combat.Rooms;

namespace Ashgate.Combat.Tests.Rooms;

public class RoomFlowTests
{
    private static WaveData Wave(int delay = 0, params string[] points) =>
        new() { DelayTicks = delay, Spawns = points.Select(p => new WaveSpawn("grunt", p)).ToList() };

    private static RoomFlow Room(params WaveData[] waves) => new(new RoomData { Waves = waves });

    private static RoomFlow Sealed(List<RoomEvent> events, params WaveData[] waves)
    {
        var room = Room(waves);
        Assert.True(room.EntryTriggerCrossed(playerLiving: true, 0, events));
        return room;
    }

    private static void KillAll(RoomFlow room, long tick, List<RoomEvent> events)
    {
        foreach (var id in room.AliveEnemies.ToList()) room.EnemyDied(id, tick, events);
    }

    [Fact]
    public void A_new_room_is_open_with_the_exit_closed()
    {
        var room = Room(Wave(0, "a"));
        Assert.Equal(RoomPhase.Open, room.Phase);
        Assert.True(room.EntryGateOpen);
        Assert.False(room.ExitGateOpen);
        Assert.Equal(-1, room.WaveIndex);
    }

    [Fact]
    public void A_living_player_on_the_trigger_seals_it_and_starts_the_first_wave()
    {
        var room = Room(Wave(0, "a", "b"));
        var events = new List<RoomEvent>();

        Assert.True(room.EntryTriggerCrossed(playerLiving: true, 5, events));

        Assert.Equal(RoomPhase.Sealed, room.Phase);
        Assert.False(room.EntryGateOpen);
        Assert.False(room.ExitGateOpen);
        Assert.Equal([RoomEventKind.Sealed, RoomEventKind.WaveStarted], events.Select(e => e.Kind));
        Assert.All(events, e => Assert.Equal(5, e.Tick));
        Assert.Equal(0, events[1].WaveIndex);
        Assert.Equal(["a", "b"], events[1].Spawns.Select(s => s.SpawnPointId));
        Assert.Equal(2, room.AliveEnemies.Count);
    }

    [Fact]
    public void A_player_who_is_out_does_not_seal_it()
    {
        var room = Room(Wave(0, "a"));
        var events = new List<RoomEvent>();

        Assert.False(room.EntryTriggerCrossed(playerLiving: false, 5, events));

        Assert.Equal(RoomPhase.Open, room.Phase);
        Assert.Empty(events);
        Assert.True(room.EntryTriggerCrossed(playerLiving: true, 9, events));
        Assert.Equal(9, events[0].Tick);
    }

    [Fact]
    public void It_seals_only_once()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a"), Wave(0, "b"));
        events.Clear();

        Assert.False(room.EntryTriggerCrossed(playerLiving: true, 3, events));
        KillAll(room, 4, events);
        events.Clear();
        Assert.False(room.EntryTriggerCrossed(playerLiving: true, 5, events));
        KillAll(room, 6, events);
        events.Clear();
        Assert.False(room.EntryTriggerCrossed(playerLiving: true, 7, events));

        Assert.Empty(events);
        Assert.Equal(RoomPhase.Cleared, room.Phase);
    }

    [Fact]
    public void Waves_run_in_order_each_after_every_enemy_of_the_one_before_died()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a", "b"), Wave(0, "c"), Wave(0, "d", "e", "f"));
        var first = events[1].Spawns;
        events.Clear();

        Assert.True(room.EnemyDied(first[0].EnemyId, 10, events));
        Assert.Empty(events);
        Assert.Equal(0, room.WaveIndex);

        Assert.True(room.EnemyDied(first[1].EnemyId, 12, events));
        var started = Assert.Single(events);
        Assert.Equal(RoomEventKind.WaveStarted, started.Kind);
        Assert.Equal(1, started.WaveIndex);
        Assert.Equal(12, started.Tick);
        Assert.Equal(["c"], started.Spawns.Select(s => s.SpawnPointId));

        events.Clear();
        KillAll(room, 20, events);
        Assert.Equal(2, Assert.Single(events).WaveIndex);
        Assert.Equal(3, room.AliveEnemies.Count);
        Assert.Equal(RoomPhase.Sealed, room.Phase);
    }

    [Fact]
    public void It_is_cleared_on_the_tick_the_last_enemy_of_the_last_wave_dies()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a"), Wave(0, "b", "c"));
        KillAll(room, 10, events);
        var last = room.AliveEnemies.ToList();
        events.Clear();

        room.EnemyDied(last[0], 30, events);
        Assert.Empty(events);
        room.EnemyDied(last[1], 31, events);

        var cleared = Assert.Single(events);
        Assert.Equal(RoomEventKind.Cleared, cleared.Kind);
        Assert.Equal(31, cleared.Tick);
        Assert.Equal(RoomPhase.Cleared, room.Phase);
        Assert.True(room.EntryGateOpen);
        Assert.True(room.ExitGateOpen);
    }

    [Fact]
    public void A_room_with_no_waves_is_a_corridor_and_never_seals()
    {
        var room = Room();
        var events = new List<RoomEvent>();

        Assert.False(room.EntryTriggerCrossed(playerLiving: true, 1, events));
        room.Update(2, events);

        Assert.True(room.IsCorridor);
        Assert.Equal(RoomPhase.Open, room.Phase);
        Assert.True(room.EntryGateOpen);
        Assert.True(room.ExitGateOpen);
        Assert.Empty(events);
    }

    [Fact]
    public void An_enemy_that_dies_while_spawning_in_still_counts_as_dead()
    {
        // Spawn-in lasts 45 ticks in the game; the room counts a death whatever state the enemy is in.
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a"), Wave(0, "b"));
        var id = events[1].Spawns[0].EnemyId;
        events.Clear();

        Assert.True(room.EnemyDied(id, 1, events));

        Assert.Equal(1, Assert.Single(events).WaveIndex);
    }

    [Fact]
    public void Two_enemies_dying_on_the_same_tick_start_the_next_wave_once()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a", "b"), Wave(0, "c"), Wave(0, "d"));
        var ids = events[1].Spawns.Select(s => s.EnemyId).ToList();
        events.Clear();

        room.EnemyDied(ids[0], 40, events);
        room.EnemyDied(ids[1], 40, events);
        room.EnemyDied(ids[1], 40, events);
        room.Update(40, events);

        var started = Assert.Single(events);
        Assert.Equal(1, started.WaveIndex);
        Assert.Equal(1, room.WaveIndex);
    }

    [Fact]
    public void Two_enemies_dying_on_the_same_tick_start_a_delayed_wave_once()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a", "b"), Wave(10, "c"), Wave(0, "d"));
        var ids = events[1].Spawns.Select(s => s.EnemyId).ToList();
        events.Clear();

        room.EnemyDied(ids[0], 40, events);
        room.EnemyDied(ids[1], 40, events);
        for (var t = 40L; t <= 60; t++) room.Update(t, events);

        var started = Assert.Single(events);
        Assert.Equal(1, started.WaveIndex);
        Assert.Equal(50, started.Tick);
    }

    [Fact]
    public void A_wave_delay_counts_from_the_seal_or_the_last_death()
    {
        var events = new List<RoomEvent>();
        var room = Room(Wave(30, "a"), Wave(20, "b"));
        room.EntryTriggerCrossed(playerLiving: true, 100, events);
        Assert.Equal([RoomEventKind.Sealed], events.Select(e => e.Kind));
        Assert.True(room.WaveDue);

        room.Update(129, events);
        Assert.Single(events);
        room.Update(130, events);
        Assert.Equal(130, events[1].Tick);
        Assert.Equal(0, events[1].WaveIndex);

        events.Clear();
        KillAll(room, 200, events);
        room.Update(219, events);
        Assert.Empty(events);
        room.Update(220, events);
        Assert.Equal(1, Assert.Single(events).WaveIndex);
    }

    [Fact]
    public void Unknown_and_repeated_death_reports_are_ignored()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a", "b"), Wave(0, "c"));
        var id = events[1].Spawns[0].EnemyId;
        events.Clear();

        Assert.False(room.EnemyDied(999, 5, events));
        Assert.True(room.EnemyDied(id, 5, events));
        Assert.False(room.EnemyDied(id, 6, events));

        Assert.Empty(events);
        Assert.Single(room.AliveEnemies);
    }

    [Fact]
    public void Every_spawned_enemy_gets_its_own_id()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a", "b"), Wave(0, "a", "b"));
        KillAll(room, 3, events);

        var ids = events.SelectMany(e => e.Spawns).Select(s => s.EnemyId).ToList();
        Assert.Equal(4, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void An_empty_wave_in_unsanitized_data_does_not_stall_the_room()
    {
        var events = new List<RoomEvent>();
        var room = Sealed(events, Wave(0, "a"), Wave(0), Wave(0, "b"));
        events.Clear();

        KillAll(room, 10, events);

        Assert.Equal([1, 2], events.Select(e => e.WaveIndex));
        Assert.Equal(2, room.WaveIndex);
        Assert.Single(room.AliveEnemies);
    }
}
