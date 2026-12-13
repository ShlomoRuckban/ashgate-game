namespace Ashgate.Combat.Players;

/// <summary>
/// The player's HP and revive numbers, in world ticks (60 per second; hit-stop doesn't pause them).
/// The client loads it from a data file; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record PlayerLifeTuning
{
    public int MaxHp { get; init; } = 200;

    /// <summary>Invulnerable ticks from a revive. Starting an attack, guard or dodge ends them early.</summary>
    public int ReviveInvulnerableTicks { get; init; } = 90;

    /// <summary>Revives each player has in a dungeon run (design.md: 3). Outside a run revives are unlimited.</summary>
    public int RevivesPerRun { get; init; } = 3;

    /// <summary>Entering a boss room refills a living player's HP.</summary>
    public bool RefillOnBossRoom { get; init; } = true;

    public const int MaxMaxHp = 100_000;

    /// <summary>Longest revive invulnerability sanitizing allows (ten seconds).</summary>
    public const int MaxInvulnerableTicks = 600;

    public const int MaxRevivesPerRun = 99;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public PlayerLifeTuning Sanitized(out List<string> problems)
    {
        var d = new PlayerLifeTuning();
        var found = new List<string>();

        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var result = this with
        {
            MaxHp = Range(MaxHp, 1, MaxMaxHp, d.MaxHp, nameof(MaxHp)),
            ReviveInvulnerableTicks = Range(ReviveInvulnerableTicks, 0, MaxInvulnerableTicks, d.ReviveInvulnerableTicks, nameof(ReviveInvulnerableTicks)),
            RevivesPerRun = Range(RevivesPerRun, 0, MaxRevivesPerRun, d.RevivesPerRun, nameof(RevivesPerRun)),
        };
        problems = found;
        return result;
    }
}
