using System.Numerics;
using Ashgate.Combat.Attacks;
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

    /// <summary>In a basic attack (see <see cref="CharacterMotor.Chain"/>): no jump; run and turn input per the attack's data.</summary>
    Attacking,

    /// <summary>Guard held (Q) on the ground: slow movement, facing locked, no jump or attack. A dodge cancels it.</summary>
    Guarding,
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

    /// <summary>An attack started: the first of a chain or the next chain step.</summary>
    AttackStarted = 1 << 5,

    /// <summary>The attack state ended: the last attack ran out or a dodge cancelled it.</summary>
    AttackEnded = 1 << 6,

    /// <summary>The guard went up (from free, or out of an attack's cancel window).</summary>
    GuardStarted = 1 << 7,

    /// <summary>The guard came down: Q released, a dodge, or the floor lost.</summary>
    GuardEnded = 1 << 8,

    /// <summary>
    /// Q was pressed this tick after at least <see cref="GuardTuning.FreshPressTicks"/> ticks
    /// released: the press opens the perfect-guard window (whether or not the guard can go up yet).
    /// </summary>
    FreshGuardPress = 1 << 9,
}

/// <summary>
/// One tick of movement intent: camera-relative <paramref name="Move"/>
/// (X right, Y forward, length at most 1), the camera yaw it is relative to,
/// whether Jump is held (releasing early makes a shorter jump), whether Guard
/// is held, and whether Guard was pressed this tick (a tap shorter than a tick
/// is pressed but not held).
/// </summary>
public readonly record struct MotorInput(Vector2 Move, float CameraYaw, bool JumpHeld, bool GuardHeld = false, bool GuardPressed = false);

/// <summary>
/// Run, turn, jump, land, dodge, basic attacks and guard, without an engine. Each physics tick the
/// client calls <see cref="Step"/> with the floor contact from its last
/// physics move, moves the body by <see cref="Velocity"/>, and hands back the
/// velocity the collision response left with <see cref="SyncVelocity"/>.
/// Velocity is world space (Y up); <see cref="Yaw"/> is the facing.
/// </summary>
public sealed class CharacterMotor
{
    private int _airTicks;
    private bool _coyote;
    private bool _onFloor;
    private float _lastVerticalSpeed;

    // Run momentum carried into an attack, braked toward what its MoveSpeedFactor allows; the lunge adds to it.
    private Vector2 _attackDrift;

    // The guard's own walking velocity (like _attackDrift), so the pushback doesn't bleed into it.
    private Vector2 _guardMove;
    private Vector2 _pushPerTick;
    private int _pushTicksLeft;
    private const int ManyTicks = int.MaxValue / 2;

    public CharacterMotor(MovementTuning tuning, float yaw = 0f, DodgeTuning? dodge = null, AttackChainTuning? attacks = null, GuardTuning? guard = null)
    {
        Tuning = tuning;
        Dodge = dodge ?? new DodgeTuning();
        Guard = guard ?? new GuardTuning();
        Chain = new AttackChain(attacks ?? new AttackChainTuning());
        Yaw = MoveMath.WrapAngle(yaw);
    }

    public MovementTuning Tuning { get; }

    public DodgeTuning Dodge { get; }

    public GuardTuning Guard { get; }

    /// <summary>Guard up, as of the last <see cref="Step"/>.</summary>
    public bool IsGuarding => State == MotorState.Guarding;

    /// <summary>Ticks in a row with Q released, as of the last <see cref="Step"/> (0 while held; large before any press).</summary>
    public int GuardReleasedTicks { get; private set; } = ManyTicks;

    /// <summary>Ticks of pushback left.</summary>
    public int PushbackTicksLeft => _pushTicksLeft;

