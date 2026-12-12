namespace Ashgate.Combat.Movement;

/// <summary>
/// How the player reacts to an enemy hit that lands, in the player's gameplay ticks (60 per second).
/// The client loads it from a data file; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record ReactionTuning
{
    /// <summary>
    /// Ticks a landed hit holds the player in a flinch (no action; presses stay buffered).
    /// Keep it below the dodge buffer, so a dodge pressed on the flinch's first tick still fires on its first free tick.
    /// </summary>
    public int FlinchTicks { get; init; } = 8;

    /// <summary>Ticks a <c>KnocksDown</c> hit keeps the player floored, before the get-up.</summary>
    public int KnockdownTicks { get; init; } = 40;

    /// <summary>Ticks the get-up takes. Attacks pass over the player while getting up.</summary>
    public int GetUpTicks { get; init; } = 20;

    /// <summary>Invulnerable ticks from the get-up's first tick; longer than <see cref="GetUpTicks"/> means the player stands up still invulnerable.</summary>
    public int GetUpInvulnerableTicks { get; init; } = 30;

    /// <summary>Knockdown-loop guard: for this many ticks after the get-up ends, a <c>KnocksDown</c> hit only flinches.</summary>
    public int KnockdownGuardTicks { get; init; } = 90;

    /// <summary>Longest value sanitizing allows for any of the tick counts (ten seconds).</summary>
    public const int MaxTicks = 600;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public ReactionTuning Sanitized(out List<string> problems)
    {
        var d = new ReactionTuning();
        var found = new List<string>();

        int Ticks(int value, int min, int fallback, string name)
        {
            if (value >= min && value <= MaxTicks) return value;
            found.Add($"{name} {value} must be {min} to {MaxTicks}; using {fallback}");
            return fallback;
        }

        var result = new ReactionTuning
        {
            FlinchTicks = Ticks(FlinchTicks, 1, d.FlinchTicks, nameof(FlinchTicks)),
            KnockdownTicks = Ticks(KnockdownTicks, 1, d.KnockdownTicks, nameof(KnockdownTicks)),
            GetUpTicks = Ticks(GetUpTicks, 0, d.GetUpTicks, nameof(GetUpTicks)),
            GetUpInvulnerableTicks = Ticks(GetUpInvulnerableTicks, 0, d.GetUpInvulnerableTicks, nameof(GetUpInvulnerableTicks)),
            KnockdownGuardTicks = Ticks(KnockdownGuardTicks, 0, d.KnockdownGuardTicks, nameof(KnockdownGuardTicks)),
        };
        problems = found;
        return result;
    }
}
