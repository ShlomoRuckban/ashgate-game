using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Attacks;

/// <summary>
/// Chains through the motor with the plan's test frame data (<see cref="AttackSim.Chain"/>):
/// startup ticks 0-3, active 4-6, recovery 7-18, free on 19; chain and cancel windows
/// 7-18; attack and dodge buffers 9 ticks. "Tick k" is k ticks after the attack started.
/// </summary>
public class AttackChainTests
{
    private const CommandKind L = CommandKind.AttackLeft;
    private const CommandKind R = CommandKind.AttackRight;
    private const CommandKind Dodge = CommandKind.Dodge;
    private const CommandKind Jump = CommandKind.Jump;

    private static ChainStep Left(int step) => new(AttackButton.Left, step);
    private static ChainStep Right(int step) => new(AttackButton.Right, step);

    /// <summary>Clicks and checks the attack started on the press tick; returns that tick.</summary>
    private static long Start(AttackSim sim, CommandKind click = L)
    {
        var events = sim.Tick(click);
        Assert.True(events.HasFlag(MotorEvents.AttackStarted), "the first attack starts on the press tick");
        Assert.Equal(0, sim.Motor.Chain.Tick);
        return sim.Now;
    }

    /// <summary>Idles up to the tick before <paramref name="tick"/>, then presses on it.</summary>
    private static void PressAt(AttackSim sim, long tick, params CommandKind[] presses)
    {
        sim.IdleUntil(tick - 1);
        sim.Tick(presses);
    }

    [Fact]
    public void Phases_change_on_the_frame_data_boundaries_and_the_character_is_free_on_tick_19()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        sim.IdleUntil(t0 + 19);

