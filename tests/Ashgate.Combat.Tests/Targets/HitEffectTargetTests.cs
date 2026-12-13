using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Tests.Bosses;

namespace Ashgate.Combat.Tests.Targets;

/// <summary>The skill hit effects on the target side: launch height factor, pull-in (also before a launch) and knock-aside.</summary>
public class HitEffectTargetTests
{
    private const float Dt = TargetStateMachine.DefaultTickSeconds;
    private const float Stop = 1.2f;

    private static readonly BodyPose Attacker = new(Vector2.Zero, 0f);

    /// <summary>A target on a flat floor at y = 0 that moves freely on the ground plane (no walls).</summary>
    private sealed class Body
    {
        public Body(TargetTuning? tuning = null, Vector2? at = null)
        {
            M = new TargetStateMachine(tuning ?? new TargetTuning());
            Ground = at ?? Vector2.Zero;
            for (var i = 0; i < 3; i++) Tick();
        }

        public TargetStateMachine M { get; }
        public Vector2 Ground;
        public float Y;
        public float MaxY;

        public void Tick()
        {
            M.Step(Dt);
            var v = M.Velocity;
            Ground += new Vector2(v.X, v.Z) * Dt;
            Y += v.Y * Dt;
            var onFloor = Y <= 0f && v.Y <= 0f;
            if (onFloor) Y = 0f;
            MaxY = MathF.Max(MaxY, Y);
            M.SyncAfterMove(onFloor ? v with { Y = 0f } : v, onFloor, Y);
        }

        public int AirtimeTicks(int? hitEvery = null, int limit = 2000)
        {
            var ticks = 0;
            while (M.State == TargetState.Airborne && ticks < limit)
            {
                Tick();
                ticks++;
                if (hitEvery is { } n && ticks % n == 0) M.TakeHit(HitOutcome.Hit);
            }
            return ticks;
        }

        /// <summary>Applies a hit the way the game does: the resolver's push and its resolved reaction.</summary>
        public TargetReaction Take(HitReaction reaction, AttackKind kind, float factor = 1f, int poiseDamage = 0)
        {
            var (direction, distance, ticks) = KnockbackRules.Resolve(reaction, Attacker, Ground);
            return M.TakeHit(HitOutcome.Hit, new Vector3(direction.X, 0f, direction.Y), reaction with { KnockbackDistance = distance, KnockbackTicks = ticks }, Dt, kind,
                poiseDamage, factor);
        }
    }

    private static HitReaction PullIn(int ticks = 10) => new(0, 5f, ticks, Mode: KnockbackMode.PullIn, PullStopDistance: Stop);

