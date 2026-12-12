using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Run;

public class GradeRulesTests
{
    private static readonly GradeTuning Tuning = new()
    {
        ClearTimeTicks = new GradeLimits(1000, 2000, 3000, 4000),
        MaxCombo = new GradeLimits(50, 30, 20, 10),
        DamageTaken = new GradeLimits(0.5, 1.0, 2.0, 3.0),
        RevivesUsed = new GradeLimits(0, 1, 2, 3),
    };

    // Each limit is inclusive; one step past it falls to the next grade.
    [Theory]
    [InlineData(0, Grade.S)]
    [InlineData(1000, Grade.S)]
    [InlineData(1001, Grade.A)]
    [InlineData(2000, Grade.A)]
    [InlineData(2001, Grade.B)]
    [InlineData(3000, Grade.B)]
    [InlineData(3001, Grade.C)]
    [InlineData(4000, Grade.C)]
    [InlineData(4001, Grade.D)]
    [InlineData(1_000_000, Grade.D)]
    public void Clear_time_grades_at_each_edge(long ticks, Grade expected) =>
        Assert.Equal(expected, GradeRules.CategoryGrade(Tuning, GradeCategory.ClearTime, ticks));

    [Theory]
    [InlineData(500, Grade.S)]
    [InlineData(50, Grade.S)]
    [InlineData(49, Grade.A)]
    [InlineData(30, Grade.A)]
    [InlineData(29, Grade.B)]
    [InlineData(20, Grade.B)]
    [InlineData(19, Grade.C)]
    [InlineData(10, Grade.C)]
    [InlineData(9, Grade.D)]
    [InlineData(0, Grade.D)]
    public void Max_combo_grades_at_each_edge(int combo, Grade expected) =>
        Assert.Equal(expected, GradeRules.CategoryGrade(Tuning, GradeCategory.MaxCombo, combo));

    [Theory]
    [InlineData(0.0, Grade.S)]
    [InlineData(0.5, Grade.S)]
    [InlineData(0.5001, Grade.A)]
    [InlineData(1.0, Grade.A)]
    [InlineData(1.0001, Grade.B)]
    [InlineData(2.0, Grade.B)]
    [InlineData(2.0001, Grade.C)]
    [InlineData(3.0, Grade.C)]
    [InlineData(3.0001, Grade.D)]
    public void Damage_taken_grades_at_each_edge(double fraction, Grade expected) =>
        Assert.Equal(expected, GradeRules.CategoryGrade(Tuning, GradeCategory.DamageTaken, fraction));

    [Theory]
    [InlineData(0, Grade.S)]
    [InlineData(1, Grade.A)]
    [InlineData(2, Grade.B)]
    [InlineData(3, Grade.C)]
    [InlineData(4, Grade.D)]
    public void Revives_used_grades_at_each_edge(int revives, Grade expected) =>
        Assert.Equal(expected, GradeRules.CategoryGrade(Tuning, GradeCategory.RevivesUsed, revives));

    // Mean of the four scores (S 4 .. D 0), nearest grade, an exact half rounds down.
    [Theory]
    [InlineData(Grade.S, Grade.S, Grade.S, Grade.S, Grade.S)] // 4.0
    [InlineData(Grade.S, Grade.S, Grade.S, Grade.A, Grade.S)] // 3.75 up
    [InlineData(Grade.S, Grade.S, Grade.A, Grade.A, Grade.A)] // 3.5 half down
    [InlineData(Grade.S, Grade.A, Grade.A, Grade.A, Grade.A)] // 3.25 down
    [InlineData(Grade.S, Grade.S, Grade.D, Grade.D, Grade.B)] // 2.0
    [InlineData(Grade.S, Grade.D, Grade.D, Grade.D, Grade.C)] // 1.0
    [InlineData(Grade.A, Grade.D, Grade.D, Grade.D, Grade.C)] // 0.75 up
    [InlineData(Grade.B, Grade.D, Grade.D, Grade.D, Grade.D)] // 0.5 half down
    [InlineData(Grade.C, Grade.D, Grade.D, Grade.D, Grade.D)] // 0.25 down
    [InlineData(Grade.D, Grade.D, Grade.D, Grade.D, Grade.D)] // 0.0
    [InlineData(Grade.S, Grade.C, Grade.C, Grade.C, Grade.B)] // 1.75 up
    [InlineData(Grade.S, Grade.S, Grade.C, Grade.D, Grade.B)] // 2.25 down
    [InlineData(Grade.S, Grade.A, Grade.B, Grade.C, Grade.B)] // 2.5 half down
    [InlineData(Grade.S, Grade.A, Grade.A, Grade.B, Grade.A)] // 3.0
    public void Overall_is_the_rounded_mean_with_a_half_rounding_down(Grade a, Grade b, Grade c, Grade d, Grade expected)
    {
        Assert.Equal(expected, GradeRules.Overall(a, b, c, d, Grade.B));
        // The order of the categories doesn't matter.
        Assert.Equal(expected, GradeRules.Overall(d, c, b, a, Grade.B));
    }

