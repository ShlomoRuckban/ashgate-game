using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Tests.Attacks;

namespace Ashgate.Combat.Tests.Movement;

public class DeathTests
{
    private static readonly HitReaction Swing = new(8, 0.6f, 8);
    private static readonly Vector2 Away = new(0, 1);

    private static AttackSim NewSim() => new(AttackSim.Chain(), guard: new GuardTuning(), reactions: new ReactionTuning(), downAttack: true);

    [Fact]
    public void Dying_makes_the_motor_dead_with_the_dead_posture()
    {
        var sim = NewSim();
        sim.Motor.Die();
        Assert.Equal(MotorState.Dead, sim.Motor.State);
        Assert.Equal(TargetPosture.Dead, sim.Motor.Posture);
        Assert.False(sim.Motor.IsInvulnerable);
        sim.Tick();
        Assert.Equal(MotorState.Dead, sim.Motor.State);
    }

    [Fact]
    public void Dying_ends_an_attack()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.AttackLeft);
        Assert.Equal(MotorState.Attacking, sim.Motor.State);
        Assert.True(sim.Motor.Die().HasFlag(MotorEvents.AttackEnded));
        Assert.False(sim.Motor.Chain.IsAttacking);
    }

    [Fact]
    public void Dying_ends_a_guard_and_a_dodge()
    {
        var sim = NewSim();
        sim.GuardHeld = true;
        sim.Tick();
        Assert.True(sim.Motor.IsGuarding);
        Assert.True(sim.Motor.Die().HasFlag(MotorEvents.GuardEnded));

        var dodging = NewSim();
        dodging.Tick(CommandKind.Dodge);
        Assert.Equal(MotorState.Dodging, dodging.Motor.State);
        Assert.True(dodging.Motor.Die().HasFlag(MotorEvents.DodgeEnded));
        Assert.Equal(-1, dodging.Motor.DodgeTick);
    }

    [Fact]
    public void Dying_ends_a_knockdown_and_its_get_up_invulnerability()
    {
        var sim = NewSim();
        sim.Motor.TakeHit(HitOutcome.Hit, Away, Swing with { KnocksDown = true }, AttackSim.Dt);
        for (var i = 0; i < 41; i++) sim.Tick();
        Assert.Equal(MotorState.GettingUp, sim.Motor.State);
        Assert.True(sim.Motor.IsInvulnerable);
        sim.Motor.Die();
        Assert.False(sim.Motor.IsInvulnerable);
        Assert.Equal(TargetPosture.Dead, sim.Motor.Posture);
    }

    [Fact]
    public void A_dead_motor_takes_no_hit_reaction()
    {
        var sim = NewSim();
        sim.Motor.Die();
        Assert.Equal(MotorEvents.None, sim.Motor.TakeHit(HitOutcome.Hit, Away, Swing, AttackSim.Dt));
        Assert.Equal(MotorState.Dead, sim.Motor.State);
    }

    [Fact]
    public void Dying_twice_does_nothing_more()
    {
        var sim = NewSim();
        sim.Motor.Die();
        Assert.Equal(MotorEvents.None, sim.Motor.Die());
    }

    [Fact]
    public void Nothing_pressed_while_dead_fires_and_no_press_is_kept_for_after_the_revive()
    {
        var sim = NewSim();
        sim.Motor.Die();
        sim.Tick(new Vector2(1, 0), 0f, CommandKind.Dodge);
        sim.Tick(CommandKind.AttackLeft);
        sim.Tick(CommandKind.Jump);
        sim.Tick(CommandKind.DownAttack);
        sim.Tick(CommandKind.Holster);
        Assert.Equal(MotorState.Dead, sim.Motor.State);
        Assert.Equal(0f, sim.Position.X, 4);
        Assert.True(sim.Motor.Revive());
        for (var i = 0; i < 5; i++)
        {
            var e = sim.Tick();
            Assert.False((e & (MotorEvents.DodgeStarted | MotorEvents.AttackStarted | MotorEvents.Jumped)) != 0, $"tick {i} after the revive: {e}");
        }
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void A_dead_motor_does_not_move_on_the_floor_and_falls_in_the_air()
    {
        var sim = NewSim();
        sim.Motor.Die();
        for (var i = 0; i < 10; i++) sim.Tick(new Vector2(0, 1), 0f);
        Assert.Equal(0f, sim.Position.Z, 4);

        var air = NewSim();
        air.Tick(CommandKind.Jump);
        air.HoldJump = true;
        for (var i = 0; i < 5; i++) air.Tick();
        Assert.True(air.Position.Y > 0.1f);
        air.Motor.Die();
        for (var i = 0; i < 120 && air.Position.Y > 0f; i++) air.Tick();
        Assert.Equal(0f, air.Position.Y, 4);
        Assert.Equal(MotorState.Dead, air.Motor.State);
    }

    [Fact]
    public void The_killing_blow_still_pushes_the_body()
    {
        var sim = NewSim();
        sim.Motor.TakeHit(HitOutcome.Hit, Away, Swing, AttackSim.Dt);
        sim.Motor.Die();
        for (var i = 0; i < 20; i++) sim.Tick();
        Assert.Equal(0.6f, sim.Position.Z, 2);
    }

    [Fact]
    public void A_revived_motor_acts_on_its_next_tick()
    {
        var sim = NewSim();
        sim.Motor.Die();
        sim.Tick();
        Assert.True(sim.Motor.Revive());
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.Equal(TargetPosture.Upright, sim.Motor.Posture);
        Assert.True(sim.Tick(CommandKind.Dodge).HasFlag(MotorEvents.DodgeStarted));
    }

    [Fact]
    public void Revive_is_refused_unless_dead()
    {
        var sim = NewSim();
        Assert.False(sim.Motor.Revive());
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }
}
