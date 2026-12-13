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
}
