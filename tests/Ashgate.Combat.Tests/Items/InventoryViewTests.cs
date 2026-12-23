using Ashgate.Combat.Items;

namespace Ashgate.Combat.Tests.Items;

/// <summary>What the inventory window shows (<see cref="InventoryView"/>) and <see cref="Equipment.CanUnequip"/>.</summary>
public class InventoryViewTests
{
    private static ItemData Gear(string id, string slot, ItemStats stats, int level = 1) => new()
    {
        Id = id, Name = id, Kind = ItemKind.Gear, Slot = slot, RequiredLevel = level, Stats = [stats],
    };

    private static readonly ItemData Helm = Gear("gear.helm", "head", new ItemStats { MaxMp = 30 });
    private static readonly ItemData Boots = Gear("gear.boots", "feet", new ItemStats { SkillCooldownCutPercent = 15, SkillMpCostCutPercent = 4 });
    private static readonly ItemData Gloves = Gear("gear.gloves", "hands", new ItemStats { SkillCooldownCutPercent = 15, SkillDamagePercent = 30, WrathRollMinAdd = 70 });
    private static readonly ItemData Coat = Gear("gear.coat", "body", new ItemStats { MaxMp = 30 }, level: 8);

    private static Equipment New(int slots = 4, int level = 10)
    {
        var catalog = new ItemCatalog([Helm, Boots, Gloves, Coat, InventoryTests.Ore, ItemDataTests.Rune], new ItemTuning { InventorySlots = slots });
        Assert.Empty(catalog.Problems);
        return new Equipment(new Inventory(catalog, new ItemIdAuthority()), level);
    }

    private static int Give(Equipment equipment, ItemData data, int count = 1)
    {
        var inventory = equipment.Inventory;
        Assert.True(inventory.Catalog.TryGet(data.Id, out var definition));
        var item = inventory.Ids.Issue(definition, data.Kind == ItemKind.Material ? definition.Rarity : Rarity.Common, count);
        Assert.True(inventory.TryAdd(item).Done);
        return inventory.Slots.ToList().FindIndex(s => s?.Id == item.Id);
    }

    [Fact]
    public void Every_inventory_slot_shows_its_item_and_why_it_cannot_be_equipped()
    {
        var equipment = New(slots: 5, level: 3);
        var helm = Give(equipment, Helm);
        var ore = Give(equipment, InventoryTests.Ore, 7);
        var rune = Give(equipment, ItemDataTests.Rune);
        var coat = Give(equipment, Coat);

        var shown = InventoryView.Build(equipment, 100);

        Assert.Equal(5, shown.Slots.Count);
        Assert.Equal(Enumerable.Range(0, 5), shown.Slots.Select(s => s.Slot));
        Assert.Equal(ItemRefusal.None, shown.Slots[helm].Equip);
        Assert.Equal(Helm.Id, shown.Slots[helm].Definition?.Id);
        Assert.Equal(ItemRefusal.NotGear, shown.Slots[ore].Equip);
        Assert.Equal(7, shown.Slots[ore].Item?.Count);
        Assert.Equal(ItemRefusal.NotGear, shown.Slots[rune].Equip);
        Assert.Equal(ItemRefusal.LevelTooLow, shown.Slots[coat].Equip);
        Assert.Null(shown.Slots[4].Item);
        Assert.Equal(ItemRefusal.EmptySlot, shown.Slots[4].Equip);
        // The view asks the same rule the request does.
        for (var i = 0; i < 4; i++) Assert.Equal(equipment.CanEquip(i), shown.Slots[i].Equip);
    }

