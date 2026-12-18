using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;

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
        var t = new WrathTuning
        {
            Max = 1, DealtPerHp = 0, TakenPerHp = WrathTuning.MaxPerHp, PerfectGuardRollMin = 0, PerfectGuardRollMax = 1,
            RoomsPerFill = 0.5, FeelPerfectGuardsPerKiloHp = 0, FeelHpLostPerKiloHp = WrathTuning.MaxFeelPerKiloHp,
            DamageOnlyMinRoomsPerFill = WrathTuning.MaxRoomsPerFill, FeelMaxDamageShare = 1,
        };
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
        var s = new WrathTuning { DealtPerHp = rate, TakenPerHp = rate }.Sanitized(out var problems);
        Assert.Equal(d.DealtPerHp, s.DealtPerHp);
        Assert.Equal(d.TakenPerHp, s.TakenPerHp);
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void A_negative_roll_low_end_falls_back()
    {
        var s = new WrathTuning { PerfectGuardRollMin = -1 }.Sanitized(out var problems);
        Assert.Equal(new WrathTuning().PerfectGuardRollMin, s.PerfectGuardRollMin);
        Assert.Single(problems);
    }

    [Fact]
    public void A_roll_high_end_below_the_low_end_falls_back()
    {
        var s = new WrathTuning { PerfectGuardRollMin = 800, PerfectGuardRollMax = 700 }.Sanitized(out var problems);
        Assert.Equal(800, s.PerfectGuardRollMin);
        Assert.Equal(new WrathTuning().PerfectGuardRollMax, s.PerfectGuardRollMax);
        Assert.Single(problems);
    }

    [Fact]
    public void Roll_ends_above_a_small_max_fall_back_inside_it()
    {
        var s = new WrathTuning { Max = 300 }.Sanitized(out var problems);
        Assert.Equal(300, s.Max);
        Assert.InRange(s.PerfectGuardRollMin, 0, 300);
        Assert.InRange(s.PerfectGuardRollMax, s.PerfectGuardRollMin, 300);
        Assert.Equal(2, problems.Count);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.49)]
    [InlineData(20.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_bad_rooms_per_fill_falls_back(double rooms)
    {
        var s = new WrathTuning { RoomsPerFill = rooms, DamageOnlyMinRoomsPerFill = rooms }.Sanitized(out var problems);
        Assert.Equal(new WrathTuning().RoomsPerFill, s.RoomsPerFill);
        Assert.Equal(new WrathTuning().DamageOnlyMinRoomsPerFill, s.DamageOnlyMinRoomsPerFill);
        Assert.Equal(2, problems.Count);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(WrathTuning.MaxFeelPerKiloHp + 1)]
    [InlineData(double.NaN)]
    public void Bad_feel_estimates_fall_back(double value)
    {
        var d = new WrathTuning();
        var s = new WrathTuning { FeelPerfectGuardsPerKiloHp = value, FeelHpLostPerKiloHp = value }.Sanitized(out var problems);
        Assert.Equal(d.FeelPerfectGuardsPerKiloHp, s.FeelPerfectGuardsPerKiloHp);
        Assert.Equal(d.FeelHpLostPerKiloHp, s.FeelHpLostPerKiloHp);
        Assert.Equal(2, problems.Count);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void A_bad_damage_share_falls_back(double share)
    {
        var s = new WrathTuning { FeelMaxDamageShare = share }.Sanitized(out var problems);
        Assert.Equal(new WrathTuning().FeelMaxDamageShare, s.FeelMaxDamageShare);
        Assert.Single(problems);
    }

    [Fact]
    public void The_roll_range_takes_passive_changes()
    {
        var t = new WrathTuning { PerfectGuardRollMin = 500, PerfectGuardRollMax = 1000 };
        Assert.Equal((500, 1000), t.PerfectGuardRoll());
        Assert.Equal((500, 1250), t.PerfectGuardRoll(new PassiveEffects { WrathRollMaxAdd = 250 }));
        Assert.Equal((600, 1000), t.PerfectGuardRoll(new PassiveEffects { WrathRollMinAdd = 100 }));
    }

    [Fact]
    public void The_roll_range_never_goes_below_zero_or_past_the_gauge()
    {
        var t = new WrathTuning { PerfectGuardRollMin = 500, PerfectGuardRollMax = 1000 };
        Assert.Equal((0, 1000), t.PerfectGuardRoll(minAdd: -5000));
        Assert.Equal((0, 0), t.PerfectGuardRoll(minAdd: -5000, maxAdd: -5000));
        Assert.Equal((t.Max, t.Max), t.PerfectGuardRoll(minAdd: int.MaxValue, maxAdd: int.MaxValue));
        // A low end raised past the high end drags the high end up with it.
        Assert.Equal((1500, 1500), t.PerfectGuardRoll(minAdd: 1000));
    }
}
