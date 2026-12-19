using Ashgate.Combat.Players;

namespace Ashgate.Combat.Tests.Players;

public class MpTuningTests
{
    [Fact]
    public void Defaults_are_clean()
    {
        var t = new MpTuning();
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
        Assert.Equal(100, t.MaxMp);
        Assert.Equal(5.0, t.RegenPerSecond);
        Assert.True(t.RefillOnRevive);
        Assert.True(t.RefillOnBossRoom);
        Assert.True(t.RefillOnRunStart);
    }

    [Fact]
    public void The_shipped_file_refills_on_run_start()
    {
        var shipped = Ashgate.Combat.Tests.Skills.ShippedSkills.Mp();
        Assert.Same(shipped, shipped.Sanitized(out var problems));
        Assert.Empty(problems);
        Assert.True(shipped.RefillOnRunStart);
    }

    [Fact]
    public void Valid_custom_values_are_kept()
    {
        var t = new MpTuning { MaxMp = MpTuning.MaxMaxMp, RegenPerSecond = 0, RefillOnRevive = false, RefillOnBossRoom = false, RefillOnRunStart = false };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
        var edge = t with { MaxMp = 1, RegenPerSecond = MpTuning.MaxRegenPerSecond };
        Assert.Same(edge, edge.Sanitized(out problems));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(MpTuning.MaxMaxMp + 1)]
    public void A_bad_max_falls_back(int max)
    {
        var s = new MpTuning { MaxMp = max, RefillOnRevive = false, RefillOnRunStart = false }.Sanitized(out var problems);
        Assert.Equal(100, s.MaxMp);
        Assert.False(s.RefillOnRevive);
        Assert.False(s.RefillOnRunStart);
        Assert.Single(problems);
        Assert.Contains(nameof(MpTuning.MaxMp), problems[0]);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.5)]
    [InlineData(MpTuning.MaxRegenPerSecond + 0.01)]
    public void A_bad_regen_falls_back(double regen)
    {
        var s = new MpTuning { RegenPerSecond = regen, MaxMp = 50, RefillOnBossRoom = false }.Sanitized(out var problems);
        Assert.Equal(5.0, s.RegenPerSecond);
        Assert.Equal(50, s.MaxMp);
        Assert.False(s.RefillOnBossRoom);
        Assert.Single(problems);
        Assert.Contains(nameof(MpTuning.RegenPerSecond), problems[0]);
    }

    [Theory]
    [InlineData(0.004, 0.0)]
    [InlineData(0.333, 0.33)]
    [InlineData(0.125, 0.13)]
    [InlineData(4.999, 5.0)]
    public void A_rate_finer_than_hundredths_is_rounded_with_a_line(double regen, double rounded)
    {
        var s = new MpTuning { RegenPerSecond = regen }.Sanitized(out var problems);
        Assert.Equal(rounded, s.RegenPerSecond);
        Assert.Single(problems);
        Assert.Contains("hundredths", problems[0]);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.33)]
    [InlineData(2.5)]
    [InlineData(999.99)]
    public void A_rate_in_hundredths_is_kept(double regen)
    {
        var t = new MpTuning { RegenPerSecond = regen };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(5.0, 500)]
    [InlineData(2.5, 250)]
    [InlineData(0.125, 13)]
    [InlineData(0, 0)]
    public void Regen_counts_in_hundredths_per_second(double regen, int hundredths) =>
        Assert.Equal(hundredths, new MpTuning { RegenPerSecond = regen }.RegenHundredthsPerSecond);
}
