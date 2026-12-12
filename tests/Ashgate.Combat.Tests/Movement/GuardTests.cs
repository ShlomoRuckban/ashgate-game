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
    public void Holding_back_while_guarding_walks_backward_with_the_facing_unchanged()
    {
        var sim = Sim();
        var yaw = sim.Motor.Yaw;
        PressGuard(sim);
        var start = sim.Position;
        // S held with the camera facing -Z: the move is toward +Z, behind the guard.
        for (var i = 0; i < 60; i++) sim.Tick(new Vector2(0, -1), 0f);
        Assert.Equal(yaw, sim.Motor.Yaw);
        Assert.True(sim.Position.Z - start.Z > 1f, $"moved {sim.Position.Z - start.Z} m backward");
        Assert.Equal(MotorState.Guarding, sim.Motor.State);
    }

    [Fact]
    public void Strafing_while_guarding_keeps_the_facing()
    {
        var sim = Sim();
        var yaw = sim.Motor.Yaw;
        PressGuard(sim);
        for (var i = 0; i < 30; i++) sim.Tick(new Vector2(1, 0), 0f);
        Assert.Equal(yaw, sim.Motor.Yaw);
        Assert.True(sim.Position.X > 0.5f);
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
        for (var i = 0; i < 10; i++) Assert.False(sim.Tick().HasFlag(MotorEvents.AttackStarted));
        // A new click after the release attacks.
        Assert.True(sim.Tick(CommandKind.AttackLeft).HasFlag(MotorEvents.AttackStarted));
    }

    [Fact]
    public void A_click_on_the_release_tick_attacks()
    {
        var sim = Sim();
        PressGuard(sim);
        sim.Tick();
        sim.GuardHeld = false;
        var e = sim.Tick(CommandKind.AttackLeft);
        Assert.True(e.HasFlag(MotorEvents.GuardEnded));
        Assert.True(e.HasFlag(MotorEvents.AttackStarted));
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
    public void A_pushback_does_nothing_unless_guarding_and_stops_when_the_guard_comes_down()
    {
        var sim = Sim();
        sim.Motor.Pushback(new Vector2(0, 1));
        Assert.Equal(0, sim.Motor.PushbackTicksLeft);

        PressGuard(sim);
        sim.Motor.Pushback(new Vector2(0, 1));
        sim.Tick();
        ReleaseGuard(sim);
        Assert.Equal(0, sim.Motor.PushbackTicksLeft);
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
        }.Sanitized(out var problems);
        Assert.Equal(new GuardTuning(), bad);
        Assert.Equal(6, problems.Count);
        Guard.Sanitized(out var none);
        Assert.Empty(none);
    }
}
