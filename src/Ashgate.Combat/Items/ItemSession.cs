using System.Diagnostics.CodeAnalysis;
using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Items;

/// <summary>
/// One player's items as a save holds them: filled inventory and rune board slots by number, worn items by equipment slot id,
/// unopened chests oldest first, and the enhancement generator's state (null: none stored). Plain values, so a server maps
/// them to and from its storage.
/// </summary>
public sealed record StoredItems(
    IReadOnlyList<StoredSlot> Inventory,
    IReadOnlyList<StoredWorn> Equipment,
    IReadOnlyList<StoredSlot> RuneBoard,
    IReadOnlyList<RewardChest> PendingChests,
    LootRngState? Enhancement)
{
    /// <summary>Why no save can have this shape, or null: a missing list or entry, a slot listed twice, a negative slot, an empty slot id, or a chest with no rows.</summary>
    public string? ShapeProblem()
    {
        if (Inventory is null || Equipment is null || RuneBoard is null || PendingChests is null) return "a list is missing";
        var numbered = new HashSet<int>();
        foreach (var entry in Inventory)
        {
            if (entry?.Item is null) return "an inventory entry is missing";
            if (entry.Slot < 0) return $"inventory slot {entry.Slot} is negative";
            if (!numbered.Add(entry.Slot)) return $"inventory slot {entry.Slot} is listed twice";
        }
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Equipment)
        {
            if (entry?.Item is null) return "an equipment entry is missing";
            if (string.IsNullOrEmpty(entry.Slot)) return "an equipment slot id is empty";
            if (!named.Add(entry.Slot)) return $"equipment slot '{entry.Slot}' is listed twice";
        }
        numbered.Clear();
        foreach (var entry in RuneBoard)
        {
            if (entry?.Item is null) return "a rune board entry is missing";
            if (entry.Slot < 0) return $"rune board slot {entry.Slot} is negative";
            if (!numbered.Add(entry.Slot)) return $"rune board slot {entry.Slot} is listed twice";
        }
        for (var i = 0; i < PendingChests.Count; i++)
        {
            if (PendingChests[i]?.Contents is not { } contents) return $"pending chest {i} is missing";
            if (contents.Count == 0) return $"pending chest {i} has no rows (a player's read, which hides chest contents)";
        }
        return null;
    }
}

/// <summary>
/// One player's items for the session: the <see cref="Inventory"/>, the <see cref="Equipment"/> worn from it, the
/// <see cref="RuneBoard"/> placed from it and the unopened reward chests (<see cref="PendingChests"/>).
/// </summary>
public sealed class PlayerItems
{
    internal PlayerItems(long playerId, ItemCatalog catalog, ItemIdAuthority ids, RuneSetCatalog sets)
    {
        PlayerId = playerId;
        Inventory = new Inventory(catalog, ids);
        Equipment = new Equipment(Inventory);
        RuneBoard = new RuneBoard(Inventory, sets);
        PendingChests = new PendingChests(playerId, ids, catalog.Tuning.MaxPendingChests);
    }

    /// <summary>True when an item with <paramref name="id"/> is anywhere in this player's items, usable or not.</summary>
    public bool Holds(long id) => Inventory.Holds(id);

    /// <summary>Every item this player holds: inventory, equipment and rune board, usable or not.</summary>
    internal IEnumerable<ItemInstance> AllItems() => Inventory.AllItems().Concat(Equipment.AllItems()).Concat(RuneBoard.AllItems());

    public long PlayerId { get; }

    public Inventory Inventory { get; }

    public Equipment Equipment { get; }

    /// <summary>The runes placed from <see cref="Inventory"/> (level 1 until the owner sets it).</summary>
    public RuneBoard RuneBoard { get; }

    /// <summary>The player's unopened reward chests, owned by <see cref="PlayerId"/>; open them only into <see cref="Inventory"/>.</summary>
    public PendingChests PendingChests { get; }
}

