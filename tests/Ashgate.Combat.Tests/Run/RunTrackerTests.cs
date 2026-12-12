using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Run;

public class RunTrackerTests
{
    private const ulong P1 = 1;
    private const ulong P2 = 2;
    private const ulong Stranger = 9;
    private const long Start = 500;

    private static readonly GradeTuning Tuning = new()
    {
        ClearTimeTicks = new GradeLimits(1000, 2000, 3000, 4000),
        MaxCombo = new GradeLimits(50, 30, 20, 10),
        DamageTaken = new GradeLimits(0.5, 1.0, 2.0, 3.0),
        RevivesUsed = new GradeLimits(0, 1, 2, 3),
    };

    private static RunTracker Solo() => new(Start, [P1]);

    private static RunTracker Duo() => new(Start, [P1, P2]);

    [Fact]
    public void A_new_run_is_running_with_zero_counts()
    {
        var run = Duo();
        Assert.Equal(RunOutcome.Running, run.Outcome);
        Assert.Equal(-1, run.EndTick);
        Assert.Equal([P1, P2], run.Players.Select(p => p.PlayerId));
        foreach (var p in run.Players)
        {
            Assert.Equal(0, p.MaxCombo);
            Assert.Equal(0, p.DamageTaken);
            Assert.Equal(0, p.RevivesUsed);
            Assert.False(p.IsOut);
            Assert.Equal(-1, p.OutTick);
        }
    }

    [Fact]
    public void A_run_needs_distinct_players()
    {
        Assert.Throws<ArgumentException>(() => new RunTracker(0, []));
        Assert.Throws<ArgumentException>(() => new RunTracker(0, [P1, P1]));
    }

    [Fact]
    public void Clear_time_counts_world_ticks_from_the_start()
    {
        var run = Solo();
        Assert.Equal(0, run.ClearTimeTicks(Start));
        Assert.Equal(0, run.ClearTimeTicks(Start - 10));
        Assert.Equal(1234, run.ClearTimeTicks(Start + 1234));
    }

