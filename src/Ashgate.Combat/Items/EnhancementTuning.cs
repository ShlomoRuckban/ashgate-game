namespace Ashgate.Combat.Items;

/// <summary>
/// Enhancement rules (design.md, Gear and loot: success falls at higher levels; a failure costs materials or a level but never
/// destroys the item). Levels +0 to <see cref="MaxLevel"/>; each attempt costs materials of <see cref="MaterialId"/> and
/// succeeds with the chance for its target level; a failure for a target level of <see cref="LevelLossFromTarget"/> or
/// higher also drops the item one level. Each level adds the item's own <see cref="ItemData.StatsPerLevel"/> to its stats. The defaults
/// are estimates, unmeasured; <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record EnhancementTuning
{
    /// <summary>Highest <see cref="MaxLevel"/> (the backend stores enhancement levels up to 20).</summary>
    public const int MaxMaxLevel = 20;

    /// <summary>Highest <see cref="LevelLossFromTarget"/> (anything above <see cref="MaxLevel"/> means a failure never costs a level).</summary>
    public const int MaxLevelLossFromTarget = 1000;

    /// <summary>Most materials one attempt may cost.</summary>
    public const int MaxMaterialsPerAttempt = ItemData.MaxStackLimit;

    public static readonly IReadOnlyList<int> DefaultChancePercent = [100, 92, 83, 75, 67, 58, 50, 42, 33, 25];

    /// <summary>Highest enhancement level.</summary>
    public int MaxLevel { get; init; } = 10;

    /// <summary>
    /// The one enhancement material's definition id (a material in the catalog; placeholder). Not checked against the catalog
    /// here, so catalogs without it stay valid: an attempt refuses it (<see cref="EnhanceRefusal.UnknownMaterial"/>), and
    /// shipped data checks it.
    /// </summary>
    public string MaterialId { get; init; } = "material.enhancement_stone";

    /// <summary>Success chance in percent per target level: entry 0 is for +1, the last for <see cref="MaxLevel"/>. Never rises.</summary>
    public IReadOnlyList<int> ChancePercent { get; init; } = DefaultChancePercent;

    /// <summary>
    /// Materials one attempt costs per target level, at least 1 each, like <see cref="ChancePercent"/>. A shorter list repeats
    /// its last entry for the levels after it without a line (one entry: the same cost at every level).
    /// </summary>
    public IReadOnlyList<int> MaterialsPerAttempt { get; init; } = [1];

    /// <summary>The target level from which a failed attempt also drops the item one level.</summary>
    public int LevelLossFromTarget { get; init; } = 6;

    /// <summary>The success chance, in percent, of an attempt from <paramref name="level"/> to the next level (0 at or above the max).</summary>
    public int ChanceFrom(int level) => level < 0 || level >= MaxLevel ? 0 : Entry(ChancePercent, level, 0);

    /// <summary>The materials an attempt from <paramref name="level"/> to the next level costs.</summary>
    public int MaterialsFrom(int level) => Math.Max(1, Entry(MaterialsPerAttempt, Math.Clamp(level, 0, Math.Max(0, MaxLevel - 1)), 1));

    /// <summary>True when a failed attempt from <paramref name="level"/> also drops the item a level.</summary>
    public bool FailureLosesLevelFrom(int level) => level + 1 >= LevelLossFromTarget;

    /// <summary>
    /// <paramref name="item"/>'s stats at <paramref name="rarity"/> and enhancement <paramref name="level"/> (kept to 0 to
    /// <see cref="MaxLevel"/>): its rarity's stats plus level times its <see cref="ItemData.StatsPerLevel"/>, inside the stats' ranges.
    /// </summary>
    public ItemStats Scaled(ItemData item, Rarity rarity, int level)
    {
        ArgumentNullException.ThrowIfNull(item);
        var stats = item.StatsAt(rarity);
        level = Math.Clamp(level, 0, Math.Max(0, MaxLevel));
        var perLevel = item.StatsPerLevel ?? ItemStats.None;
        return level == 0 || perLevel.IsNone ? stats : stats.Plus(perLevel.Times(level));
    }

    /// <summary>A copy where every invalid value is fixed, with one line per fix.</summary>
    public EnhancementTuning Sanitized(out List<string> problems)
    {
        var d = new EnhancementTuning();
        var found = new List<string>();

        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var maxLevel = Range(MaxLevel, 1, MaxMaxLevel, d.MaxLevel, nameof(MaxLevel));
        var materialId = MaterialId;
        if (!ItemData.IsValidDefinitionId(materialId))
        {
            found.Add($"{nameof(MaterialId)} '{materialId}' is not a valid item id; using '{d.MaterialId}'");
            materialId = d.MaterialId;
        }

        var chances = new List<int>();
        var rawChances = ChancePercent is { Count: > 0 } ? ChancePercent : null;
        if (rawChances is null)
        {
            found.Add($"{nameof(ChancePercent)} is empty; using the defaults");
            rawChances = d.ChancePercent;
        }
        for (var i = 0; i < rawChances.Count && i < maxLevel; i++)
        {
            var target = i + 1;
            var chance = rawChances[i];
            if (chance < 0 || chance > 100)
            {
                var clamped = Math.Clamp(chance, 0, 100);
                found.Add($"{nameof(ChancePercent)} for +{target} {chance} must be 0 to 100; using {clamped}");
                chance = clamped;
            }
            if (i > 0 && chance > chances[i - 1])
            {
                found.Add($"{nameof(ChancePercent)} for +{target} {chance} is above the one for +{target - 1}; using {chances[i - 1]}");
                chance = chances[i - 1];
            }
            chances.Add(chance);
        }
        Fit(chances, rawChances.Count, maxLevel, nameof(ChancePercent));

        var materials = new List<int>();
        var rawMaterials = MaterialsPerAttempt is { Count: > 0 } ? MaterialsPerAttempt : null;
        if (rawMaterials is null)
        {
            found.Add($"{nameof(MaterialsPerAttempt)} is empty; using 1");
            rawMaterials = [1];
        }
        for (var i = 0; i < rawMaterials.Count && i < maxLevel; i++)
            materials.Add(Range(rawMaterials[i], 1, MaxMaterialsPerAttempt, 1, $"{nameof(MaterialsPerAttempt)} for +{i + 1}"));
        // A shorter list repeats its last entry silently: one entry is the plain "same cost at every level" form.
        while (materials.Count < maxLevel) materials.Add(materials[^1]);
        if (rawMaterials.Count > maxLevel) found.Add($"{nameof(MaterialsPerAttempt)} has {rawMaterials.Count} entries for {maxLevel} levels; the rest are dropped");

        var result = new EnhancementTuning
        {
            MaxLevel = maxLevel,
            MaterialId = materialId,
            ChancePercent = chances,
            MaterialsPerAttempt = materials,
            LevelLossFromTarget = Range(LevelLossFromTarget, 1, MaxLevelLossFromTarget, d.LevelLossFromTarget, nameof(LevelLossFromTarget)),
        };
        problems = found;
        return found.Count == 0 && SameShape(result) ? this : result;

        void Fit(List<int> list, int rawCount, int levels, string name)
        {
            if (list.Count < levels)
            {
                found.Add($"{name} has {rawCount} entries for {levels} levels; the missing ones use the last ({list[^1]})");
                while (list.Count < levels) list.Add(list[^1]);
            }
            else if (rawCount > levels) found.Add($"{name} has {rawCount} entries for {levels} levels; the rest are dropped");
        }
    }

    private bool SameShape(EnhancementTuning clean) =>
        clean.MaxLevel == MaxLevel && clean.MaterialId == MaterialId && clean.LevelLossFromTarget == LevelLossFromTarget
        && clean.ChancePercent.SequenceEqual(ChancePercent) && clean.MaterialsPerAttempt.SequenceEqual(MaterialsPerAttempt);

    private static int Entry(IReadOnlyList<int>? list, int index, int fallback) =>
        list is { Count: > 0 } ? list[Math.Min(index, list.Count - 1)] : fallback;
}
