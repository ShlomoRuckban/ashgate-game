using Ashgate.Combat.Players;

namespace Ashgate.Combat.Tests.Players;

public class MpPoolTests
{
    private static void Tick(MpPool pool, int ticks)
    {
        for (var i = 0; i < ticks; i++) pool.Tick();
    }

    [Fact]
    public void A_new_pool_is_full()
    {
        var pool = new MpPool(new MpTuning());
        Assert.Equal(100, pool.Max);
        Assert.Equal(100, pool.Current);
        Assert.Empty(pool.Problems);
    }

    [Fact]
    public void Five_per_second_gives_one_point_every_twelve_ticks()
    {
        var pool = new MpPool(new MpTuning());
        Assert.True(pool.TrySpend(100));
        Tick(pool, 11);
        Assert.Equal(0, pool.Current);
        pool.Tick();
        Assert.Equal(1, pool.Current);
        Tick(pool, 60 - 12);
        Assert.Equal(5, pool.Current);
    }

    [Fact]
    public void Regen_reaches_max_and_stops()
    {
        var pool = new MpPool(new MpTuning());
        pool.TrySpend(100);
        Tick(pool, 20 * 60 - 1);
        Assert.Equal(99, pool.Current);
        pool.Tick();
        Assert.Equal(100, pool.Current);
        Tick(pool, 600);
        Assert.Equal(100, pool.Current);
    }

    [Fact]
    public void A_fractional_rate_counts_exactly()
    {
        var pool = new MpPool(new MpTuning { RegenPerSecond = 2.5 });
        pool.TrySpend(50);
        Tick(pool, 23);
        Assert.Equal(50, pool.Current);
        pool.Tick();
        Assert.Equal(51, pool.Current);
        Tick(pool, 240 - 24);
        Assert.Equal(60, pool.Current);
    }

    [Fact]
    public void A_fast_rate_fills_several_points_a_tick_and_stops_at_max()
    {
        var pool = new MpPool(new MpTuning { MaxMp = 40, RegenPerSecond = MpTuning.MaxRegenPerSecond });
        pool.TrySpend(40);
        pool.Tick();
        Assert.Equal(16, pool.Current);
        pool.Tick();
        Assert.Equal(33, pool.Current);
        pool.Tick();
        Assert.Equal(40, pool.Current);
        Tick(pool, 3);
        Assert.Equal(40, pool.Current);
    }

    [Fact]
    public void Nothing_is_stored_toward_the_next_point_while_full()
    {
        var pool = new MpPool(new MpTuning());
        Tick(pool, 100);
        pool.TrySpend(1);
        Tick(pool, 11);
        Assert.Equal(99, pool.Current);
        pool.Tick();
        Assert.Equal(100, pool.Current);
    }

    [Fact]
    public void A_zero_rate_never_regenerates()
    {
        var pool = new MpPool(new MpTuning { RegenPerSecond = 0 });
        pool.TrySpend(30);
        Tick(pool, 6000);
        Assert.Equal(70, pool.Current);
    }

    [Fact]
    public void A_spend_larger_than_current_spends_nothing()
    {
        var pool = new MpPool(new MpTuning());
        Assert.True(pool.TrySpend(70));
        Assert.False(pool.CanPay(31));
        Assert.False(pool.TrySpend(31));
        Assert.Equal(30, pool.Current);
        Assert.True(pool.TrySpend(30));
        Assert.Equal(0, pool.Current);
    }

    [Fact]
    public void A_free_spend_always_pays_and_a_negative_one_never_does()
    {
        var pool = new MpPool(new MpTuning());
        pool.TrySpend(100);
        Assert.True(pool.TrySpend(0));
        Assert.False(pool.TrySpend(-5));
        Assert.Equal(0, pool.Current);
    }

    [Fact]
    public void Refill_goes_to_max_and_drops_the_partial_point()
    {
        var pool = new MpPool(new MpTuning());
        pool.TrySpend(50);
        Tick(pool, 11);
        pool.Refill();
        Assert.Equal(100, pool.Current);
        pool.TrySpend(1);
        Tick(pool, 11);
        Assert.Equal(99, pool.Current);
        pool.Tick();
        Assert.Equal(100, pool.Current);
    }

