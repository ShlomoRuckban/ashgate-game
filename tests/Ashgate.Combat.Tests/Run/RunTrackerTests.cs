using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Run;

public class RunTrackerTests
{
    private const ulong P1 = 1;
    private const ulong P2 = 2;
    private const ulong Stranger = 9;
    private const long Start = 500;
    private const int Revives = 3;

    private static readonly GradeTuning Tuning = new()
    {
        ClearTimeTicks = new GradeLimits(1000, 2000, 3000, 4000),
        MaxCombo = new GradeLimits(50, 30, 20, 10),
        DamageTaken = new GradeLimits(0.5, 1.0, 2.0, 3.0),
        RevivesUsed = new GradeLimits(0, 1, 2, 3),
    };

    private static RunTracker Solo(int revives = Revives) => new(Start, [P1], revives);

    private static RunTracker Duo(int revives = Revives) => new(Start, [P1, P2], revives);

    /// <summary>Dies and revives <paramref name="count"/> times from <paramref name="tick"/> on; returns the next free tick.</summary>
    private static long DieAndRevive(RunTracker run, ulong player, int count, long tick)
    {
        for (var i = 0; i < count; i++)
        {
            Assert.True(run.RecordDied(player, tick++));
            Assert.True(run.RecordRevive(player, tick++));
        }
        return tick;
    }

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
            Assert.Equal(Revives, p.RevivesLeft);
            Assert.False(p.IsDead);
            Assert.False(p.IsOut);
            Assert.Equal(-1, p.OutTick);
        }
    }

    [Fact]
    public void A_run_needs_distinct_players_and_a_revive_count_of_zero_or_more()
    {
        Assert.Throws<ArgumentException>(() => new RunTracker(0, [], Revives));
        Assert.Throws<ArgumentException>(() => new RunTracker(0, [P1, P1], Revives));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RunTracker(0, [P1], -1));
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

    [Fact]
    public void Fifty_hits_of_one_hundredth_of_the_bar_grade_s_at_a_half_bar_limit()
    {
        var run = Solo();
        for (var i = 1; i <= 50; i++) run.RecordDamage(P1, 1, 100, Start + i);
        // The sum is a hair above 0.5 in floating point.
        Assert.NotEqual(0.5, run.StatsOf(P1)!.DamageTaken);
        Assert.Equal(Grade.S, run.LiveGrade(P1, Start + 60, Tuning)!.DamageTaken);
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
    public void Combo_reports_on_or_before_the_start_tick_are_ignored()
    {
        var run = Solo();
        // A max from the test room, reported before the run's combo reset took effect.
        Assert.False(run.RecordMaxCombo(P1, 80, Start - 1));
        Assert.False(run.RecordMaxCombo(P1, 80, Start));
        Assert.Equal(0, run.StatsOf(P1)!.MaxCombo);
        Assert.True(run.RecordMaxCombo(P1, 3, Start + 1));
    }

    [Fact]
    public void After_a_clear_a_combo_report_on_the_tick_after_the_end_still_counts()
    {
        var run = Solo();
        run.RecordMaxCombo(P1, 59, Start + 100);
        run.RecordCleared(Start + 200);
        // The finishing blow: the 60th hit registers one tick after the clear.
        Assert.True(run.RecordMaxCombo(P1, 60, Start + 201));
        Assert.False(run.RecordMaxCombo(P1, 61, Start + 202));
        Assert.Equal(Grade.S, run.FinalGrade(P1, Tuning)!.MaxCombo);
    }

    [Fact]
    public void A_trade_kill_keeps_the_finishers_combo_reported_up_to_the_tick_after()
    {
        var run = Solo(0);
        run.RecordMaxCombo(P1, 59, Start + 100);
        // The player goes out on the clear's tick, the out first: the clear still wins.
        Assert.True(run.RecordDied(P1, Start + 200));
        Assert.True(run.RecordCleared(Start + 200));
        Assert.True(run.RecordMaxCombo(P1, 60, Start + 201));
        Assert.False(run.RecordMaxCombo(P1, 61, Start + 202));
        Assert.Equal(60, run.StatsOf(P1)!.MaxCombo);
        Assert.Equal(Grade.S, run.FinalGrade(P1, Tuning)!.MaxCombo);
    }

    [Fact]
    public void A_trade_kill_in_the_other_order_also_keeps_the_finishers_combo()
    {
        var run = Solo(0);
        Assert.True(run.RecordCleared(Start + 200));
        Assert.True(run.RecordDied(P1, Start + 200));
        Assert.True(run.RecordMaxCombo(P1, 60, Start + 201));
    }

    [Fact]
    public void A_player_out_before_the_clears_tick_stays_frozen_in_a_cleared_run()
    {
        var run = Duo(0);
        run.RecordMaxCombo(P1, 10, Start + 50);
        Assert.True(run.RecordDied(P1, Start + 100));
        Assert.True(run.RecordCleared(Start + 200));
        Assert.False(run.RecordMaxCombo(P1, 20, Start + 200));
        Assert.False(run.RecordMaxCombo(P1, 20, Start + 201));
        Assert.Equal(10, run.StatsOf(P1)!.MaxCombo);
    }

    [Fact]
    public void After_a_failure_combo_reports_past_the_end_are_ignored()
    {
        var run = Solo(0);
        run.RecordDied(P1, Start + 100);
        Assert.False(run.RecordMaxCombo(P1, 5, Start + 101));
    }

    [Fact]
    public void Each_death_with_a_revive_left_uses_one_and_the_player_is_dead_until_revived()
    {
        var run = Solo();
        Assert.True(run.RecordDied(P1, Start + 10));
        var s = run.StatsOf(P1)!;
        Assert.True(s.IsDead);
        Assert.Equal(1, s.RevivesUsed);
        Assert.Equal(2, s.RevivesLeft);
        Assert.False(run.RecordDied(P1, Start + 11));
        Assert.True(run.RecordRevive(P1, Start + 20));
        Assert.False(s.IsDead);
        Assert.Equal(1, s.RevivesUsed);
    }

    [Fact]
    public void A_revive_is_refused_for_a_player_who_is_not_dead()
    {
        var run = Solo();
        Assert.False(run.RecordRevive(P1, Start + 1));
        run.RecordDied(P1, Start + 2);
        run.RecordRevive(P1, Start + 3);
        Assert.False(run.RecordRevive(P1, Start + 4));
        Assert.Equal(1, run.StatsOf(P1)!.RevivesUsed);
    }

    [Fact]
    public void The_death_after_the_last_revive_puts_the_player_out_and_no_revive_brings_them_back()
    {
        var run = Duo();
        var t = DieAndRevive(run, P1, Revives, Start + 1);
        var s = run.StatsOf(P1)!;
        Assert.Equal(0, s.RevivesLeft);
        Assert.False(s.IsOut);
        Assert.True(run.RecordDied(P1, t));
        Assert.True(s.IsOut);
        Assert.False(s.IsDead);
        Assert.Equal(t, s.OutTick);
        Assert.Equal(Revives, s.RevivesUsed);
        Assert.False(run.RecordRevive(P1, t + 1));
        Assert.False(run.RecordDied(P1, t + 2));
        Assert.Equal(Revives, s.RevivesUsed);
    }

    [Fact]
    public void Out_is_refused_while_the_player_has_a_revive_left()
    {
        var run = Duo();
        Assert.False(run.RecordOut(P1, Start + 1));
        var t = DieAndRevive(run, P1, Revives, Start + 2);
        Assert.True(run.RecordOut(P1, t));
        Assert.False(run.RecordOut(P1, t + 1));
        Assert.True(run.StatsOf(P1)!.IsOut);
    }

    [Fact]
    public void A_death_that_is_never_revived_still_counts_as_a_revive_used()
    {
        var run = Duo();
        Assert.True(run.RecordDied(P1, Start + 100));
        Assert.True(run.RecordCleared(Start + 500));
        var s = run.StatsOf(P1)!;
        Assert.Equal(1, s.RevivesUsed);
        Assert.True(s.IsDead);
        Assert.Equal(1, run.FinalGrade(P1, Tuning)!.Values.RevivesUsed);
        Assert.Equal(0, run.FinalGrade(P2, Tuning)!.Values.RevivesUsed);
    }

    [Fact]
    public void With_no_revives_in_the_data_the_first_death_is_out()
    {
        var run = Solo(0);
        Assert.True(run.RecordDied(P1, Start + 5));
        Assert.True(run.StatsOf(P1)!.IsOut);
        Assert.Equal(RunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public void A_players_life_events_older_than_their_latest_are_refused()
    {
        var run = Solo();
        run.RecordDied(P1, Start + 100);
        Assert.False(run.RecordRevive(P1, Start + 99));
        Assert.True(run.RecordRevive(P1, Start + 100));
        Assert.False(run.RecordDied(P1, Start + 50));
        Assert.Equal(1, run.StatsOf(P1)!.RevivesUsed);
    }

    [Fact]
    public void Events_for_unknown_players_or_before_the_start_are_ignored()
    {
        var run = Solo();
        Assert.False(run.RecordDamage(Stranger, 10, 100, Start + 1));
        Assert.False(run.RecordDied(Stranger, Start + 1));
        Assert.False(run.RecordRevive(Stranger, Start + 1));
        Assert.False(run.RecordOut(Stranger, Start + 1));
        Assert.False(run.RecordMaxCombo(Stranger, 3, Start + 1));
        Assert.Null(run.StatsOf(Stranger));
        Assert.Null(run.LiveGrade(Stranger, Start + 1, Tuning));

        Assert.False(run.RecordDamage(P1, 10, 100, Start - 1));
        Assert.False(run.RecordDied(P1, Start - 1));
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
        DieAndRevive(run, P2, 2, Start + 30);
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
    public void An_out_player_in_a_cleared_run_gets_a_grade_from_their_stats_when_they_went_out()
    {
        var run = Duo();
        run.RecordMaxCombo(P1, 22, Start + 10);
        var t = DieAndRevive(run, P1, Revives, Start + 20);
        run.RecordDied(P1, t);
        Assert.True(run.StatsOf(P1)!.IsOut);
        // An out player's stats are frozen.
        Assert.False(run.RecordDamage(P1, 10, 100, t + 1));
        Assert.False(run.RecordMaxCombo(P1, 40, t + 1));
        run.RecordCleared(Start + 1500);
        var g = run.FinalGrade(P1, Tuning)!;
        Assert.Equal(new GradeInput(1500, 22, run.StatsOf(P1)!.DamageTaken, Revives), g.Values);
        Assert.Equal(Grade.C, g.RevivesUsed);
    }

    [Fact]
    public void With_one_player_out_and_one_living_the_run_goes_on_and_with_both_out_it_fails()
    {
        var run = Duo(0);
        Assert.True(run.RecordDied(P1, Start + 100));
        Assert.Equal(RunOutcome.Running, run.Outcome);
        Assert.True(run.RecordDied(P2, Start + 200));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        Assert.Equal(Start + 200, run.EndTick);
        Assert.Null(run.FinalGrade(P1, Tuning));
        Assert.Null(run.FinalGrade(P2, Tuning));
    }

    [Fact]
    public void Solo_the_run_fails_on_the_fourth_death()
    {
        var run = Solo();
        var t = DieAndRevive(run, P1, Revives, Start + 1);
        Assert.Equal(RunOutcome.Running, run.Outcome);
        Assert.True(run.RecordDied(P1, t));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        Assert.Equal(t, run.EndTick);
    }

    [Fact]
    public void When_outs_arrive_out_of_order_the_failure_ends_on_the_latest_out_tick()
    {
        var run = Duo(0);
        // P2 went out later but its event arrives first.
        Assert.True(run.RecordDied(P2, Start + 200));
        Assert.True(run.RecordDied(P1, Start + 150));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        Assert.Equal(Start + 200, run.EndTick);
        Assert.Equal(200, run.ClearTimeTicks(Start + 999));
    }

    [Fact]
    public void A_clear_before_the_latest_out_tick_arriving_late_still_counts()
    {
        var run = Duo(0);
        run.RecordDied(P1, Start + 150);
        run.RecordDied(P2, Start + 200);
        Assert.True(run.RecordCleared(Start + 180));
        Assert.Equal(RunOutcome.Cleared, run.Outcome);
        Assert.Equal(Start + 180, run.EndTick);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_clear_and_the_last_player_going_out_on_the_same_tick_count_as_a_clear(bool outFirst)
    {
        var run = Duo(0);
        run.RecordDied(P1, Start + 100);
        const long tick = Start + 700;
        if (outFirst)
        {
            Assert.True(run.RecordDied(P2, tick));
            Assert.Equal(RunOutcome.Failed, run.Outcome);
            Assert.True(run.RecordCleared(tick));
        }
        else
        {
            Assert.True(run.RecordCleared(tick));
            Assert.True(run.RecordDied(P2, tick));
        }
        Assert.Equal(RunOutcome.Cleared, run.Outcome);
        Assert.Equal(tick, run.EndTick);
        Assert.Equal(700, run.FinalGrade(P2, Tuning)!.Values.ClearTimeTicks);
    }

    [Fact]
    public void A_clear_after_the_failure_tick_does_not_count()
    {
        var run = Solo(0);
        run.RecordDied(P1, Start + 100);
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
        Assert.False(run.RecordDied(P1, Start + 801));
        Assert.False(run.RecordMaxCombo(P1, 99, Start + 802));
        Assert.Equal(Start + 800, run.EndTick);
        Assert.Equal(0.1, run.StatsOf(P1)!.DamageTaken, 9);
        Assert.Equal(0, run.StatsOf(P1)!.RevivesUsed);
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
        // Overall goes S, then A once the clear time is two grades down, then B (capped) once it is D.
        Assert.Equal(Grade.S, overallSeen[0]);
        Assert.Contains(Grade.A, overallSeen);
        Assert.Equal(Grade.B, overallSeen[^1]);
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
        DieAndRevive(run, P1, 1, Start + 5);
        var live = run.LiveGrade(P1, Start + elapsed, Tuning);
        run.RecordCleared(Start + elapsed);
        Assert.Equal(live, run.FinalGrade(P1, Tuning));
    }

    [Fact]
    public void The_live_grade_is_null_once_the_run_is_over()
    {
        var cleared = Solo();
        cleared.RecordCleared(Start + 100);
        Assert.Null(cleared.LiveGrade(P1, Start + 100, Tuning));
        var failed = Solo(0);
        failed.RecordDied(P1, Start + 100);
        Assert.Null(failed.LiveGrade(P1, Start + 100, Tuning));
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
