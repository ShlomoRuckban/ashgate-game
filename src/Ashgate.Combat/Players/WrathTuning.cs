namespace Ashgate.Combat.Players;

/// <summary>
/// The Wrath gauge's numbers (design.md, Combat: resources). Whole gauge points, so filling is exact integer math.
/// The defaults are estimates, unmeasured; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record WrathTuning
{
    /// <summary>Points in a full gauge.</summary>
    public int Max { get; init; } = 10_000;

    /// <summary>Points per HP the player's hits remove from a target.</summary>
    public int DealtPerHp { get; init; } = 7;

    /// <summary>Points per HP the player loses.</summary>
    public int TakenPerHp { get; init; } = 10;

    /// <summary>
    /// Points per HP a perfect guard stopped, paid once per fresh guard press, so it never beats taking the hit.
    /// A plain block fills nothing.
    /// </summary>
    public int PerfectGuardPerHp { get; init; } = 10;

    /// <summary>
    /// The feel target: how many normal rooms' worth of enemy HP fill the gauge once from dealt damage alone.
    /// Only the data check reads it.
    /// </summary>
    public double RoomsPerFill { get; init; } = 2.0;

    public const int MaxMax = 1_000_000;

    public const int MaxPerHp = 10_000;

    public const double MinRoomsPerFill = 0.5;

    public const double MaxRoomsPerFill = 20.0;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public WrathTuning Sanitized(out List<string> problems)
    {
        var d = new WrathTuning();
        var found = new List<string>();

        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var rooms = RoomsPerFill;
        if (!double.IsFinite(rooms) || rooms < MinRoomsPerFill || rooms > MaxRoomsPerFill)
        {
            found.Add($"{nameof(RoomsPerFill)} {rooms} must be {MinRoomsPerFill} to {MaxRoomsPerFill}; using {d.RoomsPerFill}");
            rooms = d.RoomsPerFill;
        }

        var result = this with
        {
            Max = Range(Max, 1, MaxMax, d.Max, nameof(Max)),
            DealtPerHp = Range(DealtPerHp, 0, MaxPerHp, d.DealtPerHp, nameof(DealtPerHp)),
            TakenPerHp = Range(TakenPerHp, 0, MaxPerHp, d.TakenPerHp, nameof(TakenPerHp)),
            PerfectGuardPerHp = Range(PerfectGuardPerHp, 0, MaxPerHp, d.PerfectGuardPerHp, nameof(PerfectGuardPerHp)),
            RoomsPerFill = rooms,
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }
}
