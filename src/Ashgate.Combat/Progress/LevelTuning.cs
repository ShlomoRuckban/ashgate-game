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

    /// <summary>Default curve: 100 EXP for level 2, 50 more for each level after, 1000 for level 20 (estimate, unmeasured).</summary>
    public static readonly IReadOnlyList<int> DefaultExpPerLevel =
        new ReadOnlyCollection<int>([.. Enumerable.Range(2, LevelCap - 1).Select(level => 100 + 50 * (level - 2))]);

    /// <summary>
    /// EXP needed to go from each level to the next: the first entry takes level 1 to 2, the last 19 to 20.
    /// Exactly <see cref="LevelCap"/> - 1 entries, each above the one before.
    /// </summary>
    public IReadOnlyList<int> ExpPerLevel { get; init; } = DefaultExpPerLevel;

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

    /// <summary>
    /// A copy where unusable values are back at their defaults, with one line per fix.
    /// A curve that is missing, has the wrong length, an entry outside 1 to <see cref="MaxExpPerLevel"/>,
    /// or doesn't rise strictly falls back as a whole. A custom curve is copied, so later changes to the caller's list
    /// don't reach it; with the default curve and nothing to fix, returns this instance.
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

        problems = found;
        if (found.Count == 0 && ReferenceEquals(curve, DefaultExpPerLevel)) return this;
        if (!ReferenceEquals(curve, DefaultExpPerLevel)) curve = new ReadOnlyCollection<int>([.. curve]);
        return this with { ExpPerLevel = curve, SkillPointsPerLevel = points };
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
