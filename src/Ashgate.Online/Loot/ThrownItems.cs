using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Loot;

/// <summary>Where a taker's writes stand, as the dungeon's save queue says.</summary>
public enum WriteState
{
    /// <summary>A write is waiting or in flight.</summary>
    Pending,

    /// <summary>Nothing is waiting or in flight: every write taken so far is stored.</summary>
    Settled,

    /// <summary>The character's writes stopped for good (an unexplained 409, a refusal): nothing more will be stored.</summary>
    Stopped,
}

/// <summary>Where one thrown item stands.</summary>
public enum ThrowStage
{
    /// <summary>On the floor, in no bag and in none of the thrower's writes.</summary>
    OnFloor,

    /// <summary>Taken; the taker's write holding it hasn't been asked for yet. The thrower's writes carry it.</summary>
    Taken,

    /// <summary>Taken, and the taker's write holding it was asked for; the thrower's writes carry it until that write settles.</summary>
    WriteAsked,

    /// <summary>
    /// The thrower left while the taker's write couldn't settle: the thrower's last write carries it too, duplicate over loss,
    /// until <see cref="ThrownItems.Forget"/>.
    /// </summary>
    Kept,
}

/// <summary>One thrown item: its floor drop, the thrower, the item and who took it.</summary>
public sealed record ThrownItem(long DropId, long ThrowerId, long ItemId, ThrowStage Stage, long? TakerId);

/// <summary>What happened to a thrown item the thrower's writes no longer need to track.</summary>
public enum ReleaseKind
{
    /// <summary>The taker's write settled: the thrower's writes stop carrying the item.</summary>
    Removed,

    /// <summary>Nobody took it before its thrower left: the floor drop is gone and the item is in no record.</summary>
    Deleted,

    /// <summary>
    /// The thrower left while the taker's write couldn't settle (its queue stopped, or the settle limit passed): the thrower's
    /// last write carries the item too, duplicate over loss.
    /// </summary>
    KeptBoth,
}

/// <summary>
/// One released item. For <see cref="ReleaseKind.Removed"/> the thrower's stored record may still hold the item, so
/// <see cref="ThrownItems.Update"/> names the thrower in <see cref="ThrownItems.ThrowersWaiting"/>; the thrower's live state
/// doesn't change for any kind.
/// </summary>
public sealed record ThrowRelease(long ThrowerId, long ItemId, long DropId, ReleaseKind Kind);

/// <summary>A thrower starting to leave: its untaken items deleted at once, and the takers whose write holding a thrown item must go out now.</summary>
public sealed record ThrowerLeave(IReadOnlyList<ThrowRelease> Deleted, IReadOnlyList<long> TakersToFlush);

/// <summary>
/// Thrown items in a dungeon (SR, 2027-01-02, #411): a thrown item leaves the thrower's bag at once, so its slot is free, and
/// lies on the floor; a part of a stack gets a new id and needs no free slot (settled in M8.6h3). Whoever picks it up owns it;
/// the thrower may pick it back up too (working call, #52 M8.6h3 q1). An item another player took is carried in the thrower's
/// writes (<see cref="AddHeld"/>) until the taker's write holding it settled (<see cref="TakerWriteAsked"/>, then
/// <see cref="Update"/>), so it is never missing from both records once a write holding it landed. The thrower is saved at
/// once after a throw, a take, a taker's writes stopping and a release (<see cref="ThrowersWaiting"/>; working call), so its
/// stored record follows within one write's round trip while the backend answers, or the length of an outage. When the
/// thrower leaves the dungeon, its untaken items are deleted with their floor drops; after a dungeon crash they are gone
/// too once the write after the throw landed (inside that window one comes back to the thrower: working call, pending SR's
/// second question on PR #413). Cost: one pass over this floor's thrown items per <see cref="Update"/>
/// and per thrower write (at most the throw cap per player and room; estimate, unmeasured).
/// </summary>
public sealed class ThrownItems
{
    private readonly List<Entry> _items = [];
    private readonly Dictionary<long, long> _leavingSince = [];
    private readonly HashSet<long> _throwersToSave = [];
    private readonly Action<string>? _log;

    public ThrownItems(GroundLoot floor, Action<string>? log = null)
    {
        Floor = floor ?? throw new ArgumentNullException(nameof(floor));
        _log = log;
    }

    /// <summary>
    /// The throwers whose stored record must change now: after a throw (the untaken item leaves it), a take (the taken item
    /// joins it), a taker's writes stopping, or a release (the taker's write holding it settled, so it leaves again). A stopped
    /// queue can't take a save, so skip it (it stays named). Save each other one at once, skipping the debounce, then call <see cref="ThrowerWriteAsked"/>.
    /// </summary>
    public IReadOnlyList<long> ThrowersWaiting => [.. _throwersToSave];

