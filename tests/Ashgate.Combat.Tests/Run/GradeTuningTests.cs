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
            ClearTimeTicks = new GradeLimits(10, 20, 30, 40),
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
        var other = new GradeLimits(1, 2, 3, 4);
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

    [Fact]
    public void A_missing_reward_falls_back()
    {
        var t = new GradeTuning { RewardS = null! };
        var clean = t.Sanitized(out var problems);
        Assert.Single(problems);
        Assert.Equal(new GradeTuning().RewardS, clean.RewardS);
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
