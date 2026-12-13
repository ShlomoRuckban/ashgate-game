using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Targets;

/// <summary>Poise and launch resistance: which hits move a target.</summary>
public class PoiseTests
{
    private const float Dt = TargetStateMachine.DefaultTickSeconds;
    private static readonly Vector3 Away = new(0f, 0f, -1f);
    private static readonly HitReaction Push = new(0, 0.5f, 8);

    private static PoiseTuning Heavy(int max = 100, int recover = 30, int broken = 40, int refill = 20, float floor = 0f) =>
        new() { MaxPoise = max, RecoverDelayTicks = recover, BrokenTicks = broken, RefillTicks = refill, RefillFloor = floor };

    /// <summary>A target standing on a flat floor at y = 0; each tick moves a 1-D body.</summary>
    private sealed class Body
    {
        public Body(TargetTuning tuning)
        {
            M = new TargetStateMachine(tuning);
            for (var i = 0; i < 3; i++) Tick();
        }

        public TargetStateMachine M { get; }
        public float Y;

        public void Tick()
        {
            M.Step(Dt);
            var v = M.Velocity;
            Y += v.Y * Dt;
            var onFloor = Y <= 0f && v.Y <= 0f;
            if (onFloor) Y = 0f;
            M.SyncAfterMove(onFloor ? v with { Y = 0f } : v, onFloor, Y);
        }

        public void Hit(int poise, AttackKind kind = AttackKind.Basic) => M.TakeHit(HitOutcome.Hit, Away, Push, Dt, kind, poise);

        /// <summary>Launches it (it must be launchable), then ticks until it falls low enough for a pop to lift it.</summary>
        public void LaunchAndFall()
        {
            Hit(0, AttackKind.Launcher);
            Assert.Equal(TargetState.Airborne, M.State);
            FallLow();
        }

        /// <summary>Ticks until the airborne target falls low enough for a pop to lift it.</summary>
        public void FallLow()
        {
            for (var i = 0; i < 120 && !(M.Velocity.Y < 0f && Y < 0.8f); i++) Tick();
            Assert.Equal(TargetState.Airborne, M.State);
        }
    }

    private static Body Target(PoiseTuning? poise = null, LaunchRule launch = LaunchRule.Always) =>
        new(new TargetTuning { Poise = poise ?? new PoiseTuning(), Launch = launch });

    [Fact]
    public void With_max_poise_zero_every_hit_flinches_and_knocks_back()
    {
        var b = Target();
        Assert.Equal(PoiseState.Unarmored, b.M.Poise.State);
        Assert.False(b.M.Poise.IsArmored);
        for (var i = 0; i < 3; i++)
        {
            b.Hit(1000);
            Assert.Equal(TargetState.Flinch, b.M.State);
            Assert.Equal(Push.KnockbackTicks, b.M.DriveTicksLeft);
            Assert.Equal(PoiseState.Unarmored, b.M.Poise.State);
            for (var t = 0; t < 20; t++) b.Tick();
        }
    }

    [Fact]
    public void An_armored_hit_below_the_break_neither_flinches_nor_knocks_back()
    {
        var b = Target(Heavy());
        Assert.Equal(PoiseState.Armored, b.M.Poise.State);
        b.Hit(30);
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(0, b.M.DriveTicksLeft);
        Assert.Equal(Vector3.Zero, b.M.Velocity);
        Assert.Equal(70f, b.M.Poise.Current);
        Assert.Equal(PoiseState.Armored, b.M.Poise.State);
    }

    [Fact]
    public void Partial_poise_damage_refills_on_the_exact_tick()
    {
        var p = new Poise(Heavy(recover: 30));
        p.TakeHit(30);
        for (var i = 1; i < 30; i++)
        {
            p.Step();
            Assert.Equal(70f, p.Current);
        }
        p.Step();
        Assert.Equal(100f, p.Current);
        Assert.Equal(PoiseState.Armored, p.State);
    }