    [Theory]
    [InlineData(40, 40)]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(250, 100)]
    public void Set_clamps_to_0_and_max(int value, int expected)
    {
        var pool = new MpPool(new MpTuning());
        pool.Set(value);
        Assert.Equal(expected, pool.Current);
    }

    [Fact]
    public void Set_drops_the_partial_point()
    {
        var pool = new MpPool(new MpTuning());
        pool.TrySpend(50);
        Tick(pool, 11);
        pool.Set(40);
        // A full step (12 ticks at 5/s) after the set, not the one tick left before it.
        Tick(pool, 11);
        Assert.Equal(40, pool.Current);
        pool.Tick();
        Assert.Equal(41, pool.Current);
    }

    [Fact]
    public void GiveBack_keeps_the_partial_point_below_max_and_stops_at_max()
    {
        var pool = new MpPool(new MpTuning());
        pool.TrySpend(50);
        Tick(pool, 11);
        pool.GiveBack(10);
        Assert.Equal(60, pool.Current);
        pool.Tick();
        Assert.Equal(61, pool.Current);
        pool.GiveBack(0);
        pool.GiveBack(-5);
        Assert.Equal(61, pool.Current);
        pool.GiveBack(int.MaxValue);
        Assert.Equal(pool.Max, pool.Current);
    }

    [Fact]
    public void Bad_tuning_is_sanitized_and_reported()
    {
        var pool = new MpPool(new MpTuning { MaxMp = -3, RegenPerSecond = double.NaN });
        Assert.Equal(100, pool.Max);
        Assert.Equal(100, pool.Current);
        Assert.Equal(5.0, pool.Tuning.RegenPerSecond);
        Assert.Equal(2, pool.Problems.Count);
    }

    [Fact]
    public void A_max_bonus_raises_max_and_current_by_the_same_amount()
    {
        var pool = new MpPool(new MpTuning());
        Assert.True(pool.TrySpend(50));
        pool.SetMaxBonus(4);
        Assert.Equal(104, pool.Max);
        Assert.Equal(54, pool.Current);
        Assert.Equal(4, pool.MaxBonus);
        pool.SetMaxBonus(4);
        Assert.Equal(54, pool.Current);
    }

    [Fact]
    public void A_full_pool_stays_full_when_the_bonus_grows()
    {
        var pool = new MpPool(new MpTuning());
        pool.SetMaxBonus(18);
        Assert.Equal(118, pool.Current);
        Assert.Equal(118, pool.Max);
    }

    [Fact]
    public void A_smaller_bonus_lowers_max_and_current_but_not_below_0()
    {
        var pool = new MpPool(new MpTuning());
        pool.SetMaxBonus(30);
        Assert.True(pool.TrySpend(110));
        Assert.Equal(20, pool.Current);
        pool.SetMaxBonus(0);
        Assert.Equal(100, pool.Max);
        Assert.Equal(0, pool.Current);
        pool.SetMaxBonus(-5);
        Assert.Equal(0, pool.MaxBonus);
    }

    [Fact]
    public void Regen_fills_up_to_the_raised_max()
    {
        var pool = new MpPool(new MpTuning());
        pool.SetMaxBonus(2);
        Assert.True(pool.TrySpend(1));
        Tick(pool, 12);
        Assert.Equal(102, pool.Current);
        Tick(pool, 120);
        Assert.Equal(102, pool.Current);
    }

    [Fact]
    public void A_raised_item_max_never_raises_current_mp_and_regen_fills_the_new_room()
    {
        var pool = new MpPool(new MpTuning());
        pool.SetItemMax(50);
        Assert.Equal(150, pool.Max);
        Assert.Equal(100, pool.Current);
        Assert.Equal(50, pool.ItemMax);
        Tick(pool, 12);
        Assert.Equal(101, pool.Current);
    }

    [Fact]
    public void A_lowered_item_max_only_keeps_current_mp_inside_the_new_max()
    {
        var pool = new MpPool(new MpTuning());
        pool.SetItemMax(50);
        pool.Refill();
        pool.SetItemMax(20);
        Assert.Equal((120, 120), (pool.Current, pool.Max));
        Assert.True(pool.TrySpend(40));
        pool.SetItemMax(0);
        Assert.Equal((80, 100), (pool.Current, pool.Max));
        pool.SetItemMax(-5);
        Assert.Equal(0, pool.ItemMax);
        pool.SetItemMax(int.MaxValue);
        Assert.Equal(MpPool.MaxMaxBonus, pool.ItemMax);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(70)]
    public void Taking_an_item_max_off_and_putting_it_back_never_creates_mp(int start)
    {
        var pool = new MpPool(new MpTuning());
        pool.SetItemMax(50);
        pool.Set(start);
        for (var i = 0; i < 5; i++)
        {
            pool.SetItemMax(0);
            Assert.True(pool.Current <= start);
            pool.SetItemMax(50);
            Assert.True(pool.Current <= start);
        }
        Assert.Equal(start, pool.Current);
        Assert.Equal(150, pool.Max);
    }

    [Fact]
    public void The_item_max_adds_to_the_level_and_passive_bonuses_under_one_limit()
    {
        var pool = new MpPool(new MpTuning());
        pool.SetMaxBonus(10);
        pool.SetPassiveMax(5);
        pool.SetItemMax(50);
        Assert.Equal(165, pool.Max);
        Assert.Equal(115, pool.Current);
        pool.SetMaxBonus(MpPool.MaxMaxBonus);
        pool.SetPassiveMax(MpPool.MaxMaxBonus);
        pool.SetItemMax(MpPool.MaxMaxBonus);
        Assert.Equal(100 + MpPool.MaxMaxBonus, pool.Max);
    }
}
