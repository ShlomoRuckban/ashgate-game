using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Ashgate.Combat.Progress;

namespace Ashgate.Combat.Items;

/// <summary>
/// One item definition (design.md, Gear and loot). Owned items are <see cref="ItemInstance"/>s of it. Gear sits in one
/// equipment slot and has stats per rarity; materials stack and have no stats; runes don't stack and carry their rune
/// fields (<see cref="Rune"/>). No random stat rolls: an instance's stats come from its definition, rarity and enhancement
/// level only (<see cref="ItemInstance.Stats"/>).
/// </summary>
public sealed partial record ItemData
{
    public const int DefaultMaxStack = 99;

    public const int MaxStackLimit = 9999;

    /// <summary>Longest id (the backend stores definition ids of at most 64 characters).</summary>
    public const int MaxIdLength = 64;

    /// <summary>
    /// Lower case segments of letters, digits and underscores joined by dots (<c>gear.iron_sword</c>), at most
    /// <see cref="MaxIdLength"/> characters; unique.
    /// </summary>
    public string Id { get; init; } = "item";

    /// <summary>Placeholder name shown to the player; the id when empty.</summary>
    public string Name { get; init; } = "";

    public ItemKind Kind { get; init; } = ItemKind.Material;

    /// <summary>A material's own rarity (every stack of it has this one). Gear and runes get theirs per instance, when they drop, so theirs stays Common.</summary>
    public Rarity Rarity { get; init; } = Rarity.Common;

    /// <summary>Level needed to equip gear or place a rune, 1 to <see cref="LevelTuning.LevelCap"/>; always 1 for materials.</summary>
    public int RequiredLevel { get; init; } = 1;

    /// <summary>Most items in one stack: a material's, 1 to <see cref="MaxStackLimit"/> (null: <see cref="DefaultMaxStack"/>); gear and runes always 1.</summary>
    public int? MaxStack { get; init; }

    /// <summary>Gear's equipment slot, one of <see cref="ItemTuning.EquipmentSlots"/>; empty for materials and runes.</summary>
    public string Slot { get; init; } = "";

    /// <summary>
    /// Gear's stats per rarity: entry i is <see cref="Rarity"/> i's, lowest first. A missing or null entry keeps the rarity
    /// below's (Common: none). A rarity's stats never fall below the one below's. Empty for materials and runes.
    /// </summary>
    public IReadOnlyList<ItemStats?> Stats { get; init; } = [];

    /// <summary>
    /// What each enhancement level adds to gear's stats, the same at every rarity (<see cref="EnhancementTuning.Scaled"/>); none
    /// for materials and runes.
    /// </summary>
    public ItemStats StatsPerLevel { get; init; } = ItemStats.None;

    /// <summary>A rune's skill, set and effect per rarity; required for runes, null for gear and materials.</summary>
    public RuneData? Rune { get; init; }

