using System.Numerics;

namespace Ashgate.Combat.Movement;

public enum MotorState
{
    Grounded,
    Airborne,

    /// <summary>Short recovery after a hard landing: slower run, jumping allowed.</summary>
    Landing,
}

[Flags]
public enum MotorEvents
{
    None = 0,
    Jumped = 1 << 0,
    LeftGround = 1 << 1,
    Landed = 1 << 2,
}

/// <summary>
/// One tick of movement intent: camera-relative <paramref name="Move"/>
/// (X right, Y forward, length at most 1), the camera yaw it is relative to,
/// and whether Jump is held (releasing early makes a shorter jump).
/// </summary>
public readonly record struct MotorInput(Vector2 Move, float CameraYaw, bool JumpHeld);

/// <summary>
/// Run, turn, jump and land, without an engine. Each physics tick the client
/// calls <see cref="Step"/> with the floor contact from its last physics move,
/// moves the body by <see cref="Velocity"/>, and hands back the velocity the
/// collision response left with <see cref="SyncVelocity"/>.
/// Velocity is world space (Y up); <see cref="Yaw"/> is the facing.
/// </summary>
public sealed class CharacterMotor
{
    private int _airTicks;
    private bool _coyote;
    private float _lastVerticalSpeed;

    public CharacterMotor(MovementTuning tuning, float yaw = 0f)
    {
        Tuning = tuning;
        Yaw = MoveMath.WrapAngle(yaw);
    }

    public MovementTuning Tuning { get; }

    /// <summary>Starts airborne; the first floor contact grounds it without a hard landing.</summary>
    public MotorState State { get; private set; } = MotorState.Airborne;

    public Vector3 Velocity { get; private set; }

    /// <summary>Facing yaw in radians (see <see cref="MoveMath"/>).</summary>
    public float Yaw { get; private set; }

    /// <summary>Ticks left in <see cref="MotorState.Landing"/>, else 0.</summary>
    public int LandingTicksLeft { get; private set; }

    /// <summary>
    /// On the ground, landing, or within coyote time after walking off an edge,
    /// as of the floor contact <see cref="Step"/> last applied.
    /// </summary>
    public bool CanJump => State != MotorState.Airborne || (_coyote && _airTicks <= Tuning.CoyoteTicks);

    /// <summary>
    /// Advances one tick. <paramref name="onFloor"/> is the floor contact after
    /// the previous move. <paramref name="consumeJump"/> is asked only when the
    /// character can jump, after the floor contact is applied; it returns true
    /// to jump (and should use up the buffered press).
    /// </summary>
    public MotorEvents Step(MotorInput input, bool onFloor, Func<bool> consumeJump, float delta)
    {
        var events = UpdateGround(onFloor);
        var t = Tuning;

        var jumped = CanJump && consumeJump();
        var vy = Velocity.Y;
        if (jumped)
        {
            // Half a gravity step on the launch tick, so the per-tick peak matches JumpHeight.
            vy = MoveMath.JumpSpeed(t.Gravity, t.JumpHeight) - t.Gravity * delta / 2f;
            if (State != MotorState.Airborne) events |= MotorEvents.LeftGround;
            State = MotorState.Airborne;
            LandingTicksLeft = 0;
            _coyote = false;
            events |= MotorEvents.Jumped;
        }

        var move = input.Move.LengthSquared() > 1f ? Vector2.Normalize(input.Move) : input.Move;
        var wish = MoveMath.ToWorld(move, input.CameraYaw);
        var hasInput = wish.LengthSquared() > 1e-6f;
        var grounded = State != MotorState.Airborne;
        var speed = t.RunSpeed * (State == MotorState.Landing ? t.LandingSpeedFactor : 1f);
        var rate = grounded
            ? hasInput ? t.GroundAcceleration : t.GroundDeceleration
            : hasInput ? t.AirAcceleration : t.AirDeceleration;
        var horizontal = MoveMath.MoveToward(new Vector2(Velocity.X, Velocity.Z), wish * speed, rate * delta);

        if (hasInput) Yaw = MoveMath.TurnToward(Yaw, MoveMath.YawOf(wish), t.TurnSpeedDegrees * MathF.PI / 180f * delta);

        if (!jumped)
        {
            if (grounded)
            {
                vy = 0f;
            }
            else
            {
                var gravity = t.Gravity;
                if (vy < 0f) gravity *= t.FallGravityMultiplier;
                else if (!input.JumpHeld) gravity *= t.JumpReleaseGravityMultiplier;
                vy = MathF.Max(vy - gravity * delta, -t.MaxFallSpeed);
            }
        }

        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
        return events;
    }

    /// <summary>Takes the velocity left after the physics move (walls and ceilings remove parts of it).</summary>
    public void SyncVelocity(Vector3 velocity) => Velocity = velocity;

    /// <summary>Stops all motion and faces <paramref name="yaw"/>, airborne until the next floor contact (teleports).</summary>
    public void Reset(float yaw)
    {
        Velocity = Vector3.Zero;
        Yaw = MoveMath.WrapAngle(yaw);
        State = MotorState.Airborne;
        LandingTicksLeft = 0;
        _airTicks = 0;
        _coyote = false;
        _lastVerticalSpeed = 0f;
    }

    private MotorEvents UpdateGround(bool onFloor)
    {
        if (onFloor)
        {
            _airTicks = 0;
            _coyote = true;
            if (State == MotorState.Airborne)
            {
                var hard = -_lastVerticalSpeed >= Tuning.LandingMinFallSpeed && Tuning.LandingTicks > 0;
                State = hard ? MotorState.Landing : MotorState.Grounded;
                LandingTicksLeft = hard ? Tuning.LandingTicks : 0;
                return MotorEvents.Landed;
            }
            if (State == MotorState.Landing && --LandingTicksLeft <= 0)
            {
                LandingTicksLeft = 0;
                State = MotorState.Grounded;
            }
            return MotorEvents.None;
        }

        _airTicks++;
        if (State == MotorState.Airborne) return MotorEvents.None;
        State = MotorState.Airborne;
        LandingTicksLeft = 0;
        return MotorEvents.LeftGround;
    }
}
