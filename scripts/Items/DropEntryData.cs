using Ashgate.Combat.Loot;
using Godot;

namespace Ashgate.Items;

/// <summary>One entry of a <see cref="DropTableData"/>. Mirrors <see cref="DropEntry"/>.</summary>
public partial class DropEntryData : Resource
{
    private static readonly DropEntry Defaults = new();

    /// <summary>An item id from <c>config/items/</c>.</summary>
    [Export] public string ItemId { get; set; } = "";

    [Export(PropertyHint.Range, "0,100000,1")] public int Weight { get; set; } = Defaults.Weight;

    /// <summary>How many of a material drop at least; gear always 1.</summary>
    [Export(PropertyHint.Range, "1,9999,1")] public int MinCount { get; set; } = Defaults.MinCount;

    [Export(PropertyHint.Range, "1,9999,1")] public int MaxCount { get; set; } = Defaults.MaxCount;

    public DropEntry ToEntry() => new() { ItemId = ItemId ?? "", Weight = Weight, MinCount = MinCount, MaxCount = MaxCount };
}
