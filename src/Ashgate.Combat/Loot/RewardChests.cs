using System.Diagnostics.CodeAnalysis;
using Ashgate.Combat.Items;
using Ashgate.Combat.Run;

namespace Ashgate.Combat.Loot;

/// <summary>One reward chest: its contents, rolled when the run's grade became final, shown and given when it is opened.</summary>
public sealed record RewardChest(IReadOnlyList<LootDrop> Contents);

/// <summary>What one player's claim gave: the chests added to their pending chests, and how many the cap refused.</summary>
public sealed record ChestClaim(IReadOnlyList<RewardChest> Given, int RefusedForCap);

/// <summary>
/// The reward chests of one dungeon run: once the grade is final, each player of a cleared run gets the chest count of their
/// own final grade, also a player who was out of revives at the clear or has left the scene while their record is still
/// held (on a server, one saved and gone by the claim gets none: <see cref="ClaimAll"/> skips them); a failed run gives none. Each
/// player's chests are rolled from the chest table with that player's own generator, seeded from the run's loot seed and
/// the stable <c>PlayerId</c> (<see cref="LootStream.Chest"/>), so one player's chests never depend on another's. Claimed
/// once per player, straight into that player's <see cref="PendingChests"/>. Create one per run, with that run's tracker
/// and roster.
/// </summary>
public sealed class RunChests
{
    private readonly RunTracker _tracker;
    private readonly GradeTuning _tuning;
    private readonly DropTable _table;
    private readonly ItemCatalog _catalog;
    private readonly ulong _runSeed;
    private readonly Dictionary<ulong, long> _roster;
    private readonly Dictionary<long, Claimed> _claimed = [];

    private sealed record Claimed(GradeReport Report, IReadOnlyList<RewardChest> Chests, int RefusedForCap);

