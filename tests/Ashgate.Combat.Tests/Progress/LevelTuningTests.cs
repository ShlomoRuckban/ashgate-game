using Ashgate.Combat.Progress;

namespace Ashgate.Combat.Tests.Progress;

public class LevelTuningTests
{
    private static int[] Curve(Func<int, int> perLevel) => [.. Enumerable.Range(2, LevelTuning.LevelCap - 1).Select(perLevel)];

    [Fact]
    public void Defaults_are_clean()
    {
        var t = new LevelTuning();
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Default_curve_covers_levels_2_to_20_and_rises()
    {
        var t = new LevelTuning();
        Assert.Equal(LevelTuning.LevelCap - 1, t.ExpPerLevel.Count);
        Assert.Equal(100, t.ExpToReach(2));
        Assert.Equal(1000, t.ExpToReach(20));
        for (var level = 3; level <= LevelTuning.LevelCap; level++)
            Assert.True(t.ExpToReach(level) > t.ExpToReach(level - 1));
    }

    [Fact]
    public void Default_curve_cannot_be_changed_through_the_list()
    {
        var list = Assert.IsAssignableFrom<IList<int>>(new LevelTuning().ExpPerLevel);
        Assert.True(list.IsReadOnly);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(21)]
    public void ExpToReach_refuses_levels_off_the_curve(int level) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LevelTuning().ExpToReach(level));

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(10, 9)]
    [InlineData(20, 19)]
    public void Skill_points_earned_by_level(int level, int points) =>
        Assert.Equal(points, new LevelTuning().SkillPointsAt(level));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-3, 0)]
    [InlineData(25, 38)]
    public void Skill_points_clamp_the_level(int level, int points) =>
        Assert.Equal(points, new LevelTuning { SkillPointsPerLevel = 2 }.SkillPointsAt(level));

    [Fact]
    public void Valid_custom_values_are_kept()
    {
        var curve = Curve(l => l * l);
        var t = new LevelTuning { ExpPerLevel = curve, SkillPointsPerLevel = LevelTuning.MaxSkillPointsPerLevel };
        var s = t.Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.Equal(curve, s.ExpPerLevel);
        Assert.Equal(LevelTuning.MaxSkillPointsPerLevel, s.SkillPointsPerLevel);
    }

    [Fact]
    public void Sanitizing_copies_a_custom_curve()
    {
        var curve = Curve(l => l * 10);
        var s = new LevelTuning { ExpPerLevel = curve }.Sanitized(out _);
        curve[0] = 999_999;
        Assert.Equal(20, s.ExpToReach(2));
        Assert.True(Assert.IsAssignableFrom<IList<int>>(s.ExpPerLevel).IsReadOnly);
    }

    [Fact]
    public void Default_values_sanitize_to_the_same_instance_with_other_points()
    {
        var t = new LevelTuning { SkillPointsPerLevel = 3 };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    public static TheoryData<int[]?> BadCurves => new()
    {
        null,
        Array.Empty<int>(),
        Curve(l => l).Take(18).ToArray(),
        Curve(l => l).Append(1000).ToArray(),
        // Flat, falling, zero, negative, too large.
        Curve(l => l == 5 ? 40 : l * 10),
        Curve(l => 1000 - l),
        Curve(l => l - 2),
        Curve(l => l == 2 ? -1 : l),
        Curve(l => LevelTuning.MaxExpPerLevel - 19 + l),
    };

    [Theory]
    [MemberData(nameof(BadCurves))]
    public void A_bad_curve_falls_back_to_the_default(int[]? curve)
    {
        var t = new LevelTuning { ExpPerLevel = curve!, SkillPointsPerLevel = 2 };
        var s = t.Sanitized(out var problems);
        Assert.Equal(LevelTuning.DefaultExpPerLevel, s.ExpPerLevel);
        Assert.Equal(2, s.SkillPointsPerLevel);
        Assert.Single(problems);
        Assert.Contains(nameof(LevelTuning.ExpPerLevel), problems[0]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(LevelTuning.MaxSkillPointsPerLevel + 1)]
    public void Bad_skill_points_fall_back_to_the_default(int points)
    {
        var curve = Curve(l => l * 3);
        var s = new LevelTuning { ExpPerLevel = curve, SkillPointsPerLevel = points }.Sanitized(out var problems);
        Assert.Equal(1, s.SkillPointsPerLevel);
        Assert.Equal(curve, s.ExpPerLevel);
        Assert.Single(problems);
        Assert.Contains(nameof(LevelTuning.SkillPointsPerLevel), problems[0]);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(2, 10, 2)]
    [InlineData(10, 90, 18)]
    [InlineData(20, 190, 38)]
    [InlineData(25, 190, 38)]
    [InlineData(0, 0, 0)]
    public void Default_max_hp_and_mp_gains_add_up_by_level(int level, int hp, int mp)
    {
        var t = new LevelTuning();
        Assert.Equal(hp, t.MaxHpBonusAt(level));
        Assert.Equal(mp, t.MaxMpBonusAt(level));
    }

    [Fact]
    public void Custom_gains_add_each_levels_own_entry()
    {
        var t = new LevelTuning { MaxHpPerLevel = Curve(l => l), MaxMpPerLevel = Curve(l => l == 3 ? 7 : 0) }.Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.Equal(2 + 3 + 4, t.MaxHpBonusAt(4));
        Assert.Equal(0, t.MaxMpBonusAt(2));
        Assert.Equal(7, t.MaxMpBonusAt(3));
        Assert.Equal(7, t.MaxMpBonusAt(20));
    }

    [Fact]
    public void Exp_to_reach_from_start_sums_the_curve()
    {
        var t = new LevelTuning();
        Assert.Equal(0, t.ExpToReachFromStart(1));
        Assert.Equal(100, t.ExpToReachFromStart(2));
        Assert.Equal(250, t.ExpToReachFromStart(3));
        Assert.Equal(2700, t.ExpToReachFromStart(10));
        Assert.Equal(10_450, t.ExpToReachFromStart(20));
    }

    public static TheoryData<int[]?> BadGains => new()
    {
        null,
        Array.Empty<int>(),
        Curve(_ => 1).Take(18).ToArray(),
        Curve(l => l == 4 ? -1 : 1),
        Curve(l => l == 4 ? LevelTuning.MaxHpGainPerLevel + 1 : 1),
    };

    [Theory]
    [MemberData(nameof(BadGains))]
    public void A_bad_max_hp_gain_list_falls_back_to_the_default(int[]? gains)
    {
        var s = new LevelTuning { MaxHpPerLevel = gains!, MaxMpPerLevel = Curve(_ => 3) }.Sanitized(out var problems);
        Assert.Equal(LevelTuning.DefaultMaxHpPerLevel, s.MaxHpPerLevel);
        Assert.Equal(Curve(_ => 3), s.MaxMpPerLevel);
        Assert.Single(problems);
        Assert.Contains(nameof(LevelTuning.MaxHpPerLevel), problems[0]);
    }

    [Fact]
    public void A_bad_max_mp_gain_falls_back_and_zero_gains_are_kept()
    {
        var s = new LevelTuning { MaxHpPerLevel = Curve(_ => 0), MaxMpPerLevel = Curve(l => l == 9 ? LevelTuning.MaxMpGainPerLevel + 1 : 1) }
            .Sanitized(out var problems);
        Assert.Equal(Curve(_ => 0), s.MaxHpPerLevel);
        Assert.Equal(LevelTuning.DefaultMaxMpPerLevel, s.MaxMpPerLevel);
        Assert.Single(problems);
        Assert.Contains(nameof(LevelTuning.MaxMpPerLevel), problems[0]);
    }

    [Fact]
    public void Sanitizing_copies_custom_gain_lists()
    {
        var hp = Curve(_ => 5);
        var mp = Curve(_ => 1);
        var s = new LevelTuning { MaxHpPerLevel = hp, MaxMpPerLevel = mp }.Sanitized(out _);
        hp[0] = 999;
        mp[0] = 999;
        Assert.Equal(5, s.MaxHpBonusAt(2));
        Assert.Equal(1, s.MaxMpBonusAt(2));
    }
}
