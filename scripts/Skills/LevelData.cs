using System.Linq;
using Ashgate.Combat.Progress;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// The level curve, skill points and the max HP and MP each level adds, as a text resource (<c>config/levels.tres</c>).
/// Mirrors <see cref="LevelTuning"/>, which holds the rules and the sanitizing. Each list has one entry per level from 2 to
/// 20, in order.
/// </summary>
public partial class LevelData : Resource
{
    private static readonly LevelTuning Defaults = new();

    /// <summary>EXP to go from each level to the next (level 2's first), each above the one before.</summary>
    [Export] public int[] ExpPerLevel { get; set; } = [.. Defaults.ExpPerLevel];

    [Export(PropertyHint.Range, "1,10,1")] public int SkillPointsPerLevel { get; set; } = Defaults.SkillPointsPerLevel;

    /// <summary>Max HP each level adds (level 2's first).</summary>
    [Export] public int[] MaxHpPerLevel { get; set; } = [.. Defaults.MaxHpPerLevel];

    /// <summary>Max MP each level adds (level 2's first).</summary>
    [Export] public int[] MaxMpPerLevel { get; set; } = [.. Defaults.MaxMpPerLevel];

    /// <summary>The values as they are in the file, not sanitized yet.</summary>
    public LevelTuning ToTuning() => new()
    {
        ExpPerLevel = ExpPerLevel?.ToArray()!,
        SkillPointsPerLevel = SkillPointsPerLevel,
        MaxHpPerLevel = MaxHpPerLevel?.ToArray()!,
        MaxMpPerLevel = MaxMpPerLevel?.ToArray()!,
    };
}
