namespace Ashgate.Combat.Progress;

/// <summary>
/// One player's level and EXP. Starts at level 1 with no EXP. Adding EXP raises the level as many
/// times as it covers and keeps the remainder; at <see cref="LevelTuning.LevelCap"/> EXP stops counting.
/// </summary>
public sealed class LevelProgress
{
    private readonly LevelTuning _tuning;

    /// <param name="tuning">Sanitized level tuning.</param>
    public LevelProgress(LevelTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _tuning = tuning;
    }

    public int Level { get; private set; } = 1;

    /// <summary>EXP gathered toward the next level (always 0 at the cap).</summary>
    public long Exp { get; private set; }

    public bool AtCap => Level >= LevelTuning.LevelCap;

    /// <summary>EXP the next level needs in total (0 at the cap).</summary>
    public int ExpToNext => AtCap ? 0 : _tuning.ExpToReach(Level + 1);

    /// <summary>Skill points the current level has earned, spent or not.</summary>
    public int SkillPointsEarned => _tuning.SkillPointsAt(Level);

    /// <summary>Adds <paramref name="amount"/> EXP and returns how many levels it gained. 0 or less adds nothing.</summary>
    public int AddExp(long amount)
    {
        if (amount <= 0 || AtCap) return 0;
        var before = Level;
        // Clamped so the sum can't overflow; a curve tops out far below this.
        var exp = Exp + Math.Min(amount, long.MaxValue / 2);
        while (!AtCap && exp >= ExpToNext)
        {
            exp -= ExpToNext;
            Level++;
        }
        Exp = AtCap ? 0 : exp;
        return Level - before;
    }
}