    [Fact]
    public void A_hit_restarts_the_refill_delay()
    {
        var p = new Poise(Heavy(recover: 30));
        p.TakeHit(10);
        for (var i = 0; i < 29; i++) p.Step();
        p.TakeHit(10);
        for (var i = 0; i < 29; i++) p.Step();
        Assert.Equal(80f, p.Current);
        p.Step();
        Assert.Equal(100f, p.Current);
    }

    [Fact]
    public void The_breaking_hit_breaks_poise_for_exactly_its_ticks_with_flinch_and_knockback()
    {
        var b = Target(Heavy(broken: 40));
        b.Hit(60);
        b.Hit(40);
        Assert.Equal(PoiseState.Broken, b.M.Poise.State);
        Assert.Equal(0f, b.M.Poise.Current);
        Assert.Equal(TargetState.Flinch, b.M.State);
        Assert.Equal(Push.KnockbackTicks, b.M.DriveTicksLeft);
        for (var i = 1; i < 40; i++)
        {
            b.Tick();
            Assert.Equal(PoiseState.Broken, b.M.Poise.State);
        }
        b.Tick();
        Assert.Equal(PoiseState.Refilling, b.M.Poise.State);
    }

    [Fact]
    public void Hits_while_broken_flinch_and_knock_back_without_extending_the_break()
    {
        var b = Target(Heavy(broken: 40));
        b.Hit(100);
        for (var i = 0; i < 30; i++) b.Tick();
        b.Hit(100);
        Assert.Equal(TargetState.Flinch, b.M.State);
        Assert.Equal(Push.KnockbackTicks, b.M.DriveTicksLeft);
        Assert.Equal(10, b.M.Poise.BrokenTicksLeft);
    }

    [Fact]
    public void The_breaking_launcher_launches_a_target_that_launches_only_while_broken()
    {
        var b = Target(Heavy(), LaunchRule.WhilePoiseBroken);
        b.Hit(60, AttackKind.Launcher);
        Assert.Equal(TargetState.Standing, b.M.State);
        b.Hit(60, AttackKind.Launcher);
        Assert.Equal(PoiseState.Broken, b.M.Poise.State);
        Assert.Equal(TargetState.Airborne, b.M.State);
    }

    [Fact]
    public void Refilling_climbs_back_to_max_over_its_ticks_and_is_armored()
    {
        var p = new Poise(Heavy(broken: 1, refill: 20));
        p.TakeHit(100);
        p.Step();
        Assert.Equal(PoiseState.Refilling, p.State);
        Assert.True(p.IsArmored);
        for (var k = 1; k < 20; k++)
        {
            p.Step();
            Assert.Equal(PoiseState.Refilling, p.State);
            Assert.Equal(100f * k / 20, p.Current, 3);
        }
        p.Step();
        Assert.Equal(PoiseState.Armored, p.State);
        Assert.Equal(100f, p.Current);
    }

    [Fact]
    public void While_refilling_a_hit_short_of_zero_is_armored_and_one_that_reaches_zero_breaks_it_again()
    {
        var b = Target(Heavy(broken: 1, refill: 40));
        b.Hit(100);
        for (var i = 0; i < 20; i++) b.Tick();   // flinch over; broken for 1 tick, then 19 refill steps: 47.5
        Assert.Equal(PoiseState.Refilling, b.M.Poise.State);
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(47.5f, b.M.Poise.Current, 3);

        b.Hit(20);
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(0, b.M.DriveTicksLeft);
        Assert.Equal(27.5f, b.M.Poise.Current, 3);

        b.Hit(28);
        Assert.Equal(PoiseState.Broken, b.M.Poise.State);
        Assert.Equal(TargetState.Flinch, b.M.State);
    }