/// <summary>
/// Every player's items and the loot generators for one session (M6 keeps them in memory until the game quits; M8's
/// server owns them): one <see cref="PlayerItems"/> per player id, one <see cref="ItemIdAuthority"/> for all of them, the
/// session's ground loot generator (outside a run), each player's enhancement generator, and the running dungeon run's
/// ground loot generator. Every seed it draws itself comes from <c>drawSeed</c> (the game: the seeded global RNG), once:
/// the session seed on first use and each run's seed when the run starts. <see cref="SetSeed"/> replaces the session seed,
/// every player's enhancement seed (offline only) and the next run's seed (that run only).
/// </summary>
public sealed class ItemSession
{
    private readonly Dictionary<long, PlayerItems> _players = [];
    private readonly Dictionary<long, LootRng> _enhancement = [];
    private readonly Func<ulong> _drawSeed;
    private ulong? _sessionSeed;
    private LootRng? _sessionLoot;

    /// <param name="drawSeed">A fresh seed each call (the game: the seeded global RNG).</param>
    /// <param name="sets">The rune sets every player's board counts toward; null: none.</param>
    public ItemSession(ItemCatalog catalog, Func<ulong> drawSeed, RuneSetCatalog? sets = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(drawSeed);
        Catalog = catalog;
        _drawSeed = drawSeed;
        Sets = sets ?? new RuneSetCatalog([]);
    }

    public ItemCatalog Catalog { get; }

    /// <summary>The rune sets every player's <see cref="PlayerItems.RuneBoard"/> counts toward.</summary>
    public RuneSetCatalog Sets { get; }

    /// <summary>The one id counter every player's inventory issues from.</summary>
    public ItemIdAuthority Ids { get; } = new();

    /// <summary>The players with a record so far.</summary>
    public IReadOnlyCollection<PlayerItems> Players => _players.Values;

    /// <summary>
    /// Starts <see cref="Ids"/> at <paramref name="next"/> (the backend's next id): the PC's id authority calls it once, before
    /// any player is loaded or any id issued.
    /// </summary>
    /// <exception cref="InvalidOperationException">A player has a record already, an id was issued, or the start is set already.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="next"/> is outside 1 to <see cref="ItemIdAuthority.MaxNext"/>.</exception>
    public void StartIds(long next)
    {
        if (_players.Count > 0) throw new InvalidOperationException("players have items already; the id start must come first");
        Ids.StartAt(next);
    }

    /// <summary>
    /// Starts <see cref="Ids"/> in a range handed to this process (<see cref="ItemIdAuthority.StartInRange"/>): a dungeon calls it
    /// once, before any player is loaded or any id issued.
    /// </summary>
    /// <exception cref="InvalidOperationException">A player has a record already, an id was issued, or the start is set already.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The range isn't inside 1 to <see cref="ItemIdAuthority.MaxItemId"/>, or is empty.</exception>
    public void StartIdsInRange(long first, long count)
    {
        if (_players.Count > 0) throw new InvalidOperationException("players have items already; the id start must come first");
        Ids.StartInRange(first, count);
    }

    /// <summary>The live player other than <paramref name="playerId"/> and <paramref name="except"/> holding an item with <paramref name="itemId"/>, or null.</summary>
    public long? HolderOtherThan(long playerId, long itemId, long? except = null)
    {
        foreach (var (id, items) in _players)
            if (id != playerId && id != except && items.Holds(itemId)) return id;
        return null;
    }

    /// <summary>
    /// <paramref name="item"/> as it arrives in <paramref name="playerId"/>'s bag (a pick-up or a trade): with a new id from
    /// <see cref="Ids"/>, and one line to <paramref name="log"/>, when another live player holds its id, else unchanged. The
    /// trade's other side (<paramref name="tradeCounterpart"/>) doesn't count as a holder: in the trade's first save phase
    /// the giver still holds the item, and traded items keep their ids.
    /// </summary>
    public ItemInstance Arriving(long playerId, ItemInstance item, long? tradeCounterpart = null, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (HolderOtherThan(playerId, item.Id, tradeCounterpart) is not { } holder) return item;
        var renewed = item with { Id = Ids.Issue() };
        log?.Invoke($"player {playerId}: arriving item {item.Id} ({item.DefinitionId}) is also held by player {holder}; given id {renewed.Id}");
        return renewed;
    }

