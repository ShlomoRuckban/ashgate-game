using Ashgate.Combat.Items;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// The enhancement rules as a text resource (<c>config/enhancement.tres</c>). Mirrors <see cref="EnhancementTuning"/>, which
/// holds the rules and the sanitizing.
/// </summary>
public partial class EnhancementData : Resource
{
    private static readonly EnhancementTuning Defaults = new();

    [Export(PropertyHint.Range, "1,50,1")] public int MaxLevel { get; set; } = Defaults.MaxLevel;

    /// <summary>The one enhancement material's item id; it must be a material in <c>config/items/</c>.</summary>
    [Export] public string MaterialId { get; set; } = Defaults.MaterialId;

    /// <summary>Success chance in percent per target level: entry 0 is for +1. Never rises.</summary>
    [Export] public int[] ChancePercent { get; set; } = [.. Defaults.ChancePercent];

    /// <summary>Materials one attempt costs per target level; a shorter list repeats its last entry.</summary>
    [Export] public int[] MaterialsPerAttempt { get; set; } = [.. Defaults.MaterialsPerAttempt];

    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int StatPercentPerLevel { get; set; } = Defaults.StatPercentPerLevel;

    /// <summary>The target level from which a failed attempt also drops the item one level; above the max level: never.</summary>
    [Export(PropertyHint.Range, "1,1000,1")] public int LevelLossFromTarget { get; set; } = Defaults.LevelLossFromTarget;

    /// <summary>The values as they are in the file, not sanitized yet.</summary>
    public EnhancementTuning ToTuning() => new()
    {
        MaxLevel = MaxLevel,
        MaterialId = MaterialId ?? "",
        ChancePercent = [.. ChancePercent ?? []],
        MaterialsPerAttempt = [.. MaterialsPerAttempt ?? []],
        StatPercentPerLevel = StatPercentPerLevel,
        LevelLossFromTarget = LevelLossFromTarget,
    };
}
