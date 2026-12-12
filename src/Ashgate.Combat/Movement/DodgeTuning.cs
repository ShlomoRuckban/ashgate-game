namespace Ashgate.Combat.Movement;

/// <summary>Where a dodge is, counted in ticks from the tick it started on.</summary>
public enum DodgePhase
{
    /// <summary>Not dodging.</summary>
    None,

    /// <summary>Committed and still vulnerable; the run momentum brakes.</summary>
    Startup,

    /// <summary>Hits are ignored; the dodge covers its whole distance in this phase.</summary>
    Invulnerable,

    /// <summary>Committed and vulnerable again, standing still.</summary>
    Recovery,
}

/// <summary>
/// Dodge frame data, in physics ticks (60 per second) and metres. A dodge
/// started on tick 0 is in <see cref="DodgePhase.Startup"/> for
/// <see cref="StartupTicks"/>, then <see cref="DodgePhase.Invulnerable"/>,
/// then <see cref="DodgePhase.Recovery"/>; the tick after the last recovery
/// tick the character is free again. The client loads it from a data file;
/// <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record DodgeTuning
{
    public int StartupTicks { get; init; } = 3;
    public int InvulnerableTicks { get; init; } = 12;
    public int RecoveryTicks { get; init; } = 9;

    /// <summary>Ground distance covered during the invulnerable ticks.</summary>
    public float Distance { get; init; } = 4f;

    /// <summary>
    /// A backstep turns into a directional dodge if a direction is held on
    /// one of the first this-many ticks after it started (Shift a hair before D).
    /// </summary>
    public int DirectionLenienceTicks { get; init; } = 3;

    /// <summary>Ticks a Dodge press made while the character is busy is kept for when it is free.</summary>
    public int BufferTicks { get; init; } = 8;

    /// <summary>Sprint speed (Dodge held through the recovery). 1.4x the default run speed, a guess for the playtest.</summary>
    public float SprintSpeed { get; init; } = 8.4f;

    /// <summary>How fast the sprint gets from run speed to <see cref="SprintSpeed"/>.</summary>
    public float SprintAcceleration { get; init; } = 30f;

    public int TotalTicks => StartupTicks + InvulnerableTicks + RecoveryTicks;

    /// <summary>The phase on tick <paramref name="tick"/> of a dodge (0 = the tick it started).</summary>
    public DodgePhase PhaseAt(int tick)
    {
        if (tick < 0 || tick >= TotalTicks) return DodgePhase.None;
        if (tick < StartupTicks) return DodgePhase.Startup;
        return tick < StartupTicks + InvulnerableTicks ? DodgePhase.Invulnerable : DodgePhase.Recovery;
    }

    public bool IsInvulnerableAt(int tick) => PhaseAt(tick) == DodgePhase.Invulnerable;

    /// <summary>Ground distance covered on each invulnerable tick.</summary>
    public float DistancePerTick => Distance / InvulnerableTicks;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public DodgeTuning Sanitized(out List<string> problems)
    {
        var d = new DodgeTuning();
        var found = new List<string>();

        int Ticks(int value, int min, int fallback, string name)
        {
            if (value >= min) return value;
            found.Add($"{name} {value} must be {min} or more; using {fallback}");
            return fallback;
        }

        var distance = Distance;
        if (!float.IsFinite(distance) || distance < 0)
        {
            found.Add($"{nameof(Distance)} {distance} must be 0 or more; using {d.Distance}");
            distance = d.Distance;
        }

        float Positive(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value > 0) return value;
            found.Add($"{name} {value} must be above 0; using {fallback}");
            return fallback;
        }

        var result = new DodgeTuning
        {
            StartupTicks = Ticks(StartupTicks, 0, d.StartupTicks, nameof(StartupTicks)),
            // The distance is covered during the invulnerable ticks, so there must be at least one.
            InvulnerableTicks = Ticks(InvulnerableTicks, 1, d.InvulnerableTicks, nameof(InvulnerableTicks)),
            RecoveryTicks = Ticks(RecoveryTicks, 0, d.RecoveryTicks, nameof(RecoveryTicks)),
            Distance = distance,
            DirectionLenienceTicks = Ticks(DirectionLenienceTicks, 0, d.DirectionLenienceTicks, nameof(DirectionLenienceTicks)),
            BufferTicks = Ticks(BufferTicks, 0, d.BufferTicks, nameof(BufferTicks)),
            SprintSpeed = Positive(SprintSpeed, d.SprintSpeed, nameof(SprintSpeed)),
            SprintAcceleration = Positive(SprintAcceleration, d.SprintAcceleration, nameof(SprintAcceleration)),
        };
        problems = found;
        return result;
    }
}
