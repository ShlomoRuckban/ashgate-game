using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Run;

public class RunExpTests
{
    private const ulong P1 = 1;
    private const ulong P2 = 2;
    private const long Start = 100;

    // Base EXP 300 and the default rewards: S 450, A 375, B 300, C 270, D 225.
    private static readonly GradeTuning Tuning = new()
    {
        ClearTimeTicks = new GradeLimits(1000, 2000, 3000, 4000),
        MaxCombo = new GradeLimits(50, 30, 20, 10),
        DamageTaken = new GradeLimits(0.5, 1.0, 2.0, 3.0),
        RevivesUsed = new GradeLimits(0, 1, 2, 3),
    };

    /// <summary>Run values for each overall grade: clear ticks, max combo, damage taken (in bars), revives used.</summary>
    public static TheoryData<int, int, int, int, Grade, int> RunsForGrade => new()
    {
        { 500, 50, 0, 0, Grade.S, 450 },
        { 500, 20, 0, 0, Grade.A, 375 }, // S, B, S, S: (4+2+4+4+1)/4 = 3
        { 500, 0, 0, 0, Grade.B, 300 }, // a D in combo caps at B
        { 3500, 10, 3, 3, Grade.C, 270 }, // all C
        { 5000, 0, 4, 3, Grade.D, 225 }, // D, D, D, C: (0+0+0+1+1)/4 = 0
    };

    private static RunTracker Cleared(ulong[] players, int combo, long endTick, int damageBars = 0, int revives = 0)
    {
        var run = new RunTracker(Start, players, 3);
        foreach (var p in players)
        {
            if (combo > 0) Assert.True(run.RecordMaxCombo(p, combo, Start + 1));
            if (damageBars > 0) Assert.True(run.RecordDamage(p, damageBars * 100, 100, Start + 2));
            for (var i = 0; i < revives; i++)
            {
                Assert.True(run.RecordDied(p, Start + 10 + 2 * i));
                Assert.True(run.RecordRevive(p, Start + 11 + 2 * i));
            }
        }
        Assert.True(run.RecordCleared(endTick));
        return run;
    }

    [Theory]
    [MemberData(nameof(RunsForGrade))]
    public void A_cleared_run_gives_base_exp_times_the_final_grade_multiplier(int clearTicks, int combo, int damageBars, int revives, Grade grade, int exp)
    {
        var run = Cleared([P1], combo, Start + clearTicks, damageBars, revives);
        Assert.Equal(grade, run.FinalGrade(P1, Tuning)!.Overall);
        var award = new RunExp(run, Tuning);
        Assert.Equal(exp, award.Claim(P1, run.EndTick + 2));
        Assert.Equal(exp, award.ClaimedExp(P1));
    }

    [Fact]
    public void A_failed_run_gives_nothing()
    {
        var run = new RunTracker(Start, [P1], 0);
        Assert.True(run.RecordDied(P1, Start + 10));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        var award = new RunExp(run, Tuning);
        Assert.Equal(0, award.Claim(P1, Start + 100));
        Assert.False(award.HasClaimed(P1));
    }

    [Fact]
    public void A_running_run_gives_nothing_and_keeps_the_claim()
    {
        var run = new RunTracker(Start, [P1], 3);
        var award = new RunExp(run, Tuning);
        Assert.Equal(0, award.Claim(P1, Start + 100));
        Assert.True(run.RecordCleared(Start + 200));
        Assert.Equal(300, award.Claim(P1, Start + 202));
    }

    [Fact]
    public void Claims_before_the_grade_is_final_are_refused_and_keep_the_claim()
    {
        var run = Cleared([P1], 0, Start + 500);
        var award = new RunExp(run, Tuning);
        Assert.Equal(0, award.Claim(P1, run.EndTick));
        Assert.Equal(0, award.Claim(P1, run.EndTick + 1));
        Assert.False(award.HasClaimed(P1));
        Assert.Equal(300, award.Claim(P1, run.EndTick + 2));
    }

    [Fact]
    public void A_finishing_blow_that_moves_the_combo_across_a_limit_pays_the_final_grade()
    {
        // Combo 9 at the clear: a D, capped at B overall. The finishing blow's combo registers a tick late as 10: a C, so A.
        var run = Cleared([P1], 9, Start + 500);
        Assert.Equal(Grade.B, run.FinalGrade(P1, Tuning)!.Overall);
        var award = new RunExp(run, Tuning);
        Assert.Equal(0, award.Claim(P1, run.EndTick));
        Assert.Equal(0, award.Claim(P1, run.EndTick + 1));
        Assert.True(run.RecordMaxCombo(P1, 10, run.EndTick + 1));
        Assert.Equal(Grade.A, run.FinalGrade(P1, Tuning)!.Overall);
        Assert.Equal(375, award.Claim(P1, run.EndTick + 2));
    }

    [Fact]
    public void Asking_twice_for_the_same_run_gives_it_once()
    {
        var run = Cleared([P1], 50, Start + 500);
        var award = new RunExp(run, Tuning);
        Assert.Equal(450, award.Claim(P1, run.EndTick + 2));
        Assert.True(award.HasClaimed(P1));
        Assert.Equal(0, award.Claim(P1, run.EndTick + 2));
        Assert.Equal(0, award.Claim(P1, run.EndTick + 600));
        Assert.Equal(450, award.ClaimedExp(P1));
    }

