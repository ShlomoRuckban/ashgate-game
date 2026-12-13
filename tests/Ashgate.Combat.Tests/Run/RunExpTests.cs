using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Run;

public class RunExpTests
{
    [Theory]
    [InlineData(Grade.S, 450)]
    [InlineData(Grade.A, 375)]
    [InlineData(Grade.B, 300)]
    [InlineData(Grade.C, 270)]
    [InlineData(Grade.D, 225)]
    public void A_cleared_run_gives_base_exp_times_the_grade_multiplier(Grade grade, int exp)
    {
        var run = new RunExp(new GradeTuning());
        Assert.Equal(exp, run.For(RunOutcome.Cleared, grade));
        Assert.Equal(exp, run.Claim(7, RunOutcome.Cleared, grade));
    }

    [Theory]
    [InlineData(RunOutcome.Failed)]
    [InlineData(RunOutcome.Running)]
    public void A_failed_or_unfinished_run_gives_nothing(RunOutcome outcome)
    {
        var run = new RunExp(new GradeTuning());
        Assert.Equal(0, run.For(outcome, Grade.S));
        Assert.Equal(0, run.Claim(7, outcome, Grade.S));
        Assert.False(run.HasClaimed(7));
    }

    [Fact]
    public void Asking_twice_for_the_same_run_gives_it_once()
    {
        var run = new RunExp(new GradeTuning());
        Assert.Equal(450, run.Claim(7, RunOutcome.Cleared, Grade.S));
        Assert.True(run.HasClaimed(7));
        Assert.Equal(0, run.Claim(7, RunOutcome.Cleared, Grade.S));
        Assert.Equal(0, run.Claim(7, RunOutcome.Cleared, Grade.A));
    }

    [Fact]
    public void Asking_before_the_clear_does_not_use_up_the_claim()
    {
        var run = new RunExp(new GradeTuning());
        Assert.Equal(0, run.Claim(7, RunOutcome.Running, Grade.B));
        Assert.Equal(300, run.Claim(7, RunOutcome.Cleared, Grade.B));
    }

    [Fact]
    public void Each_player_claims_their_own_grade_once()
    {
        var run = new RunExp(new GradeTuning());
        Assert.Equal(450, run.Claim(1, RunOutcome.Cleared, Grade.S));
        Assert.Equal(225, run.Claim(2, RunOutcome.Cleared, Grade.D));
        Assert.Equal(0, run.Claim(1, RunOutcome.Cleared, Grade.S));
        Assert.Equal(0, run.Claim(2, RunOutcome.Cleared, Grade.D));
    }

    [Fact]
    public void A_new_run_can_be_claimed_again()
    {
        var tuning = new GradeTuning();
        new RunExp(tuning).Claim(7, RunOutcome.Cleared, Grade.B);
        Assert.Equal(300, new RunExp(tuning).Claim(7, RunOutcome.Cleared, Grade.B));
    }

    [Fact]
    public void Uses_the_dungeons_base_exp_and_rewards()
    {
        var tuning = new GradeTuning { BaseExp = 1000, RewardB = new GradeReward(2.0, 2), RewardA = new GradeReward(3.0, 3), RewardS = new GradeReward(4.0, 4) };
        Assert.Equal(2000, new RunExp(tuning).For(RunOutcome.Cleared, Grade.B));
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
}
