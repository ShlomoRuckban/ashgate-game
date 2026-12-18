using Ashgate.Combat.Items;
using Ashgate.Combat.Run;

namespace Ashgate.Combat.Loot;

/// <summary>One reward chest: its contents, rolled when the run's grade became final, shown and given when it is opened.</summary>
public sealed record RewardChest(IReadOnlyList<LootDrop> Contents);

/// <summary>
/// The reward chests of one dungeon run (M6 plan, assumption 14): once the grade is final, each player of a cleared run gets
/// the chest count of their own final grade, also a player who was out of revives at the clear; a failed run gives none.
/// Each player's chests are rolled from the chest table with that player's own generator, seeded from the run's loot seed
/// and the stable <c>PlayerId</c> (<see cref="LootStream.Chest"/>), so one player's chests never depend on another's.
/// Claimed once per player, like <see cref="RunExp"/>. Create one per run, with that run's tracker.
/// </summary>
public sealed class RunChests
{
    private readonly RunTracker _tracker;
    private readonly GradeTuning _tuning;
    private readonly DropTable _table;
    private readonly ItemCatalog _catalog;
    private readonly ulong _runSeed;
    private readonly Dictionary<long, IReadOnlyList<RewardChest>> _claimed = [];
    private readonly HashSet<ulong> _claimedRunIds = [];

    /// <param name="tracker">The run's tracker; the grades are read from it.</param>
    /// <param name="tuning">The dungeon's sanitized grade tuning (the chest count per grade).</param>
    /// <param name="chestTable">The dungeon's chest table, from <see cref="SanitizeTable"/>.</param>
    /// <param name="catalog">The item list the table was sanitized against.</param>
    /// <param name="runSeed">The run's loot seed.</param>
    /// <exception cref="ArgumentException">The table rolls more than the inventory has slots (not from <see cref="SanitizeTable"/>).</exception>
    public RunChests(RunTracker tracker, GradeTuning tuning, DropTable chestTable, ItemCatalog catalog, ulong runSeed)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(chestTable);
        ArgumentNullException.ThrowIfNull(catalog);
        if (chestTable.Rolls > catalog.Tuning.InventorySlots)
            throw new ArgumentException($"a chest table rolls at most {catalog.Tuning.InventorySlots} times (the inventory's slots); sanitize it with {nameof(SanitizeTable)}", nameof(chestTable));
        _tracker = tracker;
        _tuning = tuning;
        _table = chestTable;
        _catalog = catalog;
        _runSeed = runSeed;
    }

    /// <summary>
    /// <see cref="DropTable.Sanitized"/>, then the rolls cut to the inventory's slot count with one line, so one chest always
    /// fits an empty inventory (each roll gives at most one item or one stack).
    /// </summary>
    public static DropTable SanitizeTable(DropTable raw, ItemCatalog catalog, string name, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(catalog);
        var table = raw.Sanitized(catalog, name, out problems);
        var slots = catalog.Tuning.InventorySlots;
        if (table.Rolls <= slots) return table;
        problems.Add($"{name} {nameof(DropTable.Rolls)} {table.Rolls} is more than the inventory's {slots} slots, so a chest might not fit an empty inventory; using {slots}");
        return table with { Rolls = slots };
    }

    /// <summary>True once the player with this stable <c>PlayerId</c> has claimed (also when they got no chests).</summary>
    public bool HasClaimed(long playerId) => _claimed.ContainsKey(playerId);

    /// <summary>What the player's claim gave, or null before they claimed.</summary>
    public IReadOnlyList<RewardChest>? ClaimedChests(long playerId) => _claimed.GetValueOrDefault(playerId);

    /// <summary>
    /// The player's chests, the first time they are asked for once the grade is final on <paramref name="worldTick"/>; empty
    /// every other time. <paramref name="runPlayerId"/> is the player's id in the tracker (the node instance id, which
    /// changes with each scene) and <paramref name="playerId"/> the stable one the chests are keyed and seeded by; the caller
    /// maps one to the other while the run lasts. Asking before the grade is final (running, failed, or still open) returns
    /// nothing and claims nothing; so does a player not in the run, or either id already claimed.
    /// </summary>
    public IReadOnlyList<RewardChest> Claim(ulong runPlayerId, long playerId, long worldTick)
    {
        if (!_tracker.IsGradeFinal(worldTick) || _claimed.ContainsKey(playerId) || _claimedRunIds.Contains(runPlayerId)) return [];
        var grade = _tracker.FinalGrade(runPlayerId, _tuning);
        if (grade is null) return [];
        var rng = new LootRng(LootRng.Derive(_runSeed, playerId, LootStream.Chest));
        var chests = new RewardChest[Math.Max(0, grade.Reward.Chests)];
        for (var i = 0; i < chests.Length; i++) chests[i] = new RewardChest(_table.Roll(rng, _catalog));
        _claimed.Add(playerId, chests);
        _claimedRunIds.Add(runPlayerId);
        return chests;
    }
}

