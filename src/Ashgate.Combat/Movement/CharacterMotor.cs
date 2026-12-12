using System.Numerics;
using Ashgate.Combat.Input;

namespace Ashgate.Combat.Movement;

public enum MotorState
{
    Grounded,
    Airborne,

    /// <summary>Short recovery after a hard landing: slower run, jumping allowed.</summary>
    Landing,

    /// <summary>Committed to a dodge (see <see cref="CharacterMotor.DodgePhase"/>): no run, turn or jump input.</summary>
    Dodging,

    /// <summary>
    /// Faster run, entered only when a dodge ends with Dodge and a direction both
    /// held; it lasts while both stay held (a jump keeps it, see <see cref="CharacterMotor"/>).
    /// </summary>
    Sprinting,
}

[Flags]
public enum MotorEvents
{
    None = 0,
    Jumped = 1 << 0,
    LeftGround = 1 << 1,
    Landed = 1 << 2,
    DodgeStarted = 1 << 3,
    DodgeEnded = 1 << 4,
}

/// <summary>
/// One tick of movement intent: camera-relative <paramref name="Move"/>
/// (X right, Y forward, length at most 1), the camera yaw it is relative to,
/// whether Jump is held (releasing early makes a shorter jump), and whether
/// Dodge is held (holding it through a dodge's recovery sprints).
/// </summary>
public readonly record struct MotorInput(Vector2 Move, float CameraYaw, bool JumpHeld, bool DodgeHeld = false);

/// <summary>
/// Run, turn, jump, land and dodge, without an engine. Each physics tick the
/// client calls <see cref="Step"/> with the floor contact from its last
/// physics move, moves the body by <see cref="Velocity"/>, and hands back the
/// velocity the collision response left with <see cref="SyncVelocity"/>.
/// Velocity is world space (Y up); <see cref="Yaw"/> is the facing.
/// Sprint: a jump or a walk off an edge from a sprint keeps sprint speed in
/// the air, and a soft landing with Dodge and a direction still held sprints on.
/// </summary>
public sealed class CharacterMotor
{
    private bool _sprintCarry;
    private int _airTicks;
    private bool _coyote;
    private bool _onFloor;
    private float _lastVerticalSpeed;

    public CharacterMotor(MovementTuning tuning, float yaw = 0f, DodgeTuning? dodge = null)
    {
        Tuning = tuning;
        Dodge = dodge ?? new DodgeTuning();
        Yaw = MoveMath.WrapAngle(yaw);
    }

    public MovementTuning Tuning { get; }

    public DodgeTuning Dodge { get; }

    /// <summary>Starts airborne; the first floor contact grounds it without a hard landing.</summary>
    public MotorState State { get; private set; } = MotorState.Airborne;

    public Vector3 Velocity { get; private set; }

    /// <summary>Facing yaw in radians (see <see cref="MoveMath"/>).</summary>
    public float Yaw { get; private set; }

    /// <summary>Ticks left in <see cref="MotorState.Landing"/>, else 0.</summary>
    public int LandingTicksLeft { get; private set; }

    /// <summary>Tick of the current dodge (0 = the tick it started), or -1 when not dodging.</summary>
    public int DodgeTick { get; private set; } = -1;

    public DodgePhase DodgePhase => State == MotorState.Dodging ? Dodge.PhaseAt(DodgeTick) : DodgePhase.None;

    /// <summary>In the dodge's invulnerable window, as of the last <see cref="Step"/>.</summary>
    public bool IsInvulnerable => DodgePhase == DodgePhase.Invulnerable;

    /// <summary>World ground direction (X, Z) of the current or last dodge, unit length.</summary>
    public Vector2 DodgeDirection { get; private set; }

    /// <summary>The current or last dodge is a backstep (no direction held).</summary>
    public bool DodgeIsBackstep { get; private set; }

    /// <summary>
    /// On the ground, landing, or within coyote time after walking off an edge,
    /// as of the floor contact <see cref="Step"/> last applied. Never while dodging.
    /// </summary>
    public bool CanJump => State switch
    {
        MotorState.Grounded or MotorState.Landing or MotorState.Sprinting => true,
        MotorState.Airborne => _coyote && _airTicks <= Tuning.CoyoteTicks,
        _ => false,
    };

