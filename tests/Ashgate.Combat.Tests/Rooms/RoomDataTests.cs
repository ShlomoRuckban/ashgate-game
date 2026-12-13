using Ashgate.Combat.Rooms;

namespace Ashgate.Combat.Tests.Rooms;

public class RoomDataTests
{
    private static readonly HashSet<string> Kinds = ["grunt", "ranged", "heavy"];
    private static readonly HashSet<string> Points = ["a", "b", "c"];

    private static WaveSpawn S(string kind, string point) => new(kind, point);

    private static WaveData Wave(int delay, params WaveSpawn[] spawns) => new() { DelayTicks = delay, Spawns = spawns };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sanitizing_keeps_whether_the_exit_opens_on_clear(bool opens)
    {
        var data = new RoomData { Waves = [Wave(0, S("grunt", "a"))], ExitOpensOnClear = opens };
        Assert.Equal(opens, data.Sanitized(Kinds, Points, out _).ExitOpensOnClear);
        var dropped = new RoomData { Waves = [Wave(0, S("dragon", "a"))], ExitOpensOnClear = opens }.Sanitized(Kinds, Points, out _);
        Assert.True(dropped.AllWavesDropped);
        Assert.Equal(opens, dropped.ExitOpensOnClear);
    }

    [Fact]
    public void Valid_data_is_kept_with_no_problems()
    {
        var data = new RoomData { Waves = [Wave(0, S("grunt", "a"), S("heavy", "b")), Wave(30, S("ranged", "c"))] };

        var clean = data.Sanitized(Kinds, Points, out var problems);

        Assert.Empty(problems);
        Assert.Equal(2, clean.Waves.Count);
        Assert.Equal(data.Waves[0].Spawns, clean.Waves[0].Spawns);
        Assert.Equal(30, clean.Waves[1].DelayTicks);
    }

    [Fact]
    public void An_unknown_kind_is_reported_and_skipped()
    {
        var data = new RoomData { Waves = [Wave(0, S("grunt", "a"), S("dragon", "b"))] };

        var clean = data.Sanitized(Kinds, Points, out var problems);

        Assert.Equal([new WaveSpawn("grunt", "a")], clean.Waves[0].Spawns);
        Assert.Contains("unknown enemy kind 'dragon'", Assert.Single(problems));
    }

    [Fact]
    public void A_missing_spawn_point_is_reported_and_skipped()
    {
        var data = new RoomData { Waves = [Wave(0, S("grunt", "z"), S("grunt", "a"))] };

        var clean = data.Sanitized(Kinds, Points, out var problems);

        Assert.Equal([new WaveSpawn("grunt", "a")], clean.Waves[0].Spawns);
        Assert.Contains("missing spawn point 'z'", Assert.Single(problems));
    }

    [Fact]
    public void Missing_values_are_reported_and_skipped()
    {
        var data = new RoomData
        {
            Waves =
            [
                Wave(0, S("", "a"), S("grunt", ""), null!, S("grunt", "b")),
                null!,
                new WaveData { Spawns = null! },
            ],
        };

        var clean = data.Sanitized(Kinds, Points, out var problems);

        Assert.Equal([new WaveSpawn("grunt", "b")], Assert.Single(clean.Waves).Spawns);
        Assert.Equal(5, problems.Count);
    }

    [Fact]
    public void A_wave_left_empty_is_dropped_so_it_does_not_stall_the_room()
    {
        var data = new RoomData
        {
            Waves = [Wave(0, S("grunt", "a")), Wave(0, S("dragon", "a"), S("grunt", "z")), Wave(0, S("grunt", "b"))],
        };

        var clean = data.Sanitized(Kinds, Points, out var problems);

        Assert.Equal(2, clean.Waves.Count);
        Assert.Contains(problems, p => p.Contains("wave 1 has no valid spawns"));

        var room = new RoomFlow(clean);
        var events = new List<RoomEvent>();
        room.PlayerOnEntryTrigger(playerLiving: true, 0, events);
        room.EntryGateClosed(livingPlayerInside: true, 0, events);
        foreach (var id in room.AliveEnemies.ToList()) room.EnemyDied(id, 5, events);
        foreach (var id in room.AliveEnemies.ToList()) room.EnemyDied(id, 9, events);
        Assert.Equal(RoomPhase.Cleared, room.Phase);
        Assert.Equal(
            [RoomEventKind.SealStarted, RoomEventKind.Sealed, RoomEventKind.WaveStarted, RoomEventKind.WaveStarted, RoomEventKind.Cleared],
            events.Select(e => e.Kind));
    }

