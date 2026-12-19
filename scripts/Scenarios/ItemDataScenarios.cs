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
/// every drop table load without a sanitizing line; every equipment slot has gear; the enhancement material is a material; each
/// enemy kind's table and the dungeon's chest table are the checked ones, and rolling them gives only known items.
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
            var chest = data.TableOf(chestData, "chest");
            var boss = data.DropsOf(GD.Load<EnemyKindData>($"{ItemLibrary.EnemiesDir}/boss.tres"));
            var rng = new LootRng(1);
            var drops = Enumerable.Range(0, 50).SelectMany(_ => chest.Roll(rng, data.Catalog).Concat(boss.Roll(rng, data.Catalog))).ToList();
            ctx.Log($"chest {chest.Rolls} rolls; 50 chest and boss rolls gave {drops.Count} drops of {drops.Select(d => d.DefinitionId).Distinct().Count()} items");
            return !chest.DropsNothing && drops.Count > 0 && drops.All(d => data.Catalog.TryGet(d.DefinitionId, out _));
        })
        .End(2);
}
