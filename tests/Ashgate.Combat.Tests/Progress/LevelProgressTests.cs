using Ashgate.Combat.Progress;

namespace Ashgate.Combat.Tests.Progress;

public class LevelProgressTests
{
    // 10, 20, ... 190: level L needs 10 * (L - 1).
    private static readonly LevelTuning Tuning = new() { ExpPerLevel = [.. Enumerable.Range(1, 19).Select(i => 10 * i)] };

    /// <summary>Total EXP from level 1 to <paramref name="level"/> under <see cref="Tuning"/>.</summary>
    private static long TotalTo(int level) => Enumerable.Range(2, level - 1).Sum(l => (long)Tuning.ExpToReach(l));

    [Fact]
    public void Starts_at_level_1_with_no_exp()
    {
        var p = new LevelProgress(Tuning);
        Assert.Equal(1, p.Level);
        Assert.Equal(0, p.Exp);
        Assert.Equal(10, p.ExpToNext);
        Assert.False(p.AtCap);
    }

    [Fact]
    public void Exp_just_short_of_a_threshold_stays_on_the_level()
    {
        var p = new LevelProgress(Tuning);
        Assert.Equal(0, p.AddExp(9));
        Assert.Equal(1, p.Level);
        Assert.Equal(9, p.Exp);
    }

    [Fact]
    public void Exact_threshold_levels_up_with_nothing_left()
    {
        var p = new LevelProgress(Tuning);
        Assert.Equal(1, p.AddExp(10));
        Assert.Equal(2, p.Level);
        Assert.Equal(0, p.Exp);
        Assert.Equal(20, p.ExpToNext);
    }

    [Fact]
    public void Exp_adds_up_across_calls()
    {
        var p = new LevelProgress(Tuning);
        p.AddExp(6);
        Assert.Equal(1, p.AddExp(4));
        Assert.Equal(2, p.Level);
        Assert.Equal(0, p.Exp);
    }

    [Fact]
    public void One_gain_can_cover_several_levels_and_keeps_the_remainder()
    {
        var p = new LevelProgress(Tuning);
        // 10 + 20 + 30 = 60 reaches level 4; 7 more is toward level 5.
        Assert.Equal(3, p.AddExp(67));
        Assert.Equal(4, p.Level);
        Assert.Equal(7, p.Exp);
        Assert.Equal(40, p.ExpToNext);
    }

    [Fact]
    public void Reaching_the_cap_drops_the_rest_and_stops_counting()
    {
        var p = new LevelProgress(Tuning);
        Assert.Equal(19, p.AddExp(TotalTo(20) + 500));
        Assert.Equal(LevelTuning.LevelCap, p.Level);
        Assert.True(p.AtCap);
        Assert.Equal(0, p.Exp);
        Assert.Equal(0, p.ExpToNext);

        Assert.Equal(0, p.AddExp(1000));
        Assert.Equal(20, p.Level);
        Assert.Equal(0, p.Exp);
    }

    [Fact]
    public void Exact_total_to_the_cap_reaches_it()
    {
        var p = new LevelProgress(Tuning);
        p.AddExp(TotalTo(20) - 1);
        Assert.Equal(19, p.Level);
        Assert.Equal(189, p.Exp);
        Assert.Equal(1, p.AddExp(1));
        Assert.True(p.AtCap);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(long.MinValue)]
    public void Zero_or_negative_exp_adds_nothing(long amount)
    {
        var p = new LevelProgress(Tuning);
        p.AddExp(15);
        Assert.Equal(0, p.AddExp(amount));
        Assert.Equal(2, p.Level);
        Assert.Equal(5, p.Exp);
    }

    [Fact]
    public void A_huge_gain_does_not_overflow()
    {
        var p = new LevelProgress(Tuning);
        p.AddExp(5);
        Assert.Equal(19, p.AddExp(long.MaxValue));
        Assert.True(p.AtCap);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(10, 9)]
    [InlineData(20, 19)]
    public void SetLevel_sets_level_exp_and_points(int level, int points)
    {
        var p = new LevelProgress(new LevelTuning());
        p.AddExp(250);
        p.SetLevel(level, 0);
        Assert.Equal(level, p.Level);
        Assert.Equal(0, p.Exp);
        Assert.Equal(points, p.SkillPointsEarned);
    }