    [Fact]
    public void Worn_slots_follow_the_data_order_and_a_worn_item_above_the_level_adds_nothing()
    {
        var equipment = New(level: 10);
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(equipment, Coat)));
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(equipment, Helm)));
        equipment.SetLevel(5);

        var shown = InventoryView.Build(equipment, 100);

        Assert.Equal(ItemTuning.DefaultEquipmentSlots, shown.Worn.Select(w => w.Slot));
        var head = shown.Worn.Single(w => w.Slot == "head");
        var body = shown.Worn.Single(w => w.Slot == "body");
        Assert.True(head.Counts);
        Assert.False(body.Counts);
        Assert.Equal(Coat.Id, body.Item?.DefinitionId);
        Assert.Equal(ItemRefusal.EmptySlot, shown.Worn.Single(w => w.Slot == "feet").Unequip);
        Assert.Equal(new ItemStats { MaxMp = 30 }, shown.Totals.Uncapped);
    }

    [Fact]
    public void CanUnequip_agrees_with_TryUnequip_for_every_reason()
    {
        var equipment = New(slots: 2);
        Assert.Equal(ItemRefusal.UnknownEquipmentSlot, equipment.CanUnequip("tail"));
        Assert.Equal(ItemRefusal.UnknownEquipmentSlot, equipment.CanUnequip(null!));
        Assert.Equal(ItemRefusal.EmptySlot, equipment.CanUnequip("head"));
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(equipment, Helm)));
        Give(equipment, InventoryTests.Ore, 1);
        Give(equipment, InventoryTests.Ore, 20);
        Assert.Equal(0, equipment.Inventory.FreeSlots);

        Assert.Equal(ItemRefusal.InventoryFull, equipment.CanUnequip("head"));
        Assert.Equal(InventoryView.Build(equipment, 100).Worn.Single(w => w.Slot == "head").Unequip, equipment.CanUnequip("head"));
        var revision = equipment.Revision;
        Assert.Equal(ItemRefusal.InventoryFull, equipment.TryUnequip("head"));
        Assert.Equal(revision, equipment.Revision);

        Assert.Equal(ItemRefusal.None, equipment.Inventory.TryTake(0, out _));
        Assert.Equal(ItemRefusal.None, equipment.CanUnequip("head"));
        Assert.Equal(ItemRefusal.None, equipment.TryUnequip("head"));
        Assert.Equal(ItemRefusal.EmptySlot, equipment.CanUnequip("head"));
    }

    [Fact]
    public void Totals_show_the_gear_caps_cut_and_mark_only_the_kinds_they_cut()
    {
        // The worst mix: two items each under the 20% gear cap that pass it together, plus max MP past its 40% share.
        var equipment = New(slots: 6);
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(equipment, Boots)));
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(equipment, Gloves)));
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(equipment, Helm)));
        var coat = Give(equipment, Coat);
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(coat));

        var totals = InventoryView.Build(equipment, 100).Totals;

        Assert.Equal(new ItemStats { MaxMp = 60, SkillCooldownCutPercent = 30, SkillMpCostCutPercent = 4, SkillDamagePercent = 30, WrathRollMinAdd = 70 }, totals.Uncapped);
        Assert.Equal(40, totals.Capped.MaxMp);
        Assert.Equal(20, totals.Capped.SkillCooldownCutPercent);
        Assert.Equal(20, totals.Capped.SkillDamagePercent);
        Assert.Equal(4, totals.Capped.SkillMpCostCutPercent);
        Assert.Equal(70, totals.Capped.WrathRollMinAdd);
        Assert.True(totals.MaxMpCapped);
        Assert.True(totals.CooldownCapped);
        Assert.True(totals.DamageCapped);
        Assert.False(totals.MpCostCapped);
        Assert.Equal(new ItemTuning().Capped(equipment.Effects, RuneBoardEffects.None, 100).Stats, totals.Capped);
    }

    [Fact]
    public void An_empty_equipment_shows_no_totals_and_nothing_capped()
    {
        var totals = InventoryView.Build(New(), 100).Totals;
        Assert.Equal(ItemStats.None, totals.Uncapped);
        Assert.Equal(ItemStats.None, totals.Capped);
        Assert.False(totals.MaxMpCapped || totals.DamageCapped || totals.MpCostCapped || totals.CooldownCapped);
    }
}