    /// <summary>
    /// Loads a player's stored items into a new record (a server, once the ids are started with <see cref="StartIds"/>), by
    /// the load rule: nothing stored is trimmed, merged, split or dropped. An item that doesn't fit the current data (an
    /// unknown definition, a count or level its definition can't have, a material in another rarity, gear in another slot or
    /// not gear in an equipment slot, a second rune for one skill) stays in its slot as stored, unusable, with one line to
    /// <paramref name="log"/>; one in a slot the data doesn't have (past the inventory or rune board size, an unknown
    /// equipment slot) is kept aside the same way. Each is saved back unchanged by <see cref="Save"/>. An item whose id is
    /// outside 1 to <see cref="ItemIdAuthority.MaxItemId"/>, one the authority would still issue (<see cref="ItemIdAuthority.IsUnissued"/>), held twice in this record, or held by another live player gets a new id
    /// from <see cref="Ids"/>, with a line (the only change a load makes). Chests stay pending as stored, also past the cap;
    /// one the current data can't open gets a line. A stored enhancement generator (two or more non-zero words) continues; a
    /// missing or broken one is replaced by a newly seeded one, with a line. False, with nothing changed and the reason in
    /// <paramref name="problem"/>, for a stored shape no save can have: a slot listed twice, a negative slot, an empty slot
    /// id, or a chest with no rows (a player's blanked read).
    /// </summary>
    /// <exception cref="InvalidOperationException">The ids aren't started, or <paramref name="playerId"/> has a record already.</exception>
    public bool TryLoad(long playerId, StoredItems stored, Action<string>? log, [NotNullWhen(true)] out PlayerItems? items, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1; 0 is the shared ground loot's");
        if (!Ids.Started) throw new InvalidOperationException("start the item ids (StartIds) before loading a player");
        if (_players.ContainsKey(playerId)) throw new InvalidOperationException($"player {playerId} has a record already");
        items = null;
        problem = stored.ShapeProblem();
        if (problem is not null) return false;

        var others = new Dictionary<long, long>();
        foreach (var (id, other) in _players)
            foreach (var held in other.AllItems())
                others.TryAdd(held.Id, id);
        var seen = new HashSet<long>();
        ItemInstance Checked(ItemInstance item, string where)
        {
            string? reason = null;
            if (item.Id < 1 || item.Id > ItemIdAuthority.MaxItemId) reason = "is outside the item id range";
            else if (Ids.IsUnissued(item.Id)) reason = "is not issued yet";
            else if (seen.Contains(item.Id)) reason = "is held twice by this player";
            else if (others.TryGetValue(item.Id, out var holder)) reason = $"is also held by player {holder}";
            if (reason is not null)
            {
                var renewed = item with { Id = Ids.Issue() };
                log?.Invoke($"player {playerId}: item {item.Id} ({item.DefinitionId}) in {where}: its id {reason}; given id {renewed.Id}");
                item = renewed;
            }
            seen.Add(item.Id);
            return item;
        }

        var record = new PlayerItems(playerId, Catalog, Ids, Sets);
        var catalog = Catalog;
        void LogUnusable(ItemInstance item, string where, string why) =>
            log?.Invoke($"player {playerId}: item {item.Id} ({item.DefinitionId}) in {where} is unusable: {why}; kept as stored");

        // In slot order, so which of two clashing items is unusable (or re-id'd) doesn't depend on the read's order.
        foreach (var (slot, raw) in stored.Inventory.OrderBy(s => s.Slot))
        {
            var where = $"inventory slot {slot}";
            var item = Checked(raw, where);
            if (slot >= record.Inventory.Slots.Count)
            {
                LogUnusable(item, where, $"the inventory has {record.Inventory.Slots.Count} slots");
                record.Inventory.KeepOutside(new StoredSlot(slot, item));
                continue;
            }
            var why = ItemProblem(item, catalog, out _);
            if (why is not null) LogUnusable(item, where, why);
            record.Inventory.Load(slot, item, why is not null);
        }

        foreach (var (slot, raw) in stored.Equipment.OrderBy(s => s.Slot, StringComparer.Ordinal))
        {
            var where = $"equipment slot '{slot}'";
            var item = Checked(raw, where);
            if (!record.Equipment.SlotIds.Contains(slot))
            {
                LogUnusable(item, where, "the data has no such equipment slot");
                record.Equipment.KeepOutside(new StoredWorn(slot, item));
                continue;
            }
            var why = ItemProblem(item, catalog, out var definition);
            if (why is null && definition!.Kind != ItemKind.Gear) why = $"a {definition.Kind} can't be worn";
            if (why is null && definition!.Slot != slot) why = $"it is worn in '{definition.Slot}'";
            if (why is not null) LogUnusable(item, where, why);
            record.Equipment.Load(slot, item, why is not null);
        }

        foreach (var (slot, raw) in stored.RuneBoard.OrderBy(s => s.Slot))
        {
            var where = $"rune board slot {slot}";
            var item = Checked(raw, where);
            if (slot >= record.RuneBoard.Slots.Count)
            {
                LogUnusable(item, where, $"the rune board has {record.RuneBoard.Slots.Count} slots");
                record.RuneBoard.KeepOutside(new StoredSlot(slot, item));
                continue;
            }
            var why = ItemProblem(item, catalog, out var definition);
            if (why is null && (definition!.Kind != ItemKind.Rune || definition.Rune is null)) why = $"a {definition.Kind} can't be placed on the rune board";
            if (why is null && record.RuneBoard.HasUsableRuneFor(definition!.Rune!.SkillId)) why = $"a rune for '{definition.Rune.SkillId}' is placed already";
            if (why is not null) LogUnusable(item, where, why);
            record.RuneBoard.Load(slot, item, why is not null);
        }

        record.PendingChests.Load(stored.PendingChests);
        for (var i = 0; i < stored.PendingChests.Count; i++)
            if (ChestProblem(stored.PendingChests[i], catalog) is { } why)
                log?.Invoke($"player {playerId}: pending chest {i} can't be opened: {why}; kept as stored");

        LootRng? generator = null;
        if (stored.Enhancement is { } state && LootRng.TryRestore(state, out var restored)) generator = restored;
        else
        {
            generator = NewEnhancementGenerator(playerId);
            log?.Invoke(stored.Enhancement is null
                ? $"player {playerId}: no stored enhancement generator; seeded a new one"
                : $"player {playerId}: the stored enhancement generator has fewer than two non-zero words; seeded a new one");
        }

        _players.Add(playerId, record);
        _enhancement[playerId] = generator;
        items = record;
        return true;
    }