    [Fact]
    public void A_perfect_guard_staggers_an_armored_target_with_full_poise()
    {
        var b = Target(Heavy());
        Assert.Equal(100f, b.M.Poise.Current);
        b.M.Stagger();
        Assert.Equal(TargetState.Staggered, b.M.State);
        Assert.Equal(PoiseState.Armored, b.M.Poise.State);
        Assert.Equal(100f, b.M.Poise.Current);
    }

    [Fact]
    public void Hit_stop_pauses_the_poise_timers()
    {
        var b = Target(Heavy(recover: 30));
        b.Hit(30);
        b.M.Frozen = true;
        for (var i = 0; i < 100; i++) b.Tick();
        Assert.Equal(70f, b.M.Poise.Current);
        b.M.Frozen = false;
        for (var i = 0; i < 30; i++) b.Tick();
        Assert.Equal(100f, b.M.Poise.Current);
    }

    [Fact]
    public void Launch_always_launches_and_pops()
    {
        var b = Target();
        b.LaunchAndFall();
        b.Hit(0);
        Assert.Equal(1, b.M.PopsUsed);
    }

    [Fact]
    public void Launch_while_poise_broken_resists_while_armored_and_launches_and_pops_while_broken()
    {
        var armored = Target(Heavy(max: 1000), LaunchRule.WhilePoiseBroken);
        armored.Hit(10, AttackKind.Launcher);
        Assert.Equal(TargetState.Standing, armored.M.State);
        Assert.False(armored.M.Launchable);

        var broken = Target(Heavy(broken: 600), LaunchRule.WhilePoiseBroken);
        broken.Hit(100);
        for (var i = 0; i < 20; i++) broken.Tick();
        Assert.True(broken.M.Launchable);
        broken.LaunchAndFall();
        broken.Hit(0);
        Assert.Equal(1, broken.M.PopsUsed);
    }

    [Fact]
    public void Launch_while_poise_broken_stops_popping_once_the_poise_is_back_mid_air()
    {
        var b = Target(Heavy(broken: 20, refill: 0), LaunchRule.WhilePoiseBroken);
        b.Hit(100);
        b.LaunchAndFall();
        Assert.Equal(PoiseState.Armored, b.M.Poise.State);
        Assert.Equal(TargetState.Airborne, b.M.State);
        var speed = b.M.Velocity.Y;
        b.Hit(0);
        Assert.Equal(0, b.M.PopsUsed);
        Assert.Equal(speed, b.M.Velocity.Y);
    }

