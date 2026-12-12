using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Attacks;

/// <summary>Aerial attacks (LMB in the air) and the air slam (S+LMB in the air) in the motor.</summary>
public class AerialTests
{
    private const CommandKind L = CommandKind.AttackLeft;
    private const CommandKind R = CommandKind.AttackRight;
    private const CommandKind Jump = CommandKind.Jump;
    private static readonly Vector2 Back = new(0, -1);
    private const float MinHeight = 0.9f;

    private static AttackData Air(string id, TickWindow chain) => AttackSim.Attack(id, chain, new TickWindow(7, 18)) with { CancelledBy = AttackCancels.Slam };

    private static AttackChainTuning Tuning(int airCount = 2, AttackData? slam = null) => AttackSim.Chain() with
    {
        Launcher = AttackSim.Attack("Launcher"),
        LauncherCooldownTicks = 60,
        Air = Enumerable.Range(1, airCount).Select(i => Air($"A{i}", i < airCount ? new TickWindow(7, 18) : TickWindow.None)).ToArray(),
        AirAttackGravityFactor = 0.25f,
        AirAttackMaxFallSpeed = 1.5f,
        Slam = slam ?? new AttackData
        {
            Id = "Slam", StartupTicks = 3, ActiveTicks = 30, RecoveryTicks = 10,
            ChainWindow = TickWindow.None, CancelWindow = TickWindow.None, CancelledBy = AttackCancels.None, LungeDistance = 0f,
        },
        SlamMinHeight = MinHeight,
        SlamFallSpeed = 18f,
    };

    private static AttackSim Sim(AttackChainTuning? tuning = null) => new(tuning ?? Tuning(), launcher: true) { HoldJump = true };

    /// <summary>Ticks after a held jump until the feet are at least <paramref name="height"/> up (still rising).</summary>
    private static void RiseTo(AttackSim sim, float height)
    {
        sim.Tick(Jump);
        while (sim.Position.Y < height && sim.Motor.Velocity.Y > 0f) sim.Tick();
        Assert.True(sim.Position.Y >= height, $"the jump should reach {height} m");
    }

    private static void IdleUntilLanded(AttackSim sim, int limit = 600)
    {
        for (var i = 0; i < limit && !(sim.Motor.State is MotorState.Grounded or MotorState.Landing); i++) sim.Tick();
        Assert.True(sim.Motor.State is MotorState.Grounded or MotorState.Landing, "should have landed");
    }

