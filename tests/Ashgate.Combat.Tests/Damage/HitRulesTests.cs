using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

public class HitRulesTests
{
    [Theory]
    [InlineData(false, false, HitOutcome.Hit)]
    [InlineData(true, false, HitOutcome.Invulnerable)]
    [InlineData(false, true, HitOutcome.GodMode)]
    [InlineData(true, true, HitOutcome.Invulnerable)]
    public void Resolve(bool invulnerable, bool godMode, HitOutcome expected) =>
        Assert.Equal(expected, HitRules.Resolve(invulnerable, godMode));

    [Fact]
    public void A_target_is_hit_once_per_activation()
    {
        var a = new HitActivation();
        Assert.Equal(HitOutcome.Hit, a.Touch(1, false, false));
        Assert.Null(a.Touch(1, false, false));
        Assert.Null(a.Touch(1, true, false));
        Assert.Equal(HitOutcome.Hit, a.Touch(2, false, false));
    }

    [Fact]
    public void An_avoided_hit_is_reported_once_and_the_target_can_still_be_hit_when_vulnerable()
    {
        var a = new HitActivation();
        Assert.Equal(HitOutcome.Invulnerable, a.Touch(1, true, false));
        Assert.Null(a.Touch(1, true, false));
        Assert.Equal(HitOutcome.Hit, a.Touch(1, false, false));
        Assert.Null(a.Touch(1, false, false));
    }

    [Fact]
    public void Each_kind_of_avoid_is_reported_once_even_when_they_alternate()
    {
        var a = new HitActivation();
        Assert.Equal(HitOutcome.Invulnerable, a.Touch(1, true, false));
        Assert.Equal(HitOutcome.GodMode, a.Touch(1, false, true));
        Assert.Null(a.Touch(1, true, false));
        Assert.Null(a.Touch(1, false, true));
    }

    [Fact]
    public void Reset_starts_a_new_activation()
    {
        var a = new HitActivation();
        a.Touch(1, false, false);
        a.Reset();
        Assert.Equal(HitOutcome.Hit, a.Touch(1, false, false));
    }
}
