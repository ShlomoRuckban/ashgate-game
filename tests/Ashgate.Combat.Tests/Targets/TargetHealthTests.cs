using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Targets;

public class TargetHealthTests
{
    private static TargetHealth Health(int max = 100, int refill = 30) => new(new HealthTuning { MaxHp = max, RefillTicks = refill });

    [Fact]
    public void Starts_full()
    {
        var h = Health(250);
        Assert.Equal(250, h.Hp);
        Assert.Equal(250, h.MaxHp);
    }

    [Fact]
    public void Damage_lowers_hp_by_the_damage()
    {
        var h = Health();
        Assert.Equal(17, h.TakeDamage(17, 0));
        Assert.Equal(83, h.Hp);
        Assert.Equal(0, h.RefillTicksLeft);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    public void No_damage_changes_nothing(int damage)
    {
        var h = Health();
        Assert.Equal(0, h.TakeDamage(damage, 0));
        Assert.Equal(100, h.Hp);
    }

    [Fact]
    public void Hp_stops_at_zero()
    {
        var h = Health();
        h.TakeDamage(60, 0);
        Assert.Equal(40, h.TakeDamage(60, 0));
        Assert.Equal(0, h.Hp);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(90)]
    public void At_zero_it_refills_after_exactly_the_refill_ticks(int refill)
    {
        var h = Health(refill: refill);
        h.TakeDamage(100, 0);
        for (var i = 1; i < refill; i++)
        {
            h.Step();
            Assert.Equal(0, h.Hp);
        }
        h.Step();
        Assert.Equal(100, h.Hp);
        Assert.Equal(0, h.RefillTicksLeft);
    }

    [Fact]
    public void Hits_at_zero_do_not_restart_the_refill()
    {
        var h = Health(refill: 10);
        h.TakeDamage(100, 0);
        for (var i = 0; i < 5; i++) h.Step();
        Assert.Equal(0, h.TakeDamage(50, 0));
        Assert.Equal(5, h.RefillTicksLeft);
        for (var i = 0; i < 5; i++) h.Step();
        Assert.Equal(100, h.Hp);
    }

    [Fact]
    public void Steps_above_zero_change_nothing()
    {
        var h = Health();
        h.TakeDamage(10, 0);
        for (var i = 0; i < 200; i++) h.Step();
        Assert.Equal(90, h.Hp);
    }

    [Fact]
    public void Bad_values_are_replaced()
    {
        var t = new HealthTuning { MaxHp = 0, RefillTicks = -1 }.Sanitized(out var problems);
        Assert.Equal(new HealthTuning(), t);
        Assert.Equal(2, problems.Count);
    }
}
