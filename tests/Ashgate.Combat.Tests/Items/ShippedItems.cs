using System.Text.RegularExpressions;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// The shipped item data read from the repo's text resources the way the game's resource classes map them (<c>ItemFile</c>,
/// <c>ItemStatsData</c>, <c>ItemTuningData</c>, <c>EnhancementData</c>, <c>DropTableData</c>, <c>DropEntryData</c>), with their
/// export defaults for fields a file leaves out. Item files are every <c>.tres</c> in <c>config/items/</c> whose main resource is
/// an <c>ItemFile</c>; enemy tables are the <c>Drops</c> of <c>config/enemies/*.tres</c>; chest tables are <c>config/loot/*.tres</c>.
/// </summary>
internal static partial class ShippedItems
{
    public const string ItemScript = "res://scripts/Items/ItemFile.cs";

    public const string TableScript = "res://scripts/Items/DropTableData.cs";

    /// <summary>The enhancement level the data checks give the shipped gear: the shipped max level, the strongest case.</summary>
    public static int CheckedGearLevel => Enhancement().MaxLevel;

    public static string ItemsDir => Path.Combine(ShippedSkills.ConfigDir, "items");

    public static string EnemiesDir => Path.Combine(ShippedSkills.ConfigDir, "enemies");

    public static string LootDir => Path.Combine(ShippedSkills.ConfigDir, "loot");

    /// <summary><c>config/item_tuning.tres</c> as the game reads it, not sanitized.</summary>
    public static ItemTuning Tuning()
    {
        var f = Tres.Read(Path.Combine(ShippedSkills.ConfigDir, "item_tuning.tres")).Main;
        var d = new ItemTuning();
        var slots = Tres.Strings(f, "EquipmentSlots");
        return new ItemTuning
        {
            EquipmentSlots = f.ContainsKey("EquipmentSlots") ? slots : d.EquipmentSlots,
            InventorySlots = Tres.Int(f, "InventorySlots", d.InventorySlots),
            GearPercentCap = Tres.Int(f, "GearPercentCap", d.GearPercentCap),
            RunePercentCap = Tres.Int(f, "RunePercentCap", d.RunePercentCap),
            GearMaxMpCapPercent = Tres.Int(f, "GearMaxMpCapPercent", d.GearMaxMpCapPercent),
            SetMaxMpCapPercent = Tres.Int(f, "SetMaxMpCapPercent", d.SetMaxMpCapPercent),
            RuneBoardSlots = Tres.Int(f, "RuneBoardSlots", d.RuneBoardSlots),
            WrathRollLowCapPercent = Tres.Int(f, "WrathRollLowCapPercent", d.WrathRollLowCapPercent),
            WrathRollHighCapPercent = Tres.Int(f, "WrathRollHighCapPercent", d.WrathRollHighCapPercent),
        };
    }

    /// <summary><c>config/enhancement.tres</c> as the game reads it, not sanitized.</summary>
    public static EnhancementTuning Enhancement()
    {
        var f = Tres.Read(Path.Combine(ShippedSkills.ConfigDir, "enhancement.tres")).Main;
        var d = new EnhancementTuning();
        return new EnhancementTuning
        {
            MaxLevel = Tres.Int(f, "MaxLevel", d.MaxLevel),
            MaterialId = Tres.Str(f, "MaterialId", d.MaterialId),
            ChancePercent = f.ContainsKey("ChancePercent") ? Tres.Ints(f, "ChancePercent") : d.ChancePercent,
            MaterialsPerAttempt = f.ContainsKey("MaterialsPerAttempt") ? Tres.Ints(f, "MaterialsPerAttempt") : d.MaterialsPerAttempt,
            LevelLossFromTarget = Tres.Int(f, "LevelLossFromTarget", d.LevelLossFromTarget),
        };
    }