    /// <summary>The thrower's state now went into a write (queued with <see cref="CharacterSaves.Save"/>).</summary>
    public void ThrowerWriteAsked(long throwerId) => _throwersToSave.Remove(throwerId);

    public GroundLoot Floor { get; }

    /// <summary>Every thrown item not released yet (the kept ones included), oldest first.</summary>
    public IReadOnlyList<ThrownItem> Items => [.. _items.Select(e => e.View)];

    /// <summary>The thrown item behind floor drop <paramref name="dropId"/>, or null.</summary>
    public ThrownItem? Of(long dropId) => Find(dropId)?.View;

    /// <summary>True when <paramref name="dropId"/> is a thrown item still on the floor.</summary>
    public bool IsOnFloor(long dropId) => Find(dropId) is { Stage: ThrowStage.OnFloor };

    /// <summary>True while <paramref name="throwerId"/> is leaving (<see cref="BeginLeave"/> called, <see cref="Forget"/> not yet).</summary>
    public bool IsLeaving(long throwerId) => _leavingSince.ContainsKey(throwerId);

    /// <summary>
    /// Throws <paramref name="count"/> of the item in <paramref name="thrower"/>'s bag <paramref name="slot"/> (the caller checked
    /// the item is the player's, in the bag and not frozen) through
    /// <see cref="GroundLoot.DropFromInventory(long, Inventory, int, int, Vector3, GroundBounds, long, out GroundDrop?)"/>:
    /// the item leaves the bag and lies at <paramref name="feet"/> in <paramref name="room"/>. A whole stack keeps its id; a part
    /// gets a new one (refused <see cref="RequestRefusal.NoItemIds"/> with no id left). The throw cap is checked before anything
    /// changes. Refused while the thrower is leaving.
    /// </summary>
    public RequestRefusal Throw(ServerPlayer thrower, int slot, int count, Vector3 feet, GroundBounds room, long tick, out GroundDrop? drop)
    {
        ArgumentNullException.ThrowIfNull(thrower);
        drop = null;
        var bag = thrower.Items.Inventory;
        if (IsLeaving(thrower.PlayerId)) return RequestRefusal.PlayerFrozen;
        if (slot < 0 || slot >= bag.Slots.Count) return RequestRefusal.NoSuchSlot;
        if (bag.Slots[slot] is not { } stack) return RequestRefusal.EmptySlot;
        if (bag.IsUnusable(slot)) return RequestRefusal.Unusable;
        if (count < 1 || count > stack.Count) return RequestRefusal.BadCount;
        if (Floor.AtThrowLimit(thrower.PlayerId, room)) return RequestRefusal.ThrowLimit;
        if (!Floor.Catalog.TryGet(stack.DefinitionId, out _)) return RequestRefusal.UnknownItem;
        if (count < stack.Count && bag.Ids.IsExhausted) return RequestRefusal.NoItemIds;
        var laid = Floor.DropFromInventory(thrower.PlayerId, bag, slot, count, feet, room, tick, out drop);
        if (laid != ItemRefusal.None) return RefusalMap.From(laid);
        _items.Add(new Entry(drop!.Id, thrower.PlayerId, drop.Item));
        _throwersToSave.Add(thrower.PlayerId);
        return RequestRefusal.None;
    }

    /// <summary>
    /// Records that <paramref name="takerId"/> took thrown drop <paramref name="dropId"/> whole (the pick-up rules never take a
    /// thrown drop in part). Taken by its thrower, the item is simply back in the thrower's bag and forgotten here; taken by
    /// another player, the thrower's writes carry it until the taker's write holding it settled. Either way the thrower is
    /// named in <see cref="ThrowersWaiting"/>, since its stored record lacks the item since the throw.
    /// </summary>
    /// <exception cref="InvalidOperationException">The drop isn't a thrown item on the floor, or it was taken only in part.</exception>
    public void Taken(long dropId, long takerId)
    {
        if (Find(dropId) is not { Stage: ThrowStage.OnFloor } entry) throw new InvalidOperationException($"drop {dropId} is no thrown item on the floor");
        if (Floor.Drops.Any(d => d.Id == dropId)) throw new InvalidOperationException($"thrown drop {dropId} was taken only in part");
        _throwersToSave.Add(entry.ThrowerId);
        if (entry.ThrowerId == takerId)
        {
            _items.Remove(entry);
            return;
        }
        entry.Stage = ThrowStage.Taken;
        entry.TakerId = takerId;
    }