    [Fact]
    public void A_launch_with_factor_1_5_peaks_at_one_and_a_half_times_the_launch_height()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher, launchHeightFactor: 1.5f);
        b.AirtimeTicks();
        var peak = 1.5f * b.M.Tuning.LaunchHeight;
        Assert.InRange(b.MaxY, peak - 0.01f, peak + 1e-4f);
        Assert.Equal(TargetState.Downed, b.M.State);
    }

    [Fact]
    public void A_launch_never_goes_above_the_max_launch_height()
    {
        var b = new Body(new TargetTuning { LaunchHeight = 3f });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher, launchHeightFactor: AttackSpec.MaxLaunchHeightFactor);
        b.AirtimeTicks();
        Assert.InRange(b.MaxY, TargetTuning.MaxLaunchHeight - 0.01f, TargetTuning.MaxLaunchHeight + 1e-4f);
    }

    [Fact]
    public void A_factor_above_the_limit_is_clamped()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher, launchHeightFactor: 50f);
        b.AirtimeTicks();
        var peak = AttackSpec.MaxLaunchHeightFactor * b.M.Tuning.LaunchHeight;
        Assert.InRange(b.MaxY, peak - 0.01f, peak + 1e-4f);
    }

    [Fact]
    public void A_resisting_target_doesnt_launch_whatever_the_factor()
    {
        var b = new Body(new TargetTuning { Launch = LaunchRule.WhileGaugeBroken });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher, launchHeightFactor: 2f);
        Assert.NotEqual(TargetState.Airborne, b.M.State);
        Assert.Equal(TargetState.Flinch, b.M.State);
    }

    [Fact]
    public void The_airtime_bound_grows_with_the_factor()
    {
        var t = new TargetTuning();
        Assert.Equal(JuggleMath.AirtimeBoundTicks(t), JuggleMath.AirtimeBoundTicks(t, heightFactor: 1f));
        Assert.True(JuggleMath.AirtimeBoundTicks(t, heightFactor: 1.5f) > JuggleMath.AirtimeBoundTicks(t));
        Assert.True(JuggleMath.AirtimeBoundTicks(t, heightFactor: 1.8f) > JuggleMath.AirtimeBoundTicks(t, heightFactor: 1.5f));
        Assert.True(JuggleMath.AirtimeBoundTicks(t, heightFactor: 0.5f) < JuggleMath.AirtimeBoundTicks(t));
    }

    [Theory]
    [InlineData(1.5f, 1)]
    [InlineData(1.5f, 7)]
    [InlineData(1.8f, 4)]
    [InlineData(1.8f, 12)]
    [InlineData(1.25f, 9)]
    [InlineData(1.25f, 20)]
    public void A_higher_launch_hit_on_a_steady_beat_still_lands_within_its_bound(float factor, int every)
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher, launchHeightFactor: factor);
        var air = b.AirtimeTicks(every);
        Assert.Equal(TargetState.Downed, b.M.State);
        var bound = JuggleMath.AirtimeBoundTicks(b.M.Tuning, heightFactor: factor);
        Assert.True(air <= bound, $"factor {factor}, every {every}: {air} ticks, bound {bound}");
    }

    [Fact]
    public void A_pull_in_hit_ends_the_target_at_the_stop_distance()
    {
        var b = new Body(at: new Vector2(0.6f, -3.5f));
        b.Take(PullIn(), AttackKind.Basic);
        for (var i = 0; i < 30; i++) b.Tick();
        Assert.Equal(Stop, b.Ground.Length(), 3);
        Assert.True(b.Ground.Y < 0f, "the target ended behind the attacker");
    }

    [Fact]
    public void A_target_closer_than_the_stop_isnt_pushed_away_by_a_pull()
    {
        var start = new Vector2(0f, -0.7f);
        var b = new Body(at: start);
        b.Take(PullIn(), AttackKind.Basic);
        for (var i = 0; i < 30; i++) b.Tick();
        Assert.Equal(start, b.Ground);
    }

    [Fact]
    public void A_pull_and_launch_hit_pulls_on_the_ground_then_rises_from_where_the_pull_ends()
    {
        // 2.8 m of a 5 m / 10 tick pull: 6 ticks at the pull's speed.
        const int pullTicks = 6;
        var b = new Body(at: new Vector2(0f, -4f));
        Assert.Equal(TargetReaction.Moved, b.Take(PullIn(10), AttackKind.Launcher, 1.5f));
        Assert.Equal(TargetState.Flinch, b.M.State);
        Vector2? takeOff = null;
        var groundTicks = 0;
        for (var i = 0; i < 400 && b.M.State != TargetState.Downed; i++)
        {
            var before = b.Ground;
            b.Tick();
            if (takeOff is null && b.Y > 0f) takeOff = before;
            if (takeOff is null) groundTicks++;
            else Assert.Equal(takeOff.Value, b.Ground);
        }
        Assert.NotNull(takeOff);
        Assert.Equal(pullTicks, groundTicks);
        Assert.Equal(0f, takeOff!.Value.X, 3);
        Assert.Equal(-Stop, takeOff.Value.Y, 3);
        var peak = 1.5f * b.M.Tuning.LaunchHeight;
        Assert.InRange(b.MaxY, peak - 0.01f, peak + 1e-4f);
        Assert.Equal(TargetState.Downed, b.M.State);
    }

    [Fact]
    public void A_pull_and_launch_on_a_target_already_close_launches_at_once()
    {
        var b = new Body(at: new Vector2(0f, -1f));
        b.Take(PullIn(), AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
    }

    [Fact]
    public void A_pull_and_launch_on_an_airborne_target_relaunches_at_once()
    {
        var b = new Body(at: new Vector2(0f, -4f));
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        for (var i = 0; i < 10; i++) b.Tick();
        var ground = b.Ground;
        b.Take(PullIn(), AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
        b.Tick();
        Assert.Equal(ground, b.Ground);
    }

    [Fact]
    public void A_pull_and_launch_during_the_relaunch_guard_pulls_without_launching()
    {
        var b = new Body(new TargetTuning { DownedTicks = 1, GetUpTicks = 1, GetUpInvulnerableTicks = 0 }, new Vector2(0f, -4f));
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        for (var i = 0; i < 3; i++) b.Tick();
        Assert.True(b.M.RelaunchGuardTicksLeft > 0);
        b.Take(PullIn(), AttackKind.Launcher);
        for (var i = 0; i < 30; i++)
        {
            b.Tick();
            Assert.Equal(0f, b.Y);
        }
        Assert.NotEqual(TargetState.Airborne, b.M.State);
        Assert.Equal(Stop, b.Ground.Length(), 3);
    }

    [Fact]
    public void A_target_that_dies_during_the_pull_doesnt_launch()
    {
        var b = new Body(at: new Vector2(0f, -4f));
        b.Take(PullIn(), AttackKind.Launcher);
        b.Tick();
        b.M.Die();
        for (var i = 0; i < 30; i++) b.Tick();
        Assert.Equal(TargetState.Dead, b.M.State);
        Assert.Equal(0f, b.Y);
    }

    [Fact]
    public void A_knock_aside_hit_moves_the_target_off_the_attackers_line()
    {
        var aside = new HitReaction(0, 2f, 8, Mode: KnockbackMode.Aside);
        var right = new Body(at: new Vector2(0f, -1.5f));
        right.Take(aside, AttackKind.Basic);
        var left = new Body(at: new Vector2(-0.2f, -1.5f));
        left.Take(aside, AttackKind.Basic);
        for (var i = 0; i < 20; i++)
        {
            right.Tick();
            left.Tick();
        }
        Assert.Equal(2f, right.Ground.X, 3);
        Assert.Equal(-1.5f, right.Ground.Y, 3);
        Assert.Equal(-2.2f, left.Ground.X, 3);
        Assert.Equal(-1.5f, left.Ground.Y, 3);
    }

    [Fact]
    public void A_staggered_target_isnt_pulled()
    {
        var start = new Vector2(0f, -4f);
        var b = new Body(at: start);
        b.M.Stagger();
        b.Take(PullIn(), AttackKind.Basic);
        for (var i = 0; i < 20; i++) b.Tick();
        Assert.Equal(start, b.Ground);
    }

    [Fact]
    public void An_enemy_takes_the_resolvers_pull_from_the_event()
    {
        var poses = new Dictionary<ulong, BodyPose> { [1] = Attacker, [100] = new(new Vector2(0f, -4f), 0f) };
        var life = new EnemyLife(new EnemyTuning { MaxHp = 1000, SpawnInTicks = 0 });
        var resolver = new HitResolver(id => id == 100 ? life.HitState(Team.Enemies) : null, id => poses.TryGetValue(id, out var p) ? p : null);
        resolver.RegisterAttack(new AttackSpec("pull", 10, Reaction: PullIn()));
        resolver.BeginActivation(1, "pull", 1, Team.Players);
        resolver.Submit(new HitClaim(1, 100, "pull", 1, 5, life.HitState(Team.Enemies)));
        var hit = Assert.Single(resolver.Resolve());
        life.ApplyHit(hit, Dt);
        var v = life.State.Velocity;
        Assert.True(v.Z > 0f && MathF.Abs(v.X) < 1e-5f, $"velocity {v} doesn't head for the attacker");
        // 2.8 m over 6 ticks: the pull's ticks shrink with its distance.
        Assert.Equal((4f - Stop) / (6 * Dt), v.Length(), 3);
    }

    [Fact]
    public void A_killing_pull_never_ends_nearer_than_the_stop()
    {
        var b = new Body(at: new Vector2(0f, -4f));
        var (direction, distance, ticks) = KnockbackRules.Resolve(PullIn(), Attacker, b.Ground);
        b.M.TakeKillingHit(HitOutcome.Hit, new Vector3(direction.X, 0f, direction.Y), PullIn() with { KnockbackDistance = distance, KnockbackTicks = ticks },
            EnemyTuning.MaxDeathKnockbackMultiplier, Dt);
        for (var i = 0; i < 60; i++) b.Tick();
        Assert.Equal(Stop, b.Ground.Length(), 3);
        Assert.True(b.Ground.Y < 0f, "the body ended behind the attacker");
    }

    [Fact]
    public void A_killing_away_knockback_is_still_scaled()
    {
        var b = new Body(at: new Vector2(0f, -2f));
        b.M.TakeKillingHit(HitOutcome.Hit, new Vector3(0f, 0f, -1f), new HitReaction(0, 1f, 8), 2f, Dt);
        for (var i = 0; i < 30; i++) b.Tick();
        Assert.Equal(-4f, b.Ground.Y, 3);
    }

    [Fact]
    public void A_stagger_during_the_pull_drops_the_launch()
    {
        var b = new Body(at: new Vector2(0f, -4f));
        b.Take(PullIn(), AttackKind.Launcher);
        b.Tick();
        b.M.Stagger();
        for (var i = 0; i < 30; i++)
        {
            b.Tick();
            Assert.Equal(0f, b.Y);
        }
    }

    [Fact]
    public void A_later_hit_during_the_pull_drops_the_launch()
    {
        var b = new Body(at: new Vector2(0f, -4f));
        b.Take(PullIn(), AttackKind.Launcher);
        b.Tick();
        b.M.TakeHit(HitOutcome.Hit);
        for (var i = 0; i < 30; i++)
        {
            b.Tick();
            Assert.Equal(0f, b.Y);
        }
    }

    [Fact]
    public void A_launch_window_that_closes_during_the_pull_drops_the_launch()
    {
        var b = new Body(new TargetTuning { Launch = LaunchRule.WhileGaugeBroken }, new Vector2(0f, -4f));
        b.M.GaugeBroken = true;
        b.Take(PullIn(), AttackKind.Launcher);
        Assert.Equal(TargetState.Flinch, b.M.State);
        b.Tick();
        b.M.GaugeBroken = false;
        for (var i = 0; i < 30; i++)
        {
            b.Tick();
            Assert.Equal(0f, b.Y);
        }
        Assert.Equal(Stop, b.Ground.Length(), 3);
    }

    [Fact]
    public void Super_armor_gained_during_the_pull_drops_the_launch()
    {
        var b = new Body(at: new Vector2(0f, -4f));
        b.Take(PullIn(), AttackKind.Launcher);
        b.Tick();
        b.M.Unflinchable = true;
        for (var i = 0; i < 30; i++)
        {
            b.Tick();
            Assert.Equal(0f, b.Y);
        }
    }

    [Fact]
    public void A_pull_launch_that_breaks_a_super_armored_targets_poise_still_launches_like_a_plain_launcher()
    {
        // Super armor with the always-launchable rule: the poise-breaking hit is earned, with or without a pull.
        var tuning = new TargetTuning { Poise = new PoiseTuning { MaxPoise = 10, BrokenTicks = 600 } };
        var plain = new Body(tuning, new Vector2(0f, -4f)) { M = { Unflinchable = true } };
        plain.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher, 20);
        Assert.Equal(TargetState.Airborne, plain.M.State);

        var pulled = new Body(tuning, new Vector2(0f, -4f)) { M = { Unflinchable = true } };
        pulled.Take(PullIn(), AttackKind.Launcher, poiseDamage: 20);
        Assert.Equal(TargetState.Flinch, pulled.M.State);
        for (var i = 0; i < 20 && pulled.M.State != TargetState.Airborne; i++) pulled.Tick();
        Assert.Equal(TargetState.Airborne, pulled.M.State);
        Assert.Equal(Stop, pulled.Ground.Length(), 3);
    }

    [Fact]
    public void A_super_armored_target_whose_launch_rule_is_open_launches_at_once_without_a_pull()
    {
        var start = new Vector2(0f, -4f);
        var b = new Body(new TargetTuning { Launch = LaunchRule.WhileGaugeBroken }, start) { M = { GaugeBroken = true, Unflinchable = true } };
        b.Take(PullIn(), AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
        b.Tick();
        Assert.Equal(start, b.Ground);
    }

    [Theory]
    [InlineData(0.01f)]
    [InlineData(-0.01f)]
    [InlineData(0.05f)]
    public void Targets_around_the_stop_launch_within_two_ticks_of_each_other(float beyondStop)
    {
        int LaunchTick(float z)
        {
            var b = new Body(at: new Vector2(0f, -z));
            b.Take(PullIn(), AttackKind.Launcher);
            var t = 0;
            while (b.M.State != TargetState.Airborne && t < 100)
            {
                b.Tick();
                t++;
            }
            return t;
        }
        var inside = LaunchTick(Stop - 0.01f);
        Assert.InRange(LaunchTick(Stop + beyondStop) - inside, -2, 2);
    }

    [Fact]
    public void A_pull_keeps_its_speed_whatever_its_length()
    {
        var reaction = PullIn();
        var attackSpeed = reaction.KnockbackDistance / reaction.KnockbackTicks;
        foreach (var gap in new[] { 1.3f, 2f, 3.5f, 6.2f })
        {
            var (_, distance, ticks) = KnockbackRules.Resolve(reaction, Attacker, new Vector2(0f, -gap));
            var speed = distance / ticks;
            Assert.True(speed <= attackSpeed + 1e-5f, $"gap {gap}: {speed} m/tick is faster than the pull's {attackSpeed}");
            Assert.True(ticks == 1 || distance / (ticks - 1) > attackSpeed, $"gap {gap}: {ticks} ticks for {distance} m is slower than needed");
        }
    }

    [Fact]
    public void A_killing_launch_with_a_factor_never_goes_above_the_max_launch_height()
    {
        var b = new Body(new TargetTuning { LaunchHeight = 2f });
        b.M.TakeKillingHit(HitOutcome.Hit, Vector3.Zero, default, EnemyTuning.MaxDeathKnockbackMultiplier, Dt, AttackKind.Launcher, AttackSpec.MaxLaunchHeightFactor);
        for (var i = 0; i < 400; i++) b.Tick();
        Assert.True(b.MaxY <= TargetTuning.MaxLaunchHeight + 1e-3f, $"peaked at {b.MaxY} m");
        Assert.True(b.MaxY > TargetTuning.MaxLaunchHeight - 0.05f, $"peaked at {b.MaxY} m");
    }

    [Fact]
    public void The_highest_launch_stays_inside_a_jumping_players_air_attack_reach()
    {
        // Shipped data: the player's and targets' code defaults (no scene overrides them) and config/warrior_attacks.tres.
        var peak = JuggleMath.LaunchPeakHeight(new TargetTuning(), AttackSpec.MaxLaunchHeightFactor);
        var reach = new MovementTuning().JumpHeight + ShippedBossData.WarriorAttacks().Air.Min(LaunchReach.HitboxTop);
        Assert.True(peak + LaunchReach.MinOverlap <= reach, $"peak {peak} m plus {LaunchReach.MinOverlap} m is past the air reach {reach} m");
    }
}