    /// <summary>The item files of <paramref name="dir"/> (default <c>config/items/</c>) as data, not sanitized, in file name order.</summary>
    public static List<ItemData> LoadRaw(string? dir = null)
    {
        var items = new List<ItemData>();
        foreach (var path in Directory.GetFiles(dir ?? ItemsDir, "*.tres").Order(StringComparer.Ordinal))
        {
            var file = Tres.Read(path);
            if (file.MainScript != ItemScript) continue;
            var f = file.Main;
            var d = new ItemData();
            var maxStack = Tres.Int(f, "MaxStack", 0);
            var kind = (ItemKind)Tres.Int(f, "Kind", (int)d.Kind);
            var variant = file.ExtPath(f, "RuneVariant");
            // Mirrors ItemFile.HasRune and ItemFile.ToRune.
            var hasRune = kind == ItemKind.Rune || new[] { "RuneSkillId", "RuneSetId", "RuneStats", "RuneChanges", "RuneVariant" }.Any(f.ContainsKey);
            items.Add(new ItemData
            {
                Id = Tres.Str(f, "Id", d.Id),
                Name = Tres.Str(f, "DisplayName", ""),
                Kind = kind,
                Rarity = (Rarity)Tres.Int(f, "Rarity", (int)d.Rarity),
                RequiredLevel = Tres.Int(f, "RequiredLevel", d.RequiredLevel),
                MaxStack = maxStack == 0 ? null : maxStack,
                Slot = Tres.Str(f, "Slot", ""),
                Stats = Entries(file, f, "Stats").Select(s => s is null ? null : Tres.Fill(new ItemStats(), s)).ToList(),
                StatsPerLevel = Entries(file, f, "StatsPerLevel").SingleOrDefault() is { } perLevel ? Tres.Fill(new ItemStats(), perLevel) : ItemStats.None,
                Rune = !hasRune ? null : new RuneData
                {
                    SkillId = Tres.Str(f, "RuneSkillId", ""),
                    SetId = Tres.Str(f, "RuneSetId", ""),
                    Stats = Entries(file, f, "RuneStats").Select(s => s is null ? null : Tres.Fill(new ItemStats(), s)).ToList(),
                    Changes = Entries(file, f, "RuneChanges").Select(c => c is null ? null : ShippedSkills.ToModifier(file, c)).ToList(),
                    Variant = variant is null ? null : ShippedSkills.LoadFile(ShippedSkills.FromRes(variant), []),
                },
            });
        }
        return items;
    }

    public const string SetScript = "res://scripts/Items/RuneSetFile.cs";

    /// <summary>The rune set files of <c>config/items/</c> as data (mirrors <c>RuneSetFile.ToData</c>), not sanitized, in file name order.</summary>
    public static List<RuneSetData> LoadSetsRaw()
    {
        var sets = new List<RuneSetData>();
        foreach (var path in Directory.GetFiles(ItemsDir, "*.tres").Order(StringComparer.Ordinal))
        {
            var file = Tres.Read(path);
            if (file.MainScript != SetScript) continue;
            var f = file.Main;
            sets.Add(new RuneSetData
            {
                Id = Tres.Str(f, "Id", new RuneSetData().Id),
                Name = Tres.Str(f, "DisplayName", ""),
                Bonuses = Entries(file, f, "Bonuses").Select(s => s is null ? null : Tres.Fill(new ItemStats(), s)).ToList(),
            });
        }
        return sets;
    }

    /// <summary>The shipped rune sets, sanitized.</summary>
    public static RuneSetCatalog Sets() => new(LoadSetsRaw());

    /// <summary>The shipped runes checked against the shipped skills and sets, as the game's item library does.</summary>
    public static RuneSkills RuneSkills() => new(Catalog(), Sets(), ShippedSkills.Load(out _));

    /// <summary>Every shipped rune item, sanitized, in id order.</summary>
    public static List<ItemData> Runes() => Catalog().Items.Where(i => i.Kind == ItemKind.Rune).OrderBy(i => i.Id, StringComparer.Ordinal).ToList();

    /// <summary>The shipped catalog with the shipped tunings; its lines and the files' in <paramref name="problems"/>.</summary>
    public static ItemCatalog Catalog(out List<string> problems)
    {
        var catalog = new ItemCatalog(LoadRaw(), Tuning(), Enhancement());
        problems = [.. catalog.Problems];
        return catalog;
    }

    public static ItemCatalog Catalog() => Catalog(out _);

    /// <summary>Each enemy kind file's drop table by file name (no extension), not sanitized; null for a kind without one.</summary>
    public static SortedDictionary<string, DropTable?> EnemyTables()
    {
        var tables = new SortedDictionary<string, DropTable?>(StringComparer.Ordinal);
        foreach (var path in Directory.GetFiles(EnemiesDir, "*.tres"))
        {
            var file = Tres.Read(path);
            var drops = file.Refs(file.Main, "Drops").ToList();
            tables[Path.GetFileNameWithoutExtension(path)] = drops.Count == 0 ? null : ToTable(file, drops.Single());
        }
        return tables;
    }

