using Ashgate.Combat.Attacks;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Skills;

/// <summary>
/// How long skill input waits (design.md, Skills: "Short input buffer (~0.3 s)") and how long a long press is, in the
/// owner's gameplay ticks. <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record SkillInputTuning
{
    /// <summary>A sequence's last click and a skillbar key press count for a skill while at most this many ticks old.</summary>
    public int BufferTicks { get; init; } = 18;

    /// <summary>
    /// A long press: the button held on this many of the cut-short action's ticks, counted from its first tick (so the
    /// action's tick <c>LongPressTicks - 1</c> is the threshold tick). One tick fewer is a plain press.
    /// </summary>
    public int LongPressTicks { get; init; } = 18;

    public const int MaxBufferTicks = 120;

    // With 1 the threshold would fall on the action's tick 0, which the motor never checks.
    public const int MinLongPressTicks = 2;

    public const int MaxLongPressTicks = 120;

    /// <summary>
    /// <see cref="Sanitized"/>, then the long press checked against the actions it cuts short: its threshold tick
    /// (<see cref="LongPressTicks"/> - 1) must be one where a skill may cancel <paramref name="firstStep"/> (L1: inside
    /// its cancel window, with the <see cref="AttackCancels.Skill"/> flag) and inside <paramref name="dodge"/>
    /// (below its <see cref="DodgeTuning.TotalTicks"/>). Otherwise one line, and <see cref="LongPressTicks"/> goes back
    /// to its default; when the default fails too (or the value already was the default), a line says long presses
    /// can't cut what fails short.
    /// </summary>
    public SkillInputTuning Checked(AttackData firstStep, DodgeTuning dodge, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(firstStep);
        ArgumentNullException.ThrowIfNull(dodge);
        var tuning = Sanitized(out problems);
        var fails = LongPressFails(tuning.LongPressTicks, firstStep, dodge);
        if (fails == default) return tuning;
        var d = new SkillInputTuning();
        if (tuning.LongPressTicks == d.LongPressTicks)
        {
            problems.Add($"{LongPressLine(tuning.LongPressTicks, fails, firstStep, dodge)}: {CantCut(fails, firstStep)}");
            return tuning;
        }
        problems.Add($"{LongPressLine(tuning.LongPressTicks, fails, firstStep, dodge)}; using {d.LongPressTicks}");
        var defaultFails = LongPressFails(d.LongPressTicks, firstStep, dodge);
        if (defaultFails != default)
            problems.Add($"the default {LongPressLine(d.LongPressTicks, defaultFails, firstStep, dodge)} too: {CantCut(defaultFails, firstStep)}");
        return tuning with { LongPressTicks = d.LongPressTicks };
    }

    private static (bool Step, bool Dodge) LongPressFails(int longPressTicks, AttackData firstStep, DodgeTuning dodge)
    {
        var threshold = longPressTicks - 1;
        return (!firstStep.CanCancel(threshold, AttackCancels.Skill), threshold >= dodge.TotalTicks);
    }

    private static string LongPressLine(int longPressTicks, (bool Step, bool Dodge) fails, AttackData firstStep, DodgeTuning dodge)
    {
        var reasons = new List<string>();
        if (fails.Step)
            reasons.Add($"falls outside {firstStep.Id}'s {nameof(AttackCancels.Skill)} cancel window (ticks {firstStep.CancelWindow.Start} to {firstStep.CancelWindow.End})");
        if (fails.Dodge) reasons.Add($"is not below the dodge's {dodge.TotalTicks} ticks");
        return $"{nameof(LongPressTicks)} {longPressTicks}: its threshold tick {longPressTicks - 1} {string.Join(" and ", reasons)}";
    }

    private static string CantCut((bool Step, bool Dodge) fails, AttackData firstStep) =>
        $"long presses can't cut {(fails is { Step: true, Dodge: true } ? $"{firstStep.Id} or the dodge" : fails.Step ? firstStep.Id : "the dodge")} short with this data";

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public SkillInputTuning Sanitized(out List<string> problems)
    {
        var d = new SkillInputTuning();
        problems = [];
        var fixedUp = this;
        if (BufferTicks is < 1 or > MaxBufferTicks)
        {
            problems.Add($"{nameof(BufferTicks)} {BufferTicks} must be 1 to {MaxBufferTicks}; using {d.BufferTicks}");
            fixedUp = fixedUp with { BufferTicks = d.BufferTicks };
        }
        if (LongPressTicks is < MinLongPressTicks or > MaxLongPressTicks)
        {
            problems.Add($"{nameof(LongPressTicks)} {LongPressTicks} must be {MinLongPressTicks} to {MaxLongPressTicks}; using {d.LongPressTicks}");
            fixedUp = fixedUp with { LongPressTicks = d.LongPressTicks };
        }
        return fixedUp;
    }
}
