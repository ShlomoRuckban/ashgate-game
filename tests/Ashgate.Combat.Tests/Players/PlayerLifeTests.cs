using Ashgate.Combat.Players;
using Ashgate.Combat.Run;

namespace Ashgate.Combat.Tests.Players;

public class PlayerLifeTests
{
    private const ulong P1 = 1;
    private const ulong P2 = 2;
    private const long Start = 100;

    private static readonly PlayerLifeTuning Tuning = new() { MaxHp = 100, ReviveInvulnerableTicks = 30, RevivesPerRun = 3 };

    private static PlayerLife Life(PlayerLifeTuning? tuning = null, ulong id = P1) => new(id, tuning ?? Tuning);

    private static RunTracker Run(int revives = 3, params ulong[] players) => new(Start, players.Length == 0 ? [P1] : players, revives);

    /// <summary>Takes the player from full HP to 0 in one hit on <paramref name="tick"/>.</summary>
    private static LifeEvents Kill(PlayerLife life, long tick, RunTracker? run) => life.TakeDamage(life.Hp, tick, run);

    [Fact]
    public void A_new_life_is_living_at_full_hp()
    {
        var life = Life();
        Assert.Equal(100, life.Hp);
        Assert.Equal(100, life.MaxHp);
        Assert.True(life.IsLiving);
        Assert.Equal(LifeState.Living, life.State);
        Assert.False(life.CanRevive);
        Assert.False(life.IsInvulnerable);
        Assert.Equal(-1, life.DiedTick);
    }

    [Fact]
    public void Damage_lowers_hp_by_its_amount()
    {
        var life = Life();
        Assert.Equal(LifeEvents.DamageTaken, life.TakeDamage(30, 200, null));
        Assert.Equal(70, life.Hp);
        Assert.Equal(30, life.LastDamageTaken);
    }

    [Fact]
    public void Hp_never_goes_below_zero_and_overkill_is_not_counted()
    {
        var life = Life();
        life.TakeDamage(80, 200, null);
        var e = life.TakeDamage(50, 201, null);
        Assert.Equal(0, life.Hp);
        Assert.Equal(20, life.LastDamageTaken);
        Assert.True(e.HasFlag(LifeEvents.Died));
    }

