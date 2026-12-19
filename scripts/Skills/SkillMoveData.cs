using Ashgate.Combat.Attacks;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// One stretch of a skill's movement as a text resource (a sub-resource of <see cref="SkillFile"/>). Mirrors
/// <see cref="SkillMove"/>: ticks count from the skill's first tick (0), the distance is along the facing, below 0 backward.
/// </summary>
public partial class SkillMoveData : Resource
{
    [Export(PropertyHint.Range, "0,600,1,suffix:tick")] public int TicksStart { get; set; }

    /// <summary>Last tick of the move (below the start: none).</summary>
    [Export(PropertyHint.Range, "-1,600,1,suffix:tick")] public int TicksEnd { get; set; } = -1;

    /// <summary>Metres along the facing over the whole window; below 0 moves backward.</summary>
    [Export(PropertyHint.Range, "-5,5,0.05,suffix:m")] public float Distance { get; set; }

    public SkillMove ToMove() => new() { Ticks = new TickWindow(TicksStart, TicksEnd), Distance = Distance };
}
