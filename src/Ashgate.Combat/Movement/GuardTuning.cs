namespace Ashgate.Combat.Movement;

/// <summary>
/// Guard data (Q), in physics ticks (60 per second), metres and degrees. The
/// client loads it from a data file; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record GuardTuning
{
    /// <summary>Move speed while guarding, as a share of the run speed.</summary>
    public float MoveSpeedFactor { get; init; } = 0.35f;

    /// <summary>Full width of the frontal arc that blocks, centred on the facing.</summary>
    public float ArcDegrees { get; init; } = 120f;

    /// <summary>How far a blocked hit pushes the guard back, away from the attacker.</summary>
    public float PushbackDistance { get; init; } = 0.5f;

    /// <summary>Ticks the pushback is spread over.</summary>
    public int PushbackTicks { get; init; } = 8;

    /// <summary>A hit whose first touch lands 0 to this many ticks minus 1 after a fresh guard press is a perfect guard (0 = never).</summary>
    public int PerfectGuardTicks { get; init; } = 8;

    /// <summary>
    /// A guard press is fresh (opens the perfect-guard window) only after at
    /// least this many ticks with Q released, so mashing Q doesn't keep the window open.
    /// </summary>
    public int FreshPressTicks { get; init; } = 20;

    /// <summary>
    /// After the guard comes down, no attack starts for this many ticks (a dodge still can).
    /// Guarding out of an attack's cancel window must not be a cheaper recovery than the attack's own:
    /// at 12, L1 L2 cancelled into guard and repeated deals less per tick than the plain LMB chain.
    /// </summary>
    public int GuardReleaseTicks { get; init; } = 12;

    /// <summary>Ground distance of the pushback on each of its ticks.</summary>
    public float PushbackPerTick => PushbackTicks > 0 ? PushbackDistance / PushbackTicks : 0f;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public GuardTuning Sanitized(out List<string> problems)
    {
        var d = new GuardTuning();
        var found = new List<string>();

        float Range(float value, float min, float max, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= min && value <= max) return value;
            found.Add($"{name} {value} must be between {min} and {max}; using {fallback}");
            return fallback;
        }

        int Ticks(int value, int min, int fallback, string name)
        {
            if (value >= min) return value;
            found.Add($"{name} {value} must be {min} or more; using {fallback}");
            return fallback;
        }

        var result = new GuardTuning
        {
            MoveSpeedFactor = Range(MoveSpeedFactor, 0f, 1f, d.MoveSpeedFactor, nameof(MoveSpeedFactor)),
            ArcDegrees = Range(ArcDegrees, 0f, 360f, d.ArcDegrees, nameof(ArcDegrees)),
            PushbackDistance = Range(PushbackDistance, 0f, 10f, d.PushbackDistance, nameof(PushbackDistance)),
            PushbackTicks = Ticks(PushbackTicks, 1, d.PushbackTicks, nameof(PushbackTicks)),
            PerfectGuardTicks = Ticks(PerfectGuardTicks, 0, d.PerfectGuardTicks, nameof(PerfectGuardTicks)),
            FreshPressTicks = Ticks(FreshPressTicks, 0, d.FreshPressTicks, nameof(FreshPressTicks)),
            GuardReleaseTicks = Ticks(GuardReleaseTicks, 0, d.GuardReleaseTicks, nameof(GuardReleaseTicks)),
        };
        problems = found;
        return result;
    }
}
