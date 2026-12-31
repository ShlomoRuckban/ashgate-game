using Ashgate.Combat.Damage;
using Ashgate.Online.Hits;

namespace Ashgate.Online.Tests.Hits;

public class TargetHistoryTests
{
    private static readonly EnemyRef Grunt = new(2, 7);

    [Fact]
    public void A_tick_reads_the_newest_entry_at_or_before_it()
    {
        var history = new TargetHistory(60);
        history.Record(Grunt, 100, TargetPosture.Upright, 1, 0, 0);
        history.Record(Grunt, 104, TargetPosture.Downed, 2, 0, 0);
        Assert.Equal(TargetPosture.Upright, history.At(Grunt, 103)!.Value.Posture);
        Assert.Equal(TargetPosture.Downed, history.At(Grunt, 104)!.Value.Posture);
        Assert.Equal(2, history.At(Grunt, 500)!.Value.X);
    }

    [Fact]
    public void A_tick_before_the_first_entry_or_an_unknown_enemy_reads_nothing()
    {
        var history = new TargetHistory(60);
        history.Record(Grunt, 100, TargetPosture.Spawning, 0, 0, 0);
        Assert.Null(history.At(Grunt, 99));
        Assert.Null(history.At(new EnemyRef(2, 8), 100));
    }

    [Fact]
    public void A_later_record_of_the_same_tick_replaces_it_and_an_older_one_is_ignored()
    {
        var history = new TargetHistory(60);
        history.Record(Grunt, 100, TargetPosture.Upright, 1, 0, 0);
        history.Record(Grunt, 100, TargetPosture.Downed, 1, 0, 0);
        Assert.False(history.Record(Grunt, 99, TargetPosture.Dead, 1, 0, 0));
        Assert.Equal(TargetPosture.Downed, history.At(Grunt, 100)!.Value.Posture);
        Assert.Null(history.At(Grunt, 99));
    }

    [Fact]
    public void Old_entries_are_dropped_past_the_capacity_but_every_tick_inside_it_still_reads_a_state()
    {
        var history = new TargetHistory(10);
        history.Record(Grunt, 100, TargetPosture.Upright, 0, 0, 0);
        history.Record(Grunt, 105, TargetPosture.Downed, 0, 0, 0);
        history.Record(Grunt, 130, TargetPosture.GettingUp, 0, 0, 0);
        // 120 is inside the capacity: it still reads the downed entry, which is kept as the base.
        Assert.Equal(TargetPosture.Downed, history.At(Grunt, 120)!.Value.Posture);
        Assert.Null(history.At(Grunt, 100));
    }

    [Fact]
    public void A_removed_enemy_reads_nothing()
    {
        var history = new TargetHistory(60);
        history.Record(Grunt, 100, TargetPosture.Upright, 0, 0, 0);
        history.Remove(Grunt);
        Assert.Null(history.At(Grunt, 100));
        Assert.Equal(0, history.Count);
    }
}