    /// <summary>
    /// <paramref name="playerId"/>'s items as they are saved: every filled slot in order (usable or not), then the items kept
    /// aside, the pending chests oldest first and the enhancement generator's state.
    /// </summary>
    /// <exception cref="InvalidOperationException">The player has no record.</exception>
    public StoredItems Save(long playerId)
    {
        if (!_players.TryGetValue(playerId, out var items)) throw new InvalidOperationException($"player {playerId} has no record");
        var inventory = new List<StoredSlot>();
        for (var i = 0; i < items.Inventory.Slots.Count; i++)
            if (items.Inventory.Slots[i] is { } item) inventory.Add(new StoredSlot(i, item));
        inventory.AddRange(items.Inventory.Outside);
        var equipment = new List<StoredWorn>();
        foreach (var slot in items.Equipment.SlotIds)
            if (items.Equipment.In(slot) is { } item) equipment.Add(new StoredWorn(slot, item));
        equipment.AddRange(items.Equipment.Outside);
        var board = new List<StoredSlot>();
        for (var i = 0; i < items.RuneBoard.Slots.Count; i++)
            if (items.RuneBoard.Slots[i] is { } item) board.Add(new StoredSlot(i, item));
        board.AddRange(items.RuneBoard.Outside);
        return new StoredItems(inventory, equipment, board, [.. items.PendingChests.Chests], EnhancementOf(playerId).State);
    }

