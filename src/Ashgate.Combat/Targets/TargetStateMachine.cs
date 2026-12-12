using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Targets;

/// <summary>States of something that gets hit (training dummy, later enemies).</summary>
public enum TargetState
{
    Standing,

    /// <summary>Reeling from a hit for <see cref="TargetTuning.FlinchTicks"/>.</summary>
    Flinch,

    /// <summary>Knocked off balance for <see cref="TargetTuning.StaggerTicks"/>; an attacker doesn't swing.</summary>
    Staggered,
}

/// <summary>Tunable numbers for a <see cref="TargetStateMachine"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record TargetTuning
{
    /// <summary>Ticks a landed hit keeps the target flinching (0 = never flinches).</summary>
    public int FlinchTicks { get; init; } = 12;

    /// <summary>Ticks a stagger lasts (0 = never staggers).</summary>
    public int StaggerTicks { get; init; } = 90;

    /// <summary>Downward acceleration while off the floor, m/s².</summary>
    public float Gravity { get; init; } = 28f;

    /// <summary>Fastest fall, m/s.</summary>
    public float MaxFallSpeed { get; init; } = 30f;

    public TargetTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new TargetTuning();
        var result = this;
        if (FlinchTicks < 0)
        {
            problems.Add($"{nameof(FlinchTicks)} {FlinchTicks} must be 0 or more; using {defaults.FlinchTicks}");
            result = result with { FlinchTicks = defaults.FlinchTicks };
        }
        if (StaggerTicks < 0)
        {
            problems.Add($"{nameof(StaggerTicks)} {StaggerTicks} must be 0 or more; using {defaults.StaggerTicks}");
            result = result with { StaggerTicks = defaults.StaggerTicks };
        }
        if (!(Gravity > 0f) || !float.IsFinite(Gravity))
        {
            problems.Add($"{nameof(Gravity)} {Gravity} must be above 0; using {defaults.Gravity}");
            result = result with { Gravity = defaults.Gravity };
        }
        if (!(MaxFallSpeed > 0f) || !float.IsFinite(MaxFallSpeed))
        {
            problems.Add($"{nameof(MaxFallSpeed)} {MaxFallSpeed} must be above 0; using {defaults.MaxFallSpeed}");
            result = result with { MaxFallSpeed = defaults.MaxFallSpeed };
        }
        return result;
    }
}

/// <summary>
/// The engine-free state of a target, stepped once per tick of the target's
/// own clock. While <see cref="Frozen"/> (hit-stop) a step does nothing, so
/// the target's tick, its state timers and its motion pause together.
/// It also owns the target's <see cref="Velocity"/> (world space, Y up): the
/// body moves by it each tick and reports what the collision response left
/// with <see cref="SyncAfterMove"/>. Gravity applies while off the floor.
/// </summary>
public sealed class TargetStateMachine
{
    /// <summary>Seconds per tick at the fixed 60 Hz physics rate.</summary>
    public const float DefaultTickSeconds = 1f / 60f;

    private Vector2 _planar;
    private int _planarTicksLeft;
    private float _verticalSpeed;

    public TargetStateMachine(TargetTuning tuning)
    {
        Tuning = tuning;
    }

    public TargetTuning Tuning { get; }

    public TargetState State { get; private set; } = TargetState.Standing;

    /// <summary>Steps left in the current timed state (0 when <see cref="TargetState.Standing"/>).</summary>
    public int StateTicksLeft { get; private set; }

    /// <summary>The target's own tick: steps taken while not frozen.</summary>
    public long Tick { get; private set; }

    public bool Frozen { get; set; }

    /// <summary>Whether the body was on the floor after its last move. Starts false, so a target placed in the air falls.</summary>
    public bool OnFloor { get; private set; }

    /// <summary>The velocity the body should move by this tick, m/s.</summary>
    public Vector3 Velocity => new(_planar.X, _verticalSpeed, _planar.Y);

    /// <summary>Ticks of the target's own clock the current horizontal drive still lasts.</summary>
    public int DriveTicksLeft => _planarTicksLeft;

    /// <summary>
    /// Applies a resolved hit. A landed hit (re)starts the flinch; an avoided
    /// one changes nothing, and a hit doesn't cut a stagger short.
    /// </summary>
    public void TakeHit(HitOutcome outcome)
    {
        if (outcome != HitOutcome.Hit || Tuning.FlinchTicks <= 0 || State == TargetState.Staggered) return;
        State = TargetState.Flinch;
        StateTicksLeft = Tuning.FlinchTicks;
    }