        for (var k = 0; k <= 18; k++)
        {
            var r = sim.At(t0 + k);
            Assert.Equal(MotorState.Attacking, r.State);
            Assert.Equal(Left(1), r.Step);
            Assert.Equal(k, r.AttackTick);
            var expected = k <= 3 ? AttackPhase.Startup : k <= 6 ? AttackPhase.Active : AttackPhase.Recovery;
            Assert.Equal(expected, r.Phase);
        }
        var free = sim.At(t0 + 19);
        Assert.True(free.Events.HasFlag(MotorEvents.AttackEnded));
        Assert.Equal(MotorState.Grounded, free.State);
        Assert.Equal(AttackPhase.None, free.Phase);
        Assert.Null(free.Step);
        Assert.Equal(-1, free.AttackTick);
    }

    [Fact]
    public void Three_clicks_give_a_three_step_LMB_chain()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + 7, L);
        PressAt(sim, t0 + 14, L);
        sim.IdleUntil(t0 + 14 + 25);

        Assert.Equal([(t0, Left(1)), (t0 + 7, Left(2)), (t0 + 14, Left(3))], sim.Starts());
        Assert.True(sim.At(t0 + 14 + 19).Events.HasFlag(MotorEvents.AttackEnded));
    }

    [Fact]
    public void Holding_LMB_gives_one_attack()
    {
        // A held button is one press; only presses reach the chain.
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        sim.IdleUntil(t0 + 60);
        Assert.Single(sim.Starts());
    }

    [Theory]
    [InlineData(2, 7, 2)]
    [InlineData(6, 7, 2)]
    [InlineData(12, 12, 2)]
    [InlineData(18, 18, 2)]
    [InlineData(19, 19, 1)]
    public void A_click_starts_the_next_step_at_the_window_or_on_its_tick_or_a_new_chain_after_the_end(int clickTick, int startTick, int step)
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + clickTick, L);
        sim.IdleUntil(t0 + 60);

        Assert.Equal([(t0, Left(1)), (t0 + startTick, Left(step))], sim.Starts());
    }

    [Fact]
    public void A_click_older_than_the_buffer_when_the_window_opens_is_dropped()
    {
        var sim = new AttackSim(AttackSim.Chain(chain: new TickWindow(12, 18)));
        var t0 = Start(sim);
        PressAt(sim, t0 + 2, L);
        sim.IdleUntil(t0 + 40);

        Assert.Single(sim.Starts());
        Assert.Equal(MotorState.Attacking, sim.At(t0 + 18).State);
        Assert.Equal(MotorState.Grounded, sim.At(t0 + 19).State);
        Assert.False(sim.HasWaitingClick);
    }

    [Fact]
    public void Mashing_before_the_window_advances_once_on_the_newest_click_and_drops_the_rest()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        for (var k = 1; k <= 6; k++) PressAt(sim, t0 + k, L);
        sim.IdleUntil(t0 + 7);
        Assert.False(sim.HasWaitingClick);
        sim.IdleUntil(t0 + 60);

        Assert.Equal([(t0, Left(1)), (t0 + 7, Left(2))], sim.Starts());
    }

    [Fact]
    public void A_click_after_the_advance_waits_for_the_next_steps_window()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        for (var k = 1; k <= 6; k++) PressAt(sim, t0 + k, L);
        PressAt(sim, t0 + 8, L); // step 2's tick 1, before its chain window
        sim.IdleUntil(t0 + 60);

        Assert.Equal([(t0, Left(1)), (t0 + 7, Left(2)), (t0 + 14, Left(3))], sim.Starts());
    }

    [Theory]
    [InlineData(L, R, 2)]
    [InlineData(R, L, 2)]
    public void The_newest_waiting_click_picks_the_next_step(CommandKind older, CommandKind newer, int step)
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + 2, older);
        PressAt(sim, t0 + 5, newer);
        sim.IdleUntil(t0 + 60);

        var button = newer == L ? AttackButton.Left : AttackButton.Right;
        Assert.Equal([(t0, Left(1)), (t0 + 7, new ChainStep(button, step))], sim.Starts());
    }

    [Fact]
    public void A_buffered_dodge_cancels_on_the_first_tick_of_the_cancel_window()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + 2, Dodge);
        sim.IdleUntil(t0 + 7);

        var r = sim.At(t0 + 7);
        Assert.True(r.Events.HasFlag(MotorEvents.DodgeStarted));
        Assert.True(r.Events.HasFlag(MotorEvents.AttackEnded));
        Assert.Equal(MotorState.Dodging, r.State);
        Assert.Equal(MotorState.Attacking, sim.At(t0 + 6).State);
    }

    [Fact]
    public void A_dodge_older_than_its_buffer_when_the_cancel_window_opens_is_dropped()
    {
        var sim = new AttackSim(AttackSim.Chain(cancel: new TickWindow(12, 18)));
        var t0 = Start(sim);
        PressAt(sim, t0 + 2, Dodge);
        sim.IdleUntil(t0 + 40);

        Assert.DoesNotContain(sim.Log, r => r.Events.HasFlag(MotorEvents.DodgeStarted));
        Assert.Equal(MotorState.Attacking, sim.At(t0 + 18).State);
        Assert.Equal(MotorState.Grounded, sim.At(t0 + 19).State);
    }

    [Fact]
    public void A_dodge_inside_the_cancel_window_starts_on_its_tick()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + 12, Dodge);
        Assert.Equal(MotorState.Dodging, sim.At(t0 + 12).State);
        Assert.Equal(-1, sim.Motor.Chain.Tick);
    }

    [Fact]
    public void Dodge_and_click_on_the_same_tick_in_the_window_dodge_and_drop_the_click()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + 9, Dodge, L);
        Assert.False(sim.HasWaitingClick);
        sim.IdleUntil(t0 + 9 + sim.Motor.Dodge.TotalTicks + 20);

        Assert.True(sim.At(t0 + 9).Events.HasFlag(MotorEvents.DodgeStarted));
        Assert.Single(sim.Starts());
    }

    [Fact]
    public void Switching_to_RMB_in_the_window_gives_R2_the_finisher_and_LMB_after_it_starts_L1()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + 7, R);
        var r0 = t0 + 7;
        PressAt(sim, r0 + 19, L);
        sim.IdleUntil(r0 + 60);

        Assert.Equal([(t0, Left(1)), (r0, Right(2)), (r0 + 19, Left(1))], sim.Starts());
        Assert.True(sim.At(r0 + 19).Events.HasFlag(MotorEvents.AttackEnded));
    }

    [Fact]
    public void A_click_inside_a_finishers_chain_window_starts_no_next_step()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        PressAt(sim, t0 + 7, R);
        var r0 = t0 + 7;
        PressAt(sim, r0 + 7, L);
        PressAt(sim, r0 + 8, R);
        sim.IdleUntil(r0 + 18);

        Assert.Equal([(t0, Left(1)), (r0, Right(2))], sim.Starts());
    }

    [Theory]
    [InlineData(3, 2, L, 2, R, 2)] // L1 L2 then R: R has 2 steps, so its finisher R2
    [InlineData(3, 2, R, 1, L, 2)] // R1 then L: L2
    [InlineData(4, 4, L, 2, R, 3)] // L1 L2 then R: R3
    public void A_switch_continues_at_the_next_step_number_or_the_other_chains_finisher(
        int left, int right, CommandKind first, int clicksBefore, CommandKind other, int expectedStep)
    {
        var sim = new AttackSim(AttackSim.Chain(left, right));
        var start = Start(sim, first);
        for (var i = 1; i < clicksBefore; i++)
        {
            PressAt(sim, start + 7, first);
            start += 7;
        }
        PressAt(sim, start + 7, other);

        var button = other == L ? AttackButton.Left : AttackButton.Right;
        Assert.Equal((start + 7, new ChainStep(button, expectedStep)), sim.Starts()[^1]);
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(2, 3)]
    [InlineData(1, 3)]
    [InlineData(3, 1)]
    [InlineData(1, 1)]
    [InlineData(4, 4)]
    public void No_switch_click_ever_starts_step_1(int left, int right)
    {
        var chains = AttackSim.Chain(left, right);
        foreach (var first in new[] { L, R })
        {
            var count = first == L ? left : right;
            var other = first == L ? R : L;
            for (var steps = 1; steps <= count; steps++)
            {
                var sim = new AttackSim(chains);
                var start = Start(sim, first);
                for (var i = 1; i < steps; i++)
                {
                    PressAt(sim, start + 7, first);
                    start += 7;
                }
                // The switch click lands inside the current step's chain window.
                PressAt(sim, start + 7, other);
                var switched = sim.Starts().Where(s => s.Tick == start + 7).ToList();
                Assert.All(switched, s => Assert.True(s.Step.Step >= 2, $"{left}/{right}: switch after {steps} gave step {s.Step}"));
            }
        }
    }

    [Fact]
    public void Jump_and_click_on_the_same_free_tick_jump_and_keep_the_click_waiting()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var events = sim.Tick(Jump, L);

        Assert.True(events.HasFlag(MotorEvents.Jumped));
        Assert.False(events.HasFlag(MotorEvents.AttackStarted));
        Assert.True(sim.HasWaitingClick);
        Assert.True(sim.Buffer.TryPeekNewest(sim.Now, c => c.Kind == L, out var click));
        Assert.Equal(sim.Now, click.Tick);

        // No ground attack starts in the air.
        sim.IdleUntil(sim.Now + 9);
        Assert.Empty(sim.Starts());
    }

    [Fact]
    public void Dodge_and_click_on_the_same_free_tick_dodge_and_drop_the_click()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var events = sim.Tick(Dodge, L);

        Assert.True(events.HasFlag(MotorEvents.DodgeStarted));
        Assert.False(sim.HasWaitingClick);
        sim.IdleUntil(sim.Now + sim.Motor.Dodge.TotalTicks + 20);
        Assert.Empty(sim.Starts());
    }

    [Fact]
    public void An_attack_started_with_a_direction_held_faces_the_camera_forward()
    {
        const float cameraYaw = 0.3f;
        var sim = new AttackSim(AttackSim.Chain());
        var back = new Vector2(0, -1);
        for (var i = 0; i < 3; i++) sim.Tick(back, cameraYaw);
        Assert.NotEqual(cameraYaw, sim.Motor.Yaw, 3);

        sim.Tick(back, cameraYaw, L);
        Assert.True(sim.Log[^1].Events.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(cameraYaw, sim.Motor.Yaw, 5);

        // The test data locks turning, so holding S doesn't turn the attack around.
        for (var i = 0; i < 10; i++) sim.Tick(back, cameraYaw);
        Assert.Equal(cameraYaw, sim.Motor.Yaw, 5);
    }

    [Fact]
    public void A_buffered_click_pressed_with_a_direction_faces_the_current_camera_forward()
    {
        var sim = new AttackSim(AttackSim.Chain());
        var t0 = Start(sim);
        Assert.Equal(0f, sim.Motor.Yaw, 5);
        sim.IdleUntil(t0 + 1);
        sim.Tick(new Vector2(0, -1), 0.5f, L); // tick 2: S held, then released before the window
        while (sim.Now < t0 + 7) sim.Tick(Vector2.Zero, 0.8f); // the camera keeps turning

        Assert.Equal((t0 + 7, Left(2)), sim.Starts()[^1]);
        Assert.Equal(0.8f, sim.Motor.Yaw, 5);
    }

    [Fact]
    public void An_attack_started_with_nothing_held_keeps_the_facing()
    {
        var sim = new AttackSim(AttackSim.Chain());
        for (var i = 0; i < 3; i++) sim.Tick(new Vector2(1, 0), 0f);
        var facing = sim.Motor.Yaw;
        Assert.NotEqual(0f, facing, 3);

        sim.Tick(Vector2.Zero, 1.2f, L);
        Assert.True(sim.Log[^1].Events.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(facing, sim.Motor.Yaw, 5);
    }

    [Fact]
    public void The_lunge_moves_the_body_forward_over_startup_and_active_and_move_input_is_blocked()
    {
        var data = AttackSim.Attack("L1") with { LungeDistance = 0.7f };
        var sim = new AttackSim(new AttackChainTuning { BufferTicks = 9, Left = [data], Right = [data with { Id = "R1" }] });
        var x0 = sim.Position;
        var t0 = Start(sim);
        sim.IdleUntil(t0 + 6);
        Assert.Equal(-0.7f, sim.Position.Z - x0.Z, 4); // yaw 0 faces -Z
        Assert.Equal(0f, sim.Position.X - x0.X, 4);

        // Recovery with a direction held: rooted (MoveSpeedFactor 0) and no lunge.
        var z = sim.Position.Z;
        for (var k = 7; k <= 18; k++) sim.Tick(new Vector2(1, 0), 0f);
        Assert.Equal(z, sim.Position.Z, 4);
        Assert.Equal(x0.X, sim.Position.X, 4);
    }

    [Fact]
    public void Move_speed_factor_lets_the_move_input_drift_the_body()
    {
        var data = AttackSim.Attack("L1") with { MoveSpeedFactor = 0.5f };
        var sim = new AttackSim(new AttackChainTuning { BufferTicks = 9, Left = [data], Right = [data with { Id = "R1" }] });
        Start(sim);
        for (var i = 0; i < 15; i++) sim.Tick(new Vector2(1, 0), 0f);
        Assert.Equal(sim.Motor.Tuning.RunSpeed * 0.5f, sim.Motor.Velocity.X, 3);
    }

    [Fact]
    public void Chain_does_not_advance_airborne()
    {
        var data = AttackSim.Attack("L1") with { LungeDistance = 2f };
        var sim = new AttackSim(new AttackChainTuning { BufferTicks = 9, Left = [data, data with { Id = "L2" }], Right = [data with { Id = "R1" }] });
        sim.FloorEndsAtZ = sim.Position.Z - 0.5f;
        var t0 = Start(sim);
        sim.IdleUntil(t0 + 6);
        Assert.True(sim.Position.Y < 0, "the lunge carried the body off the ledge");

        PressAt(sim, t0 + 8, L);
        sim.IdleUntil(t0 + 19);

        Assert.Single(sim.Starts());
        Assert.Equal(MotorState.Attacking, sim.At(t0 + 18).State);
        Assert.Equal(MotorState.Airborne, sim.At(t0 + 19).State);
        Assert.True(sim.At(t0 + 19).Events.HasFlag(MotorEvents.AttackEnded));
    }

    [Fact]
    public void Clicks_that_outlive_the_attack_buffer_are_used_up()
    {
        var sim = new AttackSim(AttackSim.Chain(chain: new TickWindow(12, 18)));
        var t0 = Start(sim);
        PressAt(sim, t0 + 2, L);
        sim.IdleUntil(t0 + 11);
        Assert.True(sim.Buffer.TryPeekNewest(sim.Now, AttackButtons.IsAttackClick, out _));
        sim.Tick(); // tick 12: the click is 10 ticks old
        Assert.False(sim.Buffer.TryPeekNewest(sim.Now, AttackButtons.IsAttackClick, out _));
    }

    [Fact]
    public void Clicks_in_the_air_start_no_attack()
    {
        var sim = new AttackSim(AttackSim.Chain());
        sim.Tick(Jump);
        sim.Tick(L);
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Assert.Empty(sim.Starts());
    }

    [Fact]
    public void Reset_stops_the_attack()
    {
        var sim = new AttackSim(AttackSim.Chain());
        Start(sim);
        sim.Motor.Reset(0f);
        Assert.False(sim.Motor.Chain.IsAttacking);
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
    }

    [Fact]
    public void Without_attack_actions_the_motor_never_attacks()
    {
        var motor = new CharacterMotor(new MovementTuning());
        var buffer = new InputBuffer(60);
        var actions = new BufferedMotorActions(buffer, 6, 9);
        for (var t = 0; t < 5; t++)
        {
            buffer.Add(new InputCommand(t, L, Direction.None));
            actions.Now = t;
            motor.Step(new MotorInput(Vector2.Zero, 0f, false), true, actions, AttackSim.Dt);
        }
        Assert.NotEqual(MotorState.Attacking, motor.State);
    }
}