    /// <summary>On the ground (running, landing or sprinting) and not already dodging.</summary>
    public bool CanDodge => State is MotorState.Grounded or MotorState.Landing or MotorState.Sprinting;

    /// <summary>
    /// Advances one tick. <paramref name="onFloor"/> is the floor contact after
    /// the previous move. <paramref name="actions"/> is asked for a Dodge, then
    /// a Jump, only when the character is free to do each, after the floor
    /// contact is applied.
    /// </summary>
    public MotorEvents Step(MotorInput input, bool onFloor, IMotorActions actions, float delta)
    {
        var sprintHeld = input.DodgeHeld && WorldWish(input).LengthSquared() > 1e-6f;
        var events = UpdateGround(onFloor, sprintHeld);
        events |= AdvanceDodge(sprintHeld);
        if (State == MotorState.Sprinting && !sprintHeld) State = MotorState.Grounded;

        if (CanDodge && actions.TryTakeDodge(out var press))
        {
            StartDodge(input, press);
            events |= MotorEvents.DodgeStarted;
        }

        if (State == MotorState.Dodging)
        {
            StepDodge(input, delta);
            return events;
        }

        var t = Tuning;
        var jumped = CanJump && actions.TryTakeJump();
        var vy = Velocity.Y;
        if (jumped)
        {
            // Half a gravity step on the launch tick, so the per-tick peak matches JumpHeight.
            vy = MoveMath.JumpSpeed(t.Gravity, t.JumpHeight) - t.Gravity * delta / 2f;
            if (State != MotorState.Airborne) events |= MotorEvents.LeftGround;
            _sprintCarry = State == MotorState.Sprinting;
            State = MotorState.Airborne;
            LandingTicksLeft = 0;
            _coyote = false;
            events |= MotorEvents.Jumped;
        }

        var wish = WorldWish(input);
        var hasInput = wish.LengthSquared() > 1e-6f;
        var grounded = State != MotorState.Airborne;
        var sprinting = State == MotorState.Sprinting || (State == MotorState.Airborne && _sprintCarry);
        var speed = sprinting ? Dodge.SprintSpeed : t.RunSpeed * (State == MotorState.Landing ? t.LandingSpeedFactor : 1f);
        // A sprint starts from rest after the recovery: up to run speed it accelerates like a run.
        var aboveRun = new Vector2(Velocity.X, Velocity.Z).Length() >= t.RunSpeed;
        var groundRate = State == MotorState.Sprinting && aboveRun ? Dodge.SprintAcceleration : t.GroundAcceleration;
        var rate = grounded
            ? hasInput ? groundRate : t.GroundDeceleration
            : hasInput ? t.AirAcceleration : t.AirDeceleration;
        var horizontal = MoveMath.MoveToward(new Vector2(Velocity.X, Velocity.Z), wish * speed, rate * delta);

        if (hasInput) Yaw = MoveMath.TurnToward(Yaw, MoveMath.YawOf(wish), t.TurnSpeedDegrees * MathF.PI / 180f * delta);

        if (!jumped) vy = grounded ? 0f : Fall(vy, input.JumpHeld, delta);

        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
        return events;
    }

    /// <summary>Takes the velocity left after the physics move (walls and ceilings remove parts of it).</summary>
    public void SyncVelocity(Vector3 velocity) => Velocity = velocity;

    /// <summary>Stops all motion (and any dodge) and faces <paramref name="yaw"/>, airborne until the next floor contact (teleports).</summary>
    public void Reset(float yaw)
    {
        Velocity = Vector3.Zero;
        Yaw = MoveMath.WrapAngle(yaw);
        State = MotorState.Airborne;
        LandingTicksLeft = 0;
        DodgeTick = -1;
        _sprintCarry = false;
        _airTicks = 0;
        _coyote = false;
        _onFloor = false;
        _lastVerticalSpeed = 0f;
    }