    /// <summary>
    /// Applies a resolved hit with its <paramref name="reaction"/>: a landed hit
    /// flinches (as <see cref="TakeHit(HitOutcome)"/>) and is knocked back along
    /// <paramref name="away"/> (horizontal part; the attacker-to-target direction),
    /// covering the knockback distance in its ticks of
    /// <paramref name="tickSeconds"/> each, as a <see cref="Drive"/> that replaces a running one.
    /// A staggered target keeps its stagger and isn't knocked back.
    /// </summary>
    public void TakeHit(HitOutcome outcome, Vector3 away, HitReaction reaction, float tickSeconds = DefaultTickSeconds)
    {
        if (outcome != HitOutcome.Hit || State == TargetState.Staggered) return;
        TakeHit(outcome);
        if (!reaction.HasKnockback || !(tickSeconds > 0f) || !float.IsFinite(tickSeconds)) return;
        var planar = new Vector2(away.X, away.Z);
        if (!float.IsFinite(planar.X) || !float.IsFinite(planar.Y) || planar.LengthSquared() < 1e-8f) return;
        var direction = Vector2.Normalize(planar);
        var speed = reaction.KnockbackDistance / (reaction.KnockbackTicks * tickSeconds);
        Drive(new Vector3(direction.X, 0f, direction.Y) * speed, reaction.KnockbackTicks);
    }

    /// <summary>(Re)starts a stagger of <see cref="TargetTuning.StaggerTicks"/>, replacing a flinch.</summary>
    public void Stagger()
    {
        if (Tuning.StaggerTicks <= 0) return;
        State = TargetState.Staggered;
        StateTicksLeft = Tuning.StaggerTicks;
    }

    /// <summary>
    /// Moves the target horizontally at <paramref name="velocity"/> (m/s, its Y
    /// ignored) for the next <paramref name="ticks"/> unfrozen steps, then stops
    /// it. Replaces any drive already running; 0 ticks stops at once.
    /// </summary>
    public void Drive(Vector3 velocity, int ticks)
    {
        var planar = new Vector2(velocity.X, velocity.Z);
        if (ticks <= 0 || !float.IsFinite(planar.X) || !float.IsFinite(planar.Y))
        {
            _planar = Vector2.Zero;
            _planarTicksLeft = 0;
            return;
        }
        _planar = planar;
        _planarTicksLeft = ticks;
    }

    /// <summary>Stops all motion and makes the target airborne until its next floor contact (teleports).</summary>
    public void Stop()
    {
        _planar = Vector2.Zero;
        _planarTicksLeft = 0;
        _verticalSpeed = 0f;
        OnFloor = false;
    }

    /// <summary>
    /// One tick of the target's clock. A flinch or stagger ends after its
    /// ticks; a drive runs for its ticks; gravity pulls while off the floor.
    /// </summary>
    public void Step(float delta = DefaultTickSeconds)
    {
        if (Frozen) return;
        Tick++;
        StepMotion(delta);
        if (State == TargetState.Standing) return;
        if (--StateTicksLeft > 0) return;
        State = TargetState.Standing;
        StateTicksLeft = 0;
    }

    /// <summary>
    /// The velocity the body kept after moving (walls and floor take their
    /// part) and whether it now stands on the floor. A running drive continues
    /// at the kept velocity: a head-on wall ends its push, while a wall at an
    /// angle leaves the part along it, so the target slides along the wall.
    /// </summary>
    public void SyncAfterMove(Vector3 velocity, bool onFloor)
    {
        OnFloor = onFloor;
        if (_planarTicksLeft > 0) _planar = new Vector2(velocity.X, velocity.Z);
        _verticalSpeed = onFloor && velocity.Y <= 0f ? 0f : velocity.Y;
    }

    private void StepMotion(float delta)
    {
        if (_planarTicksLeft > 0)
        {
            _planarTicksLeft--;
        }
        else
        {
            _planar = Vector2.Zero;
        }
        if (OnFloor && _verticalSpeed <= 0f)
        {
            _verticalSpeed = 0f;
        }
        else
        {
            _verticalSpeed = MathF.Max(_verticalSpeed - Tuning.Gravity * delta, -Tuning.MaxFallSpeed);
        }
    }
}
