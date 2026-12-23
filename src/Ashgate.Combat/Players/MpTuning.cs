namespace Ashgate.Combat.Players;

/// <summary>
/// The player's MP numbers (design.md, Combat: resources). Regen counts on the owner's gameplay tick, 60 per second,
/// in hundredths of a point per second. The defaults are estimates, unmeasured; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record MpTuning
{
    public int MaxMp { get; init; } = 100;

    /// <summary>MP regained per second, in and out of combat, in hundredths: sanitizing rounds a finer rate, with a line.</summary>
    public double RegenPerSecond { get; init; } = 5.0;

    /// <summary>A revive refills MP.</summary>
    public bool RefillOnRevive { get; init; } = true;

    /// <summary>Entering a boss room refills a living player's MP.</summary>
    public bool RefillOnBossRoom { get; init; } = true;

    /// <summary>A dungeon run's start refills the MP of every player in the run.</summary>
    public bool RefillOnRunStart { get; init; } = true;

    public const int MaxMaxMp = 10_000;

    public const double MaxRegenPerSecond = 1000.0;

    public const int TicksPerSecond = 60;

    /// <summary><see cref="RegenPerSecond"/> in hundredths of a point, the unit the pool counts in.</summary>
    public int RegenHundredthsPerSecond => (int)Math.Round(RegenPerSecond * 100, MidpointRounding.AwayFromZero);

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public MpTuning Sanitized(out List<string> problems)
    {
        var d = new MpTuning();
        var found = new List<string>();

        var max = MaxMp;
        if (max < 1 || max > MaxMaxMp)
        {
            found.Add($"{nameof(MaxMp)} {max} must be 1 to {MaxMaxMp}; using {d.MaxMp}");
            max = d.MaxMp;
        }

        var regen = RegenPerSecond;
        if (!double.IsFinite(regen) || regen < 0 || regen > MaxRegenPerSecond)
        {
            found.Add($"{nameof(RegenPerSecond)} {regen} must be 0 to {MaxRegenPerSecond}; using {d.RegenPerSecond}");
            regen = d.RegenPerSecond;
        }
        var rounded = Math.Round(regen * 100, MidpointRounding.AwayFromZero) / 100;
        if (rounded != regen)
        {
            found.Add($"{nameof(RegenPerSecond)} {regen} counts in hundredths; using {rounded}");
            regen = rounded;
        }

        problems = found;
        return found.Count == 0 ? this : this with { MaxMp = max, RegenPerSecond = regen };
    }
}