    private static Vector2 WorldWish(MotorInput input)
    {
        var move = input.Move.LengthSquared() > 1f ? Vector2.Normalize(input.Move) : input.Move;
        return MoveMath.ToWorld(move, input.CameraYaw);
    }

    private float Fall(float vy, bool jumpHeld, float delta)
    {
        var gravity = Tuning.Gravity;
        if (vy < 0f) gravity *= Tuning.FallGravityMultiplier;
        else if (!jumpHeld) gravity *= Tuning.JumpReleaseGravityMultiplier;
        return MathF.Max(vy - gravity * delta, -Tuning.MaxFallSpeed);
    }

    /// <summary>
    /// Direction: the move held now (any length, diagonals included); else the
    /// direction held when Dodge was pressed (a buffered press); else a backstep.
    /// </summary>
    private void StartDodge(MotorInput input, InputCommand press)
    {
        var wish = WorldWish(input);
        if (wish.LengthSquared() <= 1e-6f) wish = MoveMath.ToWorld(Directions.ToVector(press.Direction), press.CameraYaw);
        DodgeIsBackstep = wish.LengthSquared() <= 1e-6f;
        DodgeDirection = DodgeIsBackstep ? -MoveMath.ToWorld(new Vector2(0, 1), Yaw) : Vector2.Normalize(wish);
        State = MotorState.Dodging;
        LandingTicksLeft = 0;
        DodgeTick = 0;
        _sprintCarry = false;
    }

    private MotorEvents AdvanceDodge(bool sprintHeld)
    {
        if (State != MotorState.Dodging) return MotorEvents.None;
        if (++DodgeTick < Dodge.TotalTicks) return MotorEvents.None;
        DodgeTick = -1;
        State = !_onFloor ? MotorState.Airborne : sprintHeld ? MotorState.Sprinting : MotorState.Grounded;
        _coyote = false;
        return MotorEvents.DodgeEnded;
    }

    private void StepDodge(MotorInput input, float delta)
    {
        if (DodgeIsBackstep && DodgeTick >= 1 && DodgeTick <= Dodge.DirectionLenienceTicks)
        {
            var wish = WorldWish(input);
            if (wish.LengthSquared() > 1e-6f)
            {
                DodgeDirection = Vector2.Normalize(wish);
                DodgeIsBackstep = false;
            }
        }

        var current = new Vector2(Velocity.X, Velocity.Z);
        var horizontal = DodgePhase switch
        {
            DodgePhase.Startup => MoveMath.MoveToward(current, Vector2.Zero, Tuning.GroundDeceleration * delta),
            DodgePhase.Invulnerable => DodgeDirection * (Dodge.DistancePerTick / delta),
            _ => Vector2.Zero,
        };
        var vy = _onFloor ? 0f : Fall(Velocity.Y, input.JumpHeld, delta);
        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
    }

    private MotorEvents UpdateGround(bool onFloor, bool sprintHeld)
    {
        var wasOnFloor = _onFloor;
        _onFloor = onFloor;
        if (State == MotorState.Dodging)
        {
            // Dodging off a ledge falls but stays committed; the state settles when the dodge ends.
            if (onFloor) _airTicks = 0;
            else _airTicks++;
            if (onFloor == wasOnFloor) return MotorEvents.None;
            return onFloor ? MotorEvents.Landed : MotorEvents.LeftGround;
        }

        if (onFloor)
        {
            _airTicks = 0;
            _coyote = true;
            if (State == MotorState.Airborne)
            {
                var hard = -_lastVerticalSpeed >= Tuning.LandingMinFallSpeed && Tuning.LandingTicks > 0;
                State = hard ? MotorState.Landing : _sprintCarry && sprintHeld ? MotorState.Sprinting : MotorState.Grounded;
                LandingTicksLeft = hard ? Tuning.LandingTicks : 0;
                _sprintCarry = false;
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
        _sprintCarry = State == MotorState.Sprinting;
        State = MotorState.Airborne;
        LandingTicksLeft = 0;
        return MotorEvents.LeftGround;
    }
}
