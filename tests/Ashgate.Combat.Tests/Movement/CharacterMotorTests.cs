using System.Numerics;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Movement;

/// <summary>
/// Runs the motor against a flat floor at y = 0 (and an optional ledge height),
/// standing in for the engine's physics move.
/// </summary>
public class CharacterMotorTests
{
    private const float Dt = 1f / 60f;
    private static readonly Vector2 Forward = new(0, 1);

    internal sealed class Sim(MovementTuning? tuning = null, DodgeTuning? dodge = null) : IMotorActions
    {
        public CharacterMotor Motor { get; } = new(tuning ?? new MovementTuning(), 0f, dodge);
        public Vector3 Position;
        public float FloorY;
        public bool OnFloor;
        public int JumpPresses;
        public readonly Queue<InputCommand> DodgePresses = new();

        /// <summary>Ground below which the floor ends (a ledge edge at this Z, toward -Z), or null for an endless floor.</summary>
        public float? FloorEndsAtZ;

        public MotorEvents Tick(Vector2 move = default, bool jump = false, bool jumpHeld = false, float yaw = 0f,
            bool dodge = false, Direction dodgeDirection = Direction.None, bool dodgeHeld = false)
        {
            if (jump) JumpPresses++;
            if (dodge) DodgePresses.Enqueue(new InputCommand(0, CommandKind.Dodge, dodgeDirection, 0, yaw));
            var events = Motor.Step(new MotorInput(move, yaw, jumpHeld || jump, dodgeHeld), OnFloor, this, Dt);
            Position += Motor.Velocity * Dt;
            var overFloor = FloorEndsAtZ is not { } edge || Position.Z >= edge;
            if (overFloor && Position.Y <= FloorY && Motor.Velocity.Y <= 0)
            {
                Position.Y = FloorY;
                OnFloor = true;
                Motor.SyncVelocity(Motor.Velocity with { Y = 0 });
            }
            else
            {
                OnFloor = false;
            }
            return events;
        }

        public void Settle()
        {
            for (var i = 0; i < 3; i++) Tick();
        }

        public bool TryTakeDodge(out InputCommand press) => DodgePresses.TryDequeue(out press);

        public bool TryTakeJump()
        {
            if (JumpPresses == 0) return false;
            JumpPresses--;
            return true;
        }
    }

