using Ashgate.Combat.Progress;

namespace Ashgate.Combat.Items;

/// <summary>A rune the board counts: the placed item (its rarity) and its definition's rune data.</summary>
public sealed record CountedRune(ItemInstance Item, RuneData Rune)
{
    /// <summary>What this rune does to its skill at its rarity.</summary>
    public ItemStats Stats => Rune.StatsAt(Item.Rarity);
}

/// <summary>
/// What the rune board adds: <see cref="Runes"/>, each counted rune by its skill id (one rune per skill), and
/// <see cref="Sets"/>, every reached set bonus added up. <see cref="SetCounts"/> is the counted runes per set id. Uncapped:
/// <see cref="ItemTuning.Capped(ItemStats, RuneBoardEffects, int)"/> caps them with gear's. The only place that says which
/// runes count: anything a rune does to its skill is read from here, never from <see cref="RuneBoard.Slots"/>.
/// </summary>
public sealed record RuneBoardEffects(IReadOnlyDictionary<string, CountedRune> Runes, ItemStats Sets, IReadOnlyDictionary<string, int> SetCounts)
{
    public static readonly RuneBoardEffects None = new(new Dictionary<string, CountedRune>(), ItemStats.None, new Dictionary<string, int>());

    /// <summary>Each counted rune's stats by its skill id.</summary>
    public IReadOnlyDictionary<string, ItemStats> RuneStats => Runes.ToDictionary(p => p.Key, p => p.Value.Stats, StringComparer.Ordinal);
}

/// <summary>Whether the rune in a board slot counts, or why not.</summary>
public enum RuneSlotStatus
{
    Empty,
    Counts,

    /// <summary>The player's level is below the rune's required level (after a level drop).</summary>
    LevelTooLow,

    /// <summary>The rune's skill isn't learned (another branch's skill, or one the class doesn't have, never is).</summary>
    SkillNotLearned,

    /// <summary>A stored rune that doesn't fit the current data (a loaded character's): it stays placed as stored and never counts.</summary>
    Unusable,
}

/// <summary>One of a set's bonuses in the preview: reached once <see cref="Pieces"/> runes of the set count.</summary>
public sealed record RuneSetBonusView(int Pieces, ItemStats Bonus, bool Reached);

/// <summary>A set with at least one rune on the board (design.md: the board previews that set's bonuses): its counted runes and its four bonuses.</summary>
public sealed record RuneSetPreview(string SetId, string Name, int Count, IReadOnlyList<RuneSetBonusView> Bonuses);

/// <summary>
/// One player's rune board (design.md, Runes): <see cref="ItemTuning.RuneBoardSlots"/> slots of one rune each, taken out of and
/// given back to that player's <see cref="Inventory"/>. At most one rune per skill. A rune counts (its stats for its skill,
/// and toward its set) only while its skill is learned and the player's <see cref="Level"/> reaches its required level; a
/// rune that doesn't count stays placed and does nothing. Changes are refused during a dungeon run. <see cref="Revision"/>
/// goes up with every change to the placed runes or the level; what counts also depends on the skill tree, which the caller
/// passes to <see cref="Effects"/> and <see cref="Preview"/>. A loaded rune that doesn't fit the current data stays in its
/// slot as stored (<see cref="IsUnusable"/>), and one placed past the slot count is kept aside (<see cref="Outside"/>);
/// neither counts or can be removed, and both are saved back unchanged.
/// </summary>
public sealed class RuneBoard
{
    private readonly ItemInstance?[] _slots;
    private readonly HashSet<int> _unusable = [];
    private readonly List<StoredSlot> _outside = [];

