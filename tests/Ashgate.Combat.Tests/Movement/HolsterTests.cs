using System.Numerics;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Tests.Attacks;

namespace Ashgate.Combat.Tests.Movement;

public class HolsterTests
{
    private static readonly Vector2 Forward = new(0, 1);

    private static AttackSim NewSim() => new(AttackSim.Chain());

    private static float GroundSpeed(CharacterMotor m) => new Vector2(m.Velocity.X, m.Velocity.Z).Length();

    private static void Run(AttackSim sim, int ticks)
    {
        for (var i = 0; i < ticks; i++) sim.Tick(Forward, 0f);
    }

    [Fact]
    public void A_holster_press_toggles_when_free()
    {
        var sim = NewSim();
        Assert.False(sim.Motor.Holstered);

        sim.Tick(CommandKind.Holster);
        Assert.True(sim.Motor.Holstered);

        sim.Tick();
        Assert.True(sim.Motor.Holstered);

        sim.Tick(CommandKind.Holster);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void A_holster_press_mid_attack_does_nothing_then_or_after()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.AttackLeft);
        sim.Tick(CommandKind.Holster);
        Assert.Equal(MotorState.Attacking, sim.Motor.State);
        Assert.False(sim.Motor.Holstered);

        // Pressed on the attack's last tick: still mid-attack, and not kept for the free tick after.
        while (sim.Motor.Chain.Tick < sim.Chains.Left[0].TotalTicks - 2) sim.Tick();
        sim.Tick(CommandKind.Holster);
        Assert.Equal(sim.Chains.Left[0].TotalTicks - 1, sim.Motor.Chain.Tick);
        sim.IdleUntil(sim.Now + 5);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void A_holster_press_mid_dodge_does_nothing_then_or_after()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Dodge);
        Assert.Equal(MotorState.Dodging, sim.Motor.State);
        for (var i = 1; i < sim.Motor.Dodge.TotalTicks; i++) sim.Tick(CommandKind.Holster);
        Assert.Equal(MotorState.Dodging, sim.Motor.State);
        sim.IdleUntil(sim.Now + 5);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void Holstered_running_is_a_sprint_at_the_sprint_speed()
    {
        var sim = NewSim();
        Run(sim, 60);
        Assert.Equal(sim.Motor.Tuning.RunSpeed, GroundSpeed(sim.Motor), 3);

        sim.Tick(Forward, 0f, CommandKind.Holster);
        Run(sim, 60);
        Assert.Equal(sim.Motor.Tuning.SprintSpeed, GroundSpeed(sim.Motor), 3);

        sim.Tick(Forward, 0f, CommandKind.Holster);
        Run(sim, 60);
        Assert.Equal(sim.Motor.Tuning.RunSpeed, GroundSpeed(sim.Motor), 3);
    }

    [Fact]
    public void An_attack_press_while_holstered_draws_and_attacks_on_the_same_tick()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Holster);
        Run(sim, 30);

        var events = sim.Tick(Forward, 0f, CommandKind.AttackLeft);

        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(MotorState.Attacking, sim.Motor.State);
        Assert.Equal(0, sim.Motor.Chain.Tick);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void Holster_and_attack_on_the_same_tick_attacks_and_stays_drawn()
    {
        var sim = NewSim();
        var events = sim.Tick(CommandKind.Holster, CommandKind.AttackLeft);
        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        sim.IdleUntil(sim.Now + 40);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void A_jump_keeps_the_holstered_state_and_the_sprint()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Holster);
        Run(sim, 40);

        var events = sim.Tick(Forward, 0f, CommandKind.Jump);
        Assert.True(events.HasFlag(MotorEvents.Jumped));
        Assert.True(sim.Motor.Holstered);
        Assert.Equal(sim.Motor.Tuning.SprintSpeed, GroundSpeed(sim.Motor), 3);

        while (sim.Motor.State == MotorState.Airborne) sim.Tick(Forward, 0f);
        Assert.True(sim.Motor.Holstered);
        Run(sim, 20);
        Assert.Equal(sim.Motor.Tuning.SprintSpeed, GroundSpeed(sim.Motor), 3);
    }

    [Fact]
    public void A_dodge_keeps_the_holstered_state()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Holster);
        Run(sim, 40);

        sim.Tick(Forward, 0f, CommandKind.Dodge);
        Assert.Equal(MotorState.Dodging, sim.Motor.State);
        Assert.True(sim.Motor.Holstered);

        Run(sim, sim.Motor.Dodge.TotalTicks + 40);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.True(sim.Motor.Holstered);
        Assert.Equal(sim.Motor.Tuning.SprintSpeed, GroundSpeed(sim.Motor), 3);
    }

    [Fact]
    public void Holstering_works_in_the_air()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Jump);
        sim.Tick();
        Assert.Equal(MotorState.Airborne, sim.Motor.State);

        sim.Tick(CommandKind.Holster);
        Assert.True(sim.Motor.Holstered);
    }

    [Fact]
    public void A_teleport_keeps_the_holstered_state()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Holster);
        sim.Motor.Reset(0f);
        Assert.True(sim.Motor.Holstered);
    }

    [Fact]
    public void Motor_actions_without_a_holster_source_never_holster()
    {
        var sim = new CharacterMotorTests.Sim();
        sim.Settle();
        sim.Tick(Forward);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void The_default_sprint_beats_chained_dodges()
    {
        var dodge = new DodgeTuning();
        var dodgeAverage = dodge.Distance / dodge.TotalTicks * 60f;
        var t = new MovementTuning();
        Assert.True(t.SprintSpeed > dodgeAverage, $"sprint {t.SprintSpeed} m/s vs chained dodges {dodgeAverage} m/s");
        Assert.True(t.SprintSpeed > t.RunSpeed);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-3f)]
    [InlineData(float.NaN)]
    public void A_bad_sprint_speed_falls_back_to_the_default(float bad)
    {
        var tuning = new MovementTuning { SprintSpeed = bad }.Sanitized(out var problems);
        Assert.Equal(new MovementTuning().SprintSpeed, tuning.SprintSpeed);
        Assert.Contains(problems, p => p.StartsWith("SprintSpeed"));
    }
}
