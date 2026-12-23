using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Items;
using Ashgate.Skills;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// One item definition as a text resource in <c>config/items/</c>: gear, materials and runes share this one format. Mirrors
/// <see cref="ItemData"/>, which holds the rules; <see cref="ItemData.TrySanitize"/> fixes or refuses bad values. A rune's
/// own fields (<see cref="RuneData"/>) sit in the Rune group.
/// </summary>
public partial class ItemFile : Resource
{
    private static readonly ItemData Defaults = new();

    /// <summary>Dot-separated lower case segments, for example <c>gear.worn_sword</c>; unique.</summary>
    [Export] public string Id { get; set; } = Defaults.Id;

    /// <summary>The name the player sees (placeholder text); empty: the id.</summary>
    [Export] public string DisplayName { get; set; } = "";

    [Export] public ItemKind Kind { get; set; } = Defaults.Kind;

    /// <summary>A material's own rarity; gear and runes get their rarity per item when they drop, so it stays Common here.</summary>
    [Export] public Rarity Rarity { get; set; } = Defaults.Rarity;

    /// <summary>Level needed to equip gear or place a rune; 1 for materials.</summary>
    [Export(PropertyHint.Range, "1,100,1")] public int RequiredLevel { get; set; } = Defaults.RequiredLevel;

    /// <summary>A material's stack size; 0: the default (<see cref="ItemData.DefaultMaxStack"/>). Gear and runes leave it at 0.</summary>
    [Export(PropertyHint.Range, "0,9999,1")] public int MaxStack { get; set; }

    /// <summary>Gear's equipment slot (one of the item tuning's slots); empty for materials and runes.</summary>
    [Export] public string Slot { get; set; } = "";

    /// <summary>Gear's stats per rarity, Common first; a missing entry keeps the rarity below's. Empty for materials and runes.</summary>
    [Export] public ItemStatsData?[] Stats { get; set; } = [];

    /// <summary>What each enhancement level adds to gear's stats, at every rarity (<see cref="ItemData.StatsPerLevel"/>); empty for materials and runes.</summary>
    [Export] public ItemStatsData? StatsPerLevel { get; set; }

    /// <summary>A rune's skill id (<see cref="RuneData.SkillId"/>); empty for gear and materials.</summary>
    [ExportGroup("Rune")]
    [Export] public string RuneSkillId { get; set; } = "";

    /// <summary>A rune's set id (<see cref="RuneData.SetId"/>), a <see cref="RuneSetFile.Id"/>.</summary>
    [Export] public string RuneSetId { get; set; } = "";

    /// <summary>A rune's skill damage, MP cost cut and cooldown cut per rarity, Common first (<see cref="RuneData.Stats"/>).</summary>
    [Export] public ItemStatsData?[] RuneStats { get; set; } = [];

    /// <summary>
    /// A rune's change to its skill's hits per rarity, Common first; only the Rare and Epic entries count, and a missing Epic
    /// entry keeps Rare's (<see cref="RuneData.Changes"/>). Of each modifier only the extra hits, the launch height, the pull-in
    /// and the hitbox scale count.
    /// </summary>
    [Export] public SkillModifierData?[] RuneChanges { get; set; } = [];

    /// <summary>A Mythic rune's variant of its skill (<see cref="RuneData.Variant"/>), a skill file outside <c>config/skills/</c>.</summary>
    [Export] public SkillFile? RuneVariant { get; set; }

    /// <summary>The item as engine-free data, not sanitized yet; a missing rune entry gets a line in <paramref name="problems"/>.</summary>
    public ItemData ToData(List<string> problems) => new()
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
        StatsPerLevel = StatsPerLevel?.ToStats() ?? ItemStats.None,
        Rune = HasRune ? ToRune(problems) : null,
    };

    // Rune fields on gear or a material still reach sanitizing, which drops them with a line.
    private bool HasRune => Kind == ItemKind.Rune || !string.IsNullOrEmpty(RuneSkillId) || !string.IsNullOrEmpty(RuneSetId)
        || RuneStats is { Length: > 0 } || RuneChanges is { Length: > 0 } || RuneVariant is not null;

    private RuneData ToRune(List<string> problems) => new()
    {
        SkillId = RuneSkillId ?? "",
        SetId = RuneSetId ?? "",
        Stats = (RuneStats ?? []).Select(s => s?.ToStats()).ToList(),
        Changes = (RuneChanges ?? []).Select((c, i) => c?.ToModifier(problems, $"{Id} rune {(i < Rarities.Count ? ((Rarity)i).ToString() : $"{i + 1} (past {Rarity.Mythic})")} change")).ToList(),
        Variant = RuneVariant?.ToData(problems),
    };
}
