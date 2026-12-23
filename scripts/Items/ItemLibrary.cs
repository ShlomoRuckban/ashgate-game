using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Enemies;
using Ashgate.Skills;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// The item data the game loads once per session: every <see cref="ItemFile"/> in <c>config/items/</c> into an
/// <see cref="ItemCatalog"/> with the item tuning (<c>config/item_tuning.tres</c>) and the enhancement tuning
/// (<c>config/enhancement.tres</c>), every <see cref="RuneSetFile"/> there into a <see cref="RuneSetCatalog"/>, the runes checked
/// against the skills and sets (<see cref="RuneSkills"/>; Mythic variants live in <c>config/items/variants/</c>, outside the
/// listing), and every drop table checked against that catalog: each enemy kind's in
/// <c>config/enemies/</c> (<see cref="EnemyKindData.Drops"/>) and each dungeon chest table in <c>config/loot/</c> (as a chest table,
/// <see cref="RunChests.TrySanitizeTable"/>; read it with <see cref="Data.ChestTableOf"/>). A missing or
/// broken file falls back to the defaults, and every sanitizing line (a table naming an unknown item among them) goes to
/// <see cref="Data.Problems"/>, also pushed as a warning.
/// </summary>
public static class ItemLibrary
{
    public const string ItemsDir = "res://config/items";
    public const string TuningPath = "res://config/item_tuning.tres";
    public const string EnhancementPath = "res://config/enhancement.tres";
    public const string EnemiesDir = "res://config/enemies";
    public const string LootDir = "res://config/loot";

    /// <param name="Catalog">Every item, sanitized, with the item and enhancement tunings.</param>
    /// <param name="Sets">Every rune set (<see cref="RuneSetFile"/>), sanitized.</param>
    /// <param name="RuneSkills">What each rune does to its skill's hits, checked against the skills (<see cref="SkillCatalog"/>).</param>
    /// <param name="Problems">Every sanitizing line of the items, the sets, the rune check, the tunings and the tables.</param>
    public sealed record Data(ItemCatalog Catalog, RuneSetCatalog Sets, RuneSkills RuneSkills, IReadOnlyList<string> Problems)
    {
        /// <summary>Each Mythic variant's name and description from its skill file, by rune item id (placeholder text).</summary>
        public IReadOnlyDictionary<string, (string Name, string Description)> VariantTexts { get; init; } =
            new Dictionary<string, (string Name, string Description)>();

        // Keyed by the resource object: Godot hands every user of a loaded file the same instance.
        internal readonly Dictionary<DropTableData, DropTable> Tables = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The sanitized table of <paramref name="data"/>; a table not loaded with the library is sanitized now, its lines pushed as
        /// warnings. None: drops nothing. A chest table (<see cref="ChestTableOf"/>) comes back as that chest table, never sanitized
        /// as a plain one; a refused chest table drops nothing.
        /// </summary>
        public DropTable TableOf(DropTableData? data, string name)
        {
            if (data is null) return new DropTable();
            if (ChestTables.TryGetValue(data, out var chest)) return chest ?? new DropTable { Rolls = 0 };
            if (Tables.TryGetValue(data, out var table)) return table;
            table = data.ToTable().Sanitized(Catalog, name, out var problems);
            foreach (var line in problems) GD.PushWarning($"[items] {line}");
            Kept.Add(data);
            return Tables[data] = table;
        }

        /// <summary>The sanitized drop table of an enemy kind; a kind without one drops nothing.</summary>
        public DropTable DropsOf(EnemyKindData? kind) => TableOf(kind?.Drops, $"{KindName(kind)} drops");

        // Chest tables apart from the plain ones; null marks a refused one, so its lines are pushed once.
        internal readonly Dictionary<DropTableData, DropTable?> ChestTables = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// <paramref name="data"/> as a chest table (<see cref="RunChests.TrySanitizeTable"/>): the one checked at load, or checked
        /// now with its lines pushed as warnings. Null for none or a refused table (no entry with a weight): the dungeon then has no
        /// chest table, since <see cref="RunChests"/> takes only a chest table.
        /// </summary>
        public DropTable? ChestTableOf(DropTableData? data)
        {
            if (data is null) return null;
            if (ChestTables.TryGetValue(data, out var table)) return table;
            table = SanitizeChest(data, Catalog, ChestName(data), out var problems);
            foreach (var line in problems) GD.PushWarning($"[items] {line}");
            Kept.Add(data);
            return ChestTables[data] = table;
        }
    }

