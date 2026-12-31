namespace Ashgate.Combat.Items;

/// <summary>Why an inventory or equipment request was refused (<see cref="None"/>: it was done).</summary>
public enum ItemRefusal
{
    None,

    /// <summary>The item's definition isn't in the catalog.</summary>
    UnknownItem,

    /// <summary>
    /// The item can't exist as it is (<see cref="ItemInstance.Problem"/>: a bad id, rarity, count or level), its enhancement
    /// level is above <see cref="EnhancementTuning.MaxLevel"/>, or its id is one the <see cref="ItemIdAuthority"/> hasn't issued yet.
    /// </summary>
    InvalidItem,

    /// <summary>This player already holds an item with that id (each item is in one place).</summary>
    AlreadyHeld,

    /// <summary>Not enough room in the inventory.</summary>
    InventoryFull,

    /// <summary>No inventory slot with that number.</summary>
    NoSuchSlot,

    /// <summary>The slot holds nothing.</summary>
    EmptySlot,

    /// <summary>A count of 0 or less, or not less than the whole stack for a split.</summary>
    BadCount,

    /// <summary>The inventory holds fewer of that item than asked for.</summary>
    NotEnough,

    /// <summary>Only materials are used up by kind.</summary>
    NotMaterial,

    /// <summary>Only gear can be equipped.</summary>
    NotGear,

    /// <summary>The player's level is below the item's required level.</summary>
    LevelTooLow,

    /// <summary>No equipment slot with that id.</summary>
    UnknownEquipmentSlot,

    /// <summary>Only runes can be placed on the rune board.</summary>
    NotRune,

    /// <summary>The rune board already holds a rune for that skill (one rune per skill).</summary>
    SkillOnBoard,

    /// <summary>Every rune board slot is taken.</summary>
    BoardFull,

    /// <summary>The rune board can't change during a dungeon run.</summary>
    RunActive,

    /// <summary>No pending reward chest with that number.</summary>
    NoSuchChest,

    /// <summary>This player already has their most thrown drops lying on the floor.</summary>
    ThrowLimit,

    /// <summary>The player stands where the scene has no floor area for drops (outside every room, corridor and floor rectangle).</summary>
    NoGroundHere,

    /// <summary>
    /// The slot holds a stored item that doesn't fit the current data (a loaded character's): it stays where it is, as stored,
    /// and nothing can use, move or replace it.
    /// </summary>
    Unusable,

    /// <summary>The player already holds the most unopened reward chests (<see cref="ItemTuning.MaxPendingChests"/>).</summary>
    ChestCap,
}

/// <summary>A stored item in a numbered slot (an inventory or rune board slot) of a saved character.</summary>
public sealed record StoredSlot(int Slot, ItemInstance Item);

/// <summary>A stored worn item in an equipment slot of a saved character.</summary>
public sealed record StoredWorn(string Slot, ItemInstance Item);

/// <summary>
/// What an add did: <see cref="Taken"/> items went in, and <see cref="Left"/> is the part that didn't (the same id, a
/// smaller count; null when everything went in).
/// </summary>
public sealed record AddResult(ItemRefusal Refusal, int Taken, ItemInstance? Left)
{
    public bool Done => Refusal == ItemRefusal.None;
}

/// <summary>
/// One player's inventory (design.md, Gear and loot): <see cref="ItemTuning.InventorySlots"/> slots of one item or one
/// material stack each. Materials fill existing stacks of their kind first. Ids follow one rule: a whole item keeps its id
/// wherever it goes, a stack merged into another retires into the target's id, and the part of a stack that moves on its own
/// (a split, a partial pickup into a new slot, a partial take) gets a new id from the <see cref="ItemIdAuthority"/> while
/// the part left behind keeps the original. Every request either happens whole or is refused with a reason. A loaded item
/// that doesn't fit the current data stays in its slot as stored (<see cref="IsUnusable"/>), and one stored past the slot
/// count is kept aside (<see cref="Outside"/>); neither can be used, moved or counted, and both are saved back unchanged.
/// </summary>
public sealed class Inventory
{
    private readonly ItemInstance?[] _slots;
    private readonly HashSet<int> _unusable = [];
    private readonly List<StoredSlot> _outside = [];