    /// <param name="tracker">The run's tracker; the grades are read from it.</param>
    /// <param name="tuning">The dungeon's sanitized grade tuning (the chest count per grade).</param>
    /// <param name="chestTable">The dungeon's chest table, from <see cref="TrySanitizeTable"/>.</param>
    /// <param name="catalog">The item list the table was sanitized against.</param>
    /// <param name="runSeed">The run's loot seed.</param>
    /// <param name="roster">
    /// The run's players by stable <c>PlayerId</c> (1 or more, one entry per player): each one's id in the tracker (its entity
    /// id, which the game makes the <c>PlayerId</c> itself; <see cref="Damage.EntityIdAuthority"/>) to that <c>PlayerId</c>. Every key must be a player of the tracker; a
    /// tracker player left off the roster (a second node of one player) gets nothing. Fixed for the run, so a claim can't
    /// pair a run id with the wrong player.
    /// </param>
    /// <exception cref="ArgumentException">The table isn't a chest table (<see cref="TrySanitizeTable"/>), or the roster is invalid.</exception>
    public RunChests(RunTracker tracker, GradeTuning tuning, DropTable chestTable, ItemCatalog catalog, ulong runSeed, IReadOnlyDictionary<ulong, long> roster)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(chestTable);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(roster);
        if (ChestProblem(chestTable, catalog) is { } problem)
            throw new ArgumentException($"not a chest table: {problem}; sanitize it with {nameof(TrySanitizeTable)}", nameof(chestTable));
        if (roster.Values.Any(id => id < 1)) throw new ArgumentException("every stable player id must be 1 or more", nameof(roster));
        if (roster.Values.Distinct().Count() != roster.Count) throw new ArgumentException("two run players share a stable player id", nameof(roster));
        foreach (var runPlayerId in roster.Keys)
            if (tracker.StatsOf(runPlayerId) is null) throw new ArgumentException($"run player {runPlayerId} on the roster isn't a player of the run", nameof(roster));
        _tracker = tracker;
        _tuning = tuning;
        _table = chestTable;
        _catalog = catalog;
        _runSeed = runSeed;
        _roster = new Dictionary<ulong, long>(roster);
    }

    /// <summary>
    /// A chest table from <paramref name="raw"/>: <see cref="DropTable.Sanitized"/>, then the shape that makes every chest give
    /// something and fit an empty inventory, one line per fix: no nothing weight, at least one roll, and at most the
    /// inventory's slot count (each roll gives one item or one stack). False, with no table, when no entry has a weight.
    /// </summary>
    public static bool TrySanitizeTable(DropTable raw, ItemCatalog catalog, string name, [NotNullWhen(true)] out DropTable? table, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(catalog);
        // 0 rolls gives a plain table's "drops nothing" line; a chest gets its own line instead, since it rolls once.
        var clean = (raw.Rolls == 0 ? raw with { Rolls = 1 } : raw).Sanitized(catalog, name, out problems);
        if (raw.Rolls == 0) problems.Add($"{name} {nameof(DropTable.Rolls)} 0: a chest holds at least one item; using 1");
        table = null;
        if (!clean.Entries.Any(e => e is { Weight: > 0 }))
        {
            problems.Add($"{name} is refused as a chest table: no entry has a weight, so its chests would be empty");
            return false;
        }
        if (clean.NothingWeight > 0)
        {
            problems.Add($"{name} {nameof(DropTable.NothingWeight)} {clean.NothingWeight}: a chest roll always gives an item, so lower {nameof(DropTable.Rolls)} for fewer items instead; using 0");
            clean = clean with { NothingWeight = 0 };
        }
        if (clean.Rolls < 1)
        {
            problems.Add($"{name} {nameof(DropTable.Rolls)} {clean.Rolls}: a chest holds at least one item; using 1");
            clean = clean with { Rolls = 1 };
        }
        var slots = catalog.Tuning.InventorySlots;
        if (clean.Rolls > slots)
        {
            problems.Add($"{name} {nameof(DropTable.Rolls)} {clean.Rolls} is more than the inventory's {slots} slots, so a chest might not fit an empty inventory; using {slots}");
            clean = clean with { Rolls = slots };
        }
        table = clean;
        return true;
    }

    private static string? ChestProblem(DropTable table, ItemCatalog catalog)
    {
        if (table.NothingWeight != 0) return "it has a nothing weight";
        if (table.Rolls < 1) return "it rolls less than once";
        if (table.Rolls > catalog.Tuning.InventorySlots) return $"it rolls more than the inventory's {catalog.Tuning.InventorySlots} slots";
        return table.DropsNothing ? "no entry has a weight" : null;
    }

    /// <summary>The run's players: tracker id to stable <c>PlayerId</c>.</summary>
    public IReadOnlyDictionary<ulong, long> Roster => _roster;

    /// <summary>True once the player with this stable <c>PlayerId</c> has claimed.</summary>
    public bool HasClaimed(long playerId) => _claimed.ContainsKey(playerId);

    /// <summary>What the player's claim gave (the chests added, not those the cap refused), or null before they claimed.</summary>
    public IReadOnlyList<RewardChest>? ClaimedChests(long playerId) => _claimed.GetValueOrDefault(playerId)?.Chests;

    /// <summary>How many of the player's rolled chests the cap refused (<see cref="ItemRefusal.ChestCap"/>), or null before they claimed.</summary>
    public int? ClaimedRefusedForCap(long playerId) => _claimed.GetValueOrDefault(playerId)?.RefusedForCap;

    /// <summary>
    /// The overall grade the player's chests were counted from, or null before they claimed. A late event can still change
    /// <see cref="RunTracker.FinalGrade"/>; the results panel shows this one so it agrees with the chest count.
    /// </summary>
    public Grade? ClaimedGrade(long playerId) => ClaimedReport(playerId)?.Overall;

    /// <summary>The whole grade report the player's chests were counted from (every category as it was at the claim), or null before they claimed.</summary>
    public GradeReport? ClaimedReport(long playerId) => _claimed.GetValueOrDefault(playerId)?.Report;

    /// <summary>
    /// Claims the chests of the roster player <paramref name="runPlayerId"/> (the tracker's id; the stable id comes from the
    /// roster), the first time it is asked once the grade is final on <paramref name="worldTick"/>, and adds them to
    /// <paramref name="into"/>. Returns the chests added; one past <paramref name="into"/>'s cap isn't given and is counted in
    /// <see cref="ClaimedRefusedForCap"/>. Gives nothing and claims nothing before the grade is final (running, failed, or
    /// still open), for a player not on the roster, or a second time.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="into"/> belongs to another player.</exception>
    public IReadOnlyList<RewardChest> Claim(ulong runPlayerId, long worldTick, PendingChests into)
    {
        ArgumentNullException.ThrowIfNull(into);
        if (!_roster.TryGetValue(runPlayerId, out var playerId)) return [];
        if (into.OwnerId != playerId) throw new ArgumentException($"those pending chests belong to player {into.OwnerId}, not {playerId}", nameof(into));
        if (!_tracker.IsGradeFinal(worldTick) || _claimed.ContainsKey(playerId)) return [];
        var grade = _tracker.FinalGrade(runPlayerId, _tuning);
        if (grade is null) return [];
        var rng = new LootRng(LootRng.Derive(_runSeed, playerId, LootStream.Chest));
        var count = Math.Max(0, grade.Reward.Chests);
        var given = new List<RewardChest>(count);
        var refused = 0;
        for (var i = 0; i < count; i++)
        {
            var chest = new RewardChest(_table.Roll(rng, _catalog));
            if (into.TryAdd(chest) == ItemRefusal.None) given.Add(chest);
            else refused++;
        }
        var chests = given.AsReadOnly();
        _claimed.Add(playerId, new Claimed(grade, chests, refused));
        return chests;
    }

    /// <summary>
    /// <see cref="Claim"/> for every roster player, in the scene or not, each into <paramref name="pendingFor"/>'s holder for
    /// their stable id. A player it gives no holder for (null: a server player saved and gone) is skipped, unclaimed, and the
    /// others still claim. Returns what each player's claim gave this call, by stable id (players who got nothing and had
    /// nothing refused are left out).
    /// </summary>
    public IReadOnlyDictionary<long, ChestClaim> ClaimAll(long worldTick, Func<long, PendingChests?> pendingFor)
    {
        ArgumentNullException.ThrowIfNull(pendingFor);
        var given = new Dictionary<long, ChestClaim>();
        if (!_tracker.IsGradeFinal(worldTick)) return given;
        foreach (var (runPlayerId, playerId) in _roster)
        {
            if (_claimed.ContainsKey(playerId)) continue;
            if (pendingFor(playerId) is not { } into) continue;
            var chests = Claim(runPlayerId, worldTick, into);
            var refused = ClaimedRefusedForCap(playerId) ?? 0;
            if (chests.Count > 0 || refused > 0) given.Add(playerId, new ChestClaim(chests, refused));
        }
        return given;
    }
}

