using Ashgate.Combat.Players;

namespace Ashgate.Combat.Tests.Players;

public class WrathTuningTests
{
    [Fact]
    public void Defaults_are_clean()
    {
        var t = new WrathTuning();
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Valid_custom_values_are_kept()
    {
        var t = new WrathTuning { Max = 1, DealtPerHp = 0, TakenPerHp = WrathTuning.MaxPerHp, PerfectGuardPerHp = 1, RoomsPerFill = 0.5 };
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(WrathTuning.MaxMax + 1)]
    public void A_bad_max_falls_back(int max)
    {
        var s = new WrathTuning { Max = max }.Sanitized(out var problems);
        Assert.Equal(new WrathTuning().Max, s.Max);
        Assert.Single(problems);
        Assert.Contains(nameof(WrathTuning.Max), problems[0]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(WrathTuning.MaxPerHp + 1)]
    public void Bad_rates_fall_back(int rate)
    {
        var d = new WrathTuning();
        var s = new WrathTuning { DealtPerHp = rate, TakenPerHp = rate, PerfectGuardPerHp = rate }.Sanitized(out var problems);
        Assert.Equal(d.DealtPerHp, s.DealtPerHp);
        Assert.Equal(d.TakenPerHp, s.TakenPerHp);
        Assert.Equal(d.PerfectGuardPerHp, s.PerfectGuardPerHp);
        Assert.Equal(3, problems.Count);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.49)]
    [InlineData(20.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_bad_rooms_per_fill_falls_back(double rooms)
    {
        var s = new WrathTuning { RoomsPerFill = rooms }.Sanitized(out var problems);
        Assert.Equal(new WrathTuning().RoomsPerFill, s.RoomsPerFill);
        Assert.Single(problems);
    }
}
