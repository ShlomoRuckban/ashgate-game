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
    /// <summary>On the floor; the item is still in the thrower's reserved slot.</summary>
    OnFloor,

    /// <summary>Taken; the taker's write holding it hasn't been asked for yet.</summary>
    Taken,

    /// <summary>Taken, and the taker's write holding it was asked for; the thrower's slot is released once it settles.</summary>
    WriteAsked,
}

/// <summary>One thrown item: its floor drop, the thrower and the item in its reserved slot, and who took it.</summary>
public sealed record ThrownItem(long DropId, long ThrowerId, long ItemId, ThrowStage Stage, long? TakerId);

/// <summary>What happened to a thrower's reserved slot.</summary>
public enum ReleaseKind
{
    /// <summary>The taker's write settled: the item left the thrower's slot.</summary>
    Removed,

    /// <summary>Nobody took it: the floor drop is gone and the item is free in its slot again.</summary>
    Returned,

    /// <summary>
    /// The thrower left while the taker's write couldn't settle (its queue stopped, or the settle limit passed): the item stays in
    /// the thrower's slot too, duplicate over loss (plan assumption 17).
    /// </summary>
    KeptBoth,
}

/// <summary>One released slot. The thrower's state changed for <see cref="ReleaseKind.Removed"/>; the caller sends and saves it.</summary>
public sealed record ThrowRelease(long ThrowerId, long ItemId, long DropId, ReleaseKind Kind);

/// <summary>A thrower starting to leave: the slots given back at once, and the takers whose write holding a thrown item must go out now.</summary>
public sealed record ThrowerLeave(IReadOnlyList<ThrowRelease> Returned, IReadOnlyList<long> TakersToFlush);

/// <summary>
/// Thrown items in a dungeon (plan assumption 17): a thrown item stays saved in the thrower's bag slot, reserved and frozen
/// (<see cref="FreezeReason.ThrownDrop"/>) for every request, with a copy on the floor that keeps its id; a part of a stack
/// is split into its own slot first (a new id and a free slot). Once taken, the slot is released only after the taker's write
/// holding the item settled (<see cref="TakerWriteAsked"/>, then <see cref="Update"/>). A thrower leaving gives every untaken
/// item back in the same step and waits for the takers' writes, up to the settle limit, keeping the item when they can't
/// settle. A new path beside <see cref="GroundLoot.DropFromInventory(long, Inventory, int, int, Vector3, GroundBounds, long, out GroundDrop?)"/>,
/// which offline play keeps. Cost: one pass over this floor's thrown items per <see cref="Update"/> (at most the throw cap per
/// player and room; estimate, unmeasured).
/// </summary>
public sealed class ThrownItems
{
    private readonly List<Entry> _items = [];
    private readonly Dictionary<long, long> _leavingSince = [];

    public ThrownItems(GroundLoot floor)
    {
        Floor = floor ?? throw new ArgumentNullException(nameof(floor));
    }

    public GroundLoot Floor { get; }

    /// <summary>Every thrown item not released yet, oldest first.</summary>
    public IReadOnlyList<ThrownItem> Items => [.. _items.Select(e => e.View)];

    /// <summary>The thrown item behind floor drop <paramref name="dropId"/>, or null.</summary>
    public ThrownItem? Of(long dropId) => Find(dropId)?.View;

    /// <summary>The thrower whose item <paramref name="itemId"/> lies on the floor, or null.</summary>
    public long? ThrowerOfItem(long itemId) =>
        _items.FirstOrDefault(e => e.Stage == ThrowStage.OnFloor && e.ItemId == itemId)?.ThrowerId;

    /// <summary>True when <paramref name="dropId"/> is a thrown item still on the floor.</summary>
    public bool IsOnFloor(long dropId) => Find(dropId) is { Stage: ThrowStage.OnFloor };

    /// <summary>True while <paramref name="throwerId"/> is leaving (<see cref="BeginLeave"/> called, <see cref="Leave"/> not done).</summary>
    public bool IsLeaving(long throwerId) => _leavingSince.ContainsKey(throwerId);

    /// <summary>
    /// <see cref="ItemSession.Arriving"/> for this floor's pick-ups: a thrown item keeps its id in the taker's bag, since its
    /// thrower still holds it in the reserved slot until the taker's write settled. Set it as the floor's <see cref="GroundLoot.Arriving"/>.
    /// </summary>
    public Func<long, ItemInstance, ItemInstance> Arriving(ItemSession session, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (playerId, item) => session.Arriving(playerId, item, ThrowerOfItem(item.Id), log);
    }

