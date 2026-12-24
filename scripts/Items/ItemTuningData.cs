using Ashgate.Combat.Items;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// The item rules shared by every item as a text resource (<c>config/item_tuning.tres</c>): equipment slots, inventory and
/// rune board sizes, and the caps on what gear, runes and set bonuses add. Mirrors <see cref="ItemTuning"/>, which holds the
/// rules and the sanitizing.
/// </summary>
public partial class ItemTuningData : Resource
{
    private static readonly ItemTuning Defaults = new();

    [Export] public string[] EquipmentSlots { get; set; } = [.. Defaults.EquipmentSlots];

    [Export(PropertyHint.Range, "1,500,1")] public int InventorySlots { get; set; } = Defaults.InventorySlots;

    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int GearPercentCap { get; set; } = Defaults.GearPercentCap;

    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int RunePercentCap { get; set; } = Defaults.RunePercentCap;

    /// <summary>In percent of the base MP pool.</summary>
    [Export(PropertyHint.Range, "0,1000,1,suffix:%")] public int GearMaxMpCapPercent { get; set; } = Defaults.GearMaxMpCapPercent;

    /// <summary>In percent of the base MP pool.</summary>
    [Export(PropertyHint.Range, "0,1000,1,suffix:%")] public int SetMaxMpCapPercent { get; set; } = Defaults.SetMaxMpCapPercent;

    [Export(PropertyHint.Range, "1,100,1")] public int RuneBoardSlots { get; set; } = Defaults.RuneBoardSlots;

    /// <summary>In percent of the Wrath gauge.</summary>
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int WrathRollLowCapPercent { get; set; } = Defaults.WrathRollLowCapPercent;

    /// <summary>In percent of the Wrath gauge.</summary>
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int WrathRollHighCapPercent { get; set; } = Defaults.WrathRollHighCapPercent;

    /// <summary>Most unopened reward chests per player; never above the backend's <c>Items:MaxPendingChests</c> (200).</summary>
    [Export(PropertyHint.Range, "1,200,1")] public int MaxPendingChests { get; set; } = Defaults.MaxPendingChests;

    /// <summary>The values as they are in the file, not sanitized yet.</summary>
    public ItemTuning ToTuning() => new()
    {
        EquipmentSlots = [.. EquipmentSlots ?? []],
        InventorySlots = InventorySlots,
        GearPercentCap = GearPercentCap,
        RunePercentCap = RunePercentCap,
        GearMaxMpCapPercent = GearMaxMpCapPercent,
        SetMaxMpCapPercent = SetMaxMpCapPercent,
        RuneBoardSlots = RuneBoardSlots,
        WrathRollLowCapPercent = WrathRollLowCapPercent,
        WrathRollHighCapPercent = WrathRollHighCapPercent,
        MaxPendingChests = MaxPendingChests,
    };
}
