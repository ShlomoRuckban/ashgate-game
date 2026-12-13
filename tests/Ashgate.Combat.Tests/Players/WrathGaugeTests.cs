using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Players;

public class WrathGaugeTests
{
    private static readonly WrathTuning Tuning = new() { Max = 1000, DealtPerHp = 2, TakenPerHp = 5, PerfectGuardFill = 150 };

    private static WrathGauge Unlocked(WrathTuning? tuning = null)
    {
        var gauge = new WrathGauge(tuning ?? Tuning);
        gauge.Unlock();
        return gauge;
    }

    private static WrathGauge Full()
    {
        var gauge = Unlocked();
        Assert.True(gauge.OnHitDealt(500, byUltimate: false));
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
    public void Locked_nothing_fills()
    {
        var gauge = new WrathGauge(Tuning);
        Assert.False(gauge.OnHitDealt(10_000, byUltimate: false));
        Assert.False(gauge.OnHitTaken(HitOutcome.Hit, 100));
        Assert.False(gauge.OnHitTaken(HitOutcome.PerfectGuard, 0));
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
    public void Dealt_damage_fills_at_its_rate()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(30, byUltimate: false));
        Assert.Equal(60, gauge.Current);
    }

    [Fact]
    public void Taken_damage_fills_at_its_rate()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitTaken(HitOutcome.Hit, 30));
        Assert.Equal(150, gauge.Current);
        Assert.False(gauge.OnHitTaken(HitOutcome.GuardBroken, 10));
        Assert.Equal(200, gauge.Current);
    }

    [Fact]
    public void It_stops_at_max()
    {
        var gauge = Unlocked();
        Assert.True(gauge.OnHitDealt(10_000, byUltimate: false));
        Assert.Equal(1000, gauge.Current);
        Assert.True(gauge.IsFull);
        Assert.False(gauge.OnHitTaken(HitOutcome.Hit, 50));
        Assert.Equal(1000, gauge.Current);
    }

    [Fact]
    public void It_reports_full_on_the_exact_hit_that_fills_it()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(499, byUltimate: false));
        Assert.Equal(998, gauge.Current);
        Assert.False(gauge.IsFull);
        Assert.True(gauge.OnHitDealt(1, byUltimate: false));
        Assert.True(gauge.IsFull);
        // Further hits on a full gauge don't report filling again.
        Assert.False(gauge.OnHitDealt(1, byUltimate: false));
    }

    [Fact]
    public void A_taken_hit_can_fill_it()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitTaken(HitOutcome.Hit, 199));
        Assert.True(gauge.OnHitTaken(HitOutcome.Hit, 1));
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
        gauge.OnHitDealt(removed, byUltimate: false);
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
        gauge.OnHitDealt(removed, byUltimate: false);
        Assert.Equal(20 * Tuning.DealtPerHp, gauge.Current);

        // At the floor a hit removes nothing and fills nothing.
        gauge.OnHitDealt(boss.TakeDamage(50, 3), byUltimate: false);
        Assert.Equal(20 * Tuning.DealtPerHp, gauge.Current);
    }

    [Fact]
    public void Taken_damage_counts_only_the_hp_the_player_lost()
    {
        var life = new PlayerLife(1, new PlayerLifeTuning { MaxHp = 40 });
        var gauge = Unlocked();
        life.TakeDamage(100, 1, null);
        Assert.Equal(40, life.LastDamageTaken);
        gauge.OnHitTaken(HitOutcome.Hit, life.LastDamageTaken);
        Assert.Equal(40 * Tuning.TakenPerHp, gauge.Current);
    }

    [Fact]
    public void A_block_fills_nothing()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitTaken(HitOutcome.Blocked, 0));
        Assert.False(gauge.OnHitTaken(HitOutcome.Blocked, 25));
        Assert.Equal(0, gauge.Current);
    }

    [Theory]
    [InlineData(HitOutcome.Invulnerable)]
    [InlineData(HitOutcome.GodMode)]
    public void An_avoided_hit_fills_nothing(HitOutcome outcome)
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitTaken(outcome, 25));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void A_perfect_guard_fills_the_flat_amount()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitTaken(HitOutcome.PerfectGuard, 0));
        Assert.Equal(150, gauge.Current);
        // The flat amount, whatever HP number comes with it.
        Assert.False(gauge.OnHitTaken(HitOutcome.PerfectGuard, 40));
        Assert.Equal(300, gauge.Current);
    }

    [Fact]
    public void Hits_of_the_ultimate_fill_nothing()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(400, byUltimate: true));
        Assert.Equal(0, gauge.Current);
    }

    [Fact]
    public void Negative_or_zero_hp_fills_nothing()
    {
        var gauge = Unlocked();
        Assert.False(gauge.OnHitDealt(-50, byUltimate: false));
        Assert.False(gauge.OnHitDealt(0, byUltimate: false));
        Assert.False(gauge.OnHitTaken(HitOutcome.Hit, -50));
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
        gauge.OnHitDealt(499, byUltimate: false);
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
        Assert.True(gauge.OnHitDealt(500, byUltimate: false));
    }

    [Fact]
    public void Large_hits_do_not_overflow()
    {
        var gauge = Unlocked(new WrathTuning { Max = WrathTuning.MaxMax, DealtPerHp = WrathTuning.MaxPerHp });
        Assert.True(gauge.OnHitDealt(int.MaxValue, byUltimate: false));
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