    [Fact]
    public void Death_comes_on_the_exact_tick_of_the_hit_that_reaches_zero()
    {
        var life = Life();
        long tick = 200;
        for (var i = 0; i < 9; i++)
        {
            var e = life.TakeDamage(10, tick++, null);
            Assert.Equal(LifeEvents.DamageTaken, e);
            Assert.True(life.IsLiving);
        }
        Assert.Equal(10, life.Hp);
        var last = life.TakeDamage(10, 517, null);
        Assert.Equal(LifeEvents.DamageTaken | LifeEvents.Died, last);
        Assert.Equal(517, life.DiedTick);
        Assert.Equal(LifeState.Dead, life.State);
        Assert.False(life.IsLiving);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Zero_or_negative_damage_does_nothing(int damage)
    {
        var life = Life();
        Assert.Equal(LifeEvents.None, life.TakeDamage(damage, 200, null));
        Assert.Equal(100, life.Hp);
        Assert.Equal(0, life.LastDamageTaken);
    }

    [Fact]
    public void A_dead_player_takes_no_more_damage()
    {
        var life = Life();
        Kill(life, 200, null);
        Assert.Equal(LifeEvents.None, life.TakeDamage(10, 201, null));
        Assert.Equal(0, life.LastDamageTaken);
        Assert.Equal(200, life.DiedTick);
    }

    [Fact]
    public void A_revive_restores_full_hp_and_starts_the_invulnerable_window()
    {
        var life = Life();
        Kill(life, 200, null);
        Assert.True(life.CanRevive);
        Assert.Equal(LifeEvents.Revived, life.Revive(250, null));
        Assert.True(life.IsLiving);
        Assert.Equal(100, life.Hp);
        Assert.Equal(30, life.ReviveInvulnerableTicksLeft);
        Assert.True(life.IsInvulnerable);
        // Each world tick steps the life before its hits are decided.
        for (var i = 0; i < 30; i++)
        {
            life.Step();
            Assert.True(life.IsInvulnerable, $"tick {i + 1} after the revive");
        }
        life.Step();
        Assert.False(life.IsInvulnerable);
        Assert.Equal(0, life.ReviveInvulnerableTicksLeft);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(120)]
    public void The_invulnerable_window_is_data(int ticks)
    {
        var life = Life(Tuning with { ReviveInvulnerableTicks = ticks });
        Kill(life, 200, null);
        life.Revive(201, null);
        var counted = 0;
        for (var i = 0; i < 1000; i++)
        {
            life.Step();
            if (!life.IsInvulnerable) break;
            counted++;
        }
        Assert.Equal(ticks, counted);
    }

    [Fact]
    public void Acting_ends_the_revive_window()
    {
        var life = Life();
        Kill(life, 200, null);
        life.Revive(201, null);
        life.Step();
        life.Step();
        Assert.True(life.IsInvulnerable);

        Assert.True(life.EndInvulnerabilityOnAction());
        Assert.False(life.IsInvulnerable);
        Assert.Equal(0, life.ReviveInvulnerableTicksLeft);
        life.Step();
        Assert.False(life.IsInvulnerable);
        Assert.False(life.EndInvulnerabilityOnAction());
    }

    [Fact]
    public void Acting_on_the_revive_tick_ends_the_window_before_it_counts()
    {
        var life = Life();
        Kill(life, 200, null);
        life.Revive(201, null);
        life.EndInvulnerabilityOnAction();
        life.Step();
        Assert.False(life.IsInvulnerable);
    }

    [Fact]
    public void A_death_the_run_refuses_is_reported()
    {
        var life = Life();
        var warnings = new List<string>();
        life.Warn = warnings.Add;
        var run = Run();
        // The run already counts this player dead (a duplicate event), so it refuses the death.
        Assert.True(run.RecordDied(P1, 150));
        Kill(life, 200, run);
        Assert.Single(warnings);
        Assert.Contains("refused", warnings[0]);
    }

    [Fact]
    public void A_renamed_life_keeps_its_hp_and_reports_to_the_run_under_the_new_id()
    {
        var life = Life(id: P2);
        life.TakeDamage(40, 150, null);
        var run = Run(3, P1);
        life.UseId(P1);
        Assert.Equal(P1, life.PlayerId);
        Assert.Equal(60, life.Hp);
        Kill(life, 200, run);
        Assert.True(run.StatsOf(P1)!.IsDead);
    }

    [Fact]
    public void A_new_life_takes_the_runs_death_and_out_for_its_id()
    {
        var run = Run(1, P1, P2);
        Kill(Life(), 150, run);
        var fresh = Life();
        Assert.Equal(LifeEvents.Died, fresh.MatchRun(run));
        Assert.True(fresh.CanRevive);
        Assert.Equal(0, fresh.Hp);
        Assert.Equal(LifeEvents.None, fresh.MatchRun(run));
        Assert.Equal(LifeEvents.Revived, fresh.Revive(160, run));
        Assert.Equal(LifeEvents.None, fresh.MatchRun(run));
        Kill(fresh, 300, run);
        var last = Life();
        Assert.Equal(LifeEvents.Died | LifeEvents.Out, last.MatchRun(run));
        Assert.Equal(LifeState.Out, last.State);
        var other = Life(id: P2);
        Assert.Equal(LifeEvents.None, other.MatchRun(run));
        Assert.True(other.IsLiving);
        Assert.Equal(LifeEvents.None, Life().MatchRun(null));
    }

    [Fact]
    public void A_running_run_that_does_not_know_the_player_is_reported()
    {
        var life = Life(id: P2);
        var warnings = new List<string>();
        life.Warn = warnings.Add;
        Kill(life, 200, Run());
        Assert.NotEmpty(warnings);
        Assert.All(warnings, w => Assert.Contains("doesn't know", w));

        warnings.Clear();
        var known = Life();
        known.Warn = warnings.Add;
        Kill(known, 200, Run());
        known.RevivesLeft(Run());
        Assert.Empty(warnings);
    }

    [Fact]
    public void A_revive_is_refused_for_a_living_player()
    {
        var life = Life();
        life.TakeDamage(40, 200, null);
        Assert.Equal(LifeEvents.None, life.Revive(201, null));
        Assert.Equal(60, life.Hp);
        Assert.False(life.IsInvulnerable);
    }

    [Fact]
    public void Dying_ends_a_running_invulnerable_window()
    {
        var life = Life();
        Kill(life, 200, null);
        life.Revive(201, null);
        // Damage can still arrive in the window from something that ignores invulnerability (a scripted hit).
        Kill(life, 202, null);
        Assert.False(life.IsInvulnerable);
    }

    [Fact]
    public void Outside_a_run_revives_are_unlimited()
    {
        var life = Life();
        long tick = 200;
        for (var i = 0; i < 10; i++)
        {
            var e = Kill(life, tick++, null);
            Assert.False(e.HasFlag(LifeEvents.Out));
            Assert.True(life.CanRevive);
            Assert.Null(life.RevivesLeft(null));
            Assert.Equal(LifeEvents.Revived, life.Revive(tick++, null));
        }
    }

    [Fact]
    public void In_a_run_each_death_uses_a_revive_and_the_fourth_death_is_out()
    {
        var run = Run();
        var life = Life();
        long tick = 200;
        Assert.Equal(3, life.RevivesLeft(run));
        for (var i = 0; i < 3; i++)
        {
            var e = Kill(life, tick++, run);
            Assert.Equal(LifeEvents.DamageTaken | LifeEvents.Died, e);
            Assert.True(life.CanRevive);
            Assert.Equal(2 - i, life.RevivesLeft(run));
            Assert.Equal(LifeEvents.Revived, life.Revive(tick++, run));
        }
        var fourth = Kill(life, tick, run);
        Assert.Equal(LifeEvents.DamageTaken | LifeEvents.Died | LifeEvents.Out, fourth);
        Assert.Equal(LifeState.Out, life.State);
        Assert.False(life.CanRevive);
        Assert.Equal(LifeEvents.None, life.Revive(tick + 1, run));
        Assert.True(run.StatsOf(P1)!.IsOut);
        Assert.Equal(3, run.StatsOf(P1)!.RevivesUsed);
        Assert.Equal(RunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public void A_run_with_no_revives_puts_the_first_death_out()
    {
        var run = Run(revives: 0);
        var life = Life();
        Assert.True(Kill(life, 200, run).HasFlag(LifeEvents.Out));
        Assert.False(life.CanRevive);
    }

    [Fact]
    public void The_revive_count_resets_when_a_new_run_starts()
    {
        var life = Life();
        var first = Run();
        long tick = 200;
        for (var i = 0; i < 2; i++)
        {
            Kill(life, tick++, first);
            life.Revive(tick++, first);
        }
        Assert.Equal(1, life.RevivesLeft(first));
        var second = new RunTracker(tick, [P1], 3);
        Assert.Equal(3, life.RevivesLeft(second));
        Kill(life, tick + 1, second);
        Assert.True(life.CanRevive);
        Assert.Equal(2, life.RevivesLeft(second));
    }

    [Fact]
    public void A_dead_player_records_the_death_and_revive_in_the_run()
    {
        var run = Run();
        var life = Life();
        Kill(life, 200, run);
        Assert.True(run.StatsOf(P1)!.IsDead);
        life.Revive(210, run);
        Assert.False(run.StatsOf(P1)!.IsDead);
        Assert.Equal(1, run.StatsOf(P1)!.RevivesUsed);
    }

    [Fact]
    public void The_hp_lost_goes_to_the_run_with_overkill_capped()
    {
        var run = Run();
        var life = Life();
        life.TakeDamage(80, 200, run);
        life.TakeDamage(50, 201, run);
        Assert.Equal(1.0, run.StatsOf(P1)!.DamageTaken, 9);
    }

    [Fact]
    public void A_run_that_is_over_counts_as_outside_a_run()
    {
        var run = Run();
        run.RecordCleared(150);
        var life = Life();
        Assert.Null(life.RevivesLeft(run));
        for (var i = 0; i < 5; i++)
        {
            Assert.False(Kill(life, 200 + 2 * i, run).HasFlag(LifeEvents.Out));
            life.Revive(201 + 2 * i, run);
        }
        Assert.Equal(0, run.StatsOf(P1)!.RevivesUsed);
    }

    [Fact]
    public void A_player_who_is_not_in_the_run_has_unlimited_revives()
    {
        var run = Run(3, P2);
        var life = Life();
        Assert.Null(life.RevivesLeft(run));
        for (var i = 0; i < 5; i++)
        {
            Assert.False(Kill(life, 200 + 2 * i, run).HasFlag(LifeEvents.Out));
            Assert.True(life.CanRevive);
            life.Revive(201 + 2 * i, run);
        }
    }

    [Fact]
    public void Two_players_in_one_run_count_their_own_revives()
    {
        var run = Run(1, P1, P2);
        var a = Life(id: P1);
        var b = Life(id: P2);
        Kill(a, 200, run);
        a.Revive(201, run);
        Assert.True(Kill(a, 202, run).HasFlag(LifeEvents.Out));
        Assert.Equal(1, b.RevivesLeft(run));
        Assert.False(Kill(b, 203, run).HasFlag(LifeEvents.Out));
        Assert.True(b.CanRevive);
        Assert.Equal(RunOutcome.Running, run.Outcome);
    }

    [Fact]
    public void Entering_a_boss_room_refills_a_living_player()
    {
        var life = Life();
        life.TakeDamage(70, 200, null);
        Assert.True(life.RefillForBossRoom());
        Assert.Equal(100, life.Hp);
    }

    [Fact]
    public void The_boss_room_refill_can_be_switched_off()
    {
        var life = Life(Tuning with { RefillOnBossRoom = false });
        life.TakeDamage(70, 200, null);
        Assert.False(life.RefillForBossRoom());
        Assert.Equal(30, life.Hp);
    }

    [Fact]
    public void The_boss_room_refill_does_not_bring_a_dead_player_back()
    {
        var life = Life();
        Kill(life, 200, null);
        Assert.False(life.RefillForBossRoom());
        Assert.Equal(0, life.Hp);
        Assert.Equal(LifeState.Dead, life.State);
    }

    [Theory]
    [InlineData(0, 30, 3, "MaxHp")]
    [InlineData(100_001, 30, 3, "MaxHp")]
    [InlineData(100, -1, 3, "ReviveInvulnerableTicks")]
    [InlineData(100, 601, 3, "ReviveInvulnerableTicks")]
    [InlineData(100, 30, -1, "RevivesPerRun")]
    [InlineData(100, 30, 100, "RevivesPerRun")]
    public void Sanitizing_replaces_bad_values_with_defaults(int maxHp, int invulnerable, int revives, string field)
    {
        var bad = new PlayerLifeTuning { MaxHp = maxHp, ReviveInvulnerableTicks = invulnerable, RevivesPerRun = revives };
        var fixedTuning = bad.Sanitized(out var problems);
        var d = new PlayerLifeTuning();
        Assert.Single(problems);
        Assert.StartsWith(field, problems[0]);
        if (field == "MaxHp") Assert.Equal(d.MaxHp, fixedTuning.MaxHp);
        if (field == "ReviveInvulnerableTicks") Assert.Equal(d.ReviveInvulnerableTicks, fixedTuning.ReviveInvulnerableTicks);
        if (field == "RevivesPerRun") Assert.Equal(d.RevivesPerRun, fixedTuning.RevivesPerRun);
    }

    [Fact]
    public void Good_values_pass_sanitizing_and_the_life_reports_its_problems()
    {
        Assert.Equal(Tuning, Tuning.Sanitized(out var none));
        Assert.Empty(none);
        var life = Life(new PlayerLifeTuning { MaxHp = -3 });
        Assert.Single(life.Problems);
        Assert.Equal(new PlayerLifeTuning().MaxHp, life.MaxHp);
    }

    [Fact]
    public void A_max_hp_bonus_raises_max_and_hp_by_the_same_amount()
    {
        var life = Life();
        life.TakeDamage(30, 200, null);
        life.SetMaxHpBonus(10);
        Assert.Equal(110, life.MaxHp);
        Assert.Equal(80, life.Hp);
        life.SetMaxHpBonus(10);
        Assert.Equal(80, life.Hp);
    }

    [Fact]
    public void A_smaller_bonus_lowers_hp_but_never_kills()
    {
        var life = Life();
        life.SetMaxHpBonus(50);
        life.TakeDamage(140, 200, null);
        Assert.Equal(10, life.Hp);
        life.SetMaxHpBonus(0);
        Assert.Equal(100, life.MaxHp);
        Assert.Equal(1, life.Hp);
        Assert.True(life.IsLiving);
    }

    [Fact]
    public void A_dead_players_hp_stays_at_0_and_a_revive_fills_the_raised_max()
    {
        var life = Life();
        Kill(life, 200, null);
        life.SetMaxHpBonus(20);
        Assert.Equal(0, life.Hp);
        Assert.Equal(120, life.MaxHp);
        life.Revive(210, null);
        Assert.Equal(120, life.Hp);
    }

    [Fact]
    public void Damage_taken_in_a_run_counts_against_the_raised_max()
    {
        var run = Run();
        var life = Life();
        life.SetMaxHpBonus(100);
        life.TakeDamage(50, Start + 1, run);
        Assert.Equal(0.25, run.StatsOf(P1)!.DamageTaken, 9);
    }
}