    /// <summary>The current attack, its phase and chain step, as of the last <see cref="Step"/>.</summary>
    public AttackChain Chain { get; }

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
        MotorState.Grounded or MotorState.Landing => true,
        MotorState.Airborne => _coyote && _airTicks <= Tuning.CoyoteTicks,
        _ => false,
    };

    /// <summary>On the ground (or landing, or guarding) and not already dodging, or on the ground inside an attack's dodge cancel window.</summary>
    public bool CanDodge => State is MotorState.Grounded or MotorState.Landing or MotorState.Guarding
        || (State == MotorState.Attacking && _onFloor && Chain.CanCancel(AttackCancels.Dodge));

    /// <summary>On the ground (or landing) and free, or on the ground inside an attack's guard cancel window.</summary>
    public bool CanGuard => State is MotorState.Grounded or MotorState.Landing
        || (State == MotorState.Attacking && _onFloor && Chain.CanCancel(AttackCancels.Guard));

    /// <summary>On the ground (or landing) and free: a click starts a new chain. Ground only until air attacks exist.</summary>
    public bool CanAttack => State is MotorState.Grounded or MotorState.Landing;

    /// <summary>
    /// Advances one tick. <paramref name="onFloor"/> is the floor contact after
    /// the previous move. <paramref name="actions"/> is asked for a Dodge, then
    /// a held Guard is applied, then <paramref name="actions"/> is asked for a Jump
    /// and <paramref name="attacks"/> for a click, only when the character
    /// is free to do each, after the floor contact is applied. Without
    /// <paramref name="attacks"/> the character never attacks.
    /// </summary>
    public MotorEvents Step(MotorInput input, bool onFloor, IMotorActions actions, float delta, IAttackActions? attacks = null)
    {
        var wasGuarding = State == MotorState.Guarding;
        var events = UpdateGround(onFloor);
        events |= AdvanceDodge();
        events |= AdvanceAttack();
        events |= TrackGuardInput(input);
        attacks?.ExpireAttacks();

        if (State == MotorState.Guarding && !input.GuardHeld) State = MotorState.Grounded;
        if (wasGuarding && State != MotorState.Guarding) events |= EndGuard();

        if (CanDodge && actions.TryTakeDodge(out var press))
        {
            if (State == MotorState.Attacking)
            {
                Chain.Stop();
                events |= MotorEvents.AttackEnded;
            }
            if (State == MotorState.Guarding) events |= EndGuard();
            // The dodge wins over a click waiting on the same tick, and the click doesn't fire after it.
            attacks?.DropAttacks();
            StartDodge(input, press);
            events |= MotorEvents.DodgeStarted;
        }

        if (State == MotorState.Dodging)
        {
            StepDodge(input, delta);
            return events;
        }

        if (input.GuardHeld && State != MotorState.Guarding && CanGuard)
        {
            if (State == MotorState.Attacking)
            {
                Chain.Stop();
                events |= MotorEvents.AttackEnded;
            }
            StartGuard();
            events |= MotorEvents.GuardStarted;
        }

        if (State == MotorState.Guarding)
        {
            // No attacking while guarding: a click made now doesn't fire once Q is released.
            attacks?.DropAttacks();
            StepGuard(input, delta);
            return events;
        }

        if (State == MotorState.Attacking)
        {
            // Off a ledge the current step finishes, but the chain needs the floor to go on.
            if (_onFloor && attacks is not null && TryTakeAttack(attacks, out var next, out var nextClick))
            {
                StartAttack(input, next, nextClick);
                events |= MotorEvents.AttackStarted;
            }
            StepAttack(input, delta);
            return events;
        }

        var t = Tuning;
        var jumped = CanJump && actions.TryTakeJump();
        // A jump wins over a click on the same tick, and the click stays waiting.
        if (!jumped && CanAttack && attacks is not null && TryTakeAttack(attacks, out var first, out var firstClick))
        {
            StartAttack(input, first, firstClick);
            StepAttack(input, delta);
            return events | MotorEvents.AttackStarted;
        }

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

        var wish = WorldWish(input);
        var hasInput = wish.LengthSquared() > 1e-6f;
        var grounded = State != MotorState.Airborne;
        var speed = t.RunSpeed * (State == MotorState.Landing ? t.LandingSpeedFactor : 1f);
        var rate = grounded
            ? hasInput ? t.GroundAcceleration : t.GroundDeceleration
            : hasInput ? t.AirAcceleration : t.AirDeceleration;
        var horizontal = MoveMath.MoveToward(new Vector2(Velocity.X, Velocity.Z), wish * speed, rate * delta);

        if (hasInput) Yaw = MoveMath.TurnToward(Yaw, MoveMath.YawOf(wish), t.TurnSpeedDegrees * MathF.PI / 180f * delta);

        if (!jumped) vy = grounded ? 0f : Fall(vy, input.JumpHeld, delta);

        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
        return events;
    }

    /// <summary>
    /// Cancels this tick's horizontal attack motion (lunge and drift) and the
    /// carried drift, for example because there is no floor ahead. Call after
    /// <see cref="Step"/> and before moving; does nothing unless attacking.
    /// </summary>
    public void StopAttackMotion()
    {
        if (State != MotorState.Attacking) return;
        _attackDrift = Vector2.Zero;
        Velocity = new Vector3(0f, Velocity.Y, 0f);
    }

    /// <summary>
    /// Pushes a raised guard back along <paramref name="away"/> (a ground
    /// direction, X and Z) by <see cref="GuardTuning.PushbackDistance"/> over
    /// <see cref="GuardTuning.PushbackTicks"/> steps; replaces a running pushback.
    /// Does nothing unless guarding; the pushback stops when the guard comes down.
    /// </summary>
    public void Pushback(Vector2 away)
    {
        if (State != MotorState.Guarding || away.LengthSquared() < 1e-8f) return;
        _pushPerTick = Vector2.Normalize(away) * Guard.PushbackPerTick;
        _pushTicksLeft = Guard.PushbackTicks;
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
        Chain.Stop();
        _attackDrift = Vector2.Zero;
        _guardMove = Vector2.Zero;
        _pushTicksLeft = 0;
        GuardReleasedTicks = ManyTicks;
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
    }

    private MotorEvents AdvanceDodge()
    {
        if (State != MotorState.Dodging) return MotorEvents.None;
        if (++DodgeTick < Dodge.TotalTicks) return MotorEvents.None;
        DodgeTick = -1;
        State = _onFloor ? MotorState.Grounded : MotorState.Airborne;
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
            // Off a ledge the recovery doesn't stop dead in mid-air; momentum decays like air braking.
            _ => _onFloor ? Vector2.Zero : MoveMath.MoveToward(current, Vector2.Zero, Tuning.AirDeceleration * delta),
        };
        var vy = _onFloor ? 0f : Fall(Velocity.Y, input.JumpHeld, delta);
        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
    }

    /// <summary>
    /// The step the newest waiting click starts now, if any; taking it uses up
    /// every waiting click. A click that starts nothing yet keeps waiting.
    /// </summary>
    private bool TryTakeAttack(IAttackActions attacks, out ChainStep step, out InputCommand click)
    {
        step = default;
        if (!attacks.TryPeekAttack(out click) || AttackButtons.Of(click.Kind) is not { } button) return false;
        if (Chain.NextFor(button) is not { } next) return false;
        attacks.DropAttacks();
        step = next;
        return true;
    }

    /// <summary>
    /// With a direction held (now, or when the click was pressed) the attack
    /// faces the camera's forward as of now; with none it keeps the current facing.
    /// </summary>
    private void StartAttack(MotorInput input, ChainStep step, InputCommand click)
    {
        if (State != MotorState.Attacking) _attackDrift = new Vector2(Velocity.X, Velocity.Z);
        if (Directions.FromMove(input.Move) != Direction.None || click.Direction != Direction.None)
            Yaw = MoveMath.WrapAngle(input.CameraYaw);
        State = MotorState.Attacking;
        LandingTicksLeft = 0;
        Chain.Start(step);
    }

    private MotorEvents AdvanceAttack()
    {
        if (State != MotorState.Attacking || !Chain.Advance()) return MotorEvents.None;
        State = _onFloor ? MotorState.Grounded : MotorState.Airborne;
        _coyote = false;
        return MotorEvents.AttackEnded;
    }

    private void StepAttack(MotorInput input, float delta)
    {
        var attack = Chain.Attack!;
        var t = Tuning;
        var wish = WorldWish(input);
        var hasInput = wish.LengthSquared() > 1e-6f;
        if (hasInput && attack.TurnSpeedFactor > 0f)
            Yaw = MoveMath.TurnToward(Yaw, MoveMath.YawOf(wish), t.TurnSpeedDegrees * attack.TurnSpeedFactor * MathF.PI / 180f * delta);

        var rate = hasInput ? t.GroundAcceleration : t.GroundDeceleration;
        _attackDrift = MoveMath.MoveToward(_attackDrift, wish * (t.RunSpeed * attack.MoveSpeedFactor), rate * delta);
        var lunge = Chain.Phase is AttackPhase.Startup or AttackPhase.Active
            ? MoveMath.ToWorld(new Vector2(0, 1), Yaw) * (attack.LungePerTick / delta)
            : Vector2.Zero;
        var horizontal = _attackDrift + lunge;
        var vy = _onFloor ? 0f : Fall(Velocity.Y, input.JumpHeld, delta);
        Velocity = new Vector3(horizontal.X, vy, horizontal.Y);
        _lastVerticalSpeed = vy;
    }

    /// <summary>Counts the ticks Q stays released and flags a press that comes after enough of them.</summary>
    private MotorEvents TrackGuardInput(MotorInput input)
    {
        var fresh = input.GuardPressed && GuardReleasedTicks >= Guard.FreshPressTicks;
        GuardReleasedTicks = input.GuardHeld || input.GuardPressed ? 0 : Math.Min(GuardReleasedTicks + 1, ManyTicks);
        return fresh ? MotorEvents.FreshGuardPress : MotorEvents.None;
    }

    /// <summary>The guard keeps the current facing; run momentum brakes toward the guard's walking speed.</summary>
    private void StartGuard()
    {
        _guardMove = new Vector2(Velocity.X, Velocity.Z);
        _pushTicksLeft = 0;
        State = MotorState.Guarding;
        LandingTicksLeft = 0;
    }

    private MotorEvents EndGuard()
    {
        _pushTicksLeft = 0;
        return MotorEvents.GuardEnded;
    }

    /// <summary>Slow movement in any direction with the facing locked (strafing), plus the pushback.</summary>
    private void StepGuard(MotorInput input, float delta)
    {
        var t = Tuning;
        var wish = WorldWish(input);
        var rate = wish.LengthSquared() > 1e-6f ? t.GroundAcceleration : t.GroundDeceleration;
        _guardMove = MoveMath.MoveToward(_guardMove, wish * (t.RunSpeed * Guard.MoveSpeedFactor), rate * delta);
        var push = Vector2.Zero;
        if (_pushTicksLeft > 0)
        {
            _pushTicksLeft--;
            push = _pushPerTick / delta;
        }
        var horizontal = _guardMove + push;
        Velocity = new Vector3(horizontal.X, 0f, horizontal.Y);
        _lastVerticalSpeed = 0f;
    }

    private MotorEvents UpdateGround(bool onFloor)
    {
        var wasOnFloor = _onFloor;
        _onFloor = onFloor;
        if (State is MotorState.Dodging or MotorState.Attacking)
        {
            // Dodging or attacking off a ledge falls but stays committed; the state settles when it ends.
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
