using System.Linq;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Items;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The game loads the shipped item data with its own resource classes (<see cref="ItemLibrary"/>): every item, the tunings and
/// every drop table load without a sanitizing line; the runes and sets load, pass the rune check and a Mythic rune has its
/// variant; every equipment slot has gear; the enhancement material is a material; each enemy kind's table and the dungeon's
/// chest table (<see cref="ItemLibrary.Data.ChestTableOf"/>) are the checked ones, and rolling them gives only known items; the
/// boss, mid-boss and chest tables load the rune rarity weights their files hold; a chest table built in code is checked as a chest table,
/// and a missing or refused one gives none.
/// </summary>
public sealed class ItemDataLoadedScenario : Scenario
{
    private static readonly string[] Kinds = ["grunt", "ranged", "heavy", "midboss", "boss"];

    public override string Name => "item_data_loaded";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s) => s
        .Check(1, "the item data loaded without a sanitizing line", ctx =>
        {
            var data = ItemLibrary.Current;
            ctx.Log($"{data.Catalog.Items.Count} items, problems: [{string.Join("; ", data.Problems)}]");
            return data.Problems.Count == 0 && data.Catalog.Items.Count >= 7;
        })
        .Check(1, "the runes and rune sets loaded, every rune passed the rune check and a Mythic rune resolves to its variant", ctx =>
        {
            var data = ItemLibrary.Current;
            var runes = data.Catalog.Items.Where(i => i.Kind == ItemKind.Rune).ToList();
            var variants = runes.Where(r => data.RuneSkills.SkillAt(r.Id, Rarity.Mythic) is { Rune: { Change: null } }).Select(r => r.Id).ToList();
            ctx.Log($"{runes.Count} runes, {data.Sets.Sets.Count} sets, Mythic variants [{string.Join(", ", variants)}], rune check [{string.Join("; ", data.RuneSkills.Problems)}]");
            return runes.Count > 0 && data.Sets.Sets.Count > 0 && data.RuneSkills.Problems.Count == 0 && variants.Count > 0
                && runes.All(r => data.Sets.TryGet(r.Rune!.SetId, out _) && data.RuneSkills.SkillAt(r.Id, Rarity.Rare) is not null);
        })
        .Check(1, "every equipment slot has gear and the enhancement material is a material", _ =>
        {
            var catalog = ItemLibrary.Current.Catalog;
            return catalog.Tuning.EquipmentSlots.All(slot => catalog.Items.Any(i => i.Kind == ItemKind.Gear && i.Slot == slot))
                && catalog.TryGet(catalog.Enhancement.MaterialId, out var material) && material.Kind == ItemKind.Material;
        })
        .Check(1, "each enemy kind's table is the checked one and drops something", ctx =>
        {
            var data = ItemLibrary.Current;
            foreach (var kind in Kinds)
            {
                var resource = GD.Load<EnemyKindData>($"{ItemLibrary.EnemiesDir}/{kind}.tres");
                var table = data.DropsOf(resource);
                ctx.Log($"{kind}: {table.Rolls} rolls, {table.Entries.Count} entries, same table twice {ReferenceEquals(table, data.DropsOf(resource))}");
                if (table.DropsNothing || !ReferenceEquals(table, data.DropsOf(resource))) return false;
            }
            return true;
        })
        .Check(1, "the dungeon's chest table is set and checked, and rolls give only known items", ctx =>
        {
            var data = ItemLibrary.Current;
            if (ctx.Scene is not DungeonRun { ChestTable: { } chestData }) return false;
            if (data.ChestTableOf(chestData) is not { } chest) return false;
            // The same object twice, also through TableOf, which never checks a chest table as a plain one.
            if (!ReferenceEquals(chest, data.ChestTableOf(chestData)) || !ReferenceEquals(chest, data.TableOf(chestData, "chest")) || chest.NothingWeight != 0)
                return false;
            var boss = data.DropsOf(GD.Load<EnemyKindData>($"{ItemLibrary.EnemiesDir}/boss.tres"));
            var rng = new LootRng(1);
            var drops = Enumerable.Range(0, 50).SelectMany(_ => chest.Roll(rng, data.Catalog).Concat(boss.Roll(rng, data.Catalog))).ToList();
            ctx.Log($"chest {chest.Rolls} rolls; 50 chest and boss rolls gave {drops.Count} drops of {drops.Select(d => d.DefinitionId).Distinct().Count()} items");
            return !chest.DropsNothing && drops.Count > 0 && drops.All(d => data.Catalog.TryGet(d.DefinitionId, out _));
        })
        .Check(1, "the boss, mid-boss and chest tables load the rune rarity weights their files hold, with Mythic above 0 and at most 1%", ctx =>
        {
            var data = ItemLibrary.Current;
            if (ctx.Scene is not DungeonRun { ChestTable: { } chestData } || data.ChestTableOf(chestData) is not { } chest) return false;
            var boss = GD.Load<EnemyKindData>($"{ItemLibrary.EnemiesDir}/boss.tres");
            var midboss = GD.Load<EnemyKindData>($"{ItemLibrary.EnemiesDir}/midboss.tres");
            var tables = new[] { ("boss", data.DropsOf(boss), boss.Drops), ("midboss", data.DropsOf(midboss), midboss.Drops), ("dungeon_chests", chest, chestData) };
            var ok = true;
            foreach (var (name, table, raw) in tables)
            {
                var weights = table.RuneRarityWeights;
                // What the loader should give: the file's own values, sanitized like the rest of the loaded table.
                var expected = (table with { RuneRarityWeights = [.. raw?.RuneRarityWeights ?? []] }).Sanitized(data.Catalog, name, out _).RuneRarityWeights;
                var mythic = weights.Count == Rarities.Count ? weights[(int)Rarity.Mythic] : 0;
                var share = weights.Count == Rarities.Count ? (double)mythic / weights.Sum() : 0;
                ctx.Log($"{name}: rune rarity weights loaded [{string.Join(", ", weights)}], from the file [{string.Join(", ", expected)}], Mythic share {share:P1}");
                ok &= weights.SequenceEqual(expected) && weights.Count == Rarities.Count && mythic > 0 && share <= 0.01;
            }
            return ok;
        })
        .Check(1, "a chest table built in code is checked as a chest table: no nothing weight, at least one roll; missing or refused: none", ctx =>
        {
            var raw = new DropTableData
            {
                Rolls = 0,
                NothingWeight = 5,
                Entries = [new DropEntryData { ItemId = ItemLibrary.Current.Catalog.Enhancement.MaterialId, Weight = 1 }],
            };
            var chest = ItemLibrary.Current.ChestTableOf(raw);
            var refused = ItemLibrary.Current.ChestTableOf(new DropTableData { Entries = [] });
            ctx.Log($"built in code: nothing weight {chest?.NothingWeight}, {chest?.Rolls} rolls; refused table null {refused is null}, none null {ItemLibrary.Current.ChestTableOf(null) is null}");
            return chest is { NothingWeight: 0, Rolls: 1, DropsNothing: false } && refused is null && ItemLibrary.Current.ChestTableOf(null) is null;
        })
        .End(2);
}
