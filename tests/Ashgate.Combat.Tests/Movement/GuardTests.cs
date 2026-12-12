using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Tests.Attacks;

namespace Ashgate.Combat.Tests.Movement;

public class GuardTests
{
    private static readonly GuardTuning Guard = new()
    {
        MoveSpeedFactor = 0.35f,
        ArcDegrees = 120f,
        PushbackDistance = 0.5f,
        PushbackTicks = 8,
        PerfectGuardTicks = 8,
        FreshPressTicks = 20,
    };

    private static AttackSim Sim(AttackChainTuning? chains = null, GuardTuning? guard = null) =>
        new(chains ?? AttackSim.Chain(), guard: guard ?? Guard);

    private static Vector2 Ground(Vector3 v) => new(v.X, v.Z);

    /// <summary>Presses Q (held from this tick on).</summary>
    private static MotorEvents PressGuard(AttackSim sim, Vector2 move = default)
    {
        sim.GuardHeld = true;
        return sim.Tick(move, 0f, CommandKind.Guard);
    }

    private static MotorEvents ReleaseGuard(AttackSim sim)
    {
        sim.GuardHeld = false;
        return sim.Tick();
    }

    [Fact]
    public void Guard_goes_up_on_the_press_and_down_on_release()
    {
        var sim = Sim();
        var e = PressGuard(sim);
        Assert.True(e.HasFlag(MotorEvents.GuardStarted));
        Assert.Equal(MotorState.Guarding, sim.Motor.State);
        for (var i = 0; i < 30; i++) Assert.False(sim.Tick().HasFlag(MotorEvents.GuardEnded));
        Assert.True(sim.Motor.IsGuarding);

        e = ReleaseGuard(sim);
        Assert.True(e.HasFlag(MotorEvents.GuardEnded));
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    [Fact]
    public void A_tap_shorter_than_a_tick_raises_no_guard()
    {
        var sim = Sim();
        var e = sim.Tick(CommandKind.Guard);
        Assert.False(e.HasFlag(MotorEvents.GuardStarted));
        Assert.False(sim.Motor.IsGuarding);
    }

    [Fact]
    public void Guarding_moves_at_the_guard_speed()
    {
        var sim = Sim();
        PressGuard(sim);
        for (var i = 0; i < 60; i++) sim.Tick(new Vector2(0, 1), 0f);
        var speed = Ground(sim.Motor.Velocity).Length();
        Assert.Equal(sim.Motor.Tuning.RunSpeed * Guard.MoveSpeedFactor, speed, 3);
    }

    [Fact]
    public void Holding_back_while_guarding_walks_away_from_the_camera_forward_facing_it()
    {
        var sim = Sim();
        const float camera = 1f;
        PressGuard(sim);
        var start = sim.Position;
        // S held: the move is opposite the camera's forward, so the guard backs off with the shield toward where the camera looks.
        for (var i = 0; i < 60; i++) sim.Tick(new Vector2(0, -1), camera);
        Assert.Equal(camera, sim.Motor.Yaw, 5);
        var forward = MoveMath.ToWorld(new Vector2(0, 1), camera);
        var moved = Ground(sim.Position - start);
        Assert.True(Vector2.Dot(moved, forward) < -1f, $"moved {Vector2.Dot(moved, forward)} m along the camera forward");
        Assert.Equal(MotorState.Guarding, sim.Motor.State);
    }

    [Fact]
    public void Strafing_while_guarding_keeps_facing_the_camera_forward()
    {
        var sim = Sim();
        const float camera = -0.7f;
        PressGuard(sim);
        var start = sim.Position;
        for (var i = 0; i < 30; i++) sim.Tick(new Vector2(1, 0), camera);
        Assert.Equal(camera, sim.Motor.Yaw, 5);
        var right = MoveMath.ToWorld(new Vector2(1, 0), camera);
        Assert.True(Vector2.Dot(Ground(sim.Position - start), right) > 0.5f);
    }

    [Fact]
    public void While_guarding_the_facing_follows_the_camera_on_the_same_tick()
    {
        var sim = Sim();
        PressGuard(sim);
        // A turn larger than the body turn speed allows in one tick (900 deg/s is 15 deg per tick).
        foreach (var camera in new[] { 0.5f, 2.5f, -2f, MathF.PI })
        {
            sim.Tick(Vector2.Zero, camera);
            Assert.Equal(MoveMath.WrapAngle(camera), sim.Motor.Yaw, 5);
        }
    }

    [Fact]
    public void No_attack_while_guarding_and_a_click_made_during_it_does_not_fire_after()
    {
        var sim = Sim();
        PressGuard(sim);
        for (var i = 0; i < 5; i++) Assert.False(sim.Tick(CommandKind.AttackLeft).HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(MotorState.Guarding, sim.Motor.State);
        var e = ReleaseGuard(sim);
        Assert.False(e.HasFlag(MotorEvents.AttackStarted));
        for (var i = 0; i < Guard.GuardReleaseTicks + 5; i++) Assert.False(sim.Tick().HasFlag(MotorEvents.AttackStarted));
        // A new click once the guard-release time has passed attacks.
        Assert.True(sim.Tick(CommandKind.AttackLeft).HasFlag(MotorEvents.AttackStarted));
    }

    [Fact]
    public void After_the_guard_drops_no_attack_starts_for_the_guard_release_ticks()
    {
        var sim = Sim(guard: Guard with { GuardReleaseTicks = 12 });
        PressGuard(sim);
        sim.Tick();
        sim.GuardHeld = false;
        // Click on the release tick and every tick after it.
        var e = sim.Tick(CommandKind.AttackLeft);
        Assert.True(e.HasFlag(MotorEvents.GuardEnded));
        var release = sim.Now;
        while (!sim.Tick(CommandKind.AttackLeft).HasFlag(MotorEvents.AttackStarted)) Assert.True(sim.Now < release + 40);
        Assert.Equal(release + 12, sim.Now);
    }

    [Fact]
    public void With_no_guard_release_ticks_a_click_on_the_release_tick_attacks()
    {
        var sim = Sim(guard: Guard with { GuardReleaseTicks = 0 });
        PressGuard(sim);
        sim.Tick();
        sim.GuardHeld = false;
        var e = sim.Tick(CommandKind.AttackLeft);
        Assert.True(e.HasFlag(MotorEvents.GuardEnded));
        Assert.True(e.HasFlag(MotorEvents.AttackStarted));
    }

    [Fact]
    public void A_dodge_is_allowed_during_the_guard_release_ticks()
    {
        var sim = Sim();
        PressGuard(sim);
        sim.Tick();
        ReleaseGuard(sim);
        Assert.True(sim.Motor.GuardReleaseTicksLeft > 0);
        Assert.True(sim.Tick(CommandKind.Dodge).HasFlag(MotorEvents.DodgeStarted));
    }

    [Fact]
    public void Guard_cancelling_an_attack_is_not_a_cheaper_recovery_than_the_attack()
    {
        // Test chain: L1 then L2 at its chain window (tick 7); guard on L2's first cancel tick (7), release a tick later, L1 again.
        // The guard-release ticks must make that loop no faster than letting L2 recover (free on its tick 19).
        var sim = Sim();
        sim.Tick(CommandKind.AttackLeft);
        while (sim.Motor.Chain.Tick < 7) sim.Tick();
        sim.Tick(CommandKind.AttackLeft);
        var l2Start = sim.Now;
        while (sim.Motor.Chain.Tick < 6) sim.Tick();
        PressGuard(sim);
        Assert.True(sim.Motor.IsGuarding);
        sim.GuardHeld = false;
        while (!sim.Tick(CommandKind.AttackLeft).HasFlag(MotorEvents.AttackStarted)) Assert.True(sim.Now < l2Start + 60);
        Assert.True(sim.Now - l2Start >= 19, $"L1 restarted {sim.Now - l2Start} ticks after L2 started");
    }

    [Fact]
    public void No_jump_while_guarding()
    {
        var sim = Sim();
        PressGuard(sim);
        var e = sim.Tick(CommandKind.Jump);
        Assert.False(e.HasFlag(MotorEvents.Jumped));
        Assert.Equal(MotorState.Guarding, sim.Motor.State);
    }

    [Fact]
    public void A_dodge_cancels_the_guard()
    {
        var sim = Sim();
        PressGuard(sim);
        sim.Tick();
        var e = sim.Tick(CommandKind.Dodge);
        Assert.True(e.HasFlag(MotorEvents.DodgeStarted));
        Assert.True(e.HasFlag(MotorEvents.GuardEnded));
        Assert.Equal(MotorState.Dodging, sim.Motor.State);
    }

    [Fact]
    public void Q_held_through_a_dodge_raises_the_guard_on_the_tick_the_dodge_ends()
    {
        var sim = Sim();
        sim.Tick(CommandKind.Dodge);
        PressGuard(sim);
        Assert.Equal(MotorState.Dodging, sim.Motor.State);
        MotorEvents e;
        do e = sim.Tick(); while (!e.HasFlag(MotorEvents.DodgeEnded));
        Assert.True(e.HasFlag(MotorEvents.GuardStarted));
    }

    [Fact]
    public void Guard_starts_from_an_attack_only_inside_its_cancel_window()
    {
        // Test chain: cancel window 7-18. Q held from attack tick 2.
        var sim = Sim();
        sim.Tick(CommandKind.AttackLeft);
        var attackStart = sim.Now;
        sim.Tick();
        PressGuard(sim);
        while (!sim.Motor.IsGuarding) sim.Tick();
        var started = sim.Log[^1];
        Assert.Equal(attackStart + 7, started.Tick);
        Assert.True(started.Events.HasFlag(MotorEvents.GuardStarted));
        Assert.True(started.Events.HasFlag(MotorEvents.AttackEnded));
        Assert.Null(sim.Motor.Chain.Step);
    }

    [Fact]
    public void With_the_cancel_window_moved_the_guard_waits_for_it()
    {
        var sim = Sim(AttackSim.Chain(cancel: new TickWindow(12, 18)));
        sim.Tick(CommandKind.AttackLeft);
        var attackStart = sim.Now;
        PressGuard(sim);
        while (!sim.Motor.IsGuarding) sim.Tick();
        Assert.Equal(attackStart + 12, sim.Log[^1].Tick);
    }

    [Fact]
    public void An_attack_not_cancelled_by_guard_runs_out_before_the_guard_goes_up()
    {
        var chains = AttackSim.Chain();
        chains = chains with { Left = [.. chains.Left.Select(a => a with { CancelledBy = AttackCancels.Dodge })] };
        var sim = Sim(chains);
        sim.Tick(CommandKind.AttackLeft);
        var attackStart = sim.Now;
        PressGuard(sim);
        while (!sim.Motor.IsGuarding) sim.Tick();
        // Free on attack tick 19: the attack ran its full length.
        Assert.Equal(attackStart + 19, sim.Log[^1].Tick);
        Assert.True(sim.Log[^1].Events.HasFlag(MotorEvents.AttackEnded));
    }

    [Fact]
    public void The_first_press_is_fresh()
    {
        var sim = Sim();
        Assert.True(PressGuard(sim).HasFlag(MotorEvents.FreshGuardPress));
    }

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    public void A_press_is_fresh_only_after_enough_ticks_with_Q_released(int releasedTicks, bool fresh)
    {
        var sim = Sim();
        PressGuard(sim);
        sim.Tick();
        sim.GuardHeld = false;
        for (var i = 0; i < releasedTicks; i++) sim.Tick();
        Assert.Equal(fresh, PressGuard(sim).HasFlag(MotorEvents.FreshGuardPress));
    }

    [Fact]
    public void Mashing_Q_gives_one_fresh_press_only()
    {
        var sim = Sim();
        var fresh = 0;
        for (var cycle = 0; cycle < 20; cycle++)
        {
            if (PressGuard(sim).HasFlag(MotorEvents.FreshGuardPress)) fresh++;
            sim.Tick();
            sim.GuardHeld = false;
            for (var i = 0; i < 4; i++) sim.Tick();
        }
        Assert.Equal(1, fresh);
    }

    [Fact]
    public void Holding_Q_where_the_guard_cannot_go_up_still_counts_as_guarding()
    {
        // Q held during an attack's startup (no guard possible yet) and released; a press soon after isn't fresh.
        var sim = Sim(AttackSim.Chain(cancel: TickWindow.None));
        sim.Tick(CommandKind.AttackLeft);
        PressGuard(sim);
        sim.Tick();
        Assert.False(sim.Motor.IsGuarding);
        sim.GuardHeld = false;
        for (var i = 0; i < 5; i++) sim.Tick();
        Assert.False(PressGuard(sim).HasFlag(MotorEvents.FreshGuardPress));
    }

    [Fact]
    public void A_fresh_press_is_flagged_even_when_the_guard_cannot_go_up_yet()
    {
        var sim = Sim();
        sim.Tick(CommandKind.Dodge);
        var e = PressGuard(sim);
        Assert.True(e.HasFlag(MotorEvents.FreshGuardPress));
        Assert.False(sim.Motor.IsGuarding);
    }

    [Fact]
    public void A_pushback_moves_the_guard_by_its_distance_over_its_ticks_then_stops()
    {
        var sim = Sim();
        PressGuard(sim);
        var start = sim.Position;
        sim.Motor.Pushback(new Vector2(0, 2));
        for (var i = 0; i < Guard.PushbackTicks; i++) sim.Tick();
        Assert.Equal(Guard.PushbackDistance, sim.Position.Z - start.Z, 4);
        Assert.Equal(0, sim.Motor.PushbackTicksLeft);
        var after = sim.Position;
        for (var i = 0; i < 10; i++) sim.Tick();
        Assert.Equal(after, sim.Position);
        Assert.Equal(start.X, sim.Position.X, 5);
    }

    [Fact]
    public void A_pushback_does_nothing_unless_guarding()
    {
        var sim = Sim();
        sim.Motor.Pushback(new Vector2(0, 1));
        sim.Tick();
        Assert.Equal(0, sim.Motor.PushbackTicksLeft);
        Assert.Equal(0, sim.Motor.BlockStunTicksLeft);
    }

    [Fact]
    public void A_block_holds_the_guard_up_for_the_pushback_even_with_Q_released()
    {
        var sim = Sim();
        PressGuard(sim);
        var start = sim.Position;
        sim.Motor.Pushback(new Vector2(0, 1));
        // Q released and LMB, Shift clicked on the first pushback tick and every tick after.
        sim.GuardHeld = false;
        var firstFree = -1L;
        for (var i = 0; i < Guard.PushbackTicks + Guard.GuardReleaseTicks + 5; i++)
        {
            var e = sim.Tick(CommandKind.AttackLeft);
            if (i < Guard.PushbackTicks)
            {
                Assert.True(sim.Motor.IsGuarding, $"guard dropped on pushback tick {i}");
                Assert.False(e.HasFlag(MotorEvents.AttackStarted));
            }
            if (e.HasFlag(MotorEvents.GuardEnded)) firstFree = i;
            if (e.HasFlag(MotorEvents.AttackStarted)) break;
        }
        Assert.Equal(Guard.PushbackTicks, firstFree);
        Assert.Equal(Guard.PushbackDistance, sim.Position.Z - start.Z, 3);
    }

    [Fact]
    public void No_dodge_during_the_block_stun()
    {
        var sim = Sim();
        PressGuard(sim);
        sim.Motor.Pushback(new Vector2(0, 1));
        Assert.False(sim.Tick(CommandKind.Dodge).HasFlag(MotorEvents.DodgeStarted));
        for (var i = 1; i < Guard.PushbackTicks; i++) Assert.False(sim.Tick().HasFlag(MotorEvents.DodgeStarted));
        // The dodge pressed on the first stun tick has expired in its buffer (9 ticks) or fires now; a fresh one fires.
        Assert.True(sim.Tick(CommandKind.Dodge).HasFlag(MotorEvents.DodgeStarted));
    }

    [Theory]
    [InlineData(0f, 1f, 0f, 1f, 0f, 1f)] // the same direction twice: one full pushback, not two
    [InlineData(0f, 1f, 0f, -1f, 0f, 0f)] // opposite directions cancel
    [InlineData(1f, 0f, 0f, 1f, 0.7071f, 0.7071f)] // perpendicular: clamped to one full pushback between them
    public void Two_blocks_on_one_tick_add_up_clamped_to_one_pushback(float ax, float az, float bx, float bz, float ex, float ez)
    {
        var sim = Sim();
        PressGuard(sim);
        var start = sim.Position;
        sim.Motor.Pushback(new Vector2(ax, az));
        sim.Motor.Pushback(new Vector2(bx, bz));
        for (var i = 0; i < Guard.PushbackTicks + 2; i++) sim.Tick();
        Assert.Equal(ex * Guard.PushbackDistance, sim.Position.X - start.X, 3);
        Assert.Equal(ez * Guard.PushbackDistance, sim.Position.Z - start.Z, 3);
    }

    [Fact]
    public void Two_blocks_in_either_order_push_the_same_way()
    {
        Vector3 Run(Vector2 first, Vector2 second)
        {
            var sim = Sim();
            PressGuard(sim);
            var start = sim.Position;
            sim.Motor.Pushback(first);
            sim.Motor.Pushback(second);
            for (var i = 0; i < Guard.PushbackTicks + 2; i++) sim.Tick();
            return sim.Position - start;
        }
        var a = new Vector2(1, 0.2f);
        var b = new Vector2(-0.3f, 1);
        var ab = Run(a, b);
        var ba = Run(b, a);
        Assert.Equal(ab.X, ba.X, 5);
        Assert.Equal(ab.Z, ba.Z, 5);
    }

    [Fact]
    public void Cancel_pushback_removes_this_ticks_push_and_the_rest_but_keeps_the_stun()
    {
        var sim = Sim();
        PressGuard(sim);
        sim.Motor.Pushback(new Vector2(0, 1));
        sim.Tick();
        Assert.True(sim.Motor.PushbackVelocity.Y > 0);
        sim.Motor.CancelPushback();
        Assert.Equal(0f, sim.Motor.Velocity.Z, 5);
        Assert.Equal(0, sim.Motor.PushbackTicksLeft);
        Assert.True(sim.Motor.BlockStunTicksLeft > 0);
    }

    [Fact]
    public void Guard_raised_with_a_direction_held_faces_the_camera_forward()
    {
        var sim = Sim();
        // S held for 3 ticks with the camera at yaw 1: the body turns toward the camera.
        for (var i = 0; i < 3; i++) sim.Tick(new Vector2(0, -1), 1f);
        Assert.NotEqual(1f, sim.Motor.Yaw, 3);
        sim.GuardHeld = true;
        sim.Tick(new Vector2(0, -1), 1f, CommandKind.Guard);
        Assert.True(sim.Motor.IsGuarding);
        Assert.Equal(1f, sim.Motor.Yaw, 4);
    }

    [Fact]
    public void Guard_raised_with_nothing_held_faces_the_camera_forward_on_its_first_tick()
    {
        var sim = Sim();
        // The body faces yaw 0 and the camera looks the other way.
        for (var i = 0; i < 10; i++) sim.Tick(Vector2.Zero, 3f);
        Assert.Equal(0f, sim.Motor.Yaw, 5);
        sim.GuardHeld = true;
        var e = sim.Tick(Vector2.Zero, 3f, CommandKind.Guard);
        Assert.True(e.HasFlag(MotorEvents.GuardStarted));
        Assert.Equal(3f, sim.Motor.Yaw, 5);
    }

    [Fact]
    public void Block_stun_and_pushback_follow_the_camera_but_push_along_the_block()
    {
        var sim = Sim();
        PressGuard(sim);
        var start = sim.Position;
        sim.Motor.Pushback(new Vector2(0, 1));
        for (var i = 0; i < Guard.PushbackTicks; i++)
        {
            var camera = 0.3f * (i + 1);
            sim.Tick(Vector2.Zero, camera);
            Assert.True(sim.Motor.BlockStunTicksLeft > 0 || i == Guard.PushbackTicks - 1);
            Assert.Equal(camera, sim.Motor.Yaw, 5);
        }
        Assert.Equal(Guard.PushbackDistance, sim.Position.Z - start.Z, 4);
        Assert.Equal(start.X, sim.Position.X, 5);
    }

    [Fact]
    public void A_short_guard_does_not_skip_a_hard_landings_slow_down()
    {
        var sim = Sim();
        // Drop from 4 m: a hard landing.
        sim.Position = sim.Position with { Y = 4f };
        while (sim.Motor.State != MotorState.Landing) sim.Tick();
        var left = sim.Motor.LandingTicksLeft;
        Assert.True(left > 2);
        PressGuard(sim);
        var e = ReleaseGuard(sim);
        Assert.True(e.HasFlag(MotorEvents.GuardEnded));
        Assert.Equal(MotorState.Landing, sim.Motor.State);
        // Two ticks passed (the guard tick and the release tick), each counted once.
        Assert.Equal(left - 2, sim.Motor.LandingTicksLeft);
    }

    [Fact]
    public void Pushed_off_a_ledge_the_guard_comes_down()
    {
        var sim = Sim();
        sim.FloorEndsAtZ = sim.Position.Z - 0.1f;
        PressGuard(sim);
        sim.Motor.Pushback(new Vector2(0, -1));
        MotorEvents all = MotorEvents.None;
        for (var i = 0; i < 20; i++) all |= sim.Tick();
        Assert.True(all.HasFlag(MotorEvents.GuardEnded));
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
    }

    [Fact]
    public void Sanitized_replaces_bad_values()
    {
        var bad = new GuardTuning
        {
            MoveSpeedFactor = 2f,
            ArcDegrees = float.NaN,
            PushbackDistance = -1f,
            PushbackTicks = 0,
            PerfectGuardTicks = -1,
            FreshPressTicks = -5,
            GuardReleaseTicks = -1,
        }.Sanitized(out var problems);
        Assert.Equal(new GuardTuning(), bad);
        Assert.Equal(7, problems.Count);
        Guard.Sanitized(out var none);
        Assert.Empty(none);
    }

    private static AttackSim LauncherSim()
    {
        var c = AttackSim.Chain();
        var all = AttackCancels.Dodge | AttackCancels.Launcher | AttackCancels.Guard;
        AttackData With(AttackData a) => a with { CancelledBy = all };
        var chains = c with
        {
            Left = c.Left.Select(With).ToArray(),
            Right = c.Right.Select(With).ToArray(),
            Launcher = AttackSim.Attack("Launcher"),
            LauncherCooldownTicks = 60,
        };
        return new AttackSim(chains, guard: Guard, launcher: true);
    }

    [Fact]
    public void Q_beats_the_launcher_on_the_same_tick_and_its_press_never_fires_later()
    {
        var sim = LauncherSim();
        sim.GuardHeld = true;
        var e = sim.Tick(new Vector2(0, -1), 0f, CommandKind.Guard, CommandKind.AttackLeft);
        Assert.True(e.HasFlag(MotorEvents.GuardStarted));
        Assert.False(e.HasFlag(MotorEvents.AttackStarted));
        ReleaseGuard(sim);
        for (var i = 0; i < Guard.GuardReleaseTicks + 20; i++) sim.Tick();
        Assert.Empty(sim.Launches());
        Assert.Empty(sim.Starts());
    }

    [Fact]
    public void The_launcher_waits_out_the_guard_release_lock()
    {
        var sim = LauncherSim();
        PressGuard(sim);
        ReleaseGuard(sim);
        Assert.False(sim.Motor.CanLaunch);
        // S+LMB on every tick after the release: the launcher starts on the first tick the lock is over, not before.
        for (var tick = 1; tick <= Guard.GuardReleaseTicks; tick++)
        {
            var e = sim.Tick(new Vector2(0, -1), 0f, CommandKind.AttackLeft);
            Assert.Equal(tick == Guard.GuardReleaseTicks, e.HasFlag(MotorEvents.LauncherStarted));
            Assert.Equal(tick == Guard.GuardReleaseTicks, e.HasFlag(MotorEvents.AttackStarted));
        }
    }

    [Fact]
    public void Q_while_holstered_draws_and_guards_on_the_same_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.Holster);
        Assert.True(sim.Motor.Holstered);
        var e = PressGuard(sim);
        Assert.True(e.HasFlag(MotorEvents.GuardStarted));
        Assert.True(sim.Motor.IsGuarding);
        Assert.False(sim.Motor.Holstered);
        ReleaseGuard(sim);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void An_h_pressed_with_q_or_while_guarding_never_holsters_after_the_release()
    {
        var sim = Sim();
        sim.GuardHeld = true;
        sim.Tick(default, 0f, CommandKind.Guard, CommandKind.Holster);
        Assert.True(sim.Motor.IsGuarding);
        sim.Tick(CommandKind.Holster);
        // Released inside the holster buffer: only the drop keeps a waiting H from firing now.
        ReleaseGuard(sim);
        for (var i = 0; i < 10; i++)
        {
            Assert.False(sim.Motor.Holstered);
            sim.Tick();
        }
        Assert.False(sim.Motor.Holstered);
    }
}