    [Fact]
    public void Every_sum_of_scores_rounds_to_the_nearest_grade_with_a_half_down()
    {
        for (var sum = 0; sum <= 16; sum++)
        {
            var a = (Grade)Math.Min(4, sum);
            var b = (Grade)Math.Clamp(sum - 4, 0, 4);
            var c = (Grade)Math.Clamp(sum - 8, 0, 4);
            var d = (Grade)Math.Clamp(sum - 12, 0, 4);
            var mean = sum / 4.0;
            var expected = mean - Math.Floor(mean) > 0.5 ? Math.Ceiling(mean) : Math.Floor(mean);
            // With the cap at S nothing is capped, so this is the plain rounded mean.
            Assert.Equal((int)expected, (int)GradeRules.Overall(a, b, c, d, Grade.S));
        }
    }

    [Theory]
    [InlineData(Grade.S, Grade.S, Grade.S, Grade.D, Grade.B, Grade.B)] // mean 3.0 (A) capped at B
    [InlineData(Grade.D, Grade.S, Grade.S, Grade.S, Grade.B, Grade.B)] // idle: clear time D
    [InlineData(Grade.S, Grade.D, Grade.S, Grade.S, Grade.B, Grade.B)] // hands-off: max combo D
    [InlineData(Grade.S, Grade.S, Grade.S, Grade.D, Grade.C, Grade.C)] // a stricter cap from data
    [InlineData(Grade.S, Grade.S, Grade.S, Grade.D, Grade.S, Grade.A)] // cap at S: no cap
    [InlineData(Grade.S, Grade.S, Grade.D, Grade.D, Grade.C, Grade.C)] // mean 2.0 (B) capped at C
    [InlineData(Grade.S, Grade.D, Grade.D, Grade.D, Grade.B, Grade.C)] // below the cap: unchanged
    [InlineData(Grade.S, Grade.S, Grade.S, Grade.C, Grade.B, Grade.A)] // no D: no cap (mean 3.25)
    public void A_d_in_any_category_caps_the_overall_grade(Grade a, Grade b, Grade c, Grade d, Grade cap, Grade expected) =>
        Assert.Equal(expected, GradeRules.Overall(a, b, c, d, cap));

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(99)]
    public void A_cap_that_is_not_a_grade_acts_as_b_even_without_sanitizing(int cap)
    {
        Assert.Equal(Grade.B, GradeRules.Overall(Grade.S, Grade.S, Grade.S, Grade.D, (Grade)cap));
        Assert.Equal(Grade.S, GradeRules.Overall(Grade.S, Grade.S, Grade.S, Grade.S, (Grade)cap));
    }

    [Fact]
    public void The_default_cap_for_a_d_is_b()
    {
        // S time, S combo, S damage but 4 revives (D): mean 3.0 would be A.
        var report = GradeRules.Report(Tuning, new GradeInput(900, 60, 0, 4));
        Assert.Equal(Grade.D, report.RevivesUsed);
        Assert.Equal(Grade.B, report.Overall);
        Assert.Equal(Tuning.RewardB, report.Reward);
    }

    [Fact]
    public void A_value_a_rounding_error_past_a_limit_still_counts_as_on_it()
    {
        Assert.Equal(Grade.S, GradeRules.CategoryGrade(Tuning, GradeCategory.DamageTaken, 0.5000000000000002));
        Assert.Equal(Grade.A, GradeRules.CategoryGrade(Tuning, GradeCategory.DamageTaken, 0.5 + 1e-6));
        Assert.Equal(Grade.S, GradeRules.CategoryGrade(Tuning, GradeCategory.MaxCombo, 50 - 1e-12));
    }

    [Theory]
    [InlineData(Grade.S, 1.5, 4)]
    [InlineData(Grade.A, 1.25, 3)]
    [InlineData(Grade.B, 1.0, 2)]
    [InlineData(Grade.C, 0.9, 1)]
    [InlineData(Grade.D, 0.75, 1)]
    public void Default_reward_per_overall_grade(Grade grade, double multiplier, int chests)
    {
        var reward = new GradeTuning().RewardFor(grade);
        Assert.Equal(multiplier, reward.ExpMultiplier);
        Assert.Equal(chests, reward.Chests);
    }

    [Fact]
    public void Report_grades_every_category_and_picks_the_reward_of_the_overall_grade()
    {
        var tuning = Tuning with { RewardB = new GradeReward(1.1, 7) };
        // S, A, C, B: sum 10, mean 2.5, half rounds down to B.
        var report = GradeRules.Report(tuning, new GradeInput(900, 30, 2.5, 2));
        Assert.Equal(Grade.S, report.ClearTime);
        Assert.Equal(Grade.A, report.MaxCombo);
        Assert.Equal(Grade.C, report.DamageTaken);
        Assert.Equal(Grade.B, report.RevivesUsed);
        Assert.Equal(Grade.B, report.Overall);
        Assert.Equal(new GradeReward(1.1, 7), report.Reward);
        Assert.Equal(Grade.C, report.For(GradeCategory.DamageTaken));
        Assert.Equal(new GradeInput(900, 30, 2.5, 2), report.Values);
    }
}
