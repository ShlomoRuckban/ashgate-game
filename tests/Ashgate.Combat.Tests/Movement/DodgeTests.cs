using System.Numerics;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Sim = Ashgate.Combat.Tests.Movement.CharacterMotorTests.Sim;

namespace Ashgate.Combat.Tests.Movement;

public class DodgeTuningTests
{
    [Fact]
    public void Phases_follow_startup_then_invulnerable_then_recovery()
    {
        var d = new DodgeTuning { StartupTicks = 3, InvulnerableTicks = 12, RecoveryTicks = 9 };
        Assert.Equal(24, d.TotalTicks);
        Assert.Equal(DodgePhase.None, d.PhaseAt(-1));
        for (var t = 0; t < 3; t++) Assert.Equal(DodgePhase.Startup, d.PhaseAt(t));
        for (var t = 3; t < 15; t++) Assert.Equal(DodgePhase.Invulnerable, d.PhaseAt(t));
        for (var t = 15; t < 24; t++) Assert.Equal(DodgePhase.Recovery, d.PhaseAt(t));
        Assert.Equal(DodgePhase.None, d.PhaseAt(24));
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(5, 2, 4)]
    [InlineData(2, 20, 0)]
    public void Invulnerable_window_is_exactly_the_ticks_after_startup(int startup, int invulnerable, int recovery)
    {
        var d = new DodgeTuning { StartupTicks = startup, InvulnerableTicks = invulnerable, RecoveryTicks = recovery };
        var window = Enumerable.Range(-2, d.TotalTicks + 4).Where(d.IsInvulnerableAt).ToArray();
        Assert.Equal(Enumerable.Range(startup, invulnerable), window);
    }

    [Fact]
    public void Distance_is_spread_over_the_invulnerable_ticks()
    {
        var d = new DodgeTuning { InvulnerableTicks = 8, Distance = 4f };
        Assert.Equal(0.5f, d.DistancePerTick, 6);
    }