    [Fact]
    public void A_duplicate_spawn_point_in_one_wave_is_reported_and_skipped()
    {
        var data = new RoomData { Waves = [Wave(0, S("grunt", "a"), S("heavy", "a"), S("grunt", "b")), Wave(0, S("grunt", "a"))] };

        var clean = data.Sanitized(Kinds, Points, out var problems);

        Assert.Equal([S("grunt", "a"), S("grunt", "b")], clean.Waves[0].Spawns);
        Assert.Equal([S("grunt", "a")], clean.Waves[1].Spawns);
        Assert.Contains("spawn point 'a' is already used", Assert.Single(problems));
    }

    [Fact]
    public void A_room_whose_waves_are_all_dropped_is_marked_so_it_seals_and_clears_with_a_problem_line()
    {
        var data = new RoomData { Waves = [Wave(0, S("dragon", "a"))] };

        var clean = data.Sanitized(Kinds, Points, out var problems);

        Assert.Empty(clean.Waves);
        Assert.True(clean.AllWavesDropped);
        Assert.Contains(problems, p => p.Contains("seals and clears"));
        Assert.False(new RoomFlow(clean).IsCorridor);

        var again = clean.Sanitized(Kinds, Points, out var againProblems);
        Assert.True(again.AllWavesDropped);
        Assert.Empty(againProblems);
    }

    [Fact]
    public void Missing_waves_mean_a_corridor()
    {
        var clean = new RoomData { Waves = null! }.Sanitized(Kinds, Points, out var problems);

        Assert.Empty(clean.Waves);
        Assert.False(clean.AllWavesDropped);
        Assert.Single(problems);
    }

    [Fact]
    public void No_waves_is_a_corridor_with_no_problems()
    {
        var clean = new RoomData().Sanitized(Kinds, Points, out var problems);

        Assert.Empty(clean.Waves);
        Assert.False(clean.AllWavesDropped);
        Assert.True(new RoomFlow(clean).IsCorridor);
        Assert.Empty(problems);
    }

    [Fact]
    public void Missing_kind_or_spawn_point_sets_are_rejected()
    {
        var data = new RoomData { Waves = [Wave(0, S("grunt", "a"))] };

        Assert.Throws<ArgumentNullException>(() => data.Sanitized(null!, Points, out _));
        Assert.Throws<ArgumentNullException>(() => data.Sanitized(Kinds, null!, out _));
    }

    [Fact]
    public void The_longest_delay_is_five_seconds()
    {
        Assert.Equal(300, RoomData.MaxDelayTicks);
    }

    [Theory]
    [InlineData(-1, 0, true)]
    [InlineData(0, 0, false)]
    [InlineData(RoomData.MaxDelayTicks, RoomData.MaxDelayTicks, false)]
    [InlineData(RoomData.MaxDelayTicks + 1, RoomData.MaxDelayTicks, true)]
    [InlineData(int.MaxValue, RoomData.MaxDelayTicks, true)]
    public void A_delay_out_of_range_is_clamped(int delay, int expected, bool reported)
    {
        var clean = new RoomData { Waves = [Wave(delay, S("grunt", "a"))] }.Sanitized(Kinds, Points, out var problems);

        Assert.Equal(expected, clean.Waves[0].DelayTicks);
        Assert.Equal(reported, problems.Any(p => p.Contains(nameof(WaveData.DelayTicks))));
    }
}