    /// <summary>
    /// The taker's state now went into a write (its save, a flush, its leave save): every item it took so far is in that
    /// write, so each one is released once the taker's writes settle. Call it only after
    /// <see cref="CharacterSaves.Save"/> queued that write: called earlier, a queue that settles before the write is queued
    /// would release the item with it in no write yet.
    /// </summary>
    public void TakerWriteAsked(long takerId)
    {
        foreach (var entry in _items)
            if (entry.Stage == ThrowStage.Taken && entry.TakerId == takerId) entry.Stage = ThrowStage.WriteAsked;
    }

    /// <summary>
    /// The takers with a taken item whose write hasn't been asked for yet. Save each at once, skipping the debounce: until
    /// that write lands, the item is safe only in the thrower's writes (working call, #52 M8.6h3 q2).
    /// </summary>
    public IReadOnlyList<long> TakersWaiting => [.. _items.Where(e => e.Stage == ThrowStage.Taken).Select(e => e.TakerId!.Value).Distinct()];

    /// <summary>The items <paramref name="throwerId"/>'s writes must carry besides its live items: taken, with the taker's write not settled, or kept.</summary>
    public IReadOnlyList<ItemInstance> HeldFor(long throwerId) =>
        [.. _items.Where(e => e.ThrowerId == throwerId && e.Stage != ThrowStage.OnFloor).Select(e => e.Item)];

    /// <summary>
    /// <paramref name="stored"/> (<paramref name="playerId"/>'s items as a save takes them) with <see cref="HeldFor"/> added,
    /// each in the lowest inventory slot number the write leaves free: a free bag slot first, so a load after a crash finds it
    /// usable, then slots past the bag (kept aside at a load, as a trade's first phase does). An item whose id the write holds
    /// already is skipped, and so is one with no slot number left below <see cref="BackendLimits.InventorySlots"/>. Set it as
    /// <see cref="CharacterSaves.AddToItemWrites"/>.
    /// </summary>
    public StoredItems AddHeld(long playerId, StoredItems stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var held = HeldFor(playerId);
        if (held.Count == 0) return stored;
        var ids = stored.Inventory.Select(s => s.Item.Id).Concat(stored.Equipment.Select(s => s.Item.Id)).Concat(stored.RuneBoard.Select(s => s.Item.Id)).ToHashSet();
        var taken = stored.Inventory.Select(s => s.Slot).ToHashSet();
        var inventory = stored.Inventory.ToList();
        var next = 0;
        foreach (var item in held)
        {
            if (!ids.Add(item.Id)) continue;
            while (next < BackendLimits.InventorySlots && taken.Contains(next)) next++;
            if (next >= BackendLimits.InventorySlots)
            {
                _log?.Invoke($"player {playerId}: no stored inventory slot left below {BackendLimits.InventorySlots}; thrown items held for a taker from item {item.Id} on aren't in this write");
                break;
            }
            inventory.Add(new StoredSlot(next++, item));
        }
        inventory.Sort((x, y) => x.Slot.CompareTo(y.Slot));
        return stored with { Inventory = inventory };
    }

    /// <summary>
    /// Releases every item whose taker's asked-for write settled (<see cref="ReleaseKind.Removed"/>). A taker whose writes
    /// stopped leaves the item in the thrower's writes until the thrower leaves, and names the thrower once in
    /// <see cref="ThrowersWaiting"/>. Leaving throwers are left to <see cref="Leave"/>.
    /// </summary>
    public IReadOnlyList<ThrowRelease> Update(Func<long, WriteState> takerWrite)
    {
        ArgumentNullException.ThrowIfNull(takerWrite);
        var released = new List<ThrowRelease>();
        foreach (var entry in _items.ToList())
        {
            if (entry.Stage is not (ThrowStage.Taken or ThrowStage.WriteAsked) || IsLeaving(entry.ThrowerId)) continue;
            var write = takerWrite(entry.TakerId!.Value);
            if (write == WriteState.Stopped && !entry.StopNoted)
            {
                entry.StopNoted = true;
                _throwersToSave.Add(entry.ThrowerId);
            }
            if (entry.Stage == ThrowStage.WriteAsked && write == WriteState.Settled)
            {
                released.Add(Release(entry, ReleaseKind.Removed));
                _throwersToSave.Add(entry.ThrowerId);
            }
        }
        return released;
    }