/// <summary>
/// One player's unopened reward chests (session, M6 plan assumption 14): claimed chests wait here until they are opened, on
/// the results panel or later from the inventory window. Opening puts a chest's whole contents into the inventory, or
/// nothing: a chest that doesn't fit is refused and stays.
/// </summary>
public sealed class PendingChests
{
    private readonly List<RewardChest> _chests = [];
    private readonly ItemIdAuthority _ids;

    /// <param name="ids">The session's one id authority; every inventory a chest opens into must use it.</param>
    public PendingChests(ItemIdAuthority ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        _ids = ids;
        Chests = _chests.AsReadOnly();
    }

    /// <summary>The unopened chests, oldest first.</summary>
    public IReadOnlyList<RewardChest> Chests { get; }

    /// <summary>Goes up by one with every change, so a window can watch it.</summary>
    public int Revision { get; private set; }

    public void Add(IEnumerable<RewardChest> chests)
    {
        ArgumentNullException.ThrowIfNull(chests);
        var before = _chests.Count;
        foreach (var chest in chests)
        {
            ArgumentNullException.ThrowIfNull(chest);
            _chests.Add(chest);
        }
        if (_chests.Count != before) Revision++;
    }

    /// <summary>Why opening chest <paramref name="index"/> into <paramref name="inventory"/> would be refused now, or <see cref="ItemRefusal.None"/>.</summary>
    /// <exception cref="ArgumentException">The inventory takes its ids from another authority.</exception>
    public ItemRefusal CanOpen(int index, Inventory inventory) => Check(index, inventory, out _);

    /// <summary>
    /// Opens chest <paramref name="index"/>: its contents go into <paramref name="inventory"/> as new items with ids from the
    /// session's authority, and the chest is gone. Refused, with the chest kept, for a bad index
    /// (<see cref="ItemRefusal.NoSuchChest"/>), contents the catalog doesn't know or can't hold, or no room for all of them.
    /// </summary>
    /// <exception cref="ArgumentException">The inventory takes its ids from another authority.</exception>
    public ItemRefusal TryOpen(int index, Inventory inventory, out IReadOnlyList<ItemInstance> items)
    {
        items = [];
        if (Check(index, inventory, out var definitions) is var refusal and not ItemRefusal.None) return refusal;
        var contents = _chests[index].Contents;
        var issued = new ItemInstance[contents.Count];
        for (var i = 0; i < issued.Length; i++) issued[i] = _ids.Issue(definitions[i], contents[i].Rarity, contents[i].Count);
        if (inventory.TryAddAll(issued) is var added and not ItemRefusal.None) return added;
        _chests.RemoveAt(index);
        Revision++;
        items = issued;
        return ItemRefusal.None;
    }

    private ItemRefusal Check(int index, Inventory inventory, out ItemData[] definitions)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        // Items from a second authority could share an id with the session's.
        if (!ReferenceEquals(inventory.Ids, _ids)) throw new ArgumentException("the inventory must use the session's item id authority", nameof(inventory));
        definitions = [];
        if (index < 0 || index >= _chests.Count) return ItemRefusal.NoSuchChest;
        var contents = _chests[index].Contents;
        definitions = new ItemData[contents.Count];
        for (var i = 0; i < contents.Count; i++)
        {
            var (definitionId, rarity, count) = contents[i];
            if (!inventory.Catalog.TryGet(definitionId, out var definition)) return ItemRefusal.UnknownItem;
            // No id yet: a stand-in id of 1 passes Problem's only id rule, so only the shape is checked (as HasRoomFor does).
            if (new ItemInstance(1, definitionId, rarity) { Count = count }.Problem(definition) is not null) return ItemRefusal.InvalidItem;
            definitions[i] = definition;
        }
        return inventory.HasRoomFor(contents.Select(d => (d.DefinitionId, d.Rarity, d.Count))) ? ItemRefusal.None : ItemRefusal.InventoryFull;
    }
}
