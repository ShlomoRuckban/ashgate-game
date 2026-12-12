namespace Ashgate.Combat.Run;

/// <summary>The values one player is graded on.</summary>
public readonly record struct GradeInput(long ClearTimeTicks, int MaxCombo, double DamageTaken, int RevivesUsed);

/// <summary>One player's grades: each category, the overall grade and its reward.</summary>
public sealed record GradeReport(
    GradeInput Values,
    Grade ClearTime,
    Grade MaxCombo,
    Grade DamageTaken,
    Grade RevivesUsed,
    Grade Overall,
    GradeReward Reward)
{
    public Grade For(GradeCategory category) => category switch
    {
        GradeCategory.ClearTime => ClearTime,
        GradeCategory.MaxCombo => MaxCombo,
        GradeCategory.DamageTaken => DamageTaken,
        GradeCategory.RevivesUsed => RevivesUsed,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null),
    };
}

/// <summary>Turns a player's run values into grades with a dungeon's <see cref="GradeTuning"/>.</summary>
public static class GradeRules
{
    /// <summary>The grade of one category's value.</summary>
    public static Grade CategoryGrade(GradeTuning tuning, GradeCategory category, double value) =>
        tuning.LimitsFor(category).GradeOf(value, GradeTuning.HigherIsBetter(category));

    /// <summary>
    /// The mean of the four category scores (S = 4 to D = 0), rounded to the
    /// nearest grade; a mean exactly halfway between two grades rounds down.
    /// </summary>
    public static Grade Overall(Grade clearTime, Grade maxCombo, Grade damageTaken, Grade revivesUsed)
    {
        var sum = (int)clearTime + (int)maxCombo + (int)damageTaken + (int)revivesUsed;
        // sum / 4 rounded half down: a remainder of 3 (x.75) goes up, 1 and 2 (x.25, x.5) go down.
        return (Grade)((sum + 1) / 4);
    }

    public static GradeReport Report(GradeTuning tuning, GradeInput values)
    {
        var clearTime = CategoryGrade(tuning, GradeCategory.ClearTime, values.ClearTimeTicks);
        var maxCombo = CategoryGrade(tuning, GradeCategory.MaxCombo, values.MaxCombo);
        var damageTaken = CategoryGrade(tuning, GradeCategory.DamageTaken, values.DamageTaken);
        var revivesUsed = CategoryGrade(tuning, GradeCategory.RevivesUsed, values.RevivesUsed);
        var overall = Overall(clearTime, maxCombo, damageTaken, revivesUsed);
        return new GradeReport(values, clearTime, maxCombo, damageTaken, revivesUsed, overall, tuning.RewardFor(overall));
    }
}
