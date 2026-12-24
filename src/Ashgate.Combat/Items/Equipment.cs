using Ashgate.Combat.Progress;

namespace Ashgate.Combat.Items;

/// <summary>
/// One player's worn gear: one item per <see cref="ItemTuning.EquipmentSlots"/> slot, taken out of and given back to that
/// player's <see cref="Inventory"/>. Equipping needs gear for a known slot and the item's required level; a filled slot swaps
/// its item into the inventory slot the new one came from, as one change. <see cref="Effects"/> is the worn items' stats sum
/// (uncapped: the caller caps it with <see cref="ItemTuning.Capped"/>), recomputed only after a change, which also raises
/// <see cref="Revision"/> by one. An item whose required level is above <see cref="Level"/> stays worn but adds nothing.
/// A loaded worn item that doesn't fit the current data stays in its slot as stored (<see cref="IsUnusable"/>: it adds
/// nothing and can't be taken off or swapped out), and one worn in a slot the data no longer has is kept aside
/// (<see cref="Outside"/>); both are saved back unchanged.
/// </summary>
public sealed class Equipment
{
    private readonly Dictionary<string, ItemInstance?> _worn = [];
    private readonly HashSet<string> _unusable = new(StringComparer.Ordinal);
    private readonly List<StoredWorn> _outside = [];