/// <summary>
/// One player's unopened reward chests, kept for the session: claimed chests wait here until they are opened, on the
/// results panel or later from the inventory window. Opening puts a chest's whole contents into the inventory, or nothing:
/// a chest that doesn't fit is refused and stays, and so does a loaded chest the current data can't open (an item it doesn't
/// know or can't hold, more stacks than the inventory has slots, or no rows). The session holder must open them only into the
/// owner's own inventory (<see cref="OwnerId"/>); the inventory doesn't know its player. At most <see cref="Cap"/> chests are
/// given; a loaded character keeps every stored chest, even past it.
/// </summary>
public sealed class PendingChests
{
    private readonly List<RewardChest> _chests = [];
    private readonly HashSet<RewardChest> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly ItemIdAuthority _ids;

    /// <param name="ownerId">The stable <c>PlayerId</c> of the player these chests belong to.</param>
    /// <param name="ids">The session's one id authority; every inventory a chest opens into must use it.</param>
    /// <param name="cap">Most chests given (<see cref="ItemTuning.MaxPendingChests"/>); kept to 1 to <see cref="ItemTuning.MaxPendingChestsLimit"/>.</param>
    public PendingChests(long ownerId, ItemIdAuthority ids, int cap = ItemTuning.MaxPendingChestsLimit)
    {
        ArgumentNullException.ThrowIfNull(ids);
        OwnerId = ownerId;
        _ids = ids;
        Cap = Math.Clamp(cap, 1, ItemTuning.MaxPendingChestsLimit);
        Chests = _chests.AsReadOnly();
    }

