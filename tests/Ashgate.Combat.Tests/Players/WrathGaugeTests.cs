using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Players;

public class WrathGaugeTests
{
    private static readonly WrathTuning Tuning = new()
    {
        Max = 1000, DealtPerHp = 2, TakenPerHp = 5, PerfectGuardRollMin = 50, PerfectGuardRollMax = 100,
    };

    private static WrathGauge Unlocked(WrathTuning? tuning = null)
    {
        var gauge = new WrathGauge(tuning ?? Tuning);
        gauge.Unlock();
        return gauge;
    }

    /// <summary>A hit taken, not lethal, outside the player's ultimate, with no perfect-guard roll unless said.</summary>
    private static bool Taken(WrathGauge gauge, HitOutcome outcome, int hp, int roll = 0, bool killed = false, bool duringOwnUltimate = false) =>
        gauge.OnHitTaken(outcome, hp, killed, duringOwnUltimate, roll);

    private static WrathGauge Full()
    {
        var gauge = Unlocked();
        Assert.True(gauge.OnHitDealt(500));
        return gauge;
    }

    [Fact]
    public void A_new_gauge_is_locked_and_empty()
    {
        var gauge = new WrathGauge(Tuning);
        Assert.False(gauge.IsUnlocked);
        Assert.Equal(0, gauge.Current);
        Assert.Equal(1000, gauge.Max);
        Assert.False(gauge.IsFull);
        Assert.Empty(gauge.Problems);
    }

