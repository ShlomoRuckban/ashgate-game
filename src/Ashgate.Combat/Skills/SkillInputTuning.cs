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
