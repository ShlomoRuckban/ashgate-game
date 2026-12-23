using Ashgate.Combat.Attacks;

namespace Ashgate.Combat.Skills;

/// <summary>
/// A stretch of a skill's ticks over which the user moves <see cref="Distance"/> metres along its facing, spread evenly
/// over <see cref="Ticks"/>: forward when positive, backward when negative (a back step), without turning. It adds to the
/// frames' lunge, and like the lunge it stops at ledges.
/// </summary>
public sealed record SkillMove
{
    /// <summary>The skill's own ticks (from 0) the move covers.</summary>
    public TickWindow Ticks { get; init; } = TickWindow.None;

    /// <summary>Metres along the facing over the whole window; below 0 moves backward.</summary>
    public float Distance { get; init; }

    /// <summary>Metres covered on each tick of <see cref="Ticks"/>.</summary>
    public float PerTick => Ticks.IsEmpty ? 0f : Distance / (Ticks.End - Ticks.Start + 1);
}