    [Fact]
    public void Launch_while_poise_broken_lets_a_target_without_poise_launch()
    {
        var b = Target(launch: LaunchRule.WhilePoiseBroken);
        Assert.True(b.M.Launchable);
        b.Hit(0, AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
    }

    [Fact]
    public void Launch_while_gauge_broken_takes_a_launcher_as_a_basic_hit_and_never_pops_until_the_gauge_breaks()
    {
        var b = Target(launch: LaunchRule.WhileGaugeBroken);
        b.Hit(0, AttackKind.Launcher);
        Assert.Equal(TargetState.Flinch, b.M.State);
        Assert.Equal(Push.KnockbackTicks, b.M.DriveTicksLeft);
        for (var i = 0; i < 20; i++) b.Tick();

        b.M.GaugeBroken = true;
        b.LaunchAndFall();
        b.Hit(0);
        Assert.Equal(1, b.M.PopsUsed);

        b.M.GaugeBroken = false;
        b.FallLow();
        var speed = b.M.Velocity.Y;
        b.Hit(0);
        b.Hit(0, AttackKind.Launcher);
        Assert.Equal(1, b.M.PopsUsed);
        Assert.Equal(speed, b.M.Velocity.Y);
        Assert.Equal(TargetState.Airborne, b.M.State);
    }

    [Fact]
    public void Poise_does_not_change_while_spawning()
    {
        var m = new TargetStateMachine(new TargetTuning { Poise = Heavy() }, spawnTicks: 30);
        Assert.Equal(TargetState.Spawning, m.State);
        m.TakeHit(HitOutcome.Hit, AttackKind.Basic, 60);
        Assert.Equal(100f, m.Poise.Current);
        Assert.Equal(PoiseState.Armored, m.Poise.State);
    }

    [Fact]
    public void Poise_is_frozen_once_dead()
    {
        var b = Target(Heavy(recover: 30, broken: 40));
        b.Hit(30);
        b.M.Die();
        for (var i = 0; i < 100; i++) b.Tick();
        Assert.Equal(70f, b.M.Poise.Current);
        b.Hit(100);
        Assert.Equal(70f, b.M.Poise.Current);
        Assert.Equal(PoiseState.Armored, b.M.Poise.State);
        Assert.Equal(TargetState.Dead, b.M.State);
    }

    [Fact]
    public void An_armored_target_still_reacts_to_its_killing_blow()
    {
        var b = Target(Heavy());
        b.M.TakeKillingHit(HitOutcome.Hit, Away, Push, 1f);
        Assert.Equal(TargetState.Dead, b.M.State);
        Assert.Equal(Push.KnockbackTicks, b.M.DriveTicksLeft);
        Assert.Equal(100f, b.M.Poise.Current);
    }

    [Fact]
    public void An_enemy_takes_the_events_poise_damage()
    {
        var life = new EnemyLife(new EnemyTuning { MaxHp = 1000, SpawnInTicks = 0, Target = new TargetTuning { Poise = Heavy() } });
        life.State.SyncAfterMove(Vector3.Zero, onFloor: true, height: 0f);
        var hit = new HitEvent(1, 2, "a", 10, HitOutcome.Hit, 5, Push, true, AttackKind.Basic, Vector2.UnitX, PoiseDamage: 40);
        life.ApplyHit(hit);
        Assert.Equal(60f, life.State.Poise.Current);
        Assert.Equal(TargetState.Standing, life.State.State);
        Assert.Equal(0, life.State.DriveTicksLeft);
        life.ApplyHit(hit with { Tick = 6, PoiseDamage = 60 });
        Assert.Equal(PoiseState.Broken, life.State.Poise.State);
        Assert.Equal(TargetState.Flinch, life.State.State);
    }

    [Fact]
    public void Refilling_starts_at_the_floor_and_reaches_max_on_the_exact_tick()
    {
        var p = new Poise(Heavy(broken: 1, refill: 20, floor: 0.5f));
        p.TakeHit(100);
        p.Step();
        Assert.Equal(PoiseState.Refilling, p.State);
        Assert.Equal(50f, p.Current);
        for (var k = 1; k < 20; k++)
        {
            p.Step();
            Assert.Equal(50f + 50f * k / 20, p.Current, 3);
        }
        p.Step();
        Assert.Equal(PoiseState.Armored, p.State);
        Assert.Equal(100f, p.Current);
    }

    [Fact]
    public void The_default_floor_is_half_of_max_poise()
    {
        Assert.Equal(0.5f, new PoiseTuning().RefillFloor);
        var p = new Poise(new PoiseTuning { MaxPoise = 101, BrokenTicks = 1 });
        p.TakeHit(101);
        p.Step();
        Assert.Equal(51f, p.Current);
    }

    [Fact]
    public void Steady_light_hits_cannot_keep_a_broken_target_broken_with_the_floor()
    {
        // A slow refill: without a floor each hit lands on less than 10 poise and breaks it again.
        static bool EverAbsorbs(float floor)
        {
            var b = Target(Heavy(broken: 40, refill: 150, floor: floor));
            b.Hit(100);
            for (var i = 0; i < 40; i++) b.Tick();
            var absorbed = false;
            for (var t = 1; t <= 300; t++)
            {
                b.Tick();
                if (t % 12 == 0 && b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 10) == TargetReaction.Absorbed) absorbed = true;
            }
            return absorbed;
        }

        Assert.True(EverAbsorbs(0.5f));
        Assert.False(EverAbsorbs(0f));
    }

