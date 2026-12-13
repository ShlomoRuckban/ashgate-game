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
    /// to its default; if the default fails too, a second line says long presses can't cut those actions short.
    /// </summary>
    public SkillInputTuning Checked(AttackData firstStep, DodgeTuning dodge, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(firstStep);
        ArgumentNullException.ThrowIfNull(dodge);
        var tuning = Sanitized(out problems);
        if (LongPressProblem(tuning.LongPressTicks, firstStep, dodge) is not { } why) return tuning;
        var d = new SkillInputTuning();
        problems.Add($"{nameof(LongPressTicks)} {tuning.LongPressTicks}: its threshold tick {tuning.LongPressTicks - 1} {why}; using {d.LongPressTicks}");
        if (d.LongPressTicks != tuning.LongPressTicks && LongPressProblem(d.LongPressTicks, firstStep, dodge) is { } defaultWhy)
            problems.Add($"the default {nameof(LongPressTicks)} {d.LongPressTicks} fails too (its threshold tick {d.LongPressTicks - 1} {defaultWhy}): long presses can't cut {firstStep.Id} or the dodge short with this data");
        return tuning with { LongPressTicks = d.LongPressTicks };
    }

    private static string? LongPressProblem(int longPressTicks, AttackData firstStep, DodgeTuning dodge)
    {
        var threshold = longPressTicks - 1;
        if (!firstStep.CanCancel(threshold, AttackCancels.Skill))
            return $"falls outside {firstStep.Id}'s {nameof(AttackCancels.Skill)} cancel window (ticks {firstStep.CancelWindow.Start} to {firstStep.CancelWindow.End})";
        return threshold < dodge.TotalTicks ? null : $"is not below the dodge's {dodge.TotalTicks} ticks";
    }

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
