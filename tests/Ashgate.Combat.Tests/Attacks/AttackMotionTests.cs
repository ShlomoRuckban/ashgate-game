using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Attacks;

public class AttackMotionTests
{
    private static AttackChainTuning Lunging() => new()
    {
        BufferTicks = 9,
        Left = [AttackSim.Attack("L1") with { LungeDistance = 1f, MoveSpeedFactor = 0.5f }],
        Right = [AttackSim.Attack("R1")],
    };

    [Fact]
    public void Stop_attack_motion_cuts_lunge_and_carried_drift_but_keeps_vertical_speed()
    {
        var sim = new AttackSim(Lunging());
        sim.Tick(new Vector2(0, 1), 0f, CommandKind.AttackLeft);
        Assert.Equal(MotorState.Attacking, sim.Motor.State);
        Assert.True(new Vector2(sim.Motor.Velocity.X, sim.Motor.Velocity.Z).Length() > 0.1f);

        sim.Motor.StopAttackMotion();
        Assert.Equal(Vector2.Zero, new Vector2(sim.Motor.Velocity.X, sim.Motor.Velocity.Z));

        // The carried drift is gone: next tick the held input rebuilds it from zero, by one tick of acceleration.
        sim.Tick(new Vector2(0, 1), 0f);
        var speed = new Vector2(sim.Motor.Velocity.X, sim.Motor.Velocity.Z).Length();
        var expected = sim.Chains.Left[0].LungePerTick / AttackSim.Dt + sim.Motor.Tuning.GroundAcceleration * AttackSim.Dt;
        Assert.InRange(speed, expected - 0.01f, expected + 0.01f);
    }

    [Fact]
    public void Stop_attack_motion_does_nothing_when_not_attacking()
    {
        var sim = new AttackSim(Lunging());
        for (var i = 0; i < 20; i++) sim.Tick(new Vector2(0, 1), 0f);
        var before = sim.Motor.Velocity;
        sim.Motor.StopAttackMotion();
        Assert.Equal(before, sim.Motor.Velocity);
    }
}