    private static Data? _current;

    // The loaded resources stay referenced for the session, so none is ever owned by a C# wrapper alone (see SceneCache).
    private static readonly List<Resource> Kept = [];

    /// <summary>The loaded data; loads it on first use.</summary>
    public static Data Current => _current ??= Load();

    private static Data Load()
    {
        var problems = new List<string>();
        var tuning = Read<ItemTuningData>(TuningPath, problems)?.ToTuning();
        var enhancement = Read<EnhancementData>(EnhancementPath, problems)?.ToTuning();

        var items = new List<ItemData>();
        var sets = new List<RuneSetData>();
        var variantTexts = new Dictionary<string, (string Name, string Description)>(System.StringComparer.Ordinal);
        var files = ListTres(ItemsDir);
        if (files.Count == 0) problems.Add($"no item files in {ItemsDir}");
        foreach (var file in files)
        {
            var resource = Load($"{ItemsDir}/{file}");
            if (resource is ItemFile item)
            {
                items.Add(item.ToData(problems));
                if (item.RuneVariant is { } variant && !string.IsNullOrEmpty(item.Id))
                    variantTexts[item.Id] = (variant.DisplayName ?? "", variant.Description ?? "");
            }
            else if (resource is RuneSetFile set) sets.Add(set.ToData());
            else problems.Add($"{ItemsDir}/{file} is not an item or rune set file; skipped");
        }
        var catalog = new ItemCatalog(items, tuning, enhancement);
        problems.AddRange(catalog.Problems);
        var setCatalog = new RuneSetCatalog(sets);
        problems.AddRange(setCatalog.Problems);
        var runeSkills = new RuneSkills(catalog, setCatalog, SkillCatalog.Current.Skills);
        problems.AddRange(runeSkills.Problems);
        var data = new Data(catalog, setCatalog, runeSkills, problems) { VariantTexts = variantTexts };

        void Check(DropTableData table, string name)
        {
            data.Tables[table] = table.ToTable().Sanitized(catalog, name, out var lines);
            problems.AddRange(lines);
        }

        foreach (var file in ListTres(EnemiesDir))
            if (Load($"{EnemiesDir}/{file}") is EnemyKindData { Drops: { } drops } kind) Check(drops, $"{KindName(kind)} drops");
        foreach (var file in ListTres(LootDir))
        {
            if (Load($"{LootDir}/{file}") is not DropTableData chest)
            {
                problems.Add($"{LootDir}/{file} is not a drop table; skipped");
                continue;
            }
            data.ChestTables[chest] = SanitizeChest(chest, catalog, $"{LootDir}/{file}", out var lines);
            problems.AddRange(lines);
        }

        foreach (var line in problems) GD.PushWarning($"[items] {line}");
        return data;
    }

    /// <summary>The chest table, or null for a refused one (no weighted entry); its line says why.</summary>
    private static DropTable? SanitizeChest(DropTableData data, ItemCatalog catalog, string name, out List<string> problems) =>
        RunChests.TrySanitizeTable(data.ToTable(), catalog, name, out var table, out problems) ? table : null;

    private static string ChestName(DropTableData data) => data.ResourcePath.Length > 0 ? data.ResourcePath : "(chest table built in code)";

    private static string KindName(EnemyKindData? kind) =>
        kind is null ? "(no kind)" : kind.ResourcePath.Length > 0 ? kind.ResourcePath.GetFile().GetBaseName() : "(kind built in code)";

    private static List<string> ListTres(string dir) =>
        ResourceLoader.ListDirectory(dir).Where(f => f.EndsWith(".tres")).Order().ToList();

    private static Resource? Load(string path)
    {
        var resource = ResourceLoader.Load(path);
        if (resource is not null) Kept.Add(resource);
        return resource;
    }

    private static T? Read<T>(string path, List<string> problems) where T : Resource
    {
        var resource = ResourceLoader.Exists(path) ? Load(path) : null;
        if (resource is T typed) return typed;
        problems.Add($"{path} is missing or not a {typeof(T).Name}; using the defaults");
        return null;
    }
}