    /// <summary>
    /// Throws <paramref name="count"/> of the item in <paramref name="thrower"/>'s bag <paramref name="slot"/> (the caller checked
    /// the item is the player's, in the bag and not frozen): the whole stack stays in its slot; a part is split into a new slot
    /// first (refused <see cref="RequestRefusal.NoItemIds"/> with no id left, or the split's own refusal, such as a full bag).
    /// The slot's item is frozen and a copy laid at <paramref name="feet"/> in <paramref name="room"/>; the throw cap is checked
    /// before anything changes. Refused while the thrower is leaving.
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
        var reserved = slot;
        if (count < stack.Count)
        {
            if (bag.Ids.IsExhausted) return RequestRefusal.NoItemIds;
            if (bag.TrySplit(slot, count, out reserved) is var split and not ItemRefusal.None) return RefusalMap.From(split);
        }
        var item = bag.Slots[reserved]!;
        var laid = Floor.LayThrown(thrower.PlayerId, item, feet, room, tick, out drop);
        if (laid != ItemRefusal.None) return RefusalMap.From(laid);
        thrower.FreezeItem(item.Id, FreezeReason.ThrownDrop);
        _items.Add(new Entry(drop!.Id, thrower.PlayerId, item.Id));
        return RequestRefusal.None;
    }

    /// <summary>
    /// Records that <paramref name="takerId"/> took thrown drop <paramref name="dropId"/> whole (the pick-up rules never take a
    /// thrown drop in part). The thrower's slot stays reserved until the taker's write holding it settled.
    /// </summary>
    /// <exception cref="InvalidOperationException">The drop isn't a thrown item on the floor, or its thrower took it.</exception>
    public void Taken(long dropId, long takerId)
    {
        if (Find(dropId) is not { Stage: ThrowStage.OnFloor } entry) throw new InvalidOperationException($"drop {dropId} is no thrown item on the floor");
        if (entry.ThrowerId == takerId) throw new InvalidOperationException($"player {takerId} can't take its own thrown drop {dropId}");
        if (Floor.Drops.Any(d => d.Id == dropId)) throw new InvalidOperationException($"thrown drop {dropId} was taken only in part");
        entry.Stage = ThrowStage.Taken;
        entry.TakerId = takerId;
    }

    /// <summary>
    /// The taker's state now went into a write (its debounced save, a flush, its leave save): every item it took so far is
    /// in that write, so each one's slot is released once the taker's writes settle. Call it only after
    /// <see cref="Ashgate.Online.Storage.CharacterSaves.Save"/> queued that write: called earlier, a queue that settles before
    /// the write is queued would release the slot with the item in no write yet.
    /// </summary>
    public void TakerWriteAsked(long takerId)
    {
        foreach (var entry in _items)
            if (entry.Stage == ThrowStage.Taken && entry.TakerId == takerId) entry.Stage = ThrowStage.WriteAsked;
    }

    /// <summary>The takers with a taken item whose write hasn't been asked for yet (a save should go out for each, debounced).</summary>
    public IReadOnlyList<long> TakersWaiting => [.. _items.Where(e => e.Stage == ThrowStage.Taken).Select(e => e.TakerId!.Value).Distinct()];

    /// <summary>
    /// Releases every slot whose taker's asked-for write settled: the item leaves the thrower's bag (its revision goes up). A
    /// taker whose writes stopped keeps the slot reserved until the thrower leaves. Leaving throwers are left to <see cref="Leave"/>.
    /// </summary>
    public IReadOnlyList<ThrowRelease> Update(Func<long, WriteState> takerWrite, Func<long, ServerPlayer?> players)
    {
        ArgumentNullException.ThrowIfNull(takerWrite);
        ArgumentNullException.ThrowIfNull(players);
        var released = new List<ThrowRelease>();
        foreach (var entry in _items.ToList())
        {
            if (entry.Stage != ThrowStage.WriteAsked || IsLeaving(entry.ThrowerId)) continue;
            if (takerWrite(entry.TakerId!.Value) == WriteState.Settled) released.Add(Release(entry, ReleaseKind.Removed, players));
        }
        return released;
    }

    /// <summary>
    /// <paramref name="throwerId"/> starts to leave (Leave run, Return, the end of its reconnect window, the dungeon closing):
    /// every item still on the floor is taken off it and free in its slot again in the same step, and the takers whose write
    /// holding one of its items wasn't asked for yet are named, so their writes go out now (skipping the debounce; call
    /// <see cref="TakerWriteAsked"/> for each). The thrower is refused further throws; finish with <see cref="Leave"/>.
    /// </summary>
    public ThrowerLeave BeginLeave(long throwerId, long tick, Func<long, ServerPlayer?> players)
    {
        ArgumentNullException.ThrowIfNull(players);
        _leavingSince.TryAdd(throwerId, tick);
        var returned = new List<ThrowRelease>();
        foreach (var entry in _items.Where(e => e.ThrowerId == throwerId && e.Stage == ThrowStage.OnFloor).ToList())
        {
            Floor.Remove(entry.DropId);
            returned.Add(Release(entry, ReleaseKind.Returned, players));
        }
        var flush = _items.Where(e => e.ThrowerId == throwerId && e.Stage == ThrowStage.Taken).Select(e => e.TakerId!.Value).Distinct().ToList();
        return new ThrowerLeave(returned, flush);
    }

    /// <summary>
    /// Whether the leaving thrower's save may go out now. Each taken item is removed from its slot once its taker's writes
    /// settled; kept (duplicate over loss) once the taker's writes stopped or <paramref name="settleLimitTicks"/> passed since
    /// <see cref="BeginLeave"/>. True, with every slot released, when none is left waiting; the thrower is then forgotten.
    /// </summary>
    /// <exception cref="InvalidOperationException"><see cref="BeginLeave"/> wasn't called for <paramref name="throwerId"/>.</exception>
    public bool Leave(long throwerId, long tick, long settleLimitTicks, Func<long, WriteState> takerWrite, Func<long, ServerPlayer?> players,
        out IReadOnlyList<ThrowRelease> released)
    {
        ArgumentNullException.ThrowIfNull(takerWrite);
        ArgumentNullException.ThrowIfNull(players);
        if (!_leavingSince.TryGetValue(throwerId, out var since)) throw new InvalidOperationException($"player {throwerId} isn't leaving");
        var timedOut = tick - since >= Math.Max(0, settleLimitTicks);
        var done = new List<ThrowRelease>();
        foreach (var entry in _items.Where(e => e.ThrowerId == throwerId).ToList())
        {
            var write = entry.TakerId is { } taker ? takerWrite(taker) : WriteState.Pending;
            // A settled queue counts only once the write holding the item was asked for.
            if (entry.Stage == ThrowStage.WriteAsked && write == WriteState.Settled) done.Add(Release(entry, ReleaseKind.Removed, players));
            else if (write == WriteState.Stopped || timedOut) done.Add(Release(entry, ReleaseKind.KeptBoth, players));
        }
        released = done;
        if (_items.Any(e => e.ThrowerId == throwerId)) return false;
        _leavingSince.Remove(throwerId);
        return true;
    }

    /// <summary>The dungeon's save queue as a <see cref="WriteState"/>; a character no longer held was let go after its last write settled.</summary>
    public static WriteState WriteStateOf(CharacterSaves saves, Guid characterId)
    {
        ArgumentNullException.ThrowIfNull(saves);
        if (!saves.IsHeld(characterId) || saves.IsSettled(characterId)) return WriteState.Settled;
        return saves.StopReason(characterId) is null ? WriteState.Pending : WriteState.Stopped;
    }

    private Entry? Find(long dropId) => _items.FirstOrDefault(e => e.DropId == dropId);

    private ThrowRelease Release(Entry entry, ReleaseKind kind, Func<long, ServerPlayer?> players)
    {
        _items.Remove(entry);
        if (players(entry.ThrowerId) is { } thrower)
        {
            thrower.ThawItem(entry.ItemId, FreezeReason.ThrownDrop);
            if (kind == ReleaseKind.Removed)
            {
                var bag = thrower.Items.Inventory;
                var slot = bag.Slots.ToList().FindIndex(s => s?.Id == entry.ItemId);
                if (slot >= 0 && bag.TryTake(slot, out _) == ItemRefusal.None) thrower.Changed();
            }
        }
        return new ThrowRelease(entry.ThrowerId, entry.ItemId, entry.DropId, kind);
    }

    private sealed class Entry(long dropId, long throwerId, long itemId)
    {
        public long DropId { get; } = dropId;
        public long ThrowerId { get; } = throwerId;
        public long ItemId { get; } = itemId;
        public ThrowStage Stage { get; set; }
        public long? TakerId { get; set; }
        public ThrownItem View => new(DropId, ThrowerId, ItemId, Stage, TakerId);
    }
}