    /// <summary>Each chest table in <c>config/loot/</c> by file name (no extension), not sanitized.</summary>
    public static SortedDictionary<string, DropTable> ChestTables()
    {
        var tables = new SortedDictionary<string, DropTable>(StringComparer.Ordinal);
        foreach (var path in Directory.GetFiles(LootDir, "*.tres"))
        {
            var file = Tres.Read(path);
            if (file.MainScript != TableScript) throw new InvalidOperationException($"{path} is not a drop table");
            tables[Path.GetFileNameWithoutExtension(path)] = ToTable(file, file.Main);
        }
        return tables;
    }

    /// <summary>Mirrors <c>DropTableData.ToTable</c>.</summary>
    private static DropTable ToTable(Tres file, Dictionary<string, string> f)
    {
        var d = new DropTable();
        var e = new DropEntry();
        return new DropTable
        {
            Rolls = Tres.Int(f, "Rolls", d.Rolls),
            NothingWeight = Tres.Int(f, "NothingWeight", d.NothingWeight),
            Entries = Entries(file, f, "Entries").Select(x => x is null ? null : new DropEntry
            {
                ItemId = Tres.Str(x, "ItemId", ""),
                Weight = Tres.Int(x, "Weight", e.Weight),
                MinCount = Tres.Int(x, "MinCount", e.MinCount),
                MaxCount = Tres.Int(x, "MaxCount", e.MaxCount),
            }).ToList(),
            RarityWeights = f.ContainsKey("RarityWeights") ? Tres.Ints(f, "RarityWeights") : d.RarityWeights,
            RuneRarityWeights = f.ContainsKey("RuneRarityWeights") ? Tres.Ints(f, "RuneRarityWeights") : d.RuneRarityWeights,
        };
    }

    /// <summary>A resource array field's entries in order, a <c>null</c> entry kept as null.</summary>
    private static IEnumerable<Dictionary<string, string>?> Entries(Tres file, Dictionary<string, string> f, string key) =>
        f.TryGetValue(key, out var list)
            ? ArrayEntry().Matches(list).Select(m => m.Groups[1].Success ? file.Sections[m.Groups[1].Value] : null)
            : [];

    [GeneratedRegex("SubResource\\(\"([^\"]+)\"\\)|\\bnull\\b")]
    private static partial Regex ArrayEntry();

    /// <summary>
    /// The strongest gear the shipped items allow, raw (not capped): for each equipment slot, the highest value of each stat over
    /// the slot's items at <paramref name="rarity"/> and enhancement <paramref name="level"/> (default <see cref="CheckedGearLevel"/>), summed over the slots. Never weaker
    /// than any set one player can wear (one item per slot), so a check that only gets harder as every stat grows holds for every
    /// set. MP sustain isn't one (a cooldown cut can shorten how long a pool lasts): it searches every mix (<c>MpSustainSearch</c>).
    /// </summary>
    public static ItemStats StrongestGearSum(ItemCatalog catalog, Rarity rarity = Rarity.Mythic, int? level = null)
    {
        var at = level ?? CheckedGearLevel;
        var sum = ItemStats.None;
        foreach (var slot in catalog.Tuning.EquipmentSlots)
        {
            var stats = catalog.Items.Where(i => i.Kind == ItemKind.Gear && i.Slot == slot)
                .Select(i => catalog.Enhancement.Scaled(i, rarity, at)).ToList();
            if (stats.Count == 0) continue;
            sum = sum.Plus(new ItemStats
            {
                MaxMp = stats.Max(s => s.MaxMp),
                SkillDamagePercent = stats.Max(s => s.SkillDamagePercent),
                SkillMpCostCutPercent = stats.Max(s => s.SkillMpCostCutPercent),
                SkillCooldownCutPercent = stats.Max(s => s.SkillCooldownCutPercent),
                WrathRollMinAdd = stats.Max(s => s.WrathRollMinAdd),
                WrathRollMaxAdd = stats.Max(s => s.WrathRollMaxAdd),
            });
        }
        return sum;
    }

    /// <summary>
    /// What the player takes from <see cref="StrongestGearSum"/> once the caps apply (<see cref="ItemTuning.Capped(ItemStats, RuneBoardEffects, int)"/>,
    /// no runes), with the shipped base MP pool.
    /// </summary>
    public static ItemTotals StrongestGear(Rarity rarity = Rarity.Mythic, int? level = null)
    {
        var catalog = Catalog();
        return catalog.Tuning.Capped(StrongestGearSum(catalog, rarity, level), RuneBoardEffects.None, ShippedSkills.Mp().MaxMp);
    }

    /// <summary>The snapshot effects of <see cref="StrongestGear"/>: what every skill use gets from it.</summary>
    public static IReadOnlyList<SkillEffect> StrongestGearEffects() => StrongestGear().SkillEffects;
}