    [Fact]
    public void SetLevel_keeps_exp_below_the_next_threshold()
    {
        var p = new LevelProgress(Tuning);
        p.SetLevel(5, 49);
        Assert.Equal(5, p.Level);
        Assert.Equal(49, p.Exp);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-4, 1)]
    [InlineData(21, 20)]
    [InlineData(int.MaxValue, 20)]
    public void SetLevel_clamps_the_level(int level, int expected)
    {
        var p = new LevelProgress(Tuning);
        p.SetLevel(level, 0);
        Assert.Equal(expected, p.Level);
    }

    [Fact]
    public void SetLevel_carries_exp_over_when_the_curve_is_lower()
    {
        // Saved at level 5 with 70 toward level 6 under a steeper curve; level 6 now needs 50, level 7 60.
        var p = new LevelProgress(Tuning, 5, 70);
        Assert.Equal(6, p.Level);
        Assert.Equal(20, p.Exp);
        p.SetLevel(5, 50 + 60 + 5);
        Assert.Equal(7, p.Level);
        Assert.Equal(5, p.Exp);
    }

    [Fact]
    public void SetLevel_drops_exp_at_the_cap_and_negative_exp()
    {
        var p = new LevelProgress(Tuning, 20, 500);
        Assert.Equal(20, p.Level);
        Assert.Equal(0, p.Exp);
        p.SetLevel(3, -10);
        Assert.Equal(3, p.Level);
        Assert.Equal(0, p.Exp);
    }

    [Fact]
    public void A_curve_of_the_wrong_length_falls_back_instead_of_throwing()
    {
        var p = new LevelProgress(new LevelTuning { ExpPerLevel = [10, 20, 30] });
        Assert.Equal(100, p.ExpToNext);
        Assert.Equal(19, p.AddExp(long.MaxValue));
        Assert.True(p.AtCap);
    }

    [Fact]
    public void Changing_the_callers_curve_later_does_not_change_progress()
    {
        var curve = Enumerable.Range(1, 19).Select(i => 10 * i).ToArray();
        var p = new LevelProgress(new LevelTuning { ExpPerLevel = curve });
        curve[0] = 500;
        Assert.Equal(10, p.ExpToNext);
    }

    [Fact]
    public void Skill_points_follow_the_level()
    {
        var p = new LevelProgress(new LevelTuning());
        Assert.Equal(0, p.SkillPointsEarned);
        p.AddExp(new LevelTuning().ExpToReach(2));
        Assert.Equal(1, p.SkillPointsEarned);
        p.AddExp(long.MaxValue);
        Assert.Equal(19, p.SkillPointsEarned);
    }

    [Fact]
    public void Exp_crossing_two_levels_gives_two_points_and_two_levels_of_gains()
    {
        var p = new LevelProgress(new LevelTuning());
        Assert.Equal(2, p.AddExp(260));
        Assert.Equal(3, p.Level);
        Assert.Equal(10, p.Exp);
        Assert.Equal(2, p.SkillPointsEarned);
        Assert.Equal(20, p.MaxHpBonus);
        Assert.Equal(4, p.MaxMpBonus);
    }

    [Fact]
    public void Total_exp_counts_every_level_reached_plus_the_remainder()
    {
        var p = new LevelProgress(Tuning);
        Assert.Equal(0, p.TotalExp);
        p.AddExp(35);
        Assert.Equal(35, p.TotalExp);
        p.SetLevel(7, 4);
        Assert.Equal(TotalTo(7) + 4, p.TotalExp);
        p.AddExp(long.MaxValue);
        Assert.Equal(TotalTo(LevelTuning.LevelCap), p.TotalExp);
    }

    [Fact]
    public void Gains_follow_the_level_both_ways()
    {
        var p = new LevelProgress(new LevelTuning());
        Assert.Equal(0, p.MaxHpBonus);
        p.SetLevel(10, 0);
        Assert.Equal(90, p.MaxHpBonus);
        Assert.Equal(18, p.MaxMpBonus);
        p.SetLevel(1, 0);
        Assert.Equal(0, p.MaxHpBonus);
        Assert.Equal(0, p.MaxMpBonus);
    }
}