    [Fact]
    public void Starts_airborne_and_grounds_softly_on_first_contact()
    {
        var sim = new Sim();
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        sim.Settle();
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    [Fact]
    public void Accelerates_to_run_speed_and_stops_when_released()
    {
        var sim = new Sim();
        sim.Settle();
        sim.Tick(Forward);
        Assert.Equal(45f * Dt, sim.Motor.Velocity.Length(), 4);
        for (var i = 0; i < 20; i++) sim.Tick(Forward);
        Assert.Equal(new Vector3(0, 0, -6), sim.Motor.Velocity);
        for (var i = 0; i < 6; i++) sim.Tick();
        Assert.Equal(Vector3.Zero, sim.Motor.Velocity);
    }

    [Fact]
    public void Movement_follows_the_camera_yaw()
    {
        var sim = new Sim();
        sim.Settle();
        for (var i = 0; i < 20; i++) sim.Tick(Forward, yaw: MathF.PI / 2);
        Assert.Equal(-6f, sim.Motor.Velocity.X, 4);
        Assert.Equal(0f, sim.Motor.Velocity.Z, 4);
    }

    [Fact]
    public void Facing_turns_smoothly_toward_the_movement()
    {
        var sim = new Sim();
        sim.Settle();
        sim.Tick(new Vector2(0, -1)); // run toward +Z: target yaw π
        Assert.Equal(900f * MathF.PI / 180 * Dt, MathF.Abs(sim.Motor.Yaw), 4);
        for (var i = 0; i < 20; i++) sim.Tick(new Vector2(0, -1));
        Assert.Equal(MathF.PI, MathF.Abs(sim.Motor.Yaw), 4);
    }

    [Fact]
    public void Facing_holds_when_there_is_no_input()
    {
        var sim = new Sim();
        sim.Settle();
        for (var i = 0; i < 10; i++) sim.Tick(new Vector2(1, 0));
        var yaw = sim.Motor.Yaw;
        sim.Tick();
        Assert.Equal(yaw, sim.Motor.Yaw);
    }

    [Fact]
    public void A_held_jump_peaks_near_the_jump_height()
    {
        var sim = new Sim();
        sim.Settle();
        var events = sim.Tick(jump: true);
        Assert.True(events.HasFlag(MotorEvents.Jumped));
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        var peak = 0f;
        while (sim.Motor.Velocity.Y > 0) { sim.Tick(jumpHeld: true); peak = MathF.Max(peak, sim.Position.Y); }
        Assert.InRange(peak, 1.25f, 1.33f);
    }

    [Fact]
    public void Releasing_jump_early_makes_a_shorter_hop()
    {
        var sim = new Sim();
        sim.Settle();
        sim.Tick(jump: true);
        var peak = 0f;
        while (sim.Motor.Velocity.Y > 0) { sim.Tick(); peak = MathF.Max(peak, sim.Position.Y); }
        Assert.InRange(peak, 0.5f, 0.75f);
    }

    [Fact]
    public void Cannot_jump_again_in_the_air()
    {
        var sim = new Sim();
        sim.Settle();
        sim.Tick(jump: true);
        sim.Tick(jumpHeld: true);
        Assert.False(sim.Motor.CanJump);
        var events = sim.Tick(jump: true);
        Assert.False(events.HasFlag(MotorEvents.Jumped));
        Assert.Equal(1, sim.JumpPresses); // never asked for, so the press stays buffered
    }

    [Fact]
    public void A_press_kept_for_the_landing_jumps_on_touchdown()
    {
        var sim = new Sim();
        sim.Settle();
        sim.Tick(jump: true);
        while (sim.Position.Y > 0.2f || sim.Motor.Velocity.Y > 0) sim.Tick(jumpHeld: true);
        sim.JumpPresses = 1; // pressed just before landing
        MotorEvents events;
        do events = sim.Tick(); while (!events.HasFlag(MotorEvents.Landed));
        Assert.True(events.HasFlag(MotorEvents.Jumped));
        Assert.True(sim.Motor.Velocity.Y > 0);
    }

    [Fact]
    public void Coyote_time_allows_a_jump_up_to_the_sixth_airborne_tick()
    {
        var sim = WalkedOffAnEdge();
        for (var air = 2; air <= 5; air++) sim.Tick();
        Assert.True(sim.Tick(jump: true).HasFlag(MotorEvents.Jumped)); // airborne tick 6
    }

    [Fact]
    public void Coyote_time_runs_out_on_the_seventh_airborne_tick()
    {
        var sim = WalkedOffAnEdge();
        for (var air = 2; air <= 6; air++) sim.Tick();
        Assert.False(sim.Tick(jump: true).HasFlag(MotorEvents.Jumped)); // airborne tick 7
        Assert.Equal(1, sim.JumpPresses);
    }

    /// <summary>Standing on a 1 m block whose floor then vanishes; returns after the first airborne tick.</summary>
    private static Sim WalkedOffAnEdge()
    {
        var sim = new Sim { FloorY = 1f };
        sim.Position.Y = 1f;
        sim.Settle();
        sim.FloorY = -10f;
        Assert.Equal(MotorEvents.None, sim.Tick()); // floor contact from the last move is still true
        Assert.True(sim.Tick().HasFlag(MotorEvents.LeftGround));
        return sim;
    }

    [Fact]
    public void Air_control_steers_but_weaker_than_on_the_ground()
    {
        var sim = new Sim();
        sim.Settle();
        sim.Tick(jump: true);
        sim.Tick(new Vector2(1, 0), jumpHeld: true);
        Assert.Equal(20f * Dt, sim.Motor.Velocity.X, 4);
    }

    [Fact]
    public void Air_momentum_carries_without_input()
    {
        var sim = new Sim();
        sim.Settle();
        for (var i = 0; i < 20; i++) sim.Tick(Forward);
        sim.Tick(Forward, jump: true);
        sim.Tick(jumpHeld: true);
        Assert.Equal(-6f + 4f * Dt, sim.Motor.Velocity.Z, 4);
    }

    [Fact]
    public void A_hard_landing_slows_for_the_landing_ticks_then_recovers()
    {
        var sim = FallFrom(3f);
        Assert.Equal(MotorState.Landing, sim.Motor.State);
        for (var i = 1; i < 6; i++)
        {
            sim.Tick(Forward);
            Assert.Equal(MotorState.Landing, sim.Motor.State);
        }
        Assert.True(sim.Motor.Velocity.Length() <= 3f + 1e-4f); // half speed
        sim.Tick(Forward);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_ordinary_jump_lands_without_the_landing_state(bool held)
    {
        var sim = new Sim();
        sim.Settle();
        sim.Tick(jump: true);
        MotorEvents events;
        do events = sim.Tick(jumpHeld: held); while (!events.HasFlag(MotorEvents.Landed));
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    /// <summary>Stands on a floor <paramref name="height"/> m up that then vanishes; returns on the landing tick at y = 0.</summary>
    private static Sim FallFrom(float height)
    {
        var sim = new Sim { FloorY = height };
        sim.Position.Y = height;
        sim.Settle();
        sim.FloorY = 0f;
        MotorEvents events;
        do events = sim.Tick(); while (!events.HasFlag(MotorEvents.Landed));
        return sim;
    }

    [Fact]
    public void A_small_drop_lands_without_the_landing_state()
    {
        var sim = new Sim();
        sim.FloorY = 0.2f;
        sim.Position.Y = 0.2f;
        sim.Settle();
        sim.FloorY = 0f;
        MotorEvents events;
        do events = sim.Tick(); while (!events.HasFlag(MotorEvents.Landed));
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    [Fact]
    public void Jumping_is_allowed_during_the_landing_state()
    {
        var sim = FallFrom(3f);
        Assert.Equal(MotorState.Landing, sim.Motor.State);
        Assert.True(sim.Motor.CanJump);
        Assert.True(sim.Tick(jump: true).HasFlag(MotorEvents.Jumped));
    }

    [Fact]
    public void Fall_speed_is_capped()
    {
        var sim = new Sim();
        sim.FloorY = -1000f;
        for (var i = 0; i < 300; i++) sim.Tick();
        Assert.Equal(-30f, sim.Motor.Velocity.Y, 4);
    }

    [Fact]
    public void Reset_stops_and_faces_the_given_yaw()
    {
        var sim = new Sim();
        sim.Settle();
        for (var i = 0; i < 10; i++) sim.Tick(Forward);
        sim.Motor.Reset(1f);
        Assert.Equal(Vector3.Zero, sim.Motor.Velocity);
        Assert.Equal(1f, sim.Motor.Yaw);
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
    }

    [Fact]
    public void Sanitized_replaces_invalid_values_and_says_which()
    {
        var bad = new MovementTuning { RunSpeed = -1, Gravity = float.NaN, CoyoteTicks = -2, LandingSpeedFactor = 0 };
        var fixedTuning = bad.Sanitized(out var problems);
        var d = new MovementTuning();
        Assert.Equal(d.RunSpeed, fixedTuning.RunSpeed);
        Assert.Equal(d.Gravity, fixedTuning.Gravity);
        Assert.Equal(d.CoyoteTicks, fixedTuning.CoyoteTicks);
        Assert.Equal(0f, fixedTuning.LandingSpeedFactor); // 0 is allowed: a full stop on landing
        Assert.Equal(3, problems.Count);
        d.Sanitized(out var none);
        Assert.Empty(none);
    }
}
