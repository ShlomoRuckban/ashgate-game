using System.Collections.ObjectModel;

namespace Ashgate.Combat.Progress;

/// <summary>
/// The level curve and the skill points levels give. The client loads it from a data file;
/// <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record LevelTuning
{
    /// <summary>The slice's level cap (design.md, Leveling).</summary>
    public const int LevelCap = 20;

    public const int MaxExpPerLevel = 1_000_000;

    public const int MaxSkillPointsPerLevel = 10;

    /// <summary>Most max HP one level may add.</summary>
    public const int MaxHpGainPerLevel = 10_000;

    /// <summary>Most max MP one level may add.</summary>
    public const int MaxMpGainPerLevel = 1_000;

    /// <summary>Default curve: 100 EXP for level 2, 50 more for each level after, 1000 for level 20 (estimate, unmeasured).</summary>
    public static readonly IReadOnlyList<int> DefaultExpPerLevel =
        new ReadOnlyCollection<int>([.. Enumerable.Range(2, LevelCap - 1).Select(level => 100 + 50 * (level - 2))]);

    /// <summary>Default max HP gain: 10 for every level from 2 on (estimate, unmeasured).</summary>
    public static readonly IReadOnlyList<int> DefaultMaxHpPerLevel = new ReadOnlyCollection<int>([.. Enumerable.Repeat(10, LevelCap - 1)]);

    /// <summary>Default max MP gain: 2 for every level from 2 on (estimate, unmeasured).</summary>
    public static readonly IReadOnlyList<int> DefaultMaxMpPerLevel = new ReadOnlyCollection<int>([.. Enumerable.Repeat(2, LevelCap - 1)]);

    /// <summary>
    /// EXP needed to go from each level to the next: the first entry takes level 1 to 2, the last 19 to 20.
    /// Exactly <see cref="LevelCap"/> - 1 entries, each above the one before.
    /// </summary>
    public IReadOnlyList<int> ExpPerLevel { get; init; } = DefaultExpPerLevel;

    /// <summary>
    /// Max HP each level adds, never damage (design.md, Leveling): the first entry is level 2's, the last level 20's.
    /// Exactly <see cref="LevelCap"/> - 1 entries, each 0 to <see cref="MaxHpGainPerLevel"/>.
    /// </summary>
    public IReadOnlyList<int> MaxHpPerLevel { get; init; } = DefaultMaxHpPerLevel;

    /// <summary>Max MP each level adds, as <see cref="MaxHpPerLevel"/>; each entry 0 to <see cref="MaxMpGainPerLevel"/>.</summary>
    public IReadOnlyList<int> MaxMpPerLevel { get; init; } = DefaultMaxMpPerLevel;

    /// <summary>Skill points each level from 2 on gives (default 1, so 19 at level 20).</summary>
    public int SkillPointsPerLevel { get; init; } = 1;

    /// <summary>EXP needed to go from <paramref name="level"/> - 1 to <paramref name="level"/> (2 to <see cref="LevelCap"/>).</summary>
    public int ExpToReach(int level)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(level, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, LevelCap);
        return ExpPerLevel[level - 2];
    }

    /// <summary>Skill points earned by reaching <paramref name="level"/>, clamped to 1 to <see cref="LevelCap"/>.</summary>
    public int SkillPointsAt(int level) => (Math.Clamp(level, 1, LevelCap) - 1) * SkillPointsPerLevel;

    /// <summary>Max HP levels 2 to <paramref name="level"/> (clamped to 1 to <see cref="LevelCap"/>) add together.</summary>
    public int MaxHpBonusAt(int level) => GainUpTo(MaxHpPerLevel, level);

    /// <summary>Max MP levels 2 to <paramref name="level"/> (clamped to 1 to <see cref="LevelCap"/>) add together.</summary>
    public int MaxMpBonusAt(int level) => GainUpTo(MaxMpPerLevel, level);

    /// <summary>EXP needed to go from level 1 to <paramref name="level"/> (clamped to 1 to <see cref="LevelCap"/>).</summary>
    public long ExpToReachFromStart(int level)
    {
        long total = 0;
        for (var l = 2; l <= Math.Clamp(level, 1, LevelCap); l++) total += ExpToReach(l);
        return total;
    }

    private static int GainUpTo(IReadOnlyList<int> gains, int level)
    {
        var total = 0;
        for (var i = 0; i < Math.Clamp(level, 1, LevelCap) - 1 && i < gains.Count; i++) total += gains[i];
        return total;
    }

    /// <summary>
    /// A copy where unusable values are back at their defaults, with one line per fix.
    /// A curve that is missing, has the wrong length, an entry outside 1 to <see cref="MaxExpPerLevel"/>,
    /// or doesn't rise strictly falls back as a whole; so does a max HP or MP gain list that is missing, has the wrong length or
    /// an entry out of range. Custom lists are copied, so later changes to the caller's lists don't reach them; with the
    /// default lists and nothing to fix, returns this instance.
    /// </summary>
    public LevelTuning Sanitized(out List<string> problems)
    {
        var found = new List<string>();

        var curve = ExpPerLevel;
        var curveProblem = CurveProblem(curve);
        if (curveProblem is not null)
        {
            found.Add($"{nameof(ExpPerLevel)}: {curveProblem}; using the default curve");
            curve = DefaultExpPerLevel;
        }

        var points = SkillPointsPerLevel;
        if (points < 1 || points > MaxSkillPointsPerLevel)
        {
            var fallback = new LevelTuning().SkillPointsPerLevel;
            found.Add($"{nameof(SkillPointsPerLevel)} {points} must be 1 to {MaxSkillPointsPerLevel}; using {fallback}");
            points = fallback;
        }

        var hp = Gains(MaxHpPerLevel, MaxHpGainPerLevel, DefaultMaxHpPerLevel, nameof(MaxHpPerLevel), found);
        var mp = Gains(MaxMpPerLevel, MaxMpGainPerLevel, DefaultMaxMpPerLevel, nameof(MaxMpPerLevel), found);

        problems = found;
        var defaults = ReferenceEquals(curve, DefaultExpPerLevel) && ReferenceEquals(hp, DefaultMaxHpPerLevel) && ReferenceEquals(mp, DefaultMaxMpPerLevel);
        if (found.Count == 0 && defaults) return this;
        return this with { ExpPerLevel = Copy(curve, DefaultExpPerLevel), SkillPointsPerLevel = points,
            MaxHpPerLevel = Copy(hp, DefaultMaxHpPerLevel), MaxMpPerLevel = Copy(mp, DefaultMaxMpPerLevel) };
    }

    private static IReadOnlyList<int> Copy(IReadOnlyList<int> list, IReadOnlyList<int> fallback) =>
        ReferenceEquals(list, fallback) ? list : new ReadOnlyCollection<int>([.. list]);

    private static IReadOnlyList<int> Gains(IReadOnlyList<int>? gains, int max, IReadOnlyList<int> fallback, string name, List<string> found)
    {
        string? problem = null;
        if (gains is null) problem = "missing";
        else if (gains.Count != LevelCap - 1) problem = $"has {gains.Count} entries, needs {LevelCap - 1} (levels 2 to {LevelCap})";
        else
            for (var i = 0; i < gains.Count && problem is null; i++)
                if (gains[i] < 0 || gains[i] > max) problem = $"level {i + 2} adds {gains[i]}, must be 0 to {max}";
        if (problem is null) return gains!;
        found.Add($"{name}: {problem}; using the default gains");
        return fallback;
    }

    private static string? CurveProblem(IReadOnlyList<int>? curve)
    {
        if (curve is null) return "missing";
        if (curve.Count != LevelCap - 1) return $"has {curve.Count} entries, needs {LevelCap - 1} (levels 2 to {LevelCap})";
        for (var i = 0; i < curve.Count; i++)
        {
            if (curve[i] < 1 || curve[i] > MaxExpPerLevel) return $"level {i + 2} needs {curve[i]}, must be 1 to {MaxExpPerLevel}";
            if (i > 0 && curve[i] <= curve[i - 1]) return $"level {i + 2} needs {curve[i]}, not more than level {i + 1}'s {curve[i - 1]}";
        }
        return null;
    }
}
