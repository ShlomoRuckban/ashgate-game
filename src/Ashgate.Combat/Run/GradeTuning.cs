namespace Ashgate.Combat.Run;

/// <summary>A dungeon grade. The numeric value is the grade's score (D = 0 to S = 4).</summary>
public enum Grade
{
    D = 0,
    C = 1,
    B = 2,
    A = 3,
    S = 4,
}

/// <summary>The four graded categories of a run.</summary>
public enum GradeCategory
{
    /// <summary>World ticks from the run's start to its clear. Lower is better.</summary>
    ClearTime,

    /// <summary>The highest combo reached in the run. Higher is better.</summary>
    MaxCombo,

    /// <summary>Damage taken as a fraction of max HP (1.0 = one full bar). Lower is better.</summary>
    DamageTaken,

    /// <summary>Revives used in the run. Lower is better.</summary>
    RevivesUsed,
}

/// <summary>
/// The limits of one category: a value at or better than <see cref="S"/> grades S,
/// else at or better than <see cref="A"/> grades A, and so on down to <see cref="C"/>.
/// Anything worse than <see cref="C"/> is D. For a lower-is-better category "better"
/// means smaller (S &lt; A &lt; B &lt; C); for max combo it means larger (S &gt; A &gt; B &gt; C).
/// </summary>
public sealed record GradeLimits(double S, double A, double B, double C)
{
    /// <summary>The grade of <paramref name="value"/>; limits are inclusive.</summary>
    public Grade GradeOf(double value, bool higherIsBetter)
    {
        bool AtOrBetter(double limit) => higherIsBetter ? value >= limit : value <= limit;
        if (AtOrBetter(S)) return Grade.S;
        if (AtOrBetter(A)) return Grade.A;
        if (AtOrBetter(B)) return Grade.B;
        return AtOrBetter(C) ? Grade.C : Grade.D;
    }

    /// <summary>Why these limits are unusable, or null when they are fine.</summary>
    public string? Problem(bool higherIsBetter)
    {
        double[] limits = [S, A, B, C];
        if (limits.Any(l => !double.IsFinite(l) || l < 0)) return "every limit must be a finite number, 0 or more";
        for (var i = 1; i < limits.Length; i++)
        {
            var inOrder = higherIsBetter ? limits[i] < limits[i - 1] : limits[i] > limits[i - 1];
            if (!inOrder) return higherIsBetter ? "limits must fall strictly from S to C" : "limits must rise strictly from S to C";
        }
        return null;
    }
}

/// <summary>What an overall grade gives: an EXP multiplier and a reward chest count (shown only until M5.7 and M6.6).</summary>
public sealed record GradeReward(double ExpMultiplier, int Chests);

/// <summary>
/// Per-dungeon grade data: the limits of each category and the reward of each
/// overall grade. <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record GradeTuning
{
    /// <summary>Clear time in world ticks (60 per second): S within 5 minutes, A 7, B 10, C 15.</summary>
    public GradeLimits ClearTimeTicks { get; init; } = new(18_000, 25_200, 36_000, 54_000);

    public GradeLimits MaxCombo { get; init; } = new(60, 40, 25, 10);

    /// <summary>Damage taken as a fraction of max HP.</summary>
    public GradeLimits DamageTaken { get; init; } = new(0.5, 1.0, 2.0, 3.0);

    public GradeLimits RevivesUsed { get; init; } = new(0, 1, 2, 3);

    public GradeReward RewardS { get; init; } = new(1.5, 4);
    public GradeReward RewardA { get; init; } = new(1.25, 3);
    public GradeReward RewardB { get; init; } = new(1.0, 2);
    public GradeReward RewardC { get; init; } = new(0.9, 1);
    public GradeReward RewardD { get; init; } = new(0.75, 1);

    public static bool HigherIsBetter(GradeCategory category) => category == GradeCategory.MaxCombo;

    public GradeLimits LimitsFor(GradeCategory category) => category switch
    {
        GradeCategory.ClearTime => ClearTimeTicks,
        GradeCategory.MaxCombo => MaxCombo,
        GradeCategory.DamageTaken => DamageTaken,
        GradeCategory.RevivesUsed => RevivesUsed,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null),
    };

    public GradeReward RewardFor(Grade grade) => grade switch
    {
        Grade.S => RewardS,
        Grade.A => RewardA,
        Grade.B => RewardB,
        Grade.C => RewardC,
        Grade.D => RewardD,
        _ => throw new ArgumentOutOfRangeException(nameof(grade), grade, null),
    };

    /// <summary>
    /// A copy where unusable values are back at their defaults, with one line per fix.
    /// A category whose limits are out of order, negative or not finite falls back as a whole.
    /// </summary>
    public GradeTuning Sanitized(out List<string> problems)
    {
        var d = new GradeTuning();
        var found = new List<string>();

        GradeLimits Limits(GradeLimits? value, GradeCategory category, string name)
        {
            var fallback = d.LimitsFor(category);
            if (value is null)
            {
                found.Add($"{name} is missing; using {Show(fallback)}");
                return fallback;
            }
            var problem = value.Problem(HigherIsBetter(category));
            if (problem is null) return value;
            found.Add($"{name} {Show(value)}: {problem}; using {Show(fallback)}");
            return fallback;
        }

        GradeReward Reward(GradeReward? value, Grade grade, string name)
        {
            var fallback = d.RewardFor(grade);
            if (value is null)
            {
                found.Add($"{name} is missing; using {fallback}");
                return fallback;
            }
            var multiplier = value.ExpMultiplier;
            if (!double.IsFinite(multiplier) || multiplier < 0)
            {
                found.Add($"{name}.{nameof(GradeReward.ExpMultiplier)} {multiplier} must be a finite number, 0 or more; using {fallback.ExpMultiplier}");
                multiplier = fallback.ExpMultiplier;
            }
            var chests = value.Chests;
            if (chests < 0)
            {
                found.Add($"{name}.{nameof(GradeReward.Chests)} {chests} must be 0 or more; using {fallback.Chests}");
                chests = fallback.Chests;
            }
            return new GradeReward(multiplier, chests);
        }

        var result = new GradeTuning
        {
            ClearTimeTicks = Limits(ClearTimeTicks, GradeCategory.ClearTime, nameof(ClearTimeTicks)),
            MaxCombo = Limits(MaxCombo, GradeCategory.MaxCombo, nameof(MaxCombo)),
            DamageTaken = Limits(DamageTaken, GradeCategory.DamageTaken, nameof(DamageTaken)),
            RevivesUsed = Limits(RevivesUsed, GradeCategory.RevivesUsed, nameof(RevivesUsed)),
            RewardS = Reward(RewardS, Grade.S, nameof(RewardS)),
            RewardA = Reward(RewardA, Grade.A, nameof(RewardA)),
            RewardB = Reward(RewardB, Grade.B, nameof(RewardB)),
            RewardC = Reward(RewardC, Grade.C, nameof(RewardC)),
            RewardD = Reward(RewardD, Grade.D, nameof(RewardD)),
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }

    private static string Show(GradeLimits l) => $"(S {l.S}, A {l.A}, B {l.B}, C {l.C})";
}