    [Fact]
    public void Damage_adds_up_as_a_fraction_of_max_hp_at_the_time_of_each_hit()
    {
        var run = Solo();
        Assert.True(run.RecordDamage(P1, 50, 200, Start + 1));
        Assert.True(run.RecordDamage(P1, 150, 200, Start + 2));
        // Max HP went up (later gear): the same amount is a smaller part of the bar.
        Assert.True(run.RecordDamage(P1, 100, 400, Start + 3));
        Assert.Equal(1.25, run.StatsOf(P1)!.DamageTaken, 9);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-5, 100)]
    [InlineData(double.NaN, 100)]
    [InlineData(double.PositiveInfinity, 100)]
    [InlineData(10, 0)]
    [InlineData(10, -100)]
    [InlineData(10, double.NaN)]
    public void Damage_with_a_bad_amount_or_max_hp_is_ignored(double amount, double maxHp)
    {
        var run = Solo();
        Assert.False(run.RecordDamage(P1, amount, maxHp, Start + 1));
        Assert.Equal(0, run.StatsOf(P1)!.DamageTaken);
    }

    [Fact]
    public void Max_combo_keeps_the_highest_reported()
    {
        var run = Solo();
        Assert.True(run.RecordMaxCombo(P1, 12, Start + 1));
        Assert.False(run.RecordMaxCombo(P1, 5, Start + 2));
        Assert.False(run.RecordMaxCombo(P1, -1, Start + 3));
        Assert.True(run.RecordMaxCombo(P1, 30, Start + 4));
        Assert.Equal(30, run.StatsOf(P1)!.MaxCombo);
    }

    [Fact]
    public void Revives_count_until_the_player_is_out()
    {
        var run = Duo();
        Assert.True(run.RecordRevive(P1, Start + 1));
        Assert.True(run.RecordRevive(P1, Start + 2));
        Assert.True(run.RecordOut(P1, Start + 3));
        Assert.False(run.RecordRevive(P1, Start + 4));
        Assert.False(run.RecordOut(P1, Start + 5));
        var s = run.StatsOf(P1)!;
        Assert.Equal(2, s.RevivesUsed);
        Assert.True(s.IsOut);
        Assert.Equal(Start + 3, s.OutTick);
    }

    [Fact]
    public void Events_for_unknown_players_or_before_the_start_are_ignored()
    {
        var run = Solo();
        Assert.False(run.RecordDamage(Stranger, 10, 100, Start + 1));
        Assert.False(run.RecordRevive(Stranger, Start + 1));
        Assert.False(run.RecordOut(Stranger, Start + 1));
        Assert.False(run.RecordMaxCombo(Stranger, 3, Start + 1));
        Assert.Null(run.StatsOf(Stranger));
        Assert.Null(run.LiveGrade(Stranger, Start + 1, Tuning));

        Assert.False(run.RecordDamage(P1, 10, 100, Start - 1));
        Assert.False(run.RecordRevive(P1, Start - 1));
        Assert.False(run.RecordCleared(Start - 1));
        Assert.Equal(RunOutcome.Running, run.Outcome);
    }

    [Fact]
    public void Two_players_get_separate_grades_from_their_own_stats()
    {
        var run = Duo();
        run.RecordMaxCombo(P1, 55, Start + 10);
        run.RecordMaxCombo(P2, 12, Start + 10);
        run.RecordDamage(P2, 250, 100, Start + 20);
        run.RecordRevive(P2, Start + 30);
        run.RecordRevive(P2, Start + 40);
        Assert.True(run.RecordCleared(Start + 900));

        var g1 = run.FinalGrade(P1, Tuning)!;
        var g2 = run.FinalGrade(P2, Tuning)!;
        // P1: S time, S combo, S damage, S revives.
        Assert.Equal(Grade.S, g1.Overall);
        Assert.Equal(new GradeInput(900, 55, 0, 0), g1.Values);
        // P2: S time, C combo, C damage, B revives: sum 8, B.
        Assert.Equal((Grade.S, Grade.C, Grade.C, Grade.B), (g2.ClearTime, g2.MaxCombo, g2.DamageTaken, g2.RevivesUsed));
        Assert.Equal(Grade.B, g2.Overall);
        Assert.Equal(900, g2.Values.ClearTimeTicks);
    }

    [Fact]
    public void With_one_player_out_and_one_living_the_run_goes_on_and_with_both_out_it_fails()
    {
        var run = Duo();
        Assert.True(run.RecordOut(P1, Start + 100));
        Assert.Equal(RunOutcome.Running, run.Outcome);
        Assert.True(run.RecordOut(P2, Start + 200));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        Assert.Equal(Start + 200, run.EndTick);
        Assert.Null(run.FinalGrade(P1, Tuning));
        Assert.Null(run.FinalGrade(P2, Tuning));
    }

    [Fact]
    public void Solo_the_run_fails_when_the_player_goes_out()
    {
        var run = Solo();
        for (var i = 1; i <= 3; i++) run.RecordRevive(P1, Start + i);
        Assert.True(run.RecordOut(P1, Start + 50));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_clear_and_the_last_player_going_out_on_the_same_tick_count_as_a_clear(bool outFirst)
    {
        var run = Duo();
        run.RecordOut(P1, Start + 100);
        const long tick = Start + 700;
        if (outFirst)
        {
            Assert.True(run.RecordOut(P2, tick));
            Assert.Equal(RunOutcome.Failed, run.Outcome);
            Assert.True(run.RecordCleared(tick));
        }
        else
        {
            Assert.True(run.RecordCleared(tick));
            Assert.True(run.RecordOut(P2, tick));
        }
        Assert.Equal(RunOutcome.Cleared, run.Outcome);
        Assert.Equal(tick, run.EndTick);
        Assert.Equal(700, run.FinalGrade(P2, Tuning)!.Values.ClearTimeTicks);
    }

    [Fact]
    public void A_clear_after_the_failure_tick_does_not_count()
    {
        var run = Solo();
        run.RecordOut(P1, Start + 100);
        Assert.False(run.RecordCleared(Start + 101));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        Assert.Equal(Start + 100, run.EndTick);
    }

    [Fact]
    public void Once_cleared_later_events_and_a_second_clear_change_nothing()
    {
        var run = Solo();
        run.RecordDamage(P1, 10, 100, Start + 5);
        Assert.True(run.RecordCleared(Start + 800));
        Assert.False(run.RecordCleared(Start + 900));
        Assert.False(run.RecordDamage(P1, 90, 100, Start + 801));
        Assert.False(run.RecordRevive(P1, Start + 801));
        Assert.False(run.RecordMaxCombo(P1, 99, Start + 801));
        Assert.False(run.RecordOut(P1, Start + 801));
        Assert.Equal(Start + 800, run.EndTick);
        Assert.Equal(0.1, run.StatsOf(P1)!.DamageTaken, 9);
        Assert.Equal(800, run.ClearTimeTicks(Start + 5000));
    }

    [Fact]
    public void The_live_grade_gets_worse_as_time_passes()
    {
        var run = Solo();
        run.RecordMaxCombo(P1, 55, Start + 1);
        var previous = Grade.S;
        var overallSeen = new List<Grade>();
        for (long t = 0; t <= 5000; t += 50)
        {
            var live = run.LiveGrade(P1, Start + t, Tuning)!;
            Assert.True(live.ClearTime <= previous, $"clear-time grade rose at {t}");
            previous = live.ClearTime;
            overallSeen.Add(live.Overall);
        }
        Assert.Equal(Grade.D, previous);
        // Overall falls from S to A once the clear time drops two grades (sum 14, a half rounds down).
        Assert.Equal(Grade.S, overallSeen[0]);
        Assert.Equal(Grade.A, overallSeen[^1]);
        for (var i = 1; i < overallSeen.Count; i++) Assert.True(overallSeen[i] <= overallSeen[i - 1]);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1001)]
    [InlineData(2500)]
    [InlineData(4001)]
    public void The_live_grade_matches_the_final_grade_when_the_run_ends_on_that_tick(long elapsed)
    {
        var run = Solo();
        run.RecordMaxCombo(P1, 25, Start + 3);
        run.RecordDamage(P1, 120, 100, Start + 4);
        run.RecordRevive(P1, Start + 5);
        var live = run.LiveGrade(P1, Start + elapsed, Tuning);
        run.RecordCleared(Start + elapsed);
        var final = run.FinalGrade(P1, Tuning);
        Assert.Equal(live, final);
        // After the end, the live grade stays frozen at the end tick.
        Assert.Equal(final, run.LiveGrade(P1, Start + elapsed + 10_000, Tuning));
    }

    [Fact]
    public void The_live_grade_changes_when_damage_is_taken()
    {
        var run = Solo();
        var before = run.LiveGrade(P1, Start + 10, Tuning)!;
        run.RecordDamage(P1, 150, 100, Start + 10);
        var after = run.LiveGrade(P1, Start + 10, Tuning)!;
        Assert.Equal(Grade.S, before.DamageTaken);
        Assert.Equal(Grade.B, after.DamageTaken);
    }

    [Fact]
    public void No_final_grade_while_the_run_is_running()
    {
        var run = Solo();
        Assert.Null(run.FinalGrade(P1, Tuning));
    }
}
