using Ashgate.Combat.Items;

namespace Ashgate.Combat.Loot;

/// <summary>One thing a drop table can give: an item by id, its weight, and how many (materials only; gear and runes 1).</summary>
public sealed record DropEntry
{
    public string ItemId { get; init; } = "";

    /// <summary>Its share of each roll against the other entries and the table's nothing weight; 0 never drops.</summary>
    public int Weight { get; init; } = 1;

    public int MinCount { get; init; } = 1;

    public int MaxCount { get; init; } = 1;
}

/// <summary>One dropped item: what it is, its rarity and how many.</summary>
public readonly record struct LootDrop(string DefinitionId, Rarity Rarity, int Count);

/// <summary>
/// What an enemy kind (or a chest) drops: <see cref="Rolls"/> picks, each one entry or nothing by weight. A gear drop's
/// rarity is picked from <see cref="RarityWeights"/>, a rune's from <see cref="RuneRarityWeights"/> when the table has them;
/// a material keeps its definition's rarity. Chances are
/// placeholders, tuned at the playtest.
/// </summary>
public sealed record DropTable
{
    public const int MaxRolls = 100;

    /// <summary>Picks per <see cref="Roll"/>, 0 to <see cref="MaxRolls"/>.</summary>
    public int Rolls { get; init; } = 1;

    /// <summary>Each roll's weight for dropping nothing, against the entries' weights.</summary>
    public int NothingWeight { get; init; }

    public IReadOnlyList<DropEntry?> Entries { get; init; } = [];

    /// <summary>
    /// Weight of each rarity for gear and runes, entry i for <see cref="Rarity"/> i, lowest first; a missing entry is 0.
    /// The default (Common only, one weight per tier) lets a new, empty table roll to nothing without sanitizing.
    /// </summary>
    public IReadOnlyList<int> RarityWeights { get; init; } = CommonOnly();

    /// <summary>
    /// Runes' own rarity weights, entry i for <see cref="Rarity"/> i (a missing entry is 0), so Mythic runes can stay very rare
    /// while gear rolls from <see cref="RarityWeights"/>. Empty (the default), or no weight at all: runes use <see cref="RarityWeights"/>.
    /// </summary>
    public IReadOnlyList<int> RuneRarityWeights { get; init; } = [];

    /// <summary>True when no roll can drop anything (no rolls, or no entry with a weight).</summary>
    public bool DropsNothing => Rolls <= 0 || !(Entries ?? []).Any(e => e is { Weight: > 0 });

    /// <summary>
    /// A clean copy checked against <paramref name="catalog"/>, with one line per fix in <paramref name="problems"/>: weights
    /// below 0 become 0; entries naming unknown items are dropped; count ranges are ordered, at least 1 and at most the
    /// material's stack (gear and runes: 1); of two entries for one item the first with a weight is kept; rolls stay 0 to <see cref="MaxRolls"/> (0 rolls drops nothing, with a line); rarity weights get one entry per rarity
    /// (a short list with a line) and, when gear or runes can drop but no rarity has a weight, Common only; rune rarity weights,
    /// when given, the same, and with no weight they are emptied (runes then use the rarity weights, with a line when runes can drop). A table with no entry that has a weight drops
    /// nothing, with a line.
    /// </summary>
    public DropTable Sanitized(ItemCatalog catalog, string name, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var found = new List<string>();
        problems = found;
        void Add(string line) => found.Add($"{name} {line}");

        var rolls = Rolls;
        if (rolls < 0 || rolls > MaxRolls)
        {
            rolls = Math.Clamp(rolls, 0, MaxRolls);
            Add($"{nameof(Rolls)} {Rolls} must be 0 to {MaxRolls}; using {rolls}");
        }
        else if (rolls == 0) Add($"{nameof(Rolls)} 0: it never rolls, so it drops nothing");

        var nothing = NothingWeight;
        if (nothing < 0)
        {
            Add($"{nameof(NothingWeight)} {nothing} must be at least 0; using 0");
            nothing = 0;
        }

        var entries = new List<DropEntry?>();
        var rarityNeeded = false;
        var runeRarityNeeded = false;
        foreach (var raw in Entries ?? [])
        {
            if (raw is null)
            {
                Add("has an empty entry; dropped");
                continue;
            }
            if (!catalog.TryGet(raw.ItemId, out var item))
            {
                Add($"entry '{raw.ItemId}' names no known item; dropped");
                continue;
            }
            var earlier = entries.FindIndex(e => e!.ItemId == item.Id);
            if (earlier >= 0)
            {
                // A weightless first entry must not hide a weighted second one.
                if (entries[earlier]!.Weight == 0 && raw.Weight > 0)
                {
                    Add($"lists {item.Id} twice; the earlier entry has no weight and is dropped");
                    entries.RemoveAt(earlier);
                }
                else
                {
                    Add($"lists {item.Id} twice; the second entry is dropped");
                    continue;
                }
            }
            var weight = raw.Weight;
            if (weight < 0)
            {
                Add($"entry {item.Id} {nameof(DropEntry.Weight)} {weight} must be at least 0; using 0");
                weight = 0;
            }
            var stack = item.MaxStack ?? 1;
            int min = raw.MinCount, max = raw.MaxCount;
            if (min > max)
            {
                (min, max) = (max, min);
                Add($"entry {item.Id} count range {raw.MinCount} to {raw.MaxCount} is reversed; using {min} to {max}");
            }
            if (min < 1 || max > stack)
            {
                int fixedMin = Math.Clamp(min, 1, stack), fixedMax = Math.Clamp(max, 1, stack);
                Add(item.Kind == ItemKind.Material
                    ? $"entry {item.Id} count range {min} to {max} must be 1 to its stack of {stack}; using {fixedMin} to {fixedMax}"
                    : $"entry {item.Id} count range {min} to {max} must be 1 for {item.Kind}; using 1");
                (min, max) = (fixedMin, fixedMax);
            }
            if (weight > 0 && item.Kind != ItemKind.Material) rarityNeeded = true;
            if (weight > 0 && item.Kind == ItemKind.Rune) runeRarityNeeded = true;
            entries.Add(raw with { Weight = weight, MinCount = min, MaxCount = max });
        }

        int[] Weights(IReadOnlyList<int>? raw, string field)
        {
            var weights = new int[Rarities.Count];
            raw ??= [];
            if (raw.Count > Rarities.Count) Add($"{field} has {raw.Count} entries, one per rarity at most ({Rarities.Count}); the rest are dropped");
            else if (raw.Count > 0 && raw.Count < Rarities.Count)
                Add($"{field} has {raw.Count} entries, one per rarity ({Rarities.Count}); the missing ones are 0");
            for (var i = 0; i < weights.Length && i < raw.Count; i++)
            {
                if (raw[i] < 0) Add($"{field} {(Rarity)i} {raw[i]} must be at least 0; using 0");
                else weights[i] = raw[i];
            }
            return weights;
        }

        var rarityWeights = Weights(RarityWeights, nameof(RarityWeights));
        if (rarityNeeded && rarityWeights.All(w => w == 0))
        {
            Add($"{nameof(RarityWeights)} has no weight but gear or runes can drop; using {Rarity.Common} only");
            rarityWeights[(int)Rarity.Common] = 1;
        }
        int[] runeWeights = [];
        if (RuneRarityWeights is { Count: > 0 } rawRune)
        {
            runeWeights = Weights(rawRune, nameof(RuneRarityWeights));
            if (runeWeights.All(w => w == 0))
            {
                if (runeRarityNeeded) Add($"{nameof(RuneRarityWeights)} has no weight but runes can drop; runes use {nameof(RarityWeights)}");
                runeWeights = [];
            }
        }

        if (!entries.Any(e => e!.Weight > 0)) Add("has no entry with a weight, so it drops nothing");

        return this with { Rolls = rolls, NothingWeight = nothing, Entries = entries, RarityWeights = rarityWeights, RuneRarityWeights = runeWeights };
    }