    /// <summary>Drops <paramref name="playerId"/>'s record and generator (the player left and was saved): their ids no longer count as held.</summary>
    public bool Remove(long playerId)
    {
        _enhancement.Remove(playerId);
        return _players.Remove(playerId);
    }

    /// <summary>Why a stored item can't be used with the current data anywhere, or null: its definition, shape and level.</summary>
    private static string? ItemProblem(ItemInstance item, ItemCatalog catalog, out ItemData? definition)
    {
        if (!catalog.TryGet(item.DefinitionId, out definition)) return "its definition isn't in the data";
        if (item.Problem(definition) is { } problem) return problem;
        return item.Level > catalog.Enhancement.MaxLevel ? $"level {item.Level} is above the highest, {catalog.Enhancement.MaxLevel}" : null;
    }

    /// <summary>Why a stored chest can't be opened with the current data whatever the bag holds, or null.</summary>
    private static string? ChestProblem(RewardChest chest, ItemCatalog catalog)
    {
        if (chest.Contents.Count > catalog.Tuning.InventorySlots)
            return $"it holds {chest.Contents.Count} stacks, more than the inventory's {catalog.Tuning.InventorySlots} slots";
        foreach (var (definitionId, rarity, count) in chest.Contents)
        {
            if (!catalog.TryGet(definitionId, out var definition)) return $"'{definitionId}' isn't in the data";
            // No id yet: a stand-in id of 1 passes Problem's only id rule, so only the shape is checked (as the open check does).
            if (new ItemInstance(1, definitionId, rarity) { Count = count }.Problem(definition) is { } problem) return problem;
        }
        return null;
    }

    private LootRng NewEnhancementGenerator(long playerId)
    {
        // A fresh seed's state has two or more non-zero words all but always; a save of one with fewer would never restore.
        while (true)
        {
            var rng = Enhancement.NewGenerator(_drawSeed(), playerId);
            if (rng.State.NonZeroWords >= 2) return rng;
        }
    }

    /// <summary>
    /// The items of <paramref name="playerId"/>. Offline they are made empty on first use (equipment and rune board at level 1:
    /// the owner sets the level); on a server (the ids started with <see cref="StartIds"/>) only a player loaded with
    /// <see cref="TryLoad"/> has items, so an empty record can never be saved over a stored one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An id below 1: <see cref="LootRng.SharedPlayerId"/> (0) is the party's.</exception>
    /// <exception cref="InvalidOperationException">On a server, <paramref name="playerId"/> isn't loaded.</exception>
    public PlayerItems For(long playerId)
    {
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1; 0 is the shared ground loot's");
        if (_players.TryGetValue(playerId, out var found)) return found;
        if (Ids.Started) throw new InvalidOperationException($"player {playerId} isn't loaded; a server gives items only to players loaded with TryLoad");
        return _players[playerId] = new PlayerItems(playerId, Catalog, Ids, Sets);
    }

    /// <summary>
    /// <paramref name="playerId"/>'s unopened reward chests (<see cref="PlayerItems.PendingChests"/>): one holder per player for the
    /// session, on the session's id authority, so a run's <see cref="RunChests.ClaimAll"/> can hand them over.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An id below 1.</exception>
    /// <exception cref="InvalidOperationException">On a server, <paramref name="playerId"/> isn't loaded (<see cref="For"/>).</exception>
    public PendingChests PendingChestsFor(long playerId) => For(playerId).PendingChests;

