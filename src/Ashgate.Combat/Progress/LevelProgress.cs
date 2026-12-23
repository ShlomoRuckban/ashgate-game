namespace Ashgate.Combat.Progress;

/// <summary>
/// One player's level and EXP. Starts at level 1 with no EXP. Adding EXP raises the level as many
/// times as it covers and keeps the remainder; at <see cref="LevelTuning.LevelCap"/> EXP stops counting.
/// </summary>
public sealed class LevelProgress
{
    private readonly LevelTuning _tuning;

    /// <param name="tuning">Level tuning; sanitized again here, so a bad curve falls back instead of throwing later.</param>
    /// <param name="level">Starting level, as for <see cref="SetLevel"/>.</param>
    /// <param name="exp">Starting EXP toward the next level, as for <see cref="SetLevel"/>.</param>
    public LevelProgress(LevelTuning tuning, int level = 1, long exp = 0)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _tuning = tuning.Sanitized(out _);
        SetLevel(level, exp);
    }

    public int Level { get; private set; } = 1;

    /// <summary>EXP gathered toward the next level (always 0 at the cap).</summary>
    public long Exp { get; private set; }

    public bool AtCap => Level >= LevelTuning.LevelCap;

    /// <summary>EXP the next level needs in total (0 at the cap).</summary>
    public int ExpToNext => AtCap ? 0 : _tuning.ExpToReach(Level + 1);

    /// <summary>Skill points the current level has earned, spent or not.</summary>
    public int SkillPointsEarned => _tuning.SkillPointsAt(Level);

    /// <summary>Max HP the current level adds to the player's base max HP.</summary>
    public int MaxHpBonus => _tuning.MaxHpBonusAt(Level);

    /// <summary>Max MP the current level adds to the player's base max MP.</summary>
    public int MaxMpBonus => _tuning.MaxMpBonusAt(Level);

    /// <summary>All EXP gathered from level 1 (what reaching the level took plus <see cref="Exp"/>); stops growing at the cap.</summary>
    public long TotalExp => _tuning.ExpToReachFromStart(Level) + Exp;

    /// <summary>The sanitized tuning this progress counts with.</summary>
    public LevelTuning Tuning => _tuning;

    /// <summary>
    /// Sets the level (clamped to 1 to <see cref="LevelTuning.LevelCap"/>) and the EXP toward the next one, for a trainer,
    /// the dev console or restoring saved progress. EXP that covers the next level (a lower curve than when it was saved)
    /// carries over as level-ups; negative EXP counts as 0.
    /// </summary>
    public void SetLevel(int level, long exp)
    {
        Level = Math.Clamp(level, 1, LevelTuning.LevelCap);
        Exp = 0;
        AddExp(exp);
    }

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