    [Fact]
    public void Defaults_are_valid()
    {
        var d = new DodgeTuning();
        Assert.Equal(d, d.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Sanitized_puts_bad_values_back_to_defaults()
    {
        var d = new DodgeTuning();
        var bad = new DodgeTuning
        {
            StartupTicks = -1,
            InvulnerableTicks = 0,
            RecoveryTicks = -3,
            Distance = float.NaN,
            DirectionLenienceTicks = -1,
            BufferTicks = -2,
        };
        Assert.Equal(d, bad.Sanitized(out var problems));
        Assert.Equal(6, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("InvulnerableTicks 0 must be 1 or more"));
    }

    [Fact]
    public void Sanitized_keeps_zero_startup_recovery_and_distance()
    {
        var zero = new DodgeTuning { StartupTicks = 0, RecoveryTicks = 0, Distance = 0, DirectionLenienceTicks = 0, BufferTicks = 0 };
        Assert.Equal(zero, zero.Sanitized(out var problems));
        Assert.Empty(problems);
    }
}

public class DodgeMotorTests
{
    private const float Dt = 1f / 60f;
    private static readonly DodgeTuning Frames = new() { StartupTicks = 3, InvulnerableTicks = 12, RecoveryTicks = 9, Distance = 4f };

    private static Sim Grounded(DodgeTuning? dodge = null)
    {
        var sim = new Sim(dodge: dodge ?? Frames);
        sim.Settle();
        return sim;
    }

    [Fact]
    public void Invulnerable_exactly_during_the_window_counted_from_the_press_tick()
    {
        var sim = Grounded();
        var events = sim.Tick(dodge: true);
        Assert.True(events.HasFlag(MotorEvents.DodgeStarted));
        var invulnerable = new List<bool> { sim.Motor.IsInvulnerable };
        for (var i = 1; i < Frames.TotalTicks; i++)
        {
            sim.Tick();
            Assert.Equal(MotorState.Dodging, sim.Motor.State);
            Assert.Equal(i, sim.Motor.DodgeTick);
            invulnerable.Add(sim.Motor.IsInvulnerable);
        }
        Assert.Equal(Enumerable.Range(0, Frames.TotalTicks).Select(Frames.IsInvulnerableAt), invulnerable);

        events = sim.Tick();
        Assert.True(events.HasFlag(MotorEvents.DodgeEnded));
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.False(sim.Motor.IsInvulnerable);
        Assert.Equal(-1, sim.Motor.DodgeTick);
    }

    [Fact]
    public void Directional_dodge_covers_the_distance_during_the_invulnerable_ticks_only()
    {
        var sim = Grounded();
        var start = sim.Position;
        sim.Tick(new Vector2(1, 0), dodge: true);
        sim.Tick();
        sim.Tick();
        Assert.Equal(start, sim.Position);
        for (var i = 0; i < Frames.InvulnerableTicks; i++) sim.Tick();
        Assert.Equal(4f, sim.Position.X - start.X, 4);
        Assert.Equal(0f, sim.Position.Z - start.Z, 4);
        for (var i = 0; i < Frames.RecoveryTicks; i++)
        {
            sim.Tick();
            Assert.Equal(Vector3.Zero, sim.Motor.Velocity);
        }
        Assert.Equal(4f, sim.Position.X - start.X, 4);
    }

    [Fact]
    public void No_direction_backsteps_away_from_the_facing_and_keeps_the_facing()
    {
        var sim = Grounded();
        for (var i = 0; i < 30; i++) sim.Tick(new Vector2(1, 0));
        for (var i = 0; i < 10; i++) sim.Tick();
        var yaw = sim.Motor.Yaw;
        Assert.Equal(-MathF.PI / 2, yaw, 4);
        var start = sim.Position;

        sim.Tick(dodge: true);
        Assert.True(sim.Motor.DodgeIsBackstep);
        for (var i = 1; i < Frames.TotalTicks; i++) sim.Tick();
        Assert.Equal(-4f, sim.Position.X - start.X, 4);
        Assert.Equal(yaw, sim.Motor.Yaw);
    }

    [Fact]
    public void Dodge_follows_the_camera_yaw_and_does_not_turn_the_body()
    {
        var sim = Grounded();
        sim.Tick(new Vector2(0, 1), yaw: MathF.PI / 2, dodge: true);
        for (var i = 1; i < Frames.TotalTicks; i++) sim.Tick(new Vector2(0, 1), yaw: MathF.PI / 2);
        Assert.Equal(-4f, sim.Position.X, 4);
        Assert.Equal(0f, sim.Motor.Yaw);
    }

    [Fact]
    public void Diagonal_input_dodges_diagonally()
    {
        var sim = Grounded();
        sim.Tick(new Vector2(1, 1), dodge: true);
        for (var i = 1; i < Frames.TotalTicks; i++) sim.Tick();
        var expected = 4f / MathF.Sqrt(2f);
        Assert.Equal(expected, sim.Position.X, 4);
        Assert.Equal(-expected, sim.Position.Z, 4);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Direction_held_within_the_lenience_turns_a_backstep_into_that_dodge(int lateTicks)
    {
        var sim = Grounded();
        sim.Tick(dodge: true);
        for (var i = 1; i < lateTicks; i++) sim.Tick();
        sim.Tick(new Vector2(1, 0));
        Assert.False(sim.Motor.DodgeIsBackstep);
        for (var i = lateTicks + 1; i < Frames.TotalTicks; i++) sim.Tick(new Vector2(1, 0));
        Assert.Equal(4f, sim.Position.X, 4);
        Assert.Equal(0f, sim.Position.Z, 4);
    }

    [Fact]
    public void Direction_held_after_the_lenience_keeps_the_backstep()
    {
        var sim = Grounded();
        sim.Tick(dodge: true);
        for (var i = 1; i <= Frames.DirectionLenienceTicks; i++) sim.Tick();
        for (var i = Frames.DirectionLenienceTicks + 1; i < Frames.TotalTicks; i++) sim.Tick(new Vector2(1, 0));
        Assert.True(sim.Motor.DodgeIsBackstep);
        Assert.Equal(4f, sim.Position.Z, 4);
        Assert.Equal(0f, sim.Position.X, 4);
    }

    [Fact]
    public void A_directional_dodge_is_not_steered_by_later_input()
    {
        var sim = Grounded();
        sim.Tick(new Vector2(1, 0), dodge: true);
        for (var i = 1; i < Frames.TotalTicks; i++) sim.Tick(new Vector2(0, 1));
        Assert.Equal(4f, sim.Position.X, 4);
        Assert.Equal(0f, sim.Position.Z, 4);
    }

    [Fact]
    public void A_buffered_press_uses_the_direction_held_when_it_was_pressed_if_none_is_held_now()
    {
        var sim = Grounded();
        sim.Tick(dodge: true, dodgeDirection: Direction.Left);
        Assert.False(sim.Motor.DodgeIsBackstep);
        for (var i = 1; i < Frames.TotalTicks; i++) sim.Tick();
        Assert.Equal(-4f, sim.Position.X, 4);
    }

    [Fact]
    public void Committed_no_jump_or_second_dodge_until_it_ends()
    {
        var sim = Grounded();
        sim.Tick(dodge: true);
        sim.Tick(jump: true, dodge: true);
        for (var i = 2; i < Frames.TotalTicks; i++)
        {
            var e = sim.Tick();
            Assert.False(e.HasFlag(MotorEvents.Jumped));
            Assert.False(e.HasFlag(MotorEvents.DodgeStarted));
        }
        // The free tick: the buffered dodge goes first; the jump waits.
        var events = sim.Tick();
        Assert.True(events.HasFlag(MotorEvents.DodgeEnded));
        Assert.True(events.HasFlag(MotorEvents.DodgeStarted));
        Assert.False(events.HasFlag(MotorEvents.Jumped));
        Assert.Equal(0, sim.Motor.DodgeTick);
        Assert.Equal(1, sim.JumpPresses);
    }

    [Fact]
    public void Dodge_beats_a_jump_pressed_on_the_same_tick()
    {
        var sim = Grounded();
        var events = sim.Tick(jump: true, dodge: true);
        Assert.True(events.HasFlag(MotorEvents.DodgeStarted));
        Assert.False(events.HasFlag(MotorEvents.Jumped));
    }

    [Fact]
    public void Can_jump_on_the_tick_the_dodge_ends()
    {
        var sim = Grounded();
        sim.Tick(dodge: true);
        for (var i = 1; i < Frames.TotalTicks; i++) sim.Tick();
        var events = sim.Tick(jump: true);
        Assert.True(events.HasFlag(MotorEvents.Jumped));
    }

    [Fact]
    public void No_dodge_in_the_air()
    {
        var sim = Grounded();
        sim.Tick(jump: true);
        sim.Tick(dodge: true);
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Assert.Single(sim.DodgePresses);
    }

    [Fact]
    public void Dodge_cancels_the_landing_state()
    {
        var sim = new Sim(dodge: Frames) { Position = new Vector3(0, 6, 0) };
        while (!sim.OnFloor) sim.Tick();
        sim.Tick();
        Assert.Equal(MotorState.Landing, sim.Motor.State);
        sim.Tick(dodge: true);
        Assert.Equal(MotorState.Dodging, sim.Motor.State);
        Assert.Equal(0, sim.Motor.LandingTicksLeft);
    }

    [Fact]
    public void Dodging_off_a_ledge_falls_but_stays_committed_then_lands()
    {
        var sim = Grounded();
        sim.FloorEndsAtZ = -1f;
        sim.Tick(new Vector2(0, 1), dodge: true);
        var leftGround = false;
        var dodgeSpeed = Frames.DistancePerTick / Dt;
        for (var i = 1; i < Frames.TotalTicks; i++)
        {
            leftGround |= sim.Tick().HasFlag(MotorEvents.LeftGround);
            Assert.Equal(MotorState.Dodging, sim.Motor.State);
            if (sim.Motor.DodgePhase == DodgePhase.Recovery)
            {
                // In the air the recovery keeps the dodge's momentum and lets it decay like air braking.
                var recoveryTick = i - Frames.StartupTicks - Frames.InvulnerableTicks + 1;
                Assert.Equal(-(dodgeSpeed - 4f * Dt * recoveryTick), sim.Motor.Velocity.Z, 3);
            }
        }
        Assert.True(leftGround);
        Assert.True(sim.Position.Y < 0f);
        Assert.True(sim.Position.Z < -4.5f);
        sim.Tick();
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Assert.False(sim.Motor.CanJump);
    }

    [Fact]
    public void Startup_brakes_the_run_momentum()
    {
        var sim = Grounded();
        for (var i = 0; i < 30; i++) sim.Tick(new Vector2(0, 1));
        sim.Tick(new Vector2(0, 1), dodge: true);
        Assert.Equal(-(6f - 60f * Dt), sim.Motor.Velocity.Z, 4);
    }

    [Fact]
    public void Reset_ends_a_dodge()
    {
        var sim = Grounded();
        sim.Tick(dodge: true);
        sim.Motor.Reset(0f);
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Assert.Equal(-1, sim.Motor.DodgeTick);
        Assert.False(sim.Motor.IsInvulnerable);
    }
}

public class BufferedMotorActionsTests
{
    [Fact]
    public void Default_dodge_buffer_covers_the_whole_recovery()
    {
        var d = new DodgeTuning();
        Assert.True(d.BufferTicks >= d.RecoveryTicks);
    }

    [Fact]
    public void A_press_on_the_first_recovery_tick_starts_the_next_dodge_on_the_free_tick()
    {
        var dodge = new DodgeTuning();
        var motor = new CharacterMotor(new MovementTuning(), 0f, dodge);
        var buffer = new InputBuffer(18);
        var actions = new BufferedMotorActions(buffer, new MovementTuning().JumpBufferTicks, dodge.BufferTicks);
        long tick = 0;
        MotorEvents Step()
        {
            actions.Now = tick;
            var e = motor.Step(new MotorInput(Vector2.Zero, 0f, false), true, actions, 1f / 60f);
            tick++;
            return e;
        }

        Step();
        buffer.Add(new InputCommand(tick, CommandKind.Dodge, Direction.None));
        var start = tick;
        Assert.True(Step().HasFlag(MotorEvents.DodgeStarted));
        while (tick < start + dodge.StartupTicks + dodge.InvulnerableTicks) Assert.False(Step().HasFlag(MotorEvents.DodgeStarted));

        Assert.Equal(DodgePhase.Recovery, dodge.PhaseAt((int)(tick - start)));
        buffer.Add(new InputCommand(tick, CommandKind.Dodge, Direction.None));
        while (tick < start + dodge.TotalTicks) Assert.False(Step().HasFlag(MotorEvents.DodgeStarted));
        Assert.True(Step().HasFlag(MotorEvents.DodgeStarted));
    }

    [Fact]
    public void Takes_a_dodge_at_most_the_dodge_buffer_old()
    {
        var buffer = new InputBuffer(18);
        buffer.Add(new InputCommand(100, CommandKind.Dodge, Direction.Right));
        var actions = new BufferedMotorActions(buffer, jumpBufferTicks: 6, dodgeBufferTicks: 8) { Now = 109 };
        Assert.False(actions.TryTakeDodge(out _));
        actions.Now = 108;
        Assert.True(actions.TryTakeDodge(out var press));
        Assert.Equal(Direction.Right, press.Direction);
        Assert.False(actions.TryTakeDodge(out _));
    }

    [Fact]
    public void Takes_a_jump_at_most_the_jump_buffer_old_and_never_a_dodge()
    {
        var buffer = new InputBuffer(18);
        buffer.Add(new InputCommand(100, CommandKind.Dodge, Direction.None));
        buffer.Add(new InputCommand(100, CommandKind.Jump, Direction.None));
        var actions = new BufferedMotorActions(buffer, jumpBufferTicks: 6, dodgeBufferTicks: 8) { Now = 107 };
        Assert.False(actions.TryTakeJump());
        actions.Now = 106;
        Assert.True(actions.TryTakeJump());
        Assert.False(actions.TryTakeJump());
        Assert.True(actions.TryTakeDodge(out _));
    }
}
