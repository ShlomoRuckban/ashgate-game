namespace Ashgate.Combat.Movement;

/// <summary>
/// Tunable values for <see cref="CharacterMotor"/>. Speeds in m/s,
/// accelerations in m/s², durations in physics ticks. The client fills it
/// from exported properties; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record MovementTuning
{
    public float RunSpeed { get; init; } = 6f;

    /// <summary>Move speed while holstered. Above chained dodges (4 m per 24 ticks, 10 m/s), so holstering is the fastest way to travel.</summary>
    public float SprintSpeed { get; init; } = 12f;
    public float GroundAcceleration { get; init; } = 45f;
    public float GroundDeceleration { get; init; } = 60f;
    public float AirAcceleration { get; init; } = 20f;
    public float AirDeceleration { get; init; } = 4f;
    public float TurnSpeedDegrees { get; init; } = 900f;

    /// <summary>Peak height of a full (held) jump, in metres.</summary>
    public float JumpHeight { get; init; } = 1.3f;
    public float Gravity { get; init; } = 28f;

    /// <summary>Gravity multiplier while falling, for a snappier descent.</summary>
    public float FallGravityMultiplier { get; init; } = 1.5f;

    /// <summary>Gravity multiplier while rising with Jump released (short hop). 1 = fixed jump height.</summary>
    public float JumpReleaseGravityMultiplier { get; init; } = 2f;
    public float MaxFallSpeed { get; init; } = 30f;

    /// <summary>Ticks after walking off an edge during which Jump still works.</summary>
    public int CoyoteTicks { get; init; } = 6;

    /// <summary>Ticks a Jump press made in the air is kept for the landing.</summary>
    public int JumpBufferTicks { get; init; } = 6;

    /// <summary>Ticks of the landing state after a hard landing (0 = none).</summary>
    public int LandingTicks { get; init; } = 6;

    /// <summary>Fall speed at touchdown from which a landing is hard (a full jump lands at about 10.6 m/s).</summary>
    public float LandingMinFallSpeed { get; init; } = 11f;

    /// <summary>Run speed multiplier during the landing state.</summary>
    public float LandingSpeedFactor { get; init; } = 0.5f;

    /// <summary>
    /// A copy where every invalid value (negative, NaN, or a zero that would
    /// stop the character for good) is back at its default, with one line per fix.
    /// </summary>
    public MovementTuning Sanitized(out List<string> problems)
    {
        var d = new MovementTuning();
        var found = new List<string>();

        float Positive(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value > 0) return value;
            found.Add($"{name} {value} must be above 0; using {fallback}");
            return fallback;
        }

        float NonNegative(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= 0) return value;
            found.Add($"{name} {value} must be 0 or more; using {fallback}");
            return fallback;
        }

        int Ticks(int value, int fallback, string name)
        {
            if (value >= 0) return value;
            found.Add($"{name} {value} must be 0 or more; using {fallback}");
            return fallback;
        }

        var result = new MovementTuning
        {
            RunSpeed = Positive(RunSpeed, d.RunSpeed, nameof(RunSpeed)),
            SprintSpeed = Positive(SprintSpeed, d.SprintSpeed, nameof(SprintSpeed)),
            GroundAcceleration = Positive(GroundAcceleration, d.GroundAcceleration, nameof(GroundAcceleration)),
            GroundDeceleration = Positive(GroundDeceleration, d.GroundDeceleration, nameof(GroundDeceleration)),
            AirAcceleration = NonNegative(AirAcceleration, d.AirAcceleration, nameof(AirAcceleration)),
            AirDeceleration = NonNegative(AirDeceleration, d.AirDeceleration, nameof(AirDeceleration)),
            TurnSpeedDegrees = Positive(TurnSpeedDegrees, d.TurnSpeedDegrees, nameof(TurnSpeedDegrees)),
            JumpHeight = Positive(JumpHeight, d.JumpHeight, nameof(JumpHeight)),
            Gravity = Positive(Gravity, d.Gravity, nameof(Gravity)),
            FallGravityMultiplier = Positive(FallGravityMultiplier, d.FallGravityMultiplier, nameof(FallGravityMultiplier)),
            JumpReleaseGravityMultiplier = Positive(JumpReleaseGravityMultiplier, d.JumpReleaseGravityMultiplier, nameof(JumpReleaseGravityMultiplier)),
            MaxFallSpeed = Positive(MaxFallSpeed, d.MaxFallSpeed, nameof(MaxFallSpeed)),
            CoyoteTicks = Ticks(CoyoteTicks, d.CoyoteTicks, nameof(CoyoteTicks)),
            JumpBufferTicks = Ticks(JumpBufferTicks, d.JumpBufferTicks, nameof(JumpBufferTicks)),
            LandingTicks = Ticks(LandingTicks, d.LandingTicks, nameof(LandingTicks)),
            LandingMinFallSpeed = NonNegative(LandingMinFallSpeed, d.LandingMinFallSpeed, nameof(LandingMinFallSpeed)),
            LandingSpeedFactor = NonNegative(LandingSpeedFactor, d.LandingSpeedFactor, nameof(LandingSpeedFactor)),
        };
        problems = found;
        return result;
    }
}
