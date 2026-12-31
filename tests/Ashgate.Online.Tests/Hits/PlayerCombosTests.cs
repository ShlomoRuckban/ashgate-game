using Ashgate.Combat.Combo;
using Ashgate.Combat.Damage;
using Ashgate.Online.Hits;

namespace Ashgate.Online.Tests.Hits;

public class PlayerCombosTests
{
    private static HitEvent Hit(long attacker, HitOutcome outcome = HitOutcome.Hit, int hitStop = 0, bool stops = false) =>
        new((ulong)attacker, 1UL << 62, "l1", 10, outcome, 0, new HitReaction(hitStop, 0, 0), stops);

    private static PlayerCombos Combos(int timeout = 120)
    {
        var combos = new PlayerCombos(new ComboTuning { TimeoutTicks = timeout });
        combos.Join(1, 0);
        combos.Join(2, 0);
        return combos;
    }

    [Fact]
    public void Each_player_s_counter_counts_only_its_own_hits_and_keeps_its_own_max()
    {
        var combos = Combos();
        for (var i = 0; i < 5; i++) combos.Register(Hit(1), 10 + i);
        for (var i = 0; i < 2; i++) combos.Register(Hit(2), 10 + i);
        Assert.Equal((5, 2), (combos.CountOf(1), combos.CountOf(2)));
        combos.EndCombo(1);
        combos.Register(Hit(1), 20);
        Assert.Equal((1, 5, 2), (combos.CountOf(1), combos.MaxOf(1), combos.MaxOf(2)));
    }

    [Fact]
    public void Only_a_landed_hit_adds_and_a_hit_by_no_player_here_is_ignored()
    {
        var combos = Combos();
        combos.Register(Hit(1, HitOutcome.Blocked), 10);
        combos.Register(Hit(1, HitOutcome.Invulnerable), 11);
        combos.Register(Hit(3), 12);
        Assert.Equal(0, combos.CountOf(1));
        Assert.Equal(0, combos.MaxOf(3));
    }

    [Fact]
    public void A_combo_times_out_on_the_server_s_ticks_after_the_timeout()
    {
        var combos = Combos(timeout: 60);
        combos.Register(Hit(1), 100);
        combos.Step(159);
        Assert.Equal(1, combos.CountOf(1));
        combos.Step(160);
        Assert.Equal(0, combos.CountOf(1));
        Assert.Equal(1, combos.MaxOf(1));
    }

    [Fact]
    public void Hit_stop_from_the_swing_s_first_landed_hit_pauses_the_timeout()
    {
        var combos = Combos(timeout: 60);
        combos.Register(Hit(1, hitStop: 10, stops: true), 100);
        combos.Step(169);
        Assert.Equal(1, combos.CountOf(1));
        combos.Step(170);
        Assert.Equal(0, combos.CountOf(1));
    }

    [Fact]
    public void A_hit_that_doesn_t_stop_its_attacker_doesn_t_pause_it()
    {
        var combos = Combos(timeout: 60);
        combos.Register(Hit(1, hitStop: 10, stops: false), 100);
        combos.Step(160);
        Assert.Equal(0, combos.CountOf(1));
    }

    [Fact]
    public void Overlapping_freezes_count_once_the_longest()
    {
        var combos = Combos(timeout: 60);
        combos.Register(Hit(1, hitStop: 10, stops: true), 100);
        // A hit taken 5 ticks later freezes it 8 more: frozen through 113 instead of 110.
        combos.Freeze(1, 105, 8);
        combos.Step(172);
        Assert.Equal(1, combos.CountOf(1));
        combos.Step(173);
        Assert.Equal(0, combos.CountOf(1));
    }

    [Fact]
    public void A_leave_forgets_the_player_and_a_rejoin_keeps_the_counter()
    {
        var combos = Combos();
        combos.Register(Hit(1), 10);
        combos.Join(1, 20);
        Assert.Equal(1, combos.MaxOf(1));
        combos.Leave(1);
        Assert.Equal(0, combos.MaxOf(1));
    }

    [Fact]
    public void A_bad_timeout_falls_back_to_the_default()
    {
        Assert.Equal(new ComboTuning().TimeoutTicks, new PlayerCombos(new ComboTuning { TimeoutTicks = 0 }).Tuning.TimeoutTicks);
    }
}