    [Fact]
    public void Jump_and_LMB_on_the_same_tick_jump_then_attack_in_the_air_on_the_next_tick()
    {
        var sim = Sim();
        var events = sim.Tick(Jump, L);
        Assert.True(events.HasFlag(MotorEvents.Jumped));
        Assert.False(events.HasFlag(MotorEvents.AttackStarted));
        var next = sim.Tick();
        Assert.True(next.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(1, sim.Motor.Chain.AirStep);
        Assert.True(sim.Motor.Velocity.Y > 0f, "the aerial attack starts while rising");
        Assert.Empty(sim.Starts());
    }

    [Fact]
    public void A_click_in_the_air_chain_window_starts_the_next_aerial_step()
    {
        var sim = Sim();
        sim.Tick(Jump);
        sim.Tick(L);
        var a1 = sim.Now;
        sim.IdleUntil(a1 + 6);
        sim.Tick(L);
        Assert.Equal([(a1, 1), (a1 + 7, 2)], sim.AirStarts());
    }

    [Fact]
    public void Clicking_through_the_whole_airtime_gives_at_most_the_air_chain_and_lands()
    {
        var tuning = Tuning(airCount: 2);
        var sim = Sim(tuning);
        sim.Tick(Jump);
        var landed = ClickUntilLanded(sim);
        Assert.True(landed > 0, "the player should land");
        Assert.Equal([1, 2], sim.AirStarts().Select(s => s.Step));
    }

    /// <summary>Clicks LMB every tick until the first floor contact after take-off; returns the airtime in ticks (0 if it never lands).</summary>
    private static int ClickUntilLanded(AttackSim sim, int limit = 600)
    {
        var start = sim.Now;
        for (var i = 0; i < limit; i++)
        {
            var events = sim.Tick(L);
            if (events.HasFlag(MotorEvents.Landed)) return (int)(sim.Now - start);
        }
        return 0;
    }

    [Fact]
    public void After_the_air_chain_ends_a_click_in_the_same_airtime_starts_nothing()
    {
        var sim = Sim(Tuning(airCount: 1));
        sim.Tick(Jump);
        sim.Tick(L);
        while (sim.Motor.Chain.IsAerial) sim.Tick();
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Assert.True(sim.Motor.AirChainSpent);
        sim.Tick(L);
        Assert.Single(sim.AirStarts());
        Assert.False(sim.Motor.Chain.IsAttacking);
    }

    [Fact]
    public void Landing_resets_the_air_chain_for_the_next_jump()
    {
        var sim = Sim(Tuning(airCount: 1));
        sim.Tick(Jump);
        sim.Tick(L);
        IdleUntilLanded(sim);
        Assert.False(sim.Motor.AirChainSpent);
        sim.IdleUntil(sim.Now + 10);
        sim.Tick(Jump);
        sim.Tick(L);
        Assert.Equal(2, sim.AirStarts().Count);
    }

    [Fact]
    public void Landing_ends_an_aerial_attack_on_the_landing_tick()
    {
        var tuning = Tuning(airCount: 1);
        tuning = tuning with { Air = [tuning.Air[0] with { RecoveryTicks = 200 }] };
        var sim = Sim(tuning);
        sim.Tick(Jump);
        sim.Tick(L);
        Assert.True(sim.Motor.Chain.IsAerial);
        while (sim.Position.Y > 0f) sim.Tick();
        Assert.True(sim.Motor.Chain.IsAerial, "the attack outlasts the airtime");
        var landing = sim.Tick();
        Assert.True(landing.HasFlag(MotorEvents.AttackEnded));
        Assert.False(sim.Motor.Chain.IsAttacking);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    [Fact]
    public void A_click_on_the_landing_tick_is_a_ground_attack()
    {
        var sim = Sim();
        sim.Tick(Jump);
        while (sim.Position.Y > 0f || sim.Motor.Velocity.Y > 0f) sim.Tick();
        sim.Tick(L);
        Assert.Empty(sim.AirStarts());
        Assert.Equal(new ChainStep(AttackButton.Left, 1), sim.Motor.Chain.Step);
    }

    [Fact]
    public void The_fall_slows_during_an_aerial_attack_but_the_rise_is_unchanged()
    {
        var plain = Sim();
        plain.Tick(Jump);
        IdleUntilLanded(plain);
        var plainPeak = plain.Log.Max(r => r.Height);
        var plainAirtime = plain.Log.Count;

        var tuning = Tuning();
        var sim = Sim(tuning);
        sim.Tick(Jump);
        sim.Tick(L);
        var fallSpeeds = new List<float>();
        while (sim.Motor.Chain.IsAerial)
        {
            sim.Tick();
            if (sim.Motor.Chain.IsAerial && sim.Motor.Velocity.Y < 0f) fallSpeeds.Add(-sim.Motor.Velocity.Y);
        }
        IdleUntilLanded(sim);
        Assert.InRange(sim.Log.Max(r => r.Height), plainPeak - 1e-4f, plainPeak + 1e-4f);
        Assert.NotEmpty(fallSpeeds);
        Assert.All(fallSpeeds, v => Assert.True(v <= tuning.AirAttackMaxFallSpeed + 1e-4f, $"fell at {v} m/s during the aerial attack"));
        Assert.True(sim.Log.Count > plainAirtime, "the slowed fall keeps the player up longer");
    }

    [Fact]
    public void An_aerial_attack_caps_a_fast_fall_at_once()
    {
        var tuning = Tuning();
        var sim = Sim(tuning);
        sim.Tick(Jump);
        while (sim.Motor.Velocity.Y > -4f) sim.Tick();
        sim.Tick(L);
        Assert.True(sim.Motor.Chain.IsAerial);
        Assert.Equal(-tuning.AirAttackMaxFallSpeed, sim.Motor.Velocity.Y, 4);
    }

    [Fact]
    public void The_airtime_with_aerial_attacks_stays_within_the_plain_airtime_plus_the_air_chain()
    {
        var plain = Sim();
        plain.Tick(Jump);
        IdleUntilLanded(plain);
        var tuning = Tuning();
        var bound = plain.Log.Count + tuning.Air.Sum(a => a.TotalTicks);

        var sim = Sim(tuning);
        sim.Tick(Jump);
        Assert.InRange(ClickUntilLanded(sim), 1, bound);
    }

    [Fact]
    public void The_guard_release_lock_holds_aerial_attacks_and_the_slam_too()
    {
        var sim = Sim();
        sim.GuardHeld = true;
        sim.Tick();
        sim.Tick();
        Assert.True(sim.Motor.IsGuarding);
        sim.GuardHeld = false;
        sim.Tick(Jump);
        Assert.True(sim.Motor.GuardReleaseTicksLeft > 0);
        sim.Tick(L);
        Assert.False(sim.Motor.Chain.IsAttacking);
        Assert.False(sim.Motor.CanSlam(float.PositiveInfinity));
        while (sim.Motor.GuardReleaseTicksLeft > 0) sim.Tick();
        sim.Tick(L);
        Assert.True(sim.Motor.Chain.IsAerial);
    }

    [Fact]
    public void RMB_in_the_air_starts_nothing()
    {
        var sim = Sim();
        sim.Tick(Jump);
        sim.Tick(R);
        Assert.False(sim.Motor.Chain.IsAttacking);
        Assert.Empty(sim.AirStarts());
    }

    [Fact]
    public void LMB_in_the_air_while_holstered_draws_and_attacks_on_the_same_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.Holster);
        Assert.True(sim.Motor.Holstered);
        sim.Tick(Jump);
        Assert.True(sim.Motor.Holstered, "the holster keeps through the jump");
        sim.Tick(L);
        Assert.True(sim.Motor.Chain.IsAerial);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void S_LMB_above_the_minimum_height_slams_hangs_then_drops_and_recovers_after_landing()
    {
        var tuning = Tuning();
        var sim = Sim(tuning);
        RiseTo(sim, MinHeight);
        var events = sim.Tick(Back, 0f, L);
        Assert.True(events.HasFlag(MotorEvents.SlamStarted));
        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        Assert.True(sim.Motor.Chain.IsSlam);
        Assert.Equal(Vector3.Zero, sim.Motor.Velocity);
        var start = sim.Now;
        sim.IdleUntil(start + tuning.Slam.StartupTicks);
        Assert.Equal(-tuning.SlamFallSpeed, sim.Motor.Velocity.Y, 4);
        Assert.Equal(0f, new Vector2(sim.Motor.Velocity.X, sim.Motor.Velocity.Z).Length(), 4);

        while (sim.Position.Y > 0f) sim.Tick();
        var landing = sim.Tick();
        Assert.True(sim.Motor.Chain.IsSlam);
        Assert.Equal(AttackPhase.Recovery, sim.Motor.Chain.Phase);
        Assert.Equal(tuning.Slam.StartupTicks + tuning.Slam.ActiveTicks, sim.Motor.Chain.Tick);
        Assert.False(landing.HasFlag(MotorEvents.AttackEnded));
        var landedAt = sim.Now;
        while (sim.Motor.Chain.IsAttacking) sim.Tick();
        Assert.Equal(landedAt + tuning.Slam.RecoveryTicks, sim.Now);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    [Fact]
    public void The_slam_recovery_takes_no_jump_dodge_or_click()
    {
        var sim = Sim();
        RiseTo(sim, MinHeight);
        sim.Tick(Back, 0f, L);
        while (sim.Position.Y > 0f) sim.Tick();
        sim.Tick();
        sim.Tick(Jump);
        sim.Tick(CommandKind.Dodge);
        sim.Tick(L);
        Assert.True(sim.Motor.Chain.IsSlam);
        Assert.Equal(MotorState.Attacking, sim.Motor.State);
    }

    [Fact]
    public void S_LMB_below_the_minimum_height_is_an_aerial_attack_not_a_slam()
    {
        var sim = Sim();
        sim.Tick(Jump);
        sim.Tick();
        Assert.True(sim.Position.Y < MinHeight);
        sim.Tick(Back, 0f, L);
        Assert.Empty(sim.Slams());
        Assert.Equal(1, sim.Motor.Chain.AirStep);
    }

    [Fact]
    public void A_slam_needs_the_minimum_height_exactly()
    {
        var tuning = Tuning();
        var motorHigh = Sim(tuning);
        RiseTo(motorHigh, MinHeight);
        Assert.True(motorHigh.Motor.CanSlam(MinHeight));
        Assert.False(motorHigh.Motor.CanSlam(MinHeight - 0.01f));
        Assert.False(motorHigh.Motor.CanSlam(float.NaN));
        Assert.True(motorHigh.Motor.CanSlam(float.PositiveInfinity));
    }

    [Fact]
    public void S_LMB_on_the_ground_is_still_the_launcher()
    {
        var sim = Sim();
        var events = sim.Tick(Back, 0f, L);
        Assert.True(events.HasFlag(MotorEvents.LauncherStarted));
        Assert.Empty(sim.Slams());
    }

    [Fact]
    public void S_LMB_pressed_in_the_air_never_fires_the_launcher_on_landing()
    {
        // The aerial chain is spent and the player is below the slam height, so the press waits into the landing.
        var sim = Sim(Tuning(airCount: 1));
        sim.Tick(Jump);
        sim.Tick(L);
        while (sim.Motor.Chain.IsAerial) sim.Tick();
        while (sim.Position.Y + sim.Motor.Velocity.Y * AttackSim.Dt * 3 > 0f) sim.Tick();
        Assert.True(sim.Position.Y > 0f && sim.Position.Y < MinHeight);
        sim.Tick(Back, 0f, L);
        IdleUntilLanded(sim);
        sim.IdleUntil(sim.Now + 3);
        Assert.Empty(sim.Launches());
        Assert.Empty(sim.Slams());
        Assert.Equal(0, sim.Motor.LauncherCooldownLeft);
    }

    [Fact]
    public void S_LMB_on_the_landing_tick_fires_the_launcher()
    {
        var sim = Sim(Tuning(airCount: 1));
        sim.Tick(Jump);
        while (sim.Position.Y > 0f || sim.Motor.Velocity.Y > 0f) sim.Tick();
        var events = sim.Tick(Back, 0f, L);
        Assert.True(events.HasFlag(MotorEvents.Landed));
        Assert.True(events.HasFlag(MotorEvents.LauncherStarted));
    }

    [Fact]
    public void The_slam_cancels_an_aerial_attack_inside_its_cancel_window_only()
    {
        var sim = Sim();
        RiseTo(sim, MinHeight);
        sim.Tick(L);
        var a1 = sim.Now;
        Assert.True(sim.Motor.Chain.IsAerial);
        sim.Tick(Back, 0f, L);
        Assert.Empty(sim.Slams());
        sim.IdleUntil(a1 + 7);
        Assert.Equal([a1 + 7], sim.Slams());
        Assert.Single(sim.AirStarts());
    }

    [Fact]
    public void F_does_nothing_in_the_air_even_inside_an_aerial_attack_that_lists_the_down_attack_cancel()
    {
        var air = Tuning().Air.Select(a => a with { CancelledBy = AttackCancels.Slam | AttackCancels.DownAttack }).ToArray();
        var sim = new AttackSim(Tuning() with { Air = air, DownAttack = AttackSim.Attack("DownAttack") }, launcher: true, downAttack: true) { HoldJump = true };
        RiseTo(sim, MinHeight);
        sim.Tick(CommandKind.DownAttack);
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        sim.Tick(L);
        var a1 = sim.Now;
        sim.IdleUntil(a1 + 6);
        sim.Tick(CommandKind.DownAttack);
        Assert.True(sim.Motor.Chain.CanCancel(AttackCancels.DownAttack), "F was pressed inside A1's down attack cancel window");
        Assert.Equal(1, sim.Motor.Chain.AirStep);
        sim.Tick(Back, 0f, L);
        Assert.Single(sim.Slams());
        for (var i = 0; i < 120 && !sim.Log[^1].Events.HasFlag(MotorEvents.Landed); i++) sim.Tick(CommandKind.DownAttack);
        Assert.True(sim.Log[^1].Events.HasFlag(MotorEvents.Landed), "should have landed");
        Assert.Empty(sim.DownAttacks());
    }

    [Fact]
    public void The_slam_faces_the_cameras_forward()
    {
        var sim = Sim();
        const float camera = 1.2f;
        RiseTo(sim, MinHeight);
        sim.Tick(Back, camera, L);
        Assert.True(sim.Motor.Chain.IsSlam);
        Assert.Equal(MoveMath.WrapAngle(camera), sim.Motor.Yaw, 4);
    }

    [Fact]
    public void A_drop_longer_than_the_active_ticks_recovers_in_the_air_and_ends()
    {
        var tuning = Tuning(slam: new AttackData
        {
            Id = "Slam", StartupTicks = 2, ActiveTicks = 1, RecoveryTicks = 5,
            ChainWindow = TickWindow.None, CancelWindow = TickWindow.None, CancelledBy = AttackCancels.None, LungeDistance = 0f,
        });
        var sim = Sim(tuning);
        RiseTo(sim, MinHeight);
        sim.Tick(Back, 0f, L);
        var start = sim.Now;
        sim.IdleUntil(start + 3);
        Assert.True(sim.Position.Y > 0f, "still in the air past the active ticks");
        Assert.Equal(AttackPhase.Recovery, sim.Motor.Chain.Phase);
        sim.IdleUntil(start + tuning.Slam.TotalTicks);
        Assert.False(sim.Motor.Chain.IsAttacking);
    }

    [Fact]
    public void Resting_on_an_enemy_ends_the_drop_like_a_landing()
    {
        // Floor far below (none at all), the body held up by an enemy: the drop must not wait for a floor.
        var tuning = Tuning();
        var sim = Sim(tuning);
        RiseTo(sim, MinHeight);
        sim.FloorEndsAtZ = 1000f;
        sim.Tick(Back, 0f, L);
        Assert.True(sim.Motor.Chain.IsSlam);
        sim.IdleUntil(sim.Now + tuning.Slam.StartupTicks + 1);
        Assert.Equal(AttackPhase.Active, sim.Motor.Chain.Phase);
        sim.OnEnemy = true;
        sim.Tick();
        var landedAt = sim.Now;
        Assert.Equal(AttackPhase.Recovery, sim.Motor.Chain.Phase);
        while (sim.Motor.Chain.IsAttacking && sim.Now < landedAt + 100) sim.Tick();
        Assert.Equal(landedAt + tuning.Slam.RecoveryTicks, sim.Now);
    }

    [Fact]
    public void The_drop_builds_no_sideways_speed_from_what_the_body_hands_back()
    {
        // Sliding down a steep contact hands back a little sideways speed every tick; the drop must not add it up.
        var tuning = Tuning();
        var sim = Sim(tuning);
        RiseTo(sim, MinHeight);
        sim.FloorEndsAtZ = 1000f;
        sim.Tick(Back, 0f, L);
        sim.IdleUntil(sim.Now + tuning.Slam.StartupTicks + 1);
        Assert.Equal(AttackPhase.Active, sim.Motor.Chain.Phase);
        sim.PushAfterMove = new Vector2(1f, 0f);
        for (var i = 0; i < 10; i++) sim.Tick();
        Assert.True(sim.Motor.Chain.IsSlam && sim.Motor.Chain.Phase == AttackPhase.Active);
        Assert.True(sim.Motor.Velocity.X <= 1f + 1e-4f, $"the drop added up the sideways speed (x speed {sim.Motor.Velocity.X})");
    }

    [Fact]
    public void The_slam_recovery_on_an_enemy_keeps_the_push_off_it()
    {
        var tuning = Tuning();
        var sim = Sim(tuning);
        RiseTo(sim, MinHeight);
        sim.FloorEndsAtZ = 1000f;
        sim.Tick(Back, 0f, L);
        sim.IdleUntil(sim.Now + tuning.Slam.StartupTicks + 1);
        sim.EnemyPush = new Vector2(3f, 0f);
        sim.Tick();
        Assert.Equal(AttackPhase.Recovery, sim.Motor.Chain.Phase);
        for (var i = 0; i < tuning.Slam.RecoveryTicks - 1; i++)
        {
            Assert.True(sim.Motor.Chain.IsSlam);
            Assert.Equal(3f, sim.Motor.Velocity.X, 4);
            sim.Tick();
        }
    }

    [Fact]
    public void The_slam_runs_once_per_airtime_and_an_enemy_is_no_floor_for_it()
    {
        var tuning = Tuning();
        var sim = Sim(tuning);
        RiseTo(sim, MinHeight);
        sim.FloorEndsAtZ = 1000f;
        sim.Tick(Back, 0f, L);
        sim.IdleUntil(sim.Now + tuning.Slam.StartupTicks + 1);
        // Lands on an enemy's top, recovers there, then slides off into the air again.
        sim.EnemyPush = new Vector2(3f, 0f);
        while (sim.Motor.Chain.IsAttacking) sim.Tick();
        sim.EnemyPush = Vector2.Zero;
        sim.Tick();
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Assert.True(sim.Motor.SlamSpent);
        sim.Tick(Back, 0f, L);
        Assert.Single(sim.Slams());

        sim.FloorEndsAtZ = null;
        IdleUntilLanded(sim);
        Assert.False(sim.Motor.SlamSpent);
        RiseTo(sim, MinHeight);
        sim.Tick(Back, 0f, L);
        Assert.Equal(2, sim.Slams().Count);
    }

    [Fact]
    public void Sanitizing_holds_the_aerial_fall_cap_to_the_editor_range()
    {
        var tuning = new AttackChainTuning { AirAttackMaxFallSpeed = 45f }.Sanitized(out var problems);
        Assert.Equal(new AttackChainTuning().AirAttackMaxFallSpeed, tuning.AirAttackMaxFallSpeed);
        Assert.Contains(problems, line => line.StartsWith(nameof(AttackChainTuning.AirAttackMaxFallSpeed)) && line.Contains($"{AttackChainTuning.MaxAirAttackMaxFallSpeed}"));
        Assert.Equal(30f, new AttackChainTuning { AirAttackMaxFallSpeed = 30f }.Sanitized(out _).AirAttackMaxFallSpeed);
    }

    [Fact]
    public void Sanitizing_keeps_the_slam_from_cancelling_into_itself()
    {
        var data = new AttackChainTuning().Slam with { CancelledBy = AttackCancels.Dodge | AttackCancels.Slam, CancelWindow = new TickWindow(64, 81) };
        var tuning = new AttackChainTuning { Slam = data }.Sanitized(out var problems);
        Assert.Equal(AttackCancels.Dodge, tuning.Slam.CancelledBy);
        Assert.Contains(problems, line => line.StartsWith("slam:") && line.Contains(nameof(AttackCancels.Slam)));
    }

    [Fact]
    public void Hop_slam_loop_stays_under_plain_lmb_share()
    {
        // Shipped numbers: the code fallback matches config/warrior_attacks.tres.
        var tuning = new AttackChainTuning();
        const int Loops = 20;

        float Damage(AttackSim sim) => sim.Log.Where(r => r.Events.HasFlag(MotorEvents.AttackStarted)).Sum(r =>
            r.Slam ? tuning.Slam.Damage : r.AirStep is { } a ? tuning.Air[a - 1].Damage : r.Step is { } s ? tuning[s].Damage : 0f);

        void IdleUntilFree(AttackSim sim)
        {
            for (var i = 0; i < 300 && !(sim.Motor.State is MotorState.Grounded or MotorState.Landing); i++) sim.Tick();
            Assert.True(sim.Motor.State is MotorState.Grounded or MotorState.Landing, "should be free on the ground");
        }

        var lmb = new AttackSim(tuning);
        var lmbStart = lmb.Now;
        while (lmb.Starts().Count < Loops * tuning.Left.Count) lmb.Tick(L);
        IdleUntilFree(lmb);
        var lmbRate = Damage(lmb) / (lmb.Now - lmbStart);

        var hop = new AttackSim(tuning, launcher: true);
        var hopStart = hop.Now;
        for (var loop = 0; loop < Loops; loop++)
        {
            IdleUntilFree(hop);
            hop.Tick(Jump, L);
            hop.Tick();
            Assert.Equal(1, hop.Motor.Chain.AirStep);
            var a1 = hop.Now;
            hop.IdleUntil(a1 + tuning.Air[0].CancelWindow.Start - 1);
            Assert.True(hop.Tick(Back, 0f, L).HasFlag(MotorEvents.SlamStarted), $"loop {loop}: S+LMB on A1's first cancel tick should slam");
        }
        IdleUntilFree(hop);
        var hopRate = Damage(hop) / (hop.Now - hopStart);

        Assert.Equal(Loops, hop.Slams().Count);
        Assert.True(hopRate <= 0.95f * lmbRate, $"hop-slam {hopRate:0.000} damage per tick against plain LMB {lmbRate:0.000} ({hopRate / lmbRate:P0})");
    }

    [Fact]
    public void Holding_a_direction_during_an_aerial_attack_never_brakes_harder_than_letting_go()
    {
        float Distance(bool holdForward)
        {
            var sim = Sim();
            var forward = new Vector2(0, 1);
            for (var i = 0; i < 30; i++) sim.Tick(forward, 0f);
            sim.Tick(forward, 0f, Jump);
            sim.Tick(forward, 0f, L);
            Assert.True(sim.Motor.Chain.IsAerial);
            var from = sim.Position;
            for (var i = 0; i < 15; i++) sim.Tick(holdForward ? forward : default, 0f);
            var d = sim.Position - from;
            return new Vector2(d.X, d.Z).Length();
        }
        var held = Distance(true);
        var released = Distance(false);
        Assert.True(held >= released - 1e-4f, $"W held went {held:0.000} m, released {released:0.000} m");
    }

    [Fact]
    public void S_LMB_while_holstered_in_the_air_draws_and_slams_on_the_same_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.Holster);
        RiseTo(sim, MinHeight);
        Assert.True(sim.Motor.Holstered);
        sim.Tick(Back, 0f, L);
        Assert.True(sim.Motor.Chain.IsSlam);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void Without_launch_actions_S_LMB_in_the_air_is_an_aerial_attack()
    {
        var sim = new AttackSim(Tuning()) { HoldJump = true };
        RiseTo(sim, MinHeight);
        sim.Tick(Back, 0f, L);
        Assert.Empty(sim.Slams());
        Assert.True(sim.Motor.Chain.IsAerial);
    }

    [Fact]
    public void Sanitizing_fixes_bad_air_and_slam_values()
    {
        var bad = new AttackChainTuning
        {
            Air = [],
            Slam = null!,
            SlamMinHeight = -1f,
            SlamFallSpeed = 0f,
            AirAttackGravityFactor = 2f,
            AirAttackMaxFallSpeed = float.NaN,
        }.Sanitized(out var problems);
        var d = new AttackChainTuning();
        Assert.Equal(d.Air.Count, bad.Air.Count);
        Assert.Equal(d.Slam.Id, bad.Slam.Id);
        Assert.Equal(d.SlamMinHeight, bad.SlamMinHeight);
        Assert.Equal(d.SlamFallSpeed, bad.SlamFallSpeed);
        Assert.Equal(d.AirAttackGravityFactor, bad.AirAttackGravityFactor);
        Assert.Equal(d.AirAttackMaxFallSpeed, bad.AirAttackMaxFallSpeed);
        Assert.Equal(6, problems.Count);
    }

    [Fact]
    public void Shipped_default_slam_and_air_chain_are_valid()
    {
        new AttackChainTuning().Sanitized(out var problems);
        Assert.Empty(problems);
    }
}
