namespace Ashgate.Combat.Skills;

/// <summary>
/// How long skill input waits (design.md, Skills: "Short input buffer (~0.3 s)"), in the owner's gameplay ticks.
/// <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record SkillInputTuning
{
    /// <summary>A sequence's last click and a skillbar key press count for a skill while at most this many ticks old.</summary>
    public int BufferTicks { get; init; } = 18;

    public const int MaxBufferTicks = 120;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public SkillInputTuning Sanitized(out List<string> problems)
    {
        var d = new SkillInputTuning();
        problems = [];
        if (BufferTicks is >= 1 and <= MaxBufferTicks) return this;
        problems.Add($"{nameof(BufferTicks)} {BufferTicks} must be 1 to {MaxBufferTicks}; using {d.BufferTicks}");
        return this with { BufferTicks = d.BufferTicks };
    }
}