    public long OwnerId { get; }

    /// <summary>Most unopened chests this player is given; a chest past it is refused (<see cref="ItemRefusal.ChestCap"/>).</summary>
    public int Cap { get; }

    /// <summary>The unopened chests, oldest first.</summary>
    public IReadOnlyList<RewardChest> Chests { get; }

    /// <summary>Goes up by one with every change, so a window can watch it.</summary>
    public int Revision { get; private set; }

    /// <summary>
    /// Gives one chest: refused with <see cref="ItemRefusal.ChestCap"/> once <see cref="Cap"/> chests are pending (the caller
    /// shows the refusal), and with <see cref="ItemRefusal.AlreadyHeld"/> for a chest already here or already opened from here
    /// (the same chest object), so handing one chest over twice can't give its items twice.
    /// </summary>
    public ItemRefusal TryAdd(RewardChest chest)
    {
        ArgumentNullException.ThrowIfNull(chest);
        if (_seen.Contains(chest)) return ItemRefusal.AlreadyHeld;
        if (_chests.Count >= Cap) return ItemRefusal.ChestCap;
        _seen.Add(chest);
        _chests.Add(chest);
        Revision++;
        return ItemRefusal.None;
    }

    /// <summary>
    /// <see cref="TryAdd"/> for each chest in order: those already here or opened from here are skipped, and those past
    /// <see cref="Cap"/> aren't given. Returns how many were added.
    /// </summary>
    public int Add(IEnumerable<RewardChest> chests)
    {
        ArgumentNullException.ThrowIfNull(chests);
        var added = 0;
        foreach (var chest in chests)
            if (TryAdd(chest) == ItemRefusal.None) added++;
        return added;
    }

    /// <summary>A loaded character's stored chests, oldest first, all kept (also past <see cref="Cap"/>: nothing stored is dropped).</summary>
    internal void Load(IEnumerable<RewardChest> chests)
    {
        foreach (var chest in chests)
        {
            if (!_seen.Add(chest)) continue;
            _chests.Add(chest);
        }
        Revision++;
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
        // Check mirrors TryAddAll's refusals for fresh items, so this add can't fail; a new rule there must be mirrored here, or ids are burned.
        if (inventory.TryAddAll(issued) is var added and not ItemRefusal.None)
            throw new InvalidOperationException($"a chest passed the open check but the inventory refused it ({added}); the open check is out of step with TryAddAll");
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
        // A chest with no rows exists only as a player's blanked read; opening it would give nothing and lose it.
        if (contents.Count == 0) return ItemRefusal.InvalidItem;
        definitions = new ItemData[contents.Count];
        for (var i = 0; i < contents.Count; i++)
        {
            var (definitionId, rarity, count) = contents[i];
            if (!inventory.Catalog.TryGet(definitionId, out var definition)) return ItemRefusal.UnknownItem;
            // No id yet: a stand-in id of 1 passes Problem's only id rule, so only the shape is checked (as HasRoomFor does).
            if (new ItemInstance(1, definitionId, rarity) { Count = count }.Problem(definition) is not null) return ItemRefusal.InvalidItem;
            definitions[i] = definition;
        }
        var rows = contents.Select(d => (d.DefinitionId, d.Rarity, d.Count));
        if (inventory.HasRoomFor(rows)) return ItemRefusal.None;
        // A loaded chest may not fit even a bag emptied of all it can move (stored before the bag shrank, or beside unusable
        // items): making room can't help, so it isn't "full".
        return inventory.HasRoomOnceEmptied(rows) ? ItemRefusal.InventoryFull : ItemRefusal.Unusable;
    }
}