    [Fact]
    public void The_fill_scale_multiplies_every_fill_rounded_to_whole_points()
    {
        var gauge = Unlocked();
        Assert.Equal(1.0, gauge.FillScale);
        gauge.SetFillScale(1.5);
        gauge.OnHitDealt(3);
        Assert.Equal(9, gauge.Current);
        Taken(gauge, HitOutcome.Hit, 5);
        Assert.Equal(9 + 38, gauge.Current);
        Taken(gauge, HitOutcome.PerfectGuard, 0, roll: 60);
        Assert.Equal(9 + 38 + 90, gauge.Current);
        gauge.SetFillScale(0);
        Assert.False(gauge.OnHitDealt(100));
        Assert.Equal(137, gauge.Current);
    }

    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(-2.0, 0.0)]
    [InlineData(50.0, WrathGauge.MaxFillScale)]
    public void A_fill_scale_out_of_range_is_kept_in_it(double scale, double kept)
    {
        var gauge = Unlocked();
        gauge.SetFillScale(scale);
        Assert.Equal(kept, gauge.FillScale);
    }

    [Fact]
    public void Refill_fills_an_unlocked_gauge_and_is_refused_while_locked()
    {
        var locked = new WrathGauge(Tuning);
        Assert.False(locked.Refill());
        Assert.Equal(0, locked.Current);
        var gauge = Unlocked();
        gauge.OnHitDealt(10);
        Assert.True(gauge.Refill());
        Assert.True(gauge.IsFull);
    }

    [Fact]
    public void Locked_nothing_fills()
    {
        var gauge = new WrathGauge(Tuning);
        Assert.False(gauge.OnHitDealt(10_000));
        Assert.False(Taken(gauge, HitOutcome.Hit, 100));
        Assert.False(Taken(gauge, HitOutcome.PerfectGuard, 0));
        Assert.Equal(0, gauge.Current);
        Assert.False(gauge.IsFull);
        Assert.False(gauge.TryUse());
    }

    [Fact]
    public void Unlocking_starts_empty()
    {
        var gauge = Unlocked();
        Assert.True(gauge.IsUnlocked);
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void Unlocking_again_keeps_the_gauge()
    {
        var gauge = Unlocked();
        gauge.OnHitDealt(100);
        gauge.Unlock();
        Assert.Equal(200, gauge.Current);
    }

    [Fact]
    public void The_dev_setter_clamps_and_is_refused_while_locked()
    {
        var locked = new WrathGauge(Tuning);
        Assert.False(locked.DevSet(1000));
        Assert.Equal(0, locked.Current);

        var gauge = Unlocked();
        Assert.True(gauge.DevSet(5000));
        Assert.Equal(1000, gauge.Current);
        Assert.True(gauge.IsFull);
        Assert.True(gauge.DevSet(-3));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void Dealt_damage_fills_at_its_rate()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(30));
        Assert.Equal(60, gauge.Current);
    }

    [Fact]
    public void Taken_damage_fills_at_its_rate()
    {
        var gauge = Unlocked();
        Assert.False(Taken(gauge, HitOutcome.Hit, 30));
        Assert.Equal(150, gauge.Current);
        Assert.False(Taken(gauge, HitOutcome.GuardBroken, 10));
        Assert.Equal(200, gauge.Current);
    }

    [Fact]
    public void It_stops_at_max()
    {
        var gauge = Unlocked();
        Assert.True(gauge.OnHitDealt(10_000));
        Assert.Equal(1000, gauge.Current);
        Assert.True(gauge.IsFull);
        Assert.False(Taken(gauge, HitOutcome.Hit, 50));
        Assert.Equal(1000, gauge.Current);
    }

    [Fact]
    public void It_reports_full_on_the_exact_hit_that_fills_it()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(499));
        Assert.Equal(998, gauge.Current);
        Assert.False(gauge.IsFull);
        Assert.True(gauge.OnHitDealt(1));
        Assert.True(gauge.IsFull);
        // Further hits on a full gauge don't report filling again.
        Assert.False(gauge.OnHitDealt(1));
    }

    [Fact]
    public void A_taken_hit_can_fill_it()
    {
        var gauge = Unlocked();
        Assert.False(Taken(gauge, HitOutcome.Hit, 199));
        Assert.True(Taken(gauge, HitOutcome.Hit, 1));
        Assert.True(gauge.IsFull);
    }

    [Fact]
    public void Overkill_counts_only_the_hp_removed()
    {
        var target = new TargetHealth(new HealthTuning { MaxHp = 60, AtZero = HealthAtZero.Die });
        Assert.Equal(50, target.TakeDamage(50, 1));
        var gauge = Unlocked();
        var removed = target.TakeDamage(50, 2);
        Assert.Equal(10, removed);
        gauge.OnHitDealt(removed);
        Assert.Equal(10 * Tuning.DealtPerHp, gauge.Current);
    }

    [Fact]
    public void A_hit_held_at_a_boss_phase_floor_counts_what_it_removed()
    {
        var boss = new TargetHealth(new HealthTuning { MaxHp = 1000, AtZero = HealthAtZero.Die }) { MinHp = 500 };
        Assert.Equal(480, boss.TakeDamage(480, 1));
        var gauge = Unlocked();

        var removed = boss.TakeDamage(50, 2);
        Assert.Equal(20, removed);
        gauge.OnHitDealt(removed);
        Assert.Equal(20 * Tuning.DealtPerHp, gauge.Current);

        // At the floor a hit removes nothing and fills nothing.
        gauge.OnHitDealt(boss.TakeDamage(50, 3));
        Assert.Equal(20 * Tuning.DealtPerHp, gauge.Current);
    }

    [Fact]
    public void Taken_damage_fills_by_what_the_player_life_reports()
    {
        var life = new PlayerLife(1, new PlayerLifeTuning { MaxHp = 100 });
        var gauge = Unlocked();
        var events = life.TakeDamage(30, 1, null);
        Assert.Equal(30, life.LastDamageTaken);
        Assert.Equal(LifeEvents.None, events & LifeEvents.Died);
        Taken(gauge, HitOutcome.Hit, life.LastDamageTaken);
        Assert.Equal(30 * Tuning.TakenPerHp, gauge.Current);
    }

    [Fact]
    public void A_block_fills_nothing()
    {
        var gauge = Unlocked();
        Assert.False(Taken(gauge, HitOutcome.Blocked, 0));
        Assert.False(Taken(gauge, HitOutcome.Blocked, 25));
        Assert.Equal(0, gauge.Current);
    }

    [Theory]
    [InlineData(HitOutcome.Invulnerable)]
    [InlineData(HitOutcome.GodMode)]
    public void An_avoided_hit_fills_nothing(HitOutcome outcome)
    {
        var gauge = Unlocked();
        Assert.False(Taken(gauge, outcome, 25));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void A_perfect_guard_fills_by_its_roll_whatever_hp_it_stopped()
    {
        var gauge = Unlocked();
        Assert.False(Taken(gauge, HitOutcome.PerfectGuard, 40, roll: 70));
        Assert.Equal(70, gauge.Current);
        Assert.False(Taken(gauge, HitOutcome.PerfectGuard, 0, roll: 55));
        Assert.Equal(125, gauge.Current);
    }

    [Fact]
    public void Every_perfect_guard_pays_even_on_the_same_guard_press()
    {
        var gauge = Unlocked();
        Taken(gauge, HitOutcome.PerfectGuard, 40, roll: 60);
        Taken(gauge, HitOutcome.PerfectGuard, 40, roll: 60);
        Taken(gauge, HitOutcome.PerfectGuard, 40, roll: 60);
        Assert.Equal(180, gauge.Current);
    }

    [Fact]
    public void A_perfect_guard_with_no_roll_pays_nothing()
    {
        var gauge = Unlocked();
        Assert.False(Taken(gauge, HitOutcome.PerfectGuard, 40));
        Assert.False(Taken(gauge, HitOutcome.PerfectGuard, 40, roll: -30));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void A_perfect_guard_while_locked_fills_nothing()
    {
        var gauge = new WrathGauge(Tuning);
        Assert.False(Taken(gauge, HitOutcome.PerfectGuard, 40, roll: 100));
        gauge.Unlock();
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void The_killing_blow_fills_nothing_and_empties_the_gauge()
    {
        var life = new PlayerLife(1, new PlayerLifeTuning { MaxHp = 40 });
        var gauge = Unlocked();
        gauge.OnHitDealt(400);
        Assert.Equal(800, gauge.Current);

        var events = life.TakeDamage(100, 1, null);
        Assert.True((events & LifeEvents.Died) != 0);
        Assert.False(gauge.OnHitTaken(HitOutcome.Hit, life.LastDamageTaken, killed: (events & LifeEvents.Died) != 0, duringOwnUltimate: false));
        Assert.Equal(0, gauge.Current);
        Assert.False(gauge.IsFull);
    }

    [Fact]
    public void A_killing_blow_that_would_fill_it_does_not_leave_it_full()
    {
        var gauge = Unlocked();
        gauge.OnHitDealt(499);
        Assert.False(Taken(gauge, HitOutcome.Hit, 200, killed: true));
        Assert.Equal(0, gauge.Current);
    }

    [Theory]
    [InlineData(HitOutcome.Hit, 0)]
    [InlineData(HitOutcome.GuardBroken, 0)]
    [InlineData(HitOutcome.PerfectGuard, 100)]
    public void Hits_taken_during_the_players_own_ultimate_fill_nothing(HitOutcome outcome, int roll)
    {
        var gauge = Unlocked();
        Assert.False(Taken(gauge, outcome, 40, roll, duringOwnUltimate: true));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void Hits_of_the_ultimate_fill_nothing()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(400, fills: false));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void Negative_or_zero_hp_fills_nothing()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(-50));
        Assert.False(gauge.OnHitDealt(0));
        Assert.False(Taken(gauge, HitOutcome.Hit, -50));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void Using_it_empties_a_full_gauge()
    {
        var gauge = Full();
        Assert.True(gauge.TryUse());
        Assert.Equal(0, gauge.Current);
        Assert.False(gauge.IsFull);
        Assert.True(gauge.IsUnlocked);
    }

    [Fact]
    public void Using_it_is_refused_when_not_full()
    {
        var gauge = Unlocked();
        gauge.OnHitDealt(499);
        Assert.False(gauge.TryUse());
        Assert.Equal(998, gauge.Current);
        Assert.False(Unlocked().TryUse());
    }

    [Fact]
    public void Using_it_twice_needs_a_refill()
    {
        var gauge = Full();
        Assert.True(gauge.TryUse());
        Assert.False(gauge.TryUse());
    }

    [Fact]
    public void Death_or_run_start_empties_it_and_keeps_it_unlocked()
    {
        var gauge = Full();
        gauge.Empty();
        Assert.Equal(0, gauge.Current);
        Assert.False(gauge.IsFull);
        Assert.True(gauge.IsUnlocked);
        Assert.True(gauge.OnHitDealt(500));
    }

    [Fact]
    public void Locking_empties_and_hides_it()
    {
        var gauge = Full();
        gauge.Lock();
        Assert.False(gauge.IsUnlocked);
        Assert.Equal(0, gauge.Current);
        Assert.False(gauge.OnHitDealt(500));
        gauge.Unlock();
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void The_fraction_follows_the_points()
    {
        var gauge = Unlocked();
        gauge.OnHitDealt(125);
        Assert.Equal(0.25f, gauge.Fraction);
    }

    [Fact]
    public void Large_hits_do_not_overflow()
    {
        var gauge = Unlocked(new WrathTuning { Max = WrathTuning.MaxMax, DealtPerHp = WrathTuning.MaxPerHp });
        Assert.True(gauge.OnHitDealt(int.MaxValue));
        Assert.Equal(WrathTuning.MaxMax, gauge.Current);
    }

    [Fact]
    public void Bad_tuning_is_sanitized_on_construction()
    {
        var gauge = new WrathGauge(new WrathTuning { Max = 0, TakenPerHp = -3 });
        Assert.Equal(new WrathTuning().Max, gauge.Max);
        Assert.Equal(new WrathTuning().TakenPerHp, gauge.Tuning.TakenPerHp);
        Assert.Equal(2, gauge.Problems.Count);
    }
}