    /// <summary>
    /// The drops of one use of this table. Throws when the table isn't sanitized (<see cref="Sanitized"/>), since its weights
    /// and ranges would be read wrong. Each roll draws the pick, then a gear or rune drop's rarity,
    /// or a material's count (also when its range is one value), in that order, so a seed always gives the same drops.
    /// </summary>
    public IReadOnlyList<LootDrop> Roll(LootRng rng, ItemCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(catalog);
        if (!LooksSanitized()) throw new InvalidOperationException("roll a drop table only after sanitizing it");
        var drops = new List<LootDrop>();
        if (DropsNothing) return drops;
        var weights = new int[Entries.Count + 1];
        weights[0] = NothingWeight;
        for (var i = 0; i < Entries.Count; i++) weights[i + 1] = Entries[i]?.Weight ?? 0;

        for (var roll = 0; roll < Rolls; roll++)
        {
            var pick = rng.PickWeighted(weights);
            if (pick <= 0) continue;
            var entry = Entries[pick - 1]!;
            if (!catalog.TryGet(entry.ItemId, out var item)) continue;
            if (item.Kind == ItemKind.Material)
            {
                var count = rng.Next(entry.MinCount, entry.MaxCount);
                drops.Add(new LootDrop(item.Id, item.Rarity, count));
            }
            else
            {
                var rarity = rng.PickWeighted(item.Kind == ItemKind.Rune && RuneRarityWeights.Count > 0 ? RuneRarityWeights : RarityWeights);
                drops.Add(new LootDrop(item.Id, rarity < 0 || rarity >= Rarities.Count ? Rarity.Common : (Rarity)rarity, 1));
            }
        }
        return drops;
    }

    private static int[] CommonOnly()
    {
        var weights = new int[Rarities.Count];
        weights[(int)Rarity.Common] = 1;
        return weights;
    }

    /// <summary>
    /// The shape <see cref="Roll"/> relies on: rolls and weights in range, one rarity weight per tier, and entries present
    /// with counts of at least 1 in order. Item ids, duplicates and stack sizes are only checked by <see cref="Sanitized"/>.
    /// </summary>
    private bool LooksSanitized() =>
        Rolls is >= 0 and <= MaxRolls && NothingWeight >= 0
        && RarityWeights is { } rarity && rarity.Count == Rarities.Count && rarity.All(w => w >= 0)
        && RuneRarityWeights is { } rune && (rune.Count == 0 || (rune.Count == Rarities.Count && rune.All(w => w >= 0) && rune.Any(w => w > 0)))
        && Entries is { } entries && entries.All(e => e is { Weight: >= 0, MinCount: >= 1 } && e.MinCount <= e.MaxCount);
}