    public Inventory(ItemCatalog catalog, ItemIdAuthority ids)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(ids);
        Catalog = catalog;
        Ids = ids;
        _slots = new ItemInstance?[catalog.Tuning.InventorySlots];
        Slots = Array.AsReadOnly(_slots);
    }

    public ItemCatalog Catalog { get; }

    /// <summary>The id counter shared with every other player's inventory.</summary>
    public ItemIdAuthority Ids { get; }

    /// <summary>Goes up by one with every change, so a window can watch it.</summary>
    public int Revision { get; private set; }

    /// <summary>Every slot in order; null is empty.</summary>
    public IReadOnlyList<ItemInstance?> Slots { get; }

    public int FreeSlots => _slots.Count(s => s is null);

    /// <summary>This player's equipment, which holds the items taken out to be worn.</summary>
    internal Equipment? Equipment { get; set; }

    /// <summary>This player's rune board, which holds the runes taken out to be placed.</summary>
    internal RuneBoard? RuneBoard { get; set; }

    /// <summary>Stored items whose slot is at or past the slot count (the data shrank): kept as stored, unusable, saved back.</summary>
    public IReadOnlyList<StoredSlot> Outside => _outside;

    /// <summary>True when <paramref name="slot"/> holds a stored item that doesn't fit the current data (<see cref="ItemRefusal.Unusable"/>).</summary>
    public bool IsUnusable(int slot) => _unusable.Contains(slot);

    /// <summary>
    /// True when an item with <paramref name="id"/> is in this inventory, this player's equipment or rune board, usable or not
    /// (<see cref="Outside"/> included).
    /// </summary>
    public bool Holds(long id) =>
        _slots.Any(s => s?.Id == id) || _outside.Any(o => o.Item.Id == id) || Equipment?.Holds(id) == true || RuneBoard?.Holds(id) == true;

    /// <summary>True when the item with <paramref name="id"/> is one of this player's unusable stored items (in any place).</summary>
    public bool IsUnusableItem(long id) =>
        _unusable.Any(slot => _slots[slot]?.Id == id) || _outside.Any(o => o.Item.Id == id)
        || Equipment?.HoldsUnusable(id) == true || RuneBoard?.HoldsUnusable(id) == true;

    /// <summary>Every item in a slot or kept outside, usable or not.</summary>
    internal IEnumerable<ItemInstance> AllItems() => _slots.OfType<ItemInstance>().Concat(_outside.Select(o => o.Item));

    /// <summary>How many of <paramref name="item"/> fit now (0 when it's refused for another reason).</summary>
    public int RoomFor(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!Catalog.TryGet(item.DefinitionId, out var definition) || item.Problem(definition) is not null
            || item.Level > Catalog.Enhancement.MaxLevel) return 0;
        return Plan(Snapshot(), definition, item.Rarity, item.Count).Taken;
    }

    /// <summary>True when every item in <paramref name="items"/> fits at once (each one a valid item of a known definition).</summary>
    public bool HasRoomFor(IEnumerable<(string DefinitionId, Rarity Rarity, int Count)> items) => HasRoomFor(Snapshot(), items);

    /// <summary>
    /// <see cref="HasRoomFor(IEnumerable{ValueTuple{string, Rarity, int}})"/> as if every usable slot were empty: the unusable
    /// stored items stay, since the player can't move them. False means making room can never help.
    /// </summary>
    internal bool HasRoomOnceEmptied(IEnumerable<(string DefinitionId, Rarity Rarity, int Count)> items) =>
        HasRoomFor([.. _slots.Select((s, i) => s is not null && _unusable.Contains(i) ? new Slot("", s.Rarity, s.Count) : (Slot?)null)], items);

    private bool HasRoomFor(Slot?[] slots, IEnumerable<(string DefinitionId, Rarity Rarity, int Count)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var (definitionId, rarity, count) in items)
        {
            if (!Catalog.TryGet(definitionId, out var definition)) return false;
            // The rows have no ids yet: a stand-in id of 1 passes Problem's only id rule (above 0), so only the shape is checked.
            if (new ItemInstance(1, definitionId, rarity) { Count = count }.Problem(definition) is not null) return false;
            var plan = Plan(slots, definition, rarity, count);
            if (plan.Taken < count) return false;
            foreach (var (slot, amount) in plan.Merges) slots[slot] = slots[slot]!.Value with { Count = slots[slot]!.Value.Count + amount };
            if (plan.NewSlot >= 0) slots[plan.NewSlot] = new Slot(definitionId, rarity, plan.NewAmount);
        }
        return true;
    }

    /// <summary>
    /// True when every item in <paramref name="items"/> fits at once, each one valid as <see cref="TryAddAll"/> checks it
    /// (a known definition, no <see cref="ItemInstance.Problem"/>, a level up to the enhancement max); ids and held items aren't checked.
    /// </summary>
    public bool HasRoomFor(IEnumerable<ItemInstance> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = items.ToList();
        foreach (var item in list)
        {
            if (item is null || !Catalog.TryGet(item.DefinitionId, out var definition)) return false;
            if (item.Problem(definition) is not null || item.Level > Catalog.Enhancement.MaxLevel) return false;
        }
        return HasRoomFor(list.Select(i => (i.DefinitionId, i.Rarity, i.Count)));
    }

    /// <summary>Adds the whole of <paramref name="item"/> or nothing.</summary>
    public AddResult TryAdd(ItemInstance item) => Add(item, item?.Count ?? 0, partial: false);

    /// <summary>
    /// Adds as much of <paramref name="item"/> as fits, at most <paramref name="most"/> (default: all of it); the rest is
    /// <see cref="AddResult.Left"/>, keeping the item's id. A part that lands in a new slot gets a new id.
    /// </summary>
    public AddResult TryAddPart(ItemInstance item, int? most = null) => Add(item, most ?? item?.Count ?? 0, partial: true);

    /// <summary>Adds every item in <paramref name="items"/>, or none of them when any is refused or they don't all fit.</summary>
    public ItemRefusal TryAddAll(IReadOnlyList<ItemInstance> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return ItemRefusal.None;
        var ids = new HashSet<long>();
        var definitions = new List<ItemData>(items.Count);
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (Check(item, out var definition) is var refusal and not ItemRefusal.None) return refusal;
            if (!ids.Add(item.Id)) return ItemRefusal.AlreadyHeld;
            definitions.Add(definition!);
        }
        if (!HasRoomFor(items)) return ItemRefusal.InventoryFull;
        for (var i = 0; i < items.Count; i++) Apply(items[i], items[i].Count, definitions[i]);
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>
    /// Puts each item of <paramref name="items"/> whole into its own free slot, lowest first, keeping its id: a stack doesn't
    /// merge into stacks of its kind (a traded item keeps its id). None go in when any is refused as <see cref="TryAddAll"/>
    /// refuses it, or when there are fewer free slots than items (<see cref="ItemRefusal.InventoryFull"/>).
    /// </summary>
    public ItemRefusal TryPlaceWhole(IReadOnlyList<ItemInstance> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return ItemRefusal.None;
        var ids = new HashSet<long>();
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (Check(item, out _) is var refusal and not ItemRefusal.None) return refusal;
            if (!ids.Add(item.Id)) return ItemRefusal.AlreadyHeld;
        }
        if (FreeSlots < items.Count) return ItemRefusal.InventoryFull;
        foreach (var item in items) _slots[FirstFree] = item;
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>Takes the whole item out of <paramref name="slot"/>; it keeps its id.</summary>
    public ItemRefusal TryTake(int slot, out ItemInstance? item)
    {
        item = null;
        if (SlotRefusal(slot) is var refusal and not ItemRefusal.None) return refusal;
        item = _slots[slot];
        _slots[slot] = null;
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>
    /// Takes <paramref name="count"/> out of the stack in <paramref name="slot"/>: the whole stack keeps its id; a part gets
    /// a new id and the part left keeps the original.
    /// </summary>
    public ItemRefusal TryTake(int slot, int count, out ItemInstance? item)
    {
        item = null;
        if (SlotRefusal(slot) is var refusal and not ItemRefusal.None) return refusal;
        var stack = _slots[slot]!;
        if (count < 1 || count > stack.Count) return ItemRefusal.BadCount;
        if (count == stack.Count) return TryTake(slot, out item);
        item = stack with { Id = Ids.Issue(), Count = count };
        _slots[slot] = stack with { Count = stack.Count - count };
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>Moves the item in <paramref name="from"/> to <paramref name="to"/>; an item already there swaps into <paramref name="from"/> (stacks don't merge).</summary>
    public ItemRefusal TryMove(int from, int to)
    {
        if (SlotRefusal(from) is var refusal and not ItemRefusal.None) return refusal;
        if (to < 0 || to >= _slots.Length) return ItemRefusal.NoSuchSlot;
        if (_unusable.Contains(to)) return ItemRefusal.Unusable;
        if (from == to) return ItemRefusal.None;
        (_slots[from], _slots[to]) = (_slots[to], _slots[from]);
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>
    /// Splits <paramref name="count"/> off the stack in <paramref name="slot"/> into the first free slot
    /// (<paramref name="newSlot"/>), with a new id; the part left keeps the original. The count must leave at least one behind.
    /// </summary>
    public ItemRefusal TrySplit(int slot, int count, out int newSlot)
    {
        newSlot = -1;
        if (SlotRefusal(slot) is var refusal and not ItemRefusal.None) return refusal;
        var stack = _slots[slot]!;
        if (count < 1 || count >= stack.Count) return ItemRefusal.BadCount;
        var free = FirstFree;
        if (free < 0) return ItemRefusal.InventoryFull;
        _slots[free] = stack with { Id = Ids.Issue(), Count = count };
        _slots[slot] = stack with { Count = stack.Count - count };
        newSlot = free;
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>How many items of <paramref name="definitionId"/> the inventory holds, every usable stack added up.</summary>
    public int CountOf(string definitionId) =>
        (int)Math.Min(int.MaxValue, Enumerable.Range(0, _slots.Length)
            .Where(i => _slots[i] is { } s && s.DefinitionId == definitionId && !_unusable.Contains(i))
            .Sum(i => (long)_slots[i]!.Count));

    /// <summary>
    /// Uses up <paramref name="count"/> of the material <paramref name="definitionId"/> (a cost), from the smallest stacks first
    /// so slots free up soonest, or nothing when the inventory holds fewer. A stack used up retires with its id; a stack used
    /// in part keeps its id. Only materials are used up by kind.
    /// </summary>
    public ItemRefusal TryRemove(string definitionId, int count)
    {
        if (!Catalog.TryGet(definitionId, out var definition)) return ItemRefusal.UnknownItem;
        if (definition.Kind != ItemKind.Material) return ItemRefusal.NotMaterial;
        if (count < 1) return ItemRefusal.BadCount;
        if (CountOf(definitionId) < count) return ItemRefusal.NotEnough;
        RemoveMaterials(definitionId, count);
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>The part of <see cref="TryRemove"/> after its checks, without the revision (the caller raises it once).</summary>
    internal void RemoveMaterials(string definitionId, int count)
    {
        var order = Enumerable.Range(0, _slots.Length)
            .Where(i => _slots[i]?.DefinitionId == definitionId && !_unusable.Contains(i))
            .OrderBy(i => _slots[i]!.Count)
            .ThenBy(i => i)
            .ToList();
        var rest = count;
        foreach (var slot in order)
        {
            var stack = _slots[slot]!;
            var used = Math.Min(rest, stack.Count);
            _slots[slot] = used == stack.Count ? null : stack with { Count = stack.Count - used };
            rest -= used;
            if (rest == 0) break;
        }
    }

    /// <summary>Puts <paramref name="item"/> in <paramref name="slot"/> without raising the revision (the caller raises it once with <see cref="Touch"/>).</summary>
    internal void Put(int slot, ItemInstance item) => _slots[slot] = item;

    /// <summary>Raises the revision once for a change made in several steps.</summary>
    internal void Touch() => Revision++;

    /// <summary>The first free slot, or -1.</summary>
    internal int FirstFree => Array.IndexOf(_slots, null);

    /// <summary>Replaces the item in <paramref name="slot"/> (equipment putting a worn item in or taking one out).</summary>
    internal void Replace(int slot, ItemInstance? item)
    {
        _slots[slot] = item;
        Revision++;
    }

    internal ItemRefusal SlotRefusal(int slot)
    {
        if (slot < 0 || slot >= _slots.Length) return ItemRefusal.NoSuchSlot;
        if (_slots[slot] is null) return ItemRefusal.EmptySlot;
        return _unusable.Contains(slot) ? ItemRefusal.Unusable : ItemRefusal.None;
    }

    /// <summary>Puts a loaded item in its empty <paramref name="slot"/>, marked unusable when <paramref name="unusable"/>.</summary>
    internal void Load(int slot, ItemInstance item, bool unusable)
    {
        if (_slots[slot] is not null) throw new InvalidOperationException($"inventory slot {slot} is taken already");
        _slots[slot] = item;
        if (unusable) _unusable.Add(slot);
        Revision++;
    }

    /// <summary>Keeps a loaded item whose slot is past the slot count, as stored.</summary>
    internal void KeepOutside(StoredSlot stored)
    {
        _outside.Add(stored);
        Revision++;
    }

    private AddResult Add(ItemInstance item, int most, bool partial)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Check(item, out var definition) is var refusal and not ItemRefusal.None) return new AddResult(refusal, 0, item);
        if (most < 1 || most > item.Count) return new AddResult(ItemRefusal.BadCount, 0, item);
        var taken = Plan(Snapshot(), definition!, item.Rarity, most).Taken;
        if (taken == 0 || (!partial && taken < item.Count)) return new AddResult(ItemRefusal.InventoryFull, 0, item);
        Apply(item, taken, definition!);
        Revision++;
        return new AddResult(ItemRefusal.None, taken, taken == item.Count ? null : item with { Count = item.Count - taken });
    }

    /// <summary>Puts <paramref name="taken"/> of <paramref name="item"/> in, as <see cref="Plan"/> says; it must fit.</summary>
    private void Apply(ItemInstance item, int taken, ItemData definition)
    {
        var plan = Plan(Snapshot(), definition, item.Rarity, taken);
        foreach (var (slot, amount) in plan.Merges) _slots[slot] = _slots[slot]! with { Count = _slots[slot]!.Count + amount };
        if (plan.NewSlot < 0) return;
        _slots[plan.NewSlot] = taken == item.Count
            ? item with { Count = plan.NewAmount }
            : item with { Id = Ids.Issue(), Count = plan.NewAmount };
    }

    /// <summary>Why <paramref name="item"/> can't be added at all (its definition, shape, level or id), ignoring room; None when it can.</summary>
    internal ItemRefusal AddRefusal(ItemInstance item) => Check(item, out _);

    private ItemRefusal Check(ItemInstance item, out ItemData? definition)
    {
        if (!Catalog.TryGet(item.DefinitionId, out definition)) return ItemRefusal.UnknownItem;
        // An id the authority hasn't issued yet would be issued again later, giving two items one id.
        if (item.Problem(definition) is not null || item.Id > ItemIdAuthority.MaxItemId || Ids.IsUnissued(item.Id)) return ItemRefusal.InvalidItem;
        if (item.Level > Catalog.Enhancement.MaxLevel) return ItemRefusal.InvalidItem;
        return Holds(item.Id) ? ItemRefusal.AlreadyHeld : ItemRefusal.None;
    }

    private readonly record struct Slot(string DefinitionId, Rarity Rarity, int Count);

    private readonly record struct AddPlan(List<(int Slot, int Amount)> Merges, int NewSlot, int NewAmount)
    {
        public int Taken => Merges.Sum(m => m.Amount) + NewAmount;
    }

    /// <summary>
    /// Stacks whose id this answers true for are planned like unusable ones: an add never merges into them, it goes to other
    /// stacks or a free slot (<see cref="RoomFor"/>, <see cref="HasRoomFor(IEnumerable{ValueTuple{string, Rarity, int}})"/>, every add). Null: none.
    /// </summary>
    public Func<long, bool>? NoMergeInto { get; set; }

    // An unusable slot reads as taken by a definition no item has (ids are never empty), so nothing merges into it.
    private Slot?[] Snapshot() =>
        [.. _slots.Select((s, i) => s is null ? (Slot?)null
            : new Slot(_unusable.Contains(i) || NoMergeInto?.Invoke(s.Id) == true ? "" : s.DefinitionId, s.Rarity, s.Count))];

    /// <summary>Where up to <paramref name="count"/> of an item would go: matching stacks with room first, in slot order, then the first free slot.</summary>
    private static AddPlan Plan(Slot?[] slots, ItemData definition, Rarity rarity, int count)
    {
        var merges = new List<(int, int)>();
        var rest = count;
        var stackable = definition.Kind == ItemKind.Material;
        var maxStack = stackable ? definition.MaxStack ?? ItemData.DefaultMaxStack : 1;
        if (stackable)
        {
            for (var i = 0; i < slots.Length && rest > 0; i++)
            {
                if (slots[i] is not { } s || s.DefinitionId != definition.Id || s.Rarity != rarity || s.Count >= maxStack) continue;
                var amount = Math.Min(rest, maxStack - s.Count);
                merges.Add((i, amount));
                rest -= amount;
            }
        }
        if (rest == 0) return new AddPlan(merges, -1, 0);
        var free = Array.IndexOf(slots, null);
        return free < 0 ? new AddPlan(merges, -1, 0) : new AddPlan(merges, free, Math.Min(rest, maxStack));
    }
}