    public RuneBoard(Inventory inventory, RuneSetCatalog sets, int level = 1)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(sets);
        if (inventory.RuneBoard is not null) throw new ArgumentException("this inventory already has a rune board", nameof(inventory));
        Inventory = inventory;
        Sets = sets;
        inventory.RuneBoard = this;
        _slots = new ItemInstance?[inventory.Catalog.Tuning.RuneBoardSlots];
        Slots = Array.AsReadOnly(_slots);
        Level = Math.Clamp(level, 1, LevelTuning.LevelCap);
    }

    public Inventory Inventory { get; }

    public RuneSetCatalog Sets { get; }

    /// <summary>Every board slot in order; null is empty.</summary>
    public IReadOnlyList<ItemInstance?> Slots { get; }

    /// <summary>The player's level, 1 to <see cref="LevelTuning.LevelCap"/>, set by <see cref="SetLevel"/>.</summary>
    public int Level { get; private set; }

    /// <summary>Goes up by one with every change to the placed runes or the level.</summary>
    public int Revision { get; private set; }

    /// <summary>Stored runes whose board slot is at or past the slot count (the data shrank): kept as stored, unusable, saved back.</summary>
    public IReadOnlyList<StoredSlot> Outside => _outside;

    /// <summary>True when <paramref name="boardSlot"/> holds a stored rune that doesn't fit the current data.</summary>
    public bool IsUnusable(int boardSlot) => _unusable.Contains(boardSlot);

    internal bool Holds(long id) => _slots.Any(s => s?.Id == id) || _outside.Any(o => o.Item.Id == id);

    internal bool HoldsUnusable(long id) => _unusable.Any(slot => _slots[slot]?.Id == id) || _outside.Any(o => o.Item.Id == id);

    /// <summary>Every placed rune and every rune kept outside, usable or not.</summary>
    internal IEnumerable<ItemInstance> AllItems() => _slots.OfType<ItemInstance>().Concat(_outside.Select(o => o.Item));

    /// <summary>True when a usable rune for <paramref name="skillId"/> sits in a slot other than <paramref name="exceptSlot"/> (one rune per skill).</summary>
    internal bool HasUsableRuneFor(string skillId, int exceptSlot = -1) =>
        Enumerable.Range(0, _slots.Length).Any(i => i != exceptSlot && _slots[i] is { } s && !_unusable.Contains(i) && RuneOf(s)?.SkillId == skillId);

    /// <summary>Places a loaded rune in its empty <paramref name="boardSlot"/>, marked unusable when <paramref name="unusable"/>.</summary>
    internal void Load(int boardSlot, ItemInstance item, bool unusable)
    {
        if (_slots[boardSlot] is not null) throw new InvalidOperationException($"rune board slot {boardSlot} is taken already");
        _slots[boardSlot] = item;
        if (unusable) _unusable.Add(boardSlot);
        Revision++;
    }

    /// <summary>Keeps a loaded rune whose board slot is past the slot count, as stored.</summary>
    internal void KeepOutside(StoredSlot stored)
    {
        _outside.Add(stored);
        Revision++;
    }

    /// <summary>Why the item in <paramref name="inventorySlot"/> can't be placed now, or <see cref="ItemRefusal.None"/>.</summary>
    public ItemRefusal CanPlace(int inventorySlot, bool runActive)
    {
        if (runActive) return ItemRefusal.RunActive;
        if (Inventory.SlotRefusal(inventorySlot) is var refusal and not ItemRefusal.None) return refusal;
        var item = Inventory.Slots[inventorySlot]!;
        if (!Inventory.Catalog.TryGet(item.DefinitionId, out var definition)) return ItemRefusal.UnknownItem;
        if (definition.Kind != ItemKind.Rune || definition.Rune is not { } rune) return ItemRefusal.NotRune;
        if (Level < definition.RequiredLevel) return ItemRefusal.LevelTooLow;
        if (HasUsableRuneFor(rune.SkillId)) return ItemRefusal.SkillOnBoard;
        return Array.IndexOf(_slots, null) < 0 ? ItemRefusal.BoardFull : ItemRefusal.None;
    }

    /// <summary>Moves the rune in <paramref name="inventorySlot"/> into the first free board slot (<paramref name="boardSlot"/>).</summary>
    public ItemRefusal TryPlace(int inventorySlot, bool runActive, out int boardSlot)
    {
        boardSlot = -1;
        if (CanPlace(inventorySlot, runActive) is var refusal and not ItemRefusal.None) return refusal;
        boardSlot = Array.IndexOf(_slots, null);
        _slots[boardSlot] = Inventory.Slots[inventorySlot];
        Inventory.Replace(inventorySlot, null);
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>Why the rune in <paramref name="boardSlot"/> can't be taken off now, or <see cref="ItemRefusal.None"/>.</summary>
    public ItemRefusal CanRemove(int boardSlot, bool runActive)
    {
        if (runActive) return ItemRefusal.RunActive;
        if (boardSlot < 0 || boardSlot >= _slots.Length) return ItemRefusal.NoSuchSlot;
        if (_slots[boardSlot] is null) return ItemRefusal.EmptySlot;
        if (_unusable.Contains(boardSlot)) return ItemRefusal.Unusable;
        return Inventory.FirstFree < 0 ? ItemRefusal.InventoryFull : ItemRefusal.None;
    }

    /// <summary>Moves the rune in <paramref name="boardSlot"/> back into the first free inventory slot.</summary>
    public ItemRefusal TryRemove(int boardSlot, bool runActive)
    {
        if (CanRemove(boardSlot, runActive) is var refusal and not ItemRefusal.None) return refusal;
        var rune = _slots[boardSlot]!;
        Inventory.Replace(Inventory.FirstFree, rune);
        _slots[boardSlot] = null;
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>Sets the player's level (kept to 1 to <see cref="LevelTuning.LevelCap"/>); placed runes stay, and those above it don't count.</summary>
    public void SetLevel(int level)
    {
        level = Math.Clamp(level, 1, LevelTuning.LevelCap);
        if (level == Level) return;
        Level = level;
        Revision++;
    }

    /// <summary>What the counted runes and the reached set bonuses add, with <paramref name="isLearned"/> telling which skills are learned.</summary>
    public RuneBoardEffects Effects(Func<string, bool> isLearned)
    {
        ArgumentNullException.ThrowIfNull(isLearned);
        var runes = new Dictionary<string, CountedRune>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var counted in Counted(isLearned))
        {
            runes[counted.Rune.SkillId] = counted;
            counts[counted.Rune.SetId] = counts.GetValueOrDefault(counted.Rune.SetId) + 1;
        }
        var sets = ItemStats.None;
        foreach (var (setId, count) in counts)
            if (Sets.TryGet(setId, out var set)) sets = sets.Plus(set.BonusFor(count));
        return new RuneBoardEffects(runes, sets, counts);
    }

    /// <summary>
    /// For each known set with at least one rune placed (counted or not), in id order: its counted runes and its four bonuses,
    /// the reached ones marked.
    /// </summary>
    public IReadOnlyList<RuneSetPreview> Preview(Func<string, bool> isLearned)
    {
        ArgumentNullException.ThrowIfNull(isLearned);
        var counts = Effects(isLearned).SetCounts;
        var placed = _slots.Where((s, i) => s is not null && !_unusable.Contains(i)).Select(s => RuneOf(s!)?.SetId).OfType<string>()
            .Distinct().Order(StringComparer.Ordinal);
        var previews = new List<RuneSetPreview>();
        foreach (var setId in placed)
        {
            if (!Sets.TryGet(setId, out var set)) continue;
            var count = counts.GetValueOrDefault(setId);
            var bonuses = RuneSetData.Pieces.Select((pieces, i) => new RuneSetBonusView(pieces, set.BonusAt(i), count >= pieces)).ToArray();
            previews.Add(new RuneSetPreview(set.Id, set.Name, count, bonuses));
        }
        return previews;
    }

    /// <summary>Whether the rune in <paramref name="boardSlot"/> counts now, or why not (<see cref="RuneSlotStatus.Empty"/> for an empty or unknown slot).</summary>
    public RuneSlotStatus SlotStatus(int boardSlot, Func<string, bool> isLearned)
    {
        ArgumentNullException.ThrowIfNull(isLearned);
        return boardSlot >= 0 && boardSlot < _slots.Length ? Status(boardSlot, isLearned, out _) : RuneSlotStatus.Empty;
    }

    private IEnumerable<CountedRune> Counted(Func<string, bool> isLearned)
    {
        for (var i = 0; i < _slots.Length; i++)
            if (Status(i, isLearned, out var rune) == RuneSlotStatus.Counts) yield return new CountedRune(_slots[i]!, rune!);
    }

    private RuneSlotStatus Status(int boardSlot, Func<string, bool> isLearned, out RuneData? rune)
    {
        rune = null;
        var item = _slots[boardSlot];
        if (item is null) return RuneSlotStatus.Empty;
        if (_unusable.Contains(boardSlot)) return RuneSlotStatus.Unusable;
        // Usable placed runes passed CanPlace or the load checks, so every one has a catalog definition with rune data.
        if (!Inventory.Catalog.TryGet(item.DefinitionId, out var definition) || definition.Rune is null) return RuneSlotStatus.Empty;
        rune = definition.Rune;
        if (definition.RequiredLevel > Level) return RuneSlotStatus.LevelTooLow;
        return isLearned(rune.SkillId) ? RuneSlotStatus.Counts : RuneSlotStatus.SkillNotLearned;
    }

    private RuneData? RuneOf(ItemInstance item) => Inventory.Catalog.TryGet(item.DefinitionId, out var definition) ? definition.Rune : null;
}
