using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Items;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// One item definition as a text resource in <c>config/items/</c>: gear and materials share this one format (runes join it
/// later). Mirrors <see cref="ItemData"/>, which holds the rules; <see cref="ItemData.TrySanitize"/> fixes or refuses bad values.
/// </summary>
public partial class ItemFile : Resource
{
    private static readonly ItemData Defaults = new();

    /// <summary>Dot-separated lower case segments, for example <c>gear.worn_sword</c>; unique.</summary>
    [Export] public string Id { get; set; } = Defaults.Id;

    /// <summary>The name the player sees (placeholder text); empty: the id.</summary>
    [Export] public string DisplayName { get; set; } = "";

    [Export] public ItemKind Kind { get; set; } = Defaults.Kind;

    /// <summary>A material's own rarity; gear gets its rarity per item when it drops, so it stays Common here.</summary>
    [Export] public Rarity Rarity { get; set; } = Defaults.Rarity;

    /// <summary>Level needed to equip gear; 1 for materials.</summary>
    [Export(PropertyHint.Range, "1,100,1")] public int RequiredLevel { get; set; } = Defaults.RequiredLevel;

    /// <summary>A material's stack size; 0: the default (<see cref="ItemData.DefaultMaxStack"/>). Gear leaves it at 0.</summary>
    [Export(PropertyHint.Range, "0,9999,1")] public int MaxStack { get; set; }

    /// <summary>Gear's equipment slot (one of the item tuning's slots); empty for materials.</summary>
    [Export] public string Slot { get; set; } = "";

    /// <summary>Gear's stats per rarity, Common first; a missing entry keeps the rarity below's. Empty for materials.</summary>
    [Export] public ItemStatsData?[] Stats { get; set; } = [];

    /// <summary>The item as engine-free data, not sanitized yet.</summary>
    public ItemData ToData() => new()
    {
        Id = Id ?? "",
        Name = DisplayName ?? "",
        Kind = Kind,
        Rarity = Rarity,
        RequiredLevel = RequiredLevel,
        // 0 means "the default"; any other value goes to sanitizing as it is.
        MaxStack = MaxStack == 0 ? null : MaxStack,
        Slot = Slot ?? "",
        Stats = (Stats ?? []).Select(s => s?.ToStats()).ToList(),
    };
}