    public Equipment(Inventory inventory, int level = 1)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (inventory.Equipment is not null) throw new ArgumentException("this inventory already has an equipment", nameof(inventory));
        Inventory = inventory;
        inventory.Equipment = this;
        foreach (var slot in Tuning.EquipmentSlots) _worn.Add(slot, null);
        Level = Math.Clamp(level, 1, LevelTuning.LevelCap);
    }

    public Inventory Inventory { get; }

    private ItemTuning Tuning => Inventory.Catalog.Tuning;

    /// <summary>The equipment slot ids, in data order.</summary>
    public IReadOnlyList<string> SlotIds => Tuning.EquipmentSlots;

    /// <summary>The player's level, 1 to <see cref="LevelTuning.LevelCap"/>, set by <see cref="SetLevel"/>.</summary>
    public int Level { get; private set; }

    /// <summary>Goes up by one with every change to the worn items or to what they add.</summary>
    public int Revision { get; private set; }

    /// <summary>The stats of every worn item the player's level allows, added up.</summary>
    public ItemStats Effects { get; private set; } = ItemStats.None;

    /// <summary>The item worn in <paramref name="slot"/>, or null (also for an unknown slot).</summary>
    public ItemInstance? In(string slot) => slot is not null && _worn.TryGetValue(slot, out var item) ? item : null;

    /// <summary>Stored worn items in slots the data doesn't have: kept as stored, unusable, saved back.</summary>
    public IReadOnlyList<StoredWorn> Outside => _outside;

    /// <summary>True when the item worn in <paramref name="slot"/> is a stored one that doesn't fit the current data.</summary>
    public bool IsUnusable(string slot) => slot is not null && _unusable.Contains(slot);

    internal bool Holds(long id) => _worn.Values.Any(i => i?.Id == id) || _outside.Any(o => o.Item.Id == id);

    internal bool HoldsUnusable(long id) => _unusable.Any(slot => _worn[slot]?.Id == id) || _outside.Any(o => o.Item.Id == id);

    /// <summary>Every worn item and every item kept outside, usable or not.</summary>
    internal IEnumerable<ItemInstance> AllItems() => _worn.Values.OfType<ItemInstance>().Concat(_outside.Select(o => o.Item));

    /// <summary>Wears a loaded item in its known, empty <paramref name="slot"/>, marked unusable when <paramref name="unusable"/>.</summary>
    internal void Load(string slot, ItemInstance item, bool unusable)
    {
        if (!_worn.TryGetValue(slot, out var worn)) throw new ArgumentException($"no equipment slot '{slot}'", nameof(slot));
        if (worn is not null) throw new InvalidOperationException($"equipment slot '{slot}' is taken already");
        _worn[slot] = item;
        if (unusable) _unusable.Add(slot);
        Changed();
    }

    /// <summary>Keeps a loaded worn item whose slot the data doesn't have, as stored.</summary>
    internal void KeepOutside(StoredWorn stored)
    {
        _outside.Add(stored);
        Revision++;
    }

    /// <summary>Why the item in <paramref name="inventorySlot"/> can't be equipped now, or <see cref="ItemRefusal.None"/>.</summary>
    public ItemRefusal CanEquip(int inventorySlot) => CanEquip(inventorySlot, out _);

    /// <summary>Wears the item in <paramref name="inventorySlot"/>; an item already in its slot goes into that inventory slot.</summary>
    public ItemRefusal TryEquip(int inventorySlot)
    {
        if (CanEquip(inventorySlot, out var definition) is var refusal and not ItemRefusal.None) return refusal;
        var item = Inventory.Slots[inventorySlot]!;
        Inventory.Replace(inventorySlot, _worn[definition!.Slot]);
        _worn[definition.Slot] = item;
        Changed();
        return ItemRefusal.None;
    }

    /// <summary>Why the item worn in <paramref name="slot"/> can't be taken off now, or <see cref="ItemRefusal.None"/>.</summary>
    public ItemRefusal CanUnequip(string slot)
    {
        if (slot is null || !_worn.TryGetValue(slot, out var item)) return ItemRefusal.UnknownEquipmentSlot;
        if (item is null) return ItemRefusal.EmptySlot;
        if (_unusable.Contains(slot)) return ItemRefusal.Unusable;
        return Inventory.FirstFree < 0 ? ItemRefusal.InventoryFull : ItemRefusal.None;
    }

    /// <summary>Takes the item worn in <paramref name="slot"/> off into the first free inventory slot.</summary>
    public ItemRefusal TryUnequip(string slot)
    {
        if (CanUnequip(slot) is var refusal and not ItemRefusal.None) return refusal;
        var item = _worn[slot]!;
        var free = Inventory.FirstFree;
        Inventory.Replace(free, item);
        _worn[slot] = null;
        Changed();
        return ItemRefusal.None;
    }

    /// <summary>Sets the player's level (kept to 1 to <see cref="LevelTuning.LevelCap"/>); worn items stay, and those above it add nothing.</summary>
    public void SetLevel(int level)
    {
        level = Math.Clamp(level, 1, LevelTuning.LevelCap);
        if (level == Level) return;
        Level = level;
        if (Sum() != Effects) Changed();
    }

    /// <summary>
    /// Puts <paramref name="item"/> in place of the same item worn in <paramref name="slot"/> (same id, definition and rarity:
    /// only its level changed), as one change, without touching the inventory, so it works with a full inventory.
    /// </summary>
    internal void ReplaceWorn(string slot, ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var worn = In(slot) ?? throw new InvalidOperationException($"nothing is worn in '{slot}'");
        if (worn.Id != item.Id || worn.DefinitionId != item.DefinitionId || worn.Rarity != item.Rarity)
            throw new ArgumentException($"item {item.Id} is not the item worn in '{slot}'", nameof(item));
        if (worn == item) return;
        _worn[slot] = item;
        Changed();
    }

    /// <summary>
    /// Sets the enhancement level of the gear worn in <paramref name="slot"/> straight to <paramref name="level"/>, kept to 0 to
    /// the max level (the dev console's way to high levels; no materials, no roll), as one change. <paramref name="item"/> is
    /// the worn item after it (null when refused).
    /// </summary>
    public ItemRefusal TrySetWornLevel(string slot, int level, out ItemInstance? item)
    {
        item = null;
        if (slot is null || !_worn.TryGetValue(slot, out var worn)) return ItemRefusal.UnknownEquipmentSlot;
        if (worn is null) return ItemRefusal.EmptySlot;
        if (_unusable.Contains(slot)) return ItemRefusal.Unusable;
        if (!Inventory.Catalog.TryGet(worn.DefinitionId, out var definition)) return ItemRefusal.UnknownItem;
        if (definition.Kind != ItemKind.Gear) return ItemRefusal.NotGear;
        item = worn with { Level = Math.Clamp(level, 0, Inventory.Catalog.Enhancement.MaxLevel) };
        ReplaceWorn(slot, item);
        return ItemRefusal.None;
    }

    private ItemRefusal CanEquip(int inventorySlot, out ItemData? definition)
    {
        definition = null;
        if (Inventory.SlotRefusal(inventorySlot) is var refusal and not ItemRefusal.None) return refusal;
        var item = Inventory.Slots[inventorySlot]!;
        if (!Inventory.Catalog.TryGet(item.DefinitionId, out definition)) return ItemRefusal.UnknownItem;
        if (definition.Kind != ItemKind.Gear) return ItemRefusal.NotGear;
        if (!_worn.ContainsKey(definition.Slot)) return ItemRefusal.UnknownEquipmentSlot;
        // Equipping swaps the worn item out, and an unusable one must stay where it is.
        if (_unusable.Contains(definition.Slot)) return ItemRefusal.Unusable;
        return Level < definition.RequiredLevel ? ItemRefusal.LevelTooLow : ItemRefusal.None;
    }

    private void Changed()
    {
        Effects = Sum();
        Revision++;
    }

    private ItemStats Sum()
    {
        var sum = ItemStats.None;
        foreach (var (slot, item) in _worn)
        {
            if (item is null || _unusable.Contains(slot) || !Inventory.Catalog.TryGet(item.DefinitionId, out var definition)) continue;
            if (definition.RequiredLevel <= Level) sum = sum.Plus(item.Stats(definition, Inventory.Catalog.Enhancement));
        }
        return sum;
    }
}
