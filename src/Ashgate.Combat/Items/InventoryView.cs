namespace Ashgate.Combat.Items;

/// <summary>One inventory slot as the inventory window shows it: the item (null when empty) and why it can't be equipped now.</summary>
public sealed record InventorySlotRow(int Slot, ItemInstance? Item, ItemData? Definition, ItemRefusal Equip);

/// <summary>
/// One equipment slot as the window shows it: the worn item (null when empty), why it can't be taken off now, and whether it
/// adds its stats (false while the player's level is below its required level, and for an unusable stored item).
/// </summary>
public sealed record WornSlotRow(string Slot, ItemInstance? Item, ItemData? Definition, ItemRefusal Unequip, bool Counts);

/// <summary>
/// The worn gear's stats added up, as the equipment sums them (<see cref="Uncapped"/>) and as the player takes them after the
/// gear caps (<see cref="Capped"/>, <see cref="ItemTuning.Capped(ItemStats, RuneBoardEffects, int)"/> with no rune board).
/// </summary>
public sealed record GearTotals(ItemStats Uncapped, ItemStats Capped)
{
    public bool MaxMpCapped => Capped.MaxMp < Uncapped.MaxMp;

    public bool DamageCapped => Capped.SkillDamagePercent < Uncapped.SkillDamagePercent;

    public bool MpCostCapped => Capped.SkillMpCostCutPercent < Uncapped.SkillMpCostCutPercent;

    public bool CooldownCapped => Capped.SkillCooldownCutPercent < Uncapped.SkillCooldownCutPercent;
}

/// <summary>What the inventory window shows: every inventory slot, every equipment slot, and the worn gear's totals.</summary>
public sealed record InventoryShown(IReadOnlyList<InventorySlotRow> Slots, IReadOnlyList<WornSlotRow> Worn, GearTotals Totals);

/// <summary>Builds what the inventory window shows from one player's <see cref="Equipment"/> and its <see cref="Inventory"/>.</summary>
public static class InventoryView
{
    /// <param name="equipment">The player's equipment; its inventory is the one shown.</param>
    /// <param name="baseMaxMp">The MP pool's own max, which the gear max MP cap is a share of.</param>
    public static InventoryShown Build(Equipment equipment, int baseMaxMp)
    {
        ArgumentNullException.ThrowIfNull(equipment);
        var inventory = equipment.Inventory;
        var catalog = inventory.Catalog;
        var slots = new List<InventorySlotRow>(inventory.Slots.Count);
        for (var i = 0; i < inventory.Slots.Count; i++)
        {
            var item = inventory.Slots[i];
            var definition = item is not null && catalog.TryGet(item.DefinitionId, out var d) ? d : null;
            slots.Add(new InventorySlotRow(i, item, definition, item is null ? ItemRefusal.EmptySlot : equipment.CanEquip(i)));
        }
        var worn = new List<WornSlotRow>(equipment.SlotIds.Count);
        foreach (var slot in equipment.SlotIds)
        {
            var item = equipment.In(slot);
            var definition = item is not null && catalog.TryGet(item.DefinitionId, out var d) ? d : null;
            var counts = item is not null && definition is not null && !equipment.IsUnusable(slot) && equipment.Level >= definition.RequiredLevel;
            worn.Add(new WornSlotRow(slot, item, definition, equipment.CanUnequip(slot), counts));
        }
        var capped = catalog.Tuning.Capped(equipment.Effects, RuneBoardEffects.None, baseMaxMp).Stats;
        return new InventoryShown(slots, worn, new GearTotals(equipment.Effects, capped));
    }
}