    [Fact]
    public void Each_player_claims_their_own_grade_once()
    {
        var run = new RunTracker(Start, [P1, P2], 3);
        Assert.True(run.RecordMaxCombo(P1, 50, Start + 1));
        Assert.True(run.RecordCleared(Start + 500));
        var award = new RunExp(run, Tuning);
        Assert.Equal(450, award.Claim(P1, run.EndTick + 2));
        Assert.Equal(300, award.Claim(P2, run.EndTick + 2));
        Assert.Equal(0, award.Claim(P1, run.EndTick + 3));
        Assert.Equal(0, award.Claim(P2, run.EndTick + 3));
    }

    [Fact]
    public void A_player_not_in_the_run_gets_nothing()
    {
        var run = Cleared([P1, P2], 50, Start + 500);
        var award = new RunExp(run, Tuning);
        Assert.Equal(0, award.Claim(999, run.EndTick + 2));
        Assert.False(award.HasClaimed(999));
        Assert.Null(award.ClaimedExp(999));
    }

    [Fact]
    public void A_new_run_can_be_claimed_again()
    {
        var first = Cleared([P1], 0, Start + 500);
        new RunExp(first, Tuning).Claim(P1, first.EndTick + 2);
        var second = Cleared([P1], 0, Start + 500);
        Assert.Equal(300, new RunExp(second, Tuning).Claim(P1, second.EndTick + 2));
    }

    [Fact]
    public void Uses_the_dungeons_base_exp_and_rewards()
    {
        var tuning = Tuning with { BaseExp = 1000, RewardB = new GradeReward(2.0, 2), RewardA = new GradeReward(3.0, 3), RewardS = new GradeReward(4.0, 4) };
        var run = Cleared([P1], 0, Start + 500);
        Assert.Equal(2000, new RunExp(run, tuning).Claim(P1, run.EndTick + 2));
    }

    [Theory]
    [InlineData(300, 1.25, 375)]
    [InlineData(301, 0.9, 271)] // 270.9
    [InlineData(5, 0.5, 3)] // 2.5 rounds up
    [InlineData(1, 0.1, 0)]
    [InlineData(0, 1.5, 0)]
    [InlineData(-10, 1.5, 0)]
    [InlineData(300, 0, 0)]
    [InlineData(300, -1, 0)]
    [InlineData(300, double.NaN, 0)]
    [InlineData(300, double.PositiveInfinity, 0)]
    [InlineData(int.MaxValue, 10, int.MaxValue)]
    public void Amount_rounds_to_the_nearest_point_and_never_goes_below_0(int baseExp, double multiplier, int exp) =>
        Assert.Equal(exp, RunExp.Amount(baseExp, multiplier));

    [Fact]
    public void A_kill_during_a_run_gives_every_player_in_it_the_kinds_exp()
    {
        var run = new RunTracker(Start, [P1, P2], 0);
        Assert.Equal(12, RunExp.ForKill(run, P1, 12, Start + 5));
        Assert.Equal(12, RunExp.ForKill(run, P2, 12, Start + 5));
    }

    [Fact]
    public void A_player_out_of_a_running_run_still_gets_kill_exp()
    {
        var run = new RunTracker(Start, [P1, P2], 0);
        Assert.True(run.RecordDied(P1, Start + 10));
        Assert.True(run.StatsOf(P1)!.IsOut);
        Assert.Equal(RunOutcome.Running, run.Outcome);
        Assert.Equal(12, RunExp.ForKill(run, P1, 12, Start + 20));
    }

    [Fact]
    public void A_kill_on_the_tick_the_last_player_goes_out_still_counts()
    {
        var run = new RunTracker(Start, [P1], 0);
        Assert.True(run.RecordDied(P1, Start + 10));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        Assert.Equal(100, RunExp.ForKill(run, P1, 100, Start + 10));
        Assert.True(run.RecordCleared(Start + 10));
        Assert.Equal(100, RunExp.ForKill(run, P1, 100, Start + 10));
        Assert.Equal(0, RunExp.ForKill(run, P1, 100, Start + 11));
    }

    [Fact]
    public void A_kill_outside_the_run_or_by_a_stranger_gives_nothing()
    {
        Assert.Equal(0, RunExp.ForKill(null, P1, 12, Start + 5));
        var running = new RunTracker(Start, [P1], 0);
        Assert.Equal(0, RunExp.ForKill(running, 999, 12, Start + 5));
        Assert.Equal(0, RunExp.ForKill(running, P1, 0, Start + 5));
        Assert.Equal(0, RunExp.ForKill(running, P1, -5, Start + 5));
        Assert.Equal(0, RunExp.ForKill(running, P1, 12, Start - 1));
        var cleared = Cleared([P1], 0, Start + 500);
        Assert.Equal(0, RunExp.ForKill(cleared, P1, 12, Start + 501));
        var failed = new RunTracker(Start, [P1], 0);
        Assert.True(failed.RecordDied(P1, Start + 10));
        Assert.Equal(0, RunExp.ForKill(failed, P1, 12, Start + 11));
    }
}