    [Fact]
    public void A_hit_with_no_poise_damage_never_breaks()
    {
        var p = new Poise(Heavy(broken: 40, refill: 20, floor: 0f));
        p.TakeHit(100);
        for (var i = 0; i < 40; i++) p.Step();
        Assert.Equal(PoiseState.Refilling, p.State);
        Assert.Equal(0f, p.Current);
        Assert.False(p.TakeHit(0));
        Assert.Equal(PoiseState.Refilling, p.State);
        Assert.False(p.TakeHit(-5));
        Assert.Equal(PoiseState.Refilling, p.State);
    }

    [Fact]
    public void Take_hit_reports_moved_absorbed_and_ignored()
    {
        var b = Target(Heavy());
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 30));
        Assert.Equal(TargetReaction.Moved, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 70));
        Assert.Equal(TargetReaction.Ignored, b.M.TakeHit(HitOutcome.Blocked, Away, Push, Dt, AttackKind.Basic, 70));
        b.M.Die();
        Assert.Equal(TargetReaction.Ignored, b.M.TakeHit(HitOutcome.Hit, AttackKind.Basic, 70));
    }

    [Fact]
    public void An_unflinchable_target_takes_no_flinch_knockback_launch_or_pop_but_still_loses_poise()
    {
        var b = Target(Heavy(max: 1000));
        b.M.Unflinchable = true;
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 0));
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Launcher, 10));
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(0, b.M.DriveTicksLeft);
        Assert.Equal(990f, b.M.Poise.Current);

        var noPoise = Target();
        noPoise.LaunchAndFall();
        noPoise.M.Unflinchable = true;
        var speed = noPoise.M.Velocity.Y;
        Assert.Equal(TargetReaction.Absorbed, noPoise.M.TakeHit(HitOutcome.Hit, AttackKind.Basic));
        Assert.Equal(TargetReaction.Absorbed, noPoise.M.TakeHit(HitOutcome.Hit, AttackKind.Slam));
        Assert.Equal(0, noPoise.M.PopsUsed);
        Assert.Equal(speed, noPoise.M.Velocity.Y);

        noPoise.M.Unflinchable = false;
        Assert.Equal(TargetReaction.Moved, noPoise.M.TakeHit(HitOutcome.Hit, AttackKind.Basic));
        Assert.Equal(1, noPoise.M.PopsUsed);
    }

    [Fact]
    public void An_unflinchable_target_with_an_open_gauge_can_be_launched_and_popped_but_not_flinched()
    {
        var b = Target(launch: LaunchRule.WhileGaugeBroken);
        b.M.Unflinchable = true;
        b.M.GaugeBroken = true;
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 0));
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(0, b.M.DriveTicksLeft);
        b.LaunchAndFall();
        b.Hit(0);
        Assert.Equal(1, b.M.PopsUsed);
    }

    [Fact]
    public void An_unflinchable_target_with_broken_poise_and_that_rule_can_be_launched()
    {
        var b = Target(Heavy(broken: 600), LaunchRule.WhilePoiseBroken);
        b.Hit(100);
        for (var i = 0; i < 20; i++) b.Tick();
        b.M.Unflinchable = true;
        b.Hit(0);
        Assert.Equal(TargetState.Standing, b.M.State);
        b.LaunchAndFall();
    }

    [Fact]
    public void The_hit_that_breaks_an_unflinchable_targets_poise_flinches_it_and_later_hits_do_not()
    {
        var b = Target(Heavy(max: 100, broken: 600));
        b.M.Unflinchable = true;
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 60));
        Assert.Equal(TargetReaction.Moved, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 60));
        Assert.Equal(TargetState.Flinch, b.M.State);
        Assert.Equal(PoiseState.Broken, b.M.Poise.State);
        Assert.Equal(Push.KnockbackTicks, b.M.DriveTicksLeft);

        for (var i = 0; i < 30; i++) b.Tick();
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 10));
        Assert.Equal(TargetState.Standing, b.M.State);
    }

    [Fact]
    public void While_it_holds_poise_hits_stop_at_one_and_the_next_hit_without_it_breaks()
    {
        var b = Target(Heavy(max: 100, broken: 600));
        b.M.Unflinchable = true;
        b.M.HoldsPoise = true;
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 60));
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 60));
        Assert.Equal(TargetReaction.Absorbed, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Launcher, 60));
        Assert.Equal(1f, b.M.Poise.Current);
        Assert.Equal(PoiseState.Armored, b.M.Poise.State);
        Assert.Equal(TargetState.Standing, b.M.State);

        b.M.Unflinchable = false;
        b.M.HoldsPoise = false;
        Assert.Equal(TargetReaction.Moved, b.M.TakeHit(HitOutcome.Hit, Away, Push, Dt, AttackKind.Basic, 1));
        Assert.Equal(PoiseState.Broken, b.M.Poise.State);
        Assert.Equal(TargetState.Flinch, b.M.State);
    }

    [Fact]
    public void An_unflinchable_target_still_reacts_to_its_killing_blow()
    {
        var b = Target();
        b.M.Unflinchable = true;
        Assert.Equal(TargetReaction.Moved, b.M.TakeKillingHit(HitOutcome.Hit, Away, Push, 1f));
        Assert.Equal(TargetState.Dead, b.M.State);
        Assert.Equal(Push.KnockbackTicks, b.M.DriveTicksLeft);
    }

    [Fact]
    public void Enemy_apply_hit_reports_the_reaction()
    {
        var life = new EnemyLife(new EnemyTuning { MaxHp = 100, SpawnInTicks = 0, Target = new TargetTuning { Poise = Heavy() } });
        life.State.SyncAfterMove(Vector3.Zero, onFloor: true, height: 0f);
        var hit = new HitEvent(1, 2, "a", 10, HitOutcome.Hit, 5, Push, true, AttackKind.Basic, Vector2.UnitX, PoiseDamage: 40);
        Assert.Equal(new EnemyHitResult(false, TargetReaction.Absorbed, 10), life.ApplyHit(hit));
        Assert.Equal(new EnemyHitResult(false, TargetReaction.Moved, 10), life.ApplyHit(hit with { Tick = 6, PoiseDamage = 60 }));
        Assert.Equal(new EnemyHitResult(true, TargetReaction.Moved, 80), life.ApplyHit(hit with { Tick = 7, Damage = 80 }));
        Assert.Equal(new EnemyHitResult(false, TargetReaction.Ignored), life.ApplyHit(hit with { Tick = 8 }));
    }

    [Fact]
    public void Sanitized_replaces_bad_poise_values()
    {
        var fixedUp = new PoiseTuning { MaxPoise = -1, RecoverDelayTicks = 0, BrokenTicks = 0, RefillTicks = -3, RefillFloor = 1.5f }.Sanitized(out var problems);
        Assert.Equal(new PoiseTuning(), fixedUp);
        Assert.Equal(5, problems.Count);
        Assert.Equal(new PoiseTuning(), new PoiseTuning { RefillFloor = float.NaN }.Sanitized(out problems));
        Assert.Single(problems);
        Assert.Equal(Heavy(), Heavy().Sanitized(out problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Target_tuning_sanitizes_its_poise_and_launch_rule()
    {
        var tuning = new TargetTuning { Poise = new PoiseTuning { MaxPoise = -5 }, Launch = (LaunchRule)99 }.Sanitized(out var problems);
        Assert.Equal(0, tuning.Poise.MaxPoise);
        Assert.Equal(LaunchRule.Always, tuning.Launch);
        Assert.Contains(problems, p => p.StartsWith("Poise: MaxPoise"));
        Assert.Contains(problems, p => p.StartsWith("Launch"));
    }
}