    /// <summary>
    /// <paramref name="throwerId"/> starts to leave the dungeon (Leave run, Return, the end of its reconnect window: a dropped
    /// connection isn't leaving before then, the dungeon closing): every item of its still on the floor is deleted with its
    /// floor drop in the same step, and the takers whose write holding one of its items wasn't asked for yet are named, so
    /// their writes go out now (call <see cref="TakerWriteAsked"/> for each). The thrower is refused further throws; go on
    /// with <see cref="Leave"/>, then <see cref="Forget"/>.
    /// </summary>
    public ThrowerLeave BeginLeave(long throwerId, long tick)
    {
        _leavingSince.TryAdd(throwerId, tick);
        var deleted = new List<ThrowRelease>();
        foreach (var entry in _items.Where(e => e.ThrowerId == throwerId && e.Stage == ThrowStage.OnFloor).ToList())
        {
            Floor.Remove(entry.DropId);
            deleted.Add(Release(entry, ReleaseKind.Deleted));
        }
        var flush = _items.Where(e => e.ThrowerId == throwerId && e.Stage == ThrowStage.Taken).Select(e => e.TakerId!.Value).Distinct().ToList();
        return new ThrowerLeave(deleted, flush);
    }

    /// <summary>
    /// Whether the leaving thrower's last save may go out now. Each taken item is removed once its taker's writes settled; kept
    /// (duplicate over loss, still carried by <see cref="AddHeld"/>) once the taker's writes stopped or
    /// <paramref name="settleLimitTicks"/> passed since <see cref="BeginLeave"/>. True when none is left waiting: save the
    /// thrower, then call <see cref="Forget"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException"><see cref="BeginLeave"/> wasn't called for <paramref name="throwerId"/>.</exception>
    public bool Leave(long throwerId, long tick, long settleLimitTicks, Func<long, WriteState> takerWrite, out IReadOnlyList<ThrowRelease> released)
    {
        ArgumentNullException.ThrowIfNull(takerWrite);
        if (!_leavingSince.TryGetValue(throwerId, out var since)) throw new InvalidOperationException($"player {throwerId} isn't leaving");
        var timedOut = tick - since >= Math.Max(0, settleLimitTicks);
        var done = new List<ThrowRelease>();
        foreach (var entry in _items.Where(e => e.ThrowerId == throwerId && e.Stage is ThrowStage.Taken or ThrowStage.WriteAsked).ToList())
        {
            var write = takerWrite(entry.TakerId!.Value);
            // A settled queue counts only once the write holding the item was asked for.
            if (entry.Stage == ThrowStage.WriteAsked && write == WriteState.Settled) done.Add(Release(entry, ReleaseKind.Removed));
            else if (write == WriteState.Stopped || timedOut)
            {
                entry.Stage = ThrowStage.Kept;
                done.Add(new ThrowRelease(entry.ThrowerId, entry.Item.Id, entry.DropId, ReleaseKind.KeptBoth));
            }
        }
        released = done;
        return !_items.Any(e => e.ThrowerId == throwerId && e.Stage is ThrowStage.Taken or ThrowStage.WriteAsked);
    }

    /// <summary>
    /// Forgets the thrower once its last save was taken after <see cref="Leave"/> returned true: its kept items leave its
    /// writes, and it may throw again if it comes back.
    /// </summary>
    /// <exception cref="InvalidOperationException">A taken item of the thrower still waits for its taker's write (<see cref="Leave"/> didn't return true).</exception>
    public void Forget(long throwerId)
    {
        if (_items.Any(e => e.ThrowerId == throwerId && e.Stage is ThrowStage.Taken or ThrowStage.WriteAsked))
            throw new InvalidOperationException($"player {throwerId} still has a taken item waiting for its taker's write");
        _items.RemoveAll(e => e.ThrowerId == throwerId && e.Stage == ThrowStage.Kept);
        _leavingSince.Remove(throwerId);
        _throwersToSave.Remove(throwerId);
    }

    /// <summary>The dungeon's save queue as a <see cref="WriteState"/>; a character no longer held was let go after its last write settled.</summary>
    public static WriteState WriteStateOf(CharacterSaves saves, Guid characterId)
    {
        ArgumentNullException.ThrowIfNull(saves);
        if (!saves.IsHeld(characterId) || saves.IsSettled(characterId)) return WriteState.Settled;
        return saves.StopReason(characterId) is null ? WriteState.Pending : WriteState.Stopped;
    }

    private Entry? Find(long dropId) => _items.FirstOrDefault(e => e.DropId == dropId);

    private ThrowRelease Release(Entry entry, ReleaseKind kind)
    {
        _items.Remove(entry);
        return new ThrowRelease(entry.ThrowerId, entry.Item.Id, entry.DropId, kind);
    }

    private sealed class Entry(long dropId, long throwerId, ItemInstance item)
    {
        public long DropId { get; } = dropId;
        public long ThrowerId { get; } = throwerId;
        public ItemInstance Item { get; } = item;
        public ThrowStage Stage { get; set; }
        public long? TakerId { get; set; }
        public bool StopNoted { get; set; }
        public ThrownItem View => new(DropId, ThrowerId, Item.Id, Stage, TakerId);
    }
}
