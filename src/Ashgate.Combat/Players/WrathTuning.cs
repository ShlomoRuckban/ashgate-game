using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Players;

/// <summary>
/// The Wrath gauge's numbers (design.md, Combat: resources; <c>config/wrath.tres</c>). Whole gauge points, so filling is
/// exact integer math. Perfect guards fill it the most, one random roll per enemy hit caught; dealt and taken damage fill a
/// little per HP removed. The feel numbers (<see cref="RoomsPerFill"/> and below) are read only by the data check. The
/// defaults are estimates, unmeasured; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record WrathTuning
{
    /// <summary>Points in a full gauge.</summary>
    public int Max { get; init; } = 10_000;

    /// <summary>Points per HP the player's hits remove from a target.</summary>
    public int DealtPerHp { get; init; } = 1;

    /// <summary>Points per HP the player loses.</summary>
    public int TakenPerHp { get; init; } = 5;

    /// <summary>Lowest roll, in points, for one enemy hit a perfect guard catches, before passives and items change the range.</summary>
    public int PerfectGuardRollMin { get; init; } = 800;

    /// <summary>Highest roll, in points (inclusive), for one enemy hit a perfect guard catches, before passives and items change the range.</summary>
    public int PerfectGuardRollMax { get; init; } = 1400;

    /// <summary>
    /// The feel target: how many normal rooms fill the gauge once from every source together (dealt and taken damage and
    /// perfect guards at the feel rates below).
    /// </summary>
    public double RoomsPerFill { get; init; } = 2.0;

    /// <summary>The feel check's estimate of perfect guards per 1000 enemy HP a room or boss fight holds.</summary>
    public double FeelPerfectGuardsPerKiloHp { get; init; } = 5.0;

    /// <summary>The feel check's estimate of HP the player loses per 1000 enemy HP.</summary>
    public double FeelHpLostPerKiloHp { get; init; } = 50.0;

    /// <summary>
    /// The feel check's floor for dealt and taken damage alone (no perfect guards): at least this many normal rooms per fill,
    /// so they fill clearly slower than with perfect guards.
    /// </summary>
    public double DamageOnlyMinRoomsPerFill { get; init; } = 3.5;

    /// <summary>
    /// The feel check's ceiling for the share of a normal room's fill that dealt and taken damage give together (0 to 1), so
    /// they fill it "only a little" next to perfect guards.
    /// </summary>
    public double FeelMaxDamageShare { get; init; } = 0.25;

    public const int MaxMax = 1_000_000;

    public const int MaxPerHp = 10_000;

    public const double MinRoomsPerFill = 0.5;

    public const double MaxRoomsPerFill = 20.0;

    /// <summary>Highest feel estimate per 1000 enemy HP (guards or HP lost).</summary>
    public const double MaxFeelPerKiloHp = 1000.0;

    /// <summary>
    /// The perfect-guard roll's range with a passive's (or item's) changes to each end added: the low end at least 0 and at
    /// most <see cref="Max"/>, the high end at least the low end and at most <see cref="Max"/>.
    /// </summary>
    public (int Min, int Max) PerfectGuardRoll(int minAdd = 0, int maxAdd = 0)
    {
        var low = (int)Math.Clamp((long)PerfectGuardRollMin + minAdd, 0, Max);
        var high = (int)Math.Clamp((long)PerfectGuardRollMax + maxAdd, low, Max);
        return (low, high);
    }

    /// <summary><see cref="PerfectGuardRoll(int, int)"/> with the learned passives' Wrath roll changes.</summary>
    public (int Min, int Max) PerfectGuardRoll(PassiveEffects passives) =>
        PerfectGuardRoll(passives?.WrathRollMinAdd ?? 0, passives?.WrathRollMaxAdd ?? 0);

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

        double Real(double value, double min, double max, double fallback, string name)
        {
            if (double.IsFinite(value) && value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var max = Range(Max, 1, MaxMax, d.Max, nameof(Max));
        var rollMin = Range(PerfectGuardRollMin, 0, max, Math.Min(d.PerfectGuardRollMin, max), nameof(PerfectGuardRollMin));
        var rollMax = Range(PerfectGuardRollMax, rollMin, max, Math.Clamp(d.PerfectGuardRollMax, rollMin, max), nameof(PerfectGuardRollMax));
        var result = this with
        {
            Max = max,
            DealtPerHp = Range(DealtPerHp, 0, MaxPerHp, d.DealtPerHp, nameof(DealtPerHp)),
            TakenPerHp = Range(TakenPerHp, 0, MaxPerHp, d.TakenPerHp, nameof(TakenPerHp)),
            PerfectGuardRollMin = rollMin,
            PerfectGuardRollMax = rollMax,
            RoomsPerFill = Real(RoomsPerFill, MinRoomsPerFill, MaxRoomsPerFill, d.RoomsPerFill, nameof(RoomsPerFill)),
            FeelPerfectGuardsPerKiloHp = Real(FeelPerfectGuardsPerKiloHp, 0, MaxFeelPerKiloHp, d.FeelPerfectGuardsPerKiloHp, nameof(FeelPerfectGuardsPerKiloHp)),
            FeelHpLostPerKiloHp = Real(FeelHpLostPerKiloHp, 0, MaxFeelPerKiloHp, d.FeelHpLostPerKiloHp, nameof(FeelHpLostPerKiloHp)),
            DamageOnlyMinRoomsPerFill = Real(DamageOnlyMinRoomsPerFill, MinRoomsPerFill, MaxRoomsPerFill, d.DamageOnlyMinRoomsPerFill,
                nameof(DamageOnlyMinRoomsPerFill)),
            FeelMaxDamageShare = Real(FeelMaxDamageShare, 0, 1, d.FeelMaxDamageShare, nameof(FeelMaxDamageShare)),
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }
}
