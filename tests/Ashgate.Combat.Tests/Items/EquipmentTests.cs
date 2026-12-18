using Ashgate.Combat.Items;
using Ashgate.Combat.Players;

namespace Ashgate.Combat.Tests.Items;

/// <summary>Equipping and unequipping, the worn items' effect sum and the item max MP channel (M6 plan, assumptions 4 to 6).</summary>
public class EquipmentTests
{
    private static ItemData Gear(string id, string slot, int maxMp, int level = 1, int damage = 0) => new()
    {
        Id = id, Name = id, Kind = ItemKind.Gear, Slot = slot, RequiredLevel = level,
        Stats = [new ItemStats { MaxMp = maxMp, SkillDamagePercent = damage }],
    };

    private static readonly ItemData Helm50 = Gear("gear.helm_50", "head", 50);
    private static readonly ItemData Helm50b = Gear("gear.helm_50b", "head", 50);
    private static readonly ItemData Helm60 = Gear("gear.helm_60", "head", 60);
    private static readonly ItemData Boots = Gear("gear.boots", "feet", 5, damage: 4);
    private static readonly ItemData Sword8 = Gear("gear.sword_l8", "weapon", 0, level: 8, damage: 10);

    private static Equipment New(int slots = 6, int level = 10)
    {
        var catalog = new ItemCatalog(
            [Helm50, Helm50b, Helm60, Boots, Sword8, InventoryTests.Ore, ItemDataTests.Rune],
            new ItemTuning { InventorySlots = slots });
        Assert.Empty(catalog.Problems);
        return new Equipment(new Inventory(catalog, new ItemIdAuthority()), level);
    }

    /// <summary>Adds a new item and returns its inventory slot.</summary>
    private static int Give(Equipment equipment, ItemData data, int count = 1)
    {
        var inventory = equipment.Inventory;
        Assert.True(inventory.Catalog.TryGet(data.Id, out var definition));
        var item = inventory.Ids.Issue(definition, Rarity.Common, count);
        Assert.True(inventory.TryAdd(item).Done);
        return inventory.Slots.ToList().FindIndex(s => s?.Id == item.Id);
    }

    [Fact]
    public void Equip_moves_gear_from_the_inventory_into_its_slot_and_unequip_moves_it_back()
    {
        var equipment = New();
        var slot = Give(equipment, Boots);
        var boots = equipment.Inventory.Slots[slot];
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(slot));
        Assert.Equal(boots, equipment.In("feet"));
        Assert.Null(equipment.Inventory.Slots[slot]);
        Assert.True(equipment.Inventory.Holds(boots!.Id));
        Assert.Equal(new ItemStats { MaxMp = 5, SkillDamagePercent = 4 }, equipment.Effects);