    [GeneratedRegex(@"^[a-z0-9_]+(\.[a-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>A valid id (<see cref="IsValidId"/>) of at most <see cref="MaxIdLength"/> characters: what an item definition's id must be.</summary>
    public static bool IsValidDefinitionId(string? id) => id is { Length: <= MaxIdLength } && IsValidId(id);

    /// <summary>The stats of an instance of this item at <paramref name="rarity"/> (none for materials and runes); an unknown rarity reads as Common.</summary>
    public ItemStats StatsAt(Rarity rarity)
    {
        if (!Enum.IsDefined(rarity)) rarity = Rarity.Common;
        var stats = ItemStats.None;
        for (var r = 0; r <= (int)rarity && r < Stats.Count; r++)
            if (Stats[r] is { } row) stats = row;
        return stats;
    }

    /// <summary>
    /// A clean copy in <paramref name="item"/> (bad values back to their defaults, gear's stats filled in for every rarity),
    /// with one line per fix or refusal in <paramref name="problems"/>. False, and no item, for a shape that can't be fixed:
    /// a bad id or unknown kind, gear without a known slot or with stats that fall as the rarity rises, stats on a
    /// material or a rune, and a rune without rune data or with a bad skill or set id.
    /// </summary>
    public bool TrySanitize(ItemTuning? tuning, [NotNullWhen(true)] out ItemData? item, out List<string> problems)
    {
        tuning = (tuning ?? new ItemTuning()).Sanitized(out _);
        var d = new ItemData();
        var found = new List<string>();
        problems = found;
        item = null;
        if (!IsValidDefinitionId(Id))
        {
            found.Add($"item id '{Id}' must be dot-separated lower case segments (letters, digits, _) of at most {MaxIdLength} characters; refused");
            return false;
        }

        void Add(string line) => found.Add($"{Id} {line}");

        bool Refuse(string why)
        {
            Add($"{why}; refused");
            return false;
        }

        if (!Enum.IsDefined(Kind)) return Refuse($"{nameof(Kind)} {Kind} is unknown");

        var name = Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Id;
            Add($"{nameof(Name)} is empty; using '{name}'");
        }

        var level = RequiredLevel;
        if (Kind == ItemKind.Material && level != d.RequiredLevel)
        {
            level = d.RequiredLevel;
            Add($"{nameof(RequiredLevel)} {RequiredLevel} means nothing for a material; using {level}");
        }
        else if (level < 1 || level > LevelTuning.LevelCap)
        {
            level = d.RequiredLevel;
            Add($"{nameof(RequiredLevel)} {RequiredLevel} must be 1 to {LevelTuning.LevelCap}; using {level}");
        }

        var rarity = Rarity;
        if (!Enum.IsDefined(rarity))
        {
            rarity = d.Rarity;
            Add($"{nameof(Rarity)} {Rarity} is unknown; using {rarity}");
        }
        else if (Kind != ItemKind.Material && rarity != d.Rarity)
        {
            rarity = d.Rarity;
            Add($"{nameof(Rarity)} {Rarity} is only for materials ({Kind} gets its rarity per item); using {rarity}");
        }

        var stats = Stats ?? [];
        var perLevel = StatsPerLevel ?? ItemStats.None;
        var slot = Slot ?? "";
        int maxStack;
        if (Kind == ItemKind.Material)
        {
            maxStack = MaxStack ?? DefaultMaxStack;
            if (maxStack < 1 || maxStack > MaxStackLimit)
            {
                Add($"{nameof(MaxStack)} {maxStack} must be 1 to {MaxStackLimit}; using {DefaultMaxStack}");
                maxStack = DefaultMaxStack;
            }
        }
        else
        {
            maxStack = 1;
            if (MaxStack is { } stack && stack != 1) Add($"{nameof(MaxStack)} {stack} must be 1 for {Kind}; using 1");
        }

        if (Kind != ItemKind.Gear)
        {
            if (stats.Any(s => s is { IsNone: false })) return Refuse($"a {Kind} has no {nameof(Stats)} (only gear does)");
            if (!perLevel.IsNone) return Refuse($"a {Kind} has no {nameof(StatsPerLevel)} (only gear does)");
            stats = [];
            if (slot.Length > 0)
            {
                Add($"{nameof(Slot)} '{slot}' is only for gear; dropped");
                slot = "";
            }
        }
        else
        {
            if (!tuning.HasSlot(slot)) return Refuse($"gear {nameof(Slot)} '{slot}' must be one of {string.Join(", ", tuning.EquipmentSlots)}");
            if (stats.Count > Rarities.Count) Add($"{nameof(Stats)} has {stats.Count} entries, one per rarity at most ({Rarities.Count}); the rest are dropped");
            var filled = new List<ItemStats?>(Rarities.Count);
            var below = ItemStats.None;
            foreach (var r in Rarities.All)
            {
                var row = (int)r < stats.Count ? stats[(int)r] : null;
                var clean = row is null ? below : row.Sanitized($"{Id} {r} stats", found.Add);
                if (!clean.IsAtLeast(below)) return Refuse($"{r} stats are lower than {(Rarity)((int)r - 1)}'s (stats never fall as the rarity rises)");
                filled.Add(clean);
                below = clean;
            }
            stats = filled;
            if (filled.All(s => s!.IsNone)) Add($"gear has no {nameof(Stats)} at any rarity, so it changes nothing");
            perLevel = perLevel.Sanitized($"{Id} {nameof(StatsPerLevel)}", found.Add);
        }

        var rune = Rune;
        if (Kind == ItemKind.Rune)
        {
            if (rune is null) return Refuse($"a rune needs its {nameof(Rune)} data (skill, set and stats)");
            if (!rune.TrySanitize(Id, found.Add, out rune)) return false;
        }
        else if (rune is not null)
        {
            Add($"{nameof(Rune)} data is only for runes; dropped");
            rune = null;
        }

        item = this with
        {
            Name = name,
            RequiredLevel = level,
            Rarity = rarity,
            MaxStack = maxStack,
            Slot = slot,
            Stats = stats,
            StatsPerLevel = perLevel,
            Rune = rune,
        };
        return true;
    }
}
