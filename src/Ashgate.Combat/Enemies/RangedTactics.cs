using System.Numerics;

namespace Ashgate.Combat.Enemies;

/// <summary>
/// The distances a ranged enemy keeps from its target, in metres: farther than <see cref="ApproachDistance"/> it walks
/// in, closer than <see cref="BackOffDistance"/> it backs off, and either way it stops once it is
/// <see cref="KeepDistance"/> away; in between it stands. <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record RangedTuning
{
    public float KeepDistance { get; init; } = 8f;

    public float BackOffDistance { get; init; } = 5f;

    public float ApproachDistance { get; init; } = 11f;

    /// <summary>
    /// A copy with bad values fixed, one problem line each: each distance 0 to <see cref="EnemyBrainTuning.MaxDistance"/>
    /// (else its default), then the back-off distance at most the keep distance and the approach distance at least it.
    /// </summary>
    public RangedTuning Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var defaults = new RangedTuning();
        float Metres(float value, float fallback, string name)
        {
            if (value >= 0f && value <= EnemyBrainTuning.MaxDistance) return value;
            found.Add($"{name} {value} must be 0 to {EnemyBrainTuning.MaxDistance}; using {fallback}");
            return fallback;
        }
        var keep = Metres(KeepDistance, defaults.KeepDistance, nameof(KeepDistance));
        var backOff = Metres(BackOffDistance, defaults.BackOffDistance, nameof(BackOffDistance));
        var approach = Metres(ApproachDistance, defaults.ApproachDistance, nameof(ApproachDistance));
        if (backOff > keep)
        {
            found.Add($"{nameof(BackOffDistance)} {backOff} is above {nameof(KeepDistance)} {keep}; using {keep}");
            backOff = keep;
        }
        if (approach < keep)
        {
            found.Add($"{nameof(ApproachDistance)} {approach} is below {nameof(KeepDistance)} {keep}; using {keep}");
            approach = keep;
        }
        problems = found;
        return this with { KeepDistance = keep, BackOffDistance = backOff, ApproachDistance = approach };
    }
}

/// <summary>
/// A ranged enemy's choices (one instance per brain: it remembers whether it is walking in or backing off). It starts
/// the first attack in data order that is off cooldown with the target in its range, at any distance; the brain asks
/// only with a slot and a clear line. Otherwise it keeps its distance (<see cref="RangedTuning"/>), with or without a
/// slot: it walks in when the target is too far, backs off when it is too close, and stands in between. With the target
/// out of sight it walks at them while farther than the keep distance, backs straight out when closer, and at the keep
/// distance circles them (<see cref="BlindCircleStepRadians"/> ahead) until it sees them again.
/// </summary>
public sealed class RangedTactics : IEnemyTactics
{
    private enum Mode
    {
        Hold,
        Approach,
        BackOff,
    }

    /// <summary>Within this many metres of the keep distance it counts as there (a walking body stops a little short of its goal).</summary>
    public const float ArriveTolerance = 0.25f;

    /// <summary>Out of sight inside the keep distance it walks toward the point this far round the circle (always the same way).</summary>
    public const float BlindCircleStepRadians = MathF.PI / 4f;

    private Mode _mode;

    public RangedTactics(RangedTuning tuning)
    {
        Tuning = tuning.Sanitized(out var problems);
        Problems = problems;
    }

    public RangedTuning Tuning { get; }

    /// <summary>What sanitizing the tuning replaced, for the caller to log.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>Whether its latest move target was walking in (true), backing off (false) or none (null: standing).</summary>
    public bool? Approaching => _mode switch
    {
        Mode.Approach => true,
        Mode.BackOff => false,
        _ => null,
    };

    public int ChooseAttack(in TacticsContext context) => MeleeTactics.Instance.ChooseAttack(context);

    public Vector2? MoveTarget(in TacticsContext context)
    {
        var target = context.Target.Position;
        var distance = context.Distance;
        var fromTarget = context.Self.Position - target;
        var away = fromTarget.LengthSquared() > 1e-8f ? Vector2.Normalize(fromTarget) : -context.Self.Forward;
        if (!context.Target.LineOfSight)
        {
            // It walks the path toward them only down to the keep distance, then circles them until it sees them, so it
            // doesn't come round a pillar right next to them.
            if (distance > Tuning.KeepDistance + ArriveTolerance)
            {
                _mode = Mode.Approach;
                return target;
            }
            if (distance < Tuning.KeepDistance - ArriveTolerance)
            {
                _mode = Mode.BackOff;
                return target + away * Tuning.KeepDistance;
            }
            _mode = Mode.Hold;
            // The point ahead sits keep / cos(step) out, so walking at it holds the keep distance instead of spiralling in.
            var (sin, cos) = MathF.SinCos(BlindCircleStepRadians);
            var ahead = new Vector2(away.X * cos - away.Y * sin, away.X * sin + away.Y * cos);
            return target + ahead * (Tuning.KeepDistance / cos);
        }
        if (distance < Tuning.BackOffDistance) _mode = Mode.BackOff;
        else if (distance > Tuning.ApproachDistance) _mode = Mode.Approach;
        if ((_mode == Mode.BackOff && distance >= Tuning.KeepDistance - ArriveTolerance)
            || (_mode == Mode.Approach && distance <= Tuning.KeepDistance + ArriveTolerance)) _mode = Mode.Hold;
        if (_mode == Mode.Hold) return null;
        return target + away * Tuning.KeepDistance;
    }
}