        Assert.Equal(ItemRefusal.None, equipment.TryUnequip("feet"));
        Assert.Null(equipment.In("feet"));
        Assert.Equal(boots, equipment.Inventory.Slots[0]);
        Assert.Equal(ItemStats.None, equipment.Effects);
    }

    [Fact]
    public void Equip_refuses_each_bad_request_with_its_reason_and_changes_nothing()
    {
        var equipment = New(level: 5);
        var ore = Give(equipment, InventoryTests.Ore, 3);
        var rune = Give(equipment, ItemDataTests.Rune);
        var sword = Give(equipment, Sword8);
        var revision = equipment.Revision;
        Assert.Equal(ItemRefusal.NoSuchSlot, equipment.TryEquip(-1));
        Assert.Equal(ItemRefusal.NoSuchSlot, equipment.TryEquip(6));
        Assert.Equal(ItemRefusal.EmptySlot, equipment.TryEquip(5));
        Assert.Equal(ItemRefusal.NotGear, equipment.TryEquip(ore));
        Assert.Equal(ItemRefusal.NotGear, equipment.TryEquip(rune));
        Assert.Equal(ItemRefusal.LevelTooLow, equipment.CanEquip(sword));
        Assert.Equal(ItemRefusal.LevelTooLow, equipment.TryEquip(sword));
        Assert.Equal(revision, equipment.Revision);
        Assert.Null(equipment.In("weapon"));
        equipment.SetLevel(8);
        Assert.Equal(ItemRefusal.None, equipment.CanEquip(sword));
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(sword));
    }

    [Fact]
    public void Unequip_refuses_an_unknown_slot_an_empty_slot_and_a_full_inventory()
    {
        var equipment = New(slots: 2);
        Assert.Equal(ItemRefusal.UnknownEquipmentSlot, equipment.TryUnequip("ring"));
        Assert.Equal(ItemRefusal.UnknownEquipmentSlot, equipment.TryUnequip(null!));
        Assert.Equal(ItemRefusal.EmptySlot, equipment.TryUnequip("head"));
        equipment.TryEquip(Give(equipment, Boots));
        Give(equipment, Helm50);
        Give(equipment, Helm50b);
        var revision = equipment.Revision;
        Assert.Equal(ItemRefusal.InventoryFull, equipment.TryUnequip("feet"));
        Assert.NotNull(equipment.In("feet"));
        Assert.Equal(revision, equipment.Revision);
    }

    [Fact]
    public void Equipping_into_a_filled_slot_swaps_the_worn_item_into_that_inventory_slot_as_one_change()
    {
        var equipment = New(slots: 2);
        equipment.TryEquip(Give(equipment, Helm50));
        var old = equipment.In("head");
        var slot = Give(equipment, Helm60);
        var incoming = equipment.Inventory.Slots[slot];
        Give(equipment, Boots); // the inventory is full now: a swap needs no free slot
        Assert.Equal(0, equipment.Inventory.FreeSlots);
        var revision = equipment.Revision;
        var inventoryRevision = equipment.Inventory.Revision;
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(slot));
        Assert.Equal(revision + 1, equipment.Revision);
        Assert.Equal(inventoryRevision + 1, equipment.Inventory.Revision);
        Assert.Equal(incoming, equipment.In("head"));
        Assert.Equal(old, equipment.Inventory.Slots[slot]);
        Assert.Equal(new ItemStats { MaxMp = 60 }, equipment.Effects);
    }

    [Fact]
    public void The_effect_sum_changes_only_after_an_equip_change_and_matches_the_worn_items_stats()
    {
        var equipment = New();
        Give(equipment, Helm50);
        var boots = Give(equipment, Boots);
        Assert.Equal(ItemStats.None, equipment.Effects);
        var effects = equipment.Effects;
        var revision = equipment.Revision;
        Give(equipment, Helm60);
        equipment.Inventory.TryMove(0, 5);
        equipment.TryEquip(-1);
        Assert.Same(effects, equipment.Effects);
        Assert.Equal(revision, equipment.Revision);

        equipment.TryEquip(5);
        Assert.Equal(revision + 1, equipment.Revision);
        equipment.TryEquip(boots);
        Assert.Equal(revision + 2, equipment.Revision);
        var expected = Helm50.StatsAt(Rarity.Common).Plus(Boots.StatsAt(Rarity.Common));
        Assert.Equal(expected, equipment.Effects);
        Assert.Equal(new ItemStats { MaxMp = 55, SkillDamagePercent = 4 }, equipment.Effects);
    }

    [Fact]
    public void A_level_drop_below_a_worn_items_requirement_keeps_it_worn_but_it_adds_nothing_until_the_level_is_back()
    {
        var equipment = New(level: 8);
        equipment.TryEquip(Give(equipment, Sword8));
        equipment.TryEquip(Give(equipment, Boots));
        var sword = equipment.In("weapon");
        Assert.Equal(new ItemStats { MaxMp = 5, SkillDamagePercent = 14 }, equipment.Effects);
        var revision = equipment.Revision;

        equipment.SetLevel(7);
        Assert.Equal(sword, equipment.In("weapon"));
        Assert.Equal(new ItemStats { MaxMp = 5, SkillDamagePercent = 4 }, equipment.Effects);
        Assert.Equal(revision + 1, equipment.Revision);

        equipment.SetLevel(5);
        Assert.Equal(revision + 1, equipment.Revision);

        equipment.SetLevel(8);
        Assert.Equal(new ItemStats { MaxMp = 5, SkillDamagePercent = 14 }, equipment.Effects);
        Assert.Equal(revision + 2, equipment.Revision);
    }

    [Fact]
    public void An_inventory_has_one_equipment_and_an_equipped_item_counts_as_held()
    {
        var equipment = New();
        Assert.Throws<ArgumentException>(() => new Equipment(equipment.Inventory));
        var slot = Give(equipment, Boots);
        var boots = equipment.Inventory.Slots[slot]!;
        equipment.TryEquip(slot);
        Assert.Equal(ItemRefusal.AlreadyHeld, equipment.Inventory.TryAdd(boots).Refusal);
    }

    /// <summary>
    /// The MP rule of a swap (M6 plan, assumption 5), with the caller setting the item channel once per equipment revision
    /// from <see cref="Equipment.Effects"/>. These are raw totals: <see cref="ItemTuning.Capped"/> (gear max MP at most 50% of
    /// the base pool) is applied by the player code that feeds the channel, not by the channel, so a +60 item stands for the raw channel here.
    /// </summary>
    [Theory]
    [InlineData("gear.helm_50", "gear.helm_50b", 150, 150, 150)]
    [InlineData("gear.helm_60", "gear.helm_50", 160, 150, 150)]
    [InlineData("gear.helm_50", "gear.helm_60", 150, 160, 150)]
    public void A_same_slot_swap_at_full_mp_sets_the_mp_channel_once(string worn, string incoming, int fullBefore, int maxAfter, int currentAfter)
    {
        var equipment = New();
        var pool = new MpPool(new MpTuning());
        var seen = equipment.Revision;
        var updates = 0;
        void Sync()
        {
            if (equipment.Revision == seen) return;
            seen = equipment.Revision;
            updates++;
            pool.SetItemMax(equipment.Effects.MaxMp);
        }

        equipment.Inventory.Catalog.TryGet(worn, out var wornData);
        equipment.Inventory.Catalog.TryGet(incoming, out var incomingData);
        equipment.TryEquip(Give(equipment, wornData!));
        Sync();
        pool.Refill();
        Assert.Equal((fullBefore, fullBefore), (pool.Current, pool.Max));

        updates = 0;
        equipment.TryEquip(Give(equipment, incomingData!));
        Sync();
        Assert.Equal(1, updates);
        Assert.Equal((currentAfter, maxAfter), (pool.Current, pool.Max));
    }
}