    /// <summary>
    /// <see cref="PendingChestsFor"/>, but null on a server for a player that isn't loaded, so a run's
    /// <see cref="RunChests.ClaimAll"/> skips a player saved and gone before the claim instead of throwing.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An id below 1.</exception>
    public PendingChests? LoadedPendingChestsFor(long playerId) =>
        playerId >= 1 && Ids.Started && !_players.ContainsKey(playerId) ? null : For(playerId).PendingChests;

    /// <summary>The session's seed: set by <see cref="SetSeed"/>, or drawn on first use.</summary>
    public ulong SessionSeed => _sessionSeed ??= _drawSeed();

    /// <summary>The session's seed if it is set or drawn already, else null; reading it never draws (for showing it).</summary>
    public ulong? SessionSeedIfSet => _sessionSeed;

    /// <summary>The ground loot generator outside a run (the test room), from <see cref="SessionSeed"/>.</summary>
    public LootRng SessionLoot => _sessionLoot ??= new LootRng(LootRng.Derive(SessionSeed, LootRng.SharedPlayerId, LootStream.Session));

    /// <summary>
    /// <paramref name="playerId"/>'s enhancement generator, one per player for the session, from <see cref="SessionSeed"/> and the id
    /// (<see cref="Enhancement.NewGenerator"/>). On a server only a loaded player has one (the stored or newly seeded one from <see cref="TryLoad"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">On a server, <paramref name="playerId"/> isn't loaded.</exception>
    public LootRng EnhancementOf(long playerId)
    {
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1");
        if (_enhancement.TryGetValue(playerId, out var rng)) return rng;
        if (Ids.Started) throw new InvalidOperationException($"player {playerId} isn't loaded; a server's enhancement generators come from TryLoad");
        return _enhancement[playerId] = Enhancement.NewGenerator(SessionSeed, playerId);
    }

    /// <summary>The seed the next run starts with, once (null: that run draws one).</summary>
    public ulong? NextRunSeed { get; private set; }

    /// <summary>The running run's loot seed (null outside a run).</summary>
    public ulong? RunSeed { get; private set; }

    /// <summary>Whether <see cref="RunSeed"/> came from <see cref="SetSeed"/> rather than a draw.</summary>
    public bool RunSeedWasSet { get; private set; }

    /// <summary>The running run's ground loot generator (null outside a run).</summary>
    public LootRng? RunLoot { get; private set; }

    /// <summary>The generator ground drops roll from now: the run's during a run, the session's outside one.</summary>
    public LootRng GroundLoot => RunLoot ?? SessionLoot;

    /// <summary>
    /// The test hook and the dev console's <c>loot_seed</c>: <paramref name="seed"/> becomes the session seed (the session's
    /// ground loot starts over from it), every player's enhancement seed (each generator starts over from it and the
    /// player's id; on a server, where they are stored state, loaded generators are kept) and the next run's seed, used by
    /// that run only. A run already going keeps its own seed.
    /// </summary>
    public void SetSeed(ulong seed)
    {
        _sessionSeed = seed;
        _sessionLoot = null;
        if (!Ids.Started) _enhancement.Clear();
        NextRunSeed = seed;
    }

    /// <summary>
    /// A dungeon run starts: its seed is <see cref="NextRunSeed"/> (used up here) or a fresh draw, and its ground loot
    /// generator starts from it. Replaces a run still marked as going. Returns the seed.
    /// </summary>
    public ulong StartRun()
    {
        RunSeedWasSet = NextRunSeed is not null;
        var seed = NextRunSeed ?? _drawSeed();
        NextRunSeed = null;
        RunSeed = seed;
        RunLoot = new LootRng(LootRng.Derive(seed, LootRng.SharedPlayerId, LootStream.GroundLoot));
        return seed;
    }

    /// <summary>The run is over (its scene went): ground loot rolls from the session's generator again.</summary>
    public void EndRun()
    {
        RunSeed = null;
        RunSeedWasSet = false;
        RunLoot = null;
    }
}
