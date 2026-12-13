using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Run;

public class GradeTuningTests
{
    [Fact]
    public void Defaults_are_clean()
    {
        var t = new GradeTuning();
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Defaults_match_the_working_assumption_rewards()
    {
        var t = new GradeTuning();
        Assert.Equal(new GradeReward(1.5, 4), t.RewardS);
        Assert.Equal(new GradeReward(1.25, 3), t.RewardA);
        Assert.Equal(new GradeReward(1.0, 2), t.RewardB);
        Assert.Equal(new GradeReward(0.9, 1), t.RewardC);
        Assert.Equal(new GradeReward(0.75, 1), t.RewardD);
    }

    [Fact]
    public void Valid_custom_limits_are_kept()
    {
        var t = new GradeTuning
        {
            ClearTimeTicks = new GradeLimits(600, 1200, 1800, 2400),
            MaxCombo = new GradeLimits(4, 3, 2, 0),
            DamageTaken = new GradeLimits(0, 0.1, 0.2, 0.3),
            RevivesUsed = new GradeLimits(0, 1, 2, 3),
            RewardD = new GradeReward(0, 0),
        };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    public static TheoryData<GradeCategory, GradeLimits> BadLimits => new()
    {
        // Out of order.
        { GradeCategory.ClearTime, new GradeLimits(2000, 1000, 3000, 4000) },
        { GradeCategory.ClearTime, new GradeLimits(1000, 2000, 2000, 4000) },
        { GradeCategory.DamageTaken, new GradeLimits(3, 2, 1, 0.5) },
        { GradeCategory.RevivesUsed, new GradeLimits(0, 2, 1, 3) },
        // Max combo is higher-is-better, so rising limits are out of order.
        { GradeCategory.MaxCombo, new GradeLimits(10, 20, 30, 40) },
        { GradeCategory.MaxCombo, new GradeLimits(40, 30, 30, 10) },
        // Not usable numbers.
        { GradeCategory.ClearTime, new GradeLimits(double.NaN, 2000, 3000, 4000) },
        { GradeCategory.DamageTaken, new GradeLimits(0.5, 1, 2, double.PositiveInfinity) },
        { GradeCategory.RevivesUsed, new GradeLimits(-1, 1, 2, 3) },
        { GradeCategory.MaxCombo, new GradeLimits(60, 40, 25, -10) },
    };

    [Theory]
    [MemberData(nameof(BadLimits))]
    public void Bad_limits_are_reported_and_the_category_falls_back_to_its_defaults(GradeCategory category, GradeLimits bad)
    {
        var defaults = new GradeTuning();
        // Whole seconds and whole percents, so no category draws a display warning.
        var other = new GradeLimits(60, 120, 180, 240);
        var otherCategory = category == GradeCategory.ClearTime ? GradeCategory.RevivesUsed : GradeCategory.ClearTime;
        var t = With(With(defaults, otherCategory, other), category, bad);

        var clean = t.Sanitized(out var problems);

        var line = Assert.Single(problems);
        Assert.StartsWith(Name(category), line);
        Assert.Equal(defaults.LimitsFor(category), clean.LimitsFor(category));
        // The other categories keep their (valid) values.
        Assert.Equal(other, clean.LimitsFor(otherCategory));
    }

    [Fact]
    public void Missing_limits_are_reported_and_fall_back()
    {
        var t = new GradeTuning { MaxCombo = null! };
        var clean = t.Sanitized(out var problems);
        Assert.Contains(problems, p => p.StartsWith(nameof(GradeTuning.MaxCombo)));
        Assert.Equal(new GradeTuning().MaxCombo, clean.MaxCombo);
    }

    [Theory]
    [InlineData(double.NaN, 2, 1.0, 2)]
    [InlineData(-0.5, 2, 1.0, 2)]
    [InlineData(double.PositiveInfinity, 2, 1.0, 2)]
    [InlineData(1.1, -1, 1.1, 2)]
    [InlineData(-1, -1, 1.0, 2)]
    public void Bad_rewards_are_reported_and_fall_back_per_field(double multiplier, int chests, double expectedMultiplier, int expectedChests)
    {
        var t = new GradeTuning { RewardB = new GradeReward(multiplier, chests) };
        var clean = t.Sanitized(out var problems);
        Assert.NotEmpty(problems);
        Assert.All(problems, p => Assert.StartsWith(nameof(GradeTuning.RewardB), p));
        Assert.Equal(new GradeReward(expectedMultiplier, expectedChests), clean.RewardB);
        Assert.Equal(new GradeTuning().RewardA, clean.RewardA);
    }

    // On S, the best grade, so the order check can't be what catches them.
    [Theory]
    [InlineData(10.5, 4, 1.5, 4)]
    [InlineData(1.5, 21, 1.5, 4)]
    public void Rewards_above_the_upper_bound_fall_back(double multiplier, int chests, double expectedMultiplier, int expectedChests)
    {
        var clean = new GradeTuning { RewardS = new GradeReward(multiplier, chests) }.Sanitized(out var problems);
        var line = Assert.Single(problems);
        Assert.StartsWith(nameof(GradeTuning.RewardS), line);
        Assert.Equal(new GradeReward(expectedMultiplier, expectedChests), clean.RewardS);
    }

    [Fact]
    public void The_upper_bounds_themselves_are_allowed()
    {
        var t = new GradeTuning { RewardS = new GradeReward(GradeTuning.MaxExpMultiplier, GradeTuning.MaxChests) };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    public static TheoryData<GradeTuning> DroppingRewards => new()
    {
        // A better grade with a smaller multiplier.
        new GradeTuning { RewardA = new GradeReward(1.6, 3) },
        // A better grade with fewer chests.
        new GradeTuning { RewardC = new GradeReward(0.9, 3) },
        // D above C.
        new GradeTuning { RewardD = new GradeReward(0.95, 1) },
    };

    [Theory]
    [MemberData(nameof(DroppingRewards))]
    public void Rewards_that_drop_from_a_worse_grade_to_a_better_one_are_reported_and_all_fall_back(GradeTuning t)
    {
        var defaults = new GradeTuning();
        var clean = t.Sanitized(out var problems);
        var line = Assert.Single(problems);
        Assert.Contains("rewards must not drop", line);
        foreach (var g in Enum.GetValues<Grade>()) Assert.Equal(defaults.RewardFor(g), clean.RewardFor(g));
    }

    [Fact]
    public void Equal_rewards_on_neighbouring_grades_are_allowed()
    {
        var t = new GradeTuning { RewardC = new GradeReward(0.75, 1) };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void A_d_cap_that_is_not_a_grade_falls_back_to_b(int cap)
    {
        var clean = new GradeTuning { AnyDCap = (Grade)cap }.Sanitized(out var problems);
        Assert.Single(problems);
        Assert.Equal(Grade.B, clean.AnyDCap);
    }

    [Fact]
    public void A_valid_d_cap_is_kept()
    {
        var t = new GradeTuning { AnyDCap = Grade.C };
        Assert.Same(t, t.Sanitized(out _));
    }

    [Fact]
    public void A_missing_reward_falls_back()
    {
        var t = new GradeTuning { RewardS = null! };
        var clean = t.Sanitized(out var problems);
        Assert.Single(problems);
        Assert.Equal(new GradeTuning().RewardS, clean.RewardS);
    }

    [Fact]
    public void A_damage_limit_that_is_not_a_whole_percent_is_kept_with_a_warning()
    {
        var t = new GradeTuning { DamageTaken = new GradeLimits(0.125, 1.0, 2.0, 3.0) };
        var clean = t.Sanitized(out var problems);
        var line = Assert.Single(problems);
        Assert.StartsWith(nameof(GradeTuning.DamageTaken), line);
        Assert.Contains("whole percent", line);
        Assert.Equal(t, clean);
    }

    [Fact]
    public void A_clear_time_limit_that_is_not_whole_seconds_is_kept_with_a_warning()
    {
        var t = new GradeTuning { ClearTimeTicks = new GradeLimits(18_000, 25_200, 36_030, 54_000) };
        var clean = t.Sanitized(out var problems);
        var line = Assert.Single(problems);
        Assert.StartsWith(nameof(GradeTuning.ClearTimeTicks), line);
        Assert.Contains("whole second", line);
        Assert.Equal(t, clean);
    }

    [Fact]
    public void Damage_limits_that_are_whole_percents_after_float_error_get_no_warning()
    {
        var t = new GradeTuning { DamageTaken = new GradeLimits(0.07, 0.11, 0.29, 0.57) };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(GradeTuning.MaxBaseExp + 1)]
    public void A_base_exp_out_of_range_falls_back(int baseExp)
    {
        var clean = new GradeTuning { BaseExp = baseExp }.Sanitized(out var problems);
        Assert.Equal(new GradeTuning().BaseExp, clean.BaseExp);
        Assert.Single(problems);
        Assert.Contains(nameof(GradeTuning.BaseExp), problems[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(GradeTuning.MaxBaseExp)]
    public void A_base_exp_in_range_is_kept(int baseExp)
    {
        var t = new GradeTuning { BaseExp = baseExp };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void A_base_exp_is_kept_when_other_values_fall_back()
    {
        var clean = new GradeTuning { BaseExp = 1234, AnyDCap = (Grade)9 }.Sanitized(out _);
        Assert.Equal(1234, clean.BaseExp);
    }

    private static string Name(GradeCategory c) => c switch
    {
        GradeCategory.ClearTime => nameof(GradeTuning.ClearTimeTicks),
        GradeCategory.MaxCombo => nameof(GradeTuning.MaxCombo),
        GradeCategory.DamageTaken => nameof(GradeTuning.DamageTaken),
        _ => nameof(GradeTuning.RevivesUsed),
    };

    private static GradeTuning With(GradeTuning t, GradeCategory c, GradeLimits l) => c switch
    {
        GradeCategory.ClearTime => t with { ClearTimeTicks = l },
        GradeCategory.MaxCombo => t with { MaxCombo = l },
        GradeCategory.DamageTaken => t with { DamageTaken = l },
        _ => t with { RevivesUsed = l },
    };
}
