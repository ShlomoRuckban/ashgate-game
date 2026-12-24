using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Trading;

/// <summary>
/// Trades between two players on one server (plan assumption 11): a request and its answer, then each side offers and
/// withdraws bag items (not worn gear, placed runes or unusable stored items), both lock (any offer change unlocks both),
/// both confirm, and the items swap in one step when both bags have room for what they receive once their own offer is
/// gone; else the confirm is refused with a reason and both sides are unlocked. Items keep their ids and arrive whole (a
/// stack doesn't merge into stacks of its kind). An offered item is frozen (<see cref="FreezeReason.Trade"/>), so the
/// item requests refuse to change it, and confirm re-checks every offered item is still in its slot as offered. Town,
/// position and range come from the caller (<see cref="TradeContext"/>); <see cref="Watch"/> ends a trade whose sides
/// left town, moved apart or were frozen, and <see cref="Leave"/> ends a leaving player's. A swap saves both characters in
/// two phases through <see cref="CharacterSaves.BeginTrade(Guid, Guid, StoredItems, StoredItems)"/>: first both records
/// with the received items added and the given items still present, then both after the swap, so a crash during the
/// writes can duplicate an item but never loses one. Not thread-safe (the server's main thread).
/// Cost: a confirm copies both players' stored items once (estimate, unmeasured).
/// </summary>
public sealed class TradeRules
{
    private readonly CharacterSaves _saves;
    private readonly ItemSession _session;
    private readonly Action<string>? _log;
    private readonly Dictionary<long, Trade> _trades = [];
    private readonly Dictionary<long, TradeRequest> _requests = [];
    private readonly Dictionary<long, Queue<long>> _actions = [];

    public TradeRules(CharacterSaves saves, ItemSession session, TradeLimits? limits = null, Action<string>? log = null)
    {
        _saves = saves ?? throw new ArgumentNullException(nameof(saves));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        Limits = (limits ?? new TradeLimits()).Sanitized();
        _log = log;
    }

    public TradeLimits Limits { get; }

    /// <summary>The open trade <paramref name="playerId"/> is in, or null.</summary>
    public Trade? TradeOf(long playerId) => _trades.GetValueOrDefault(playerId);

    /// <summary>The request <paramref name="playerId"/> sent and is still waiting on, or null.</summary>
    public TradeRequest? RequestFrom(long playerId) => _requests.GetValueOrDefault(playerId);

    /// <summary>The open trades, each once.</summary>
    public IReadOnlyCollection<Trade> Trades => [.. _trades.Values.Distinct()];

    /// <summary>
    /// <paramref name="from"/> asks <paramref name="to"/> to trade; a request from <paramref name="from"/> still waiting is
    /// replaced. Refused for a rate limit, the same player, a frozen or busy side, a side the saves can't trade, or a place
    /// check (<see cref="TradeRefusal.NotInTown"/>, <see cref="TradeRefusal.NotInWorld"/>, <see cref="TradeRefusal.OutOfRange"/>).
    /// </summary>
    public TradeResult Request(Trader from, Trader to, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(from.PlayerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (from.PlayerId == to.PlayerId || from.CharacterId == to.CharacterId) return Refused(TradeRefusal.SelfTrade);
        if (CanStart(from, to, context) is var refusal and not TradeRefusal.None) return Refused(refusal);
        _requests[from.PlayerId] = new TradeRequest(from, to, context.Tick);
        return new TradeResult(TradeRefusal.None, null);
    }

    /// <summary>
    /// <paramref name="to"/> accepts the waiting request from <paramref name="fromPlayer"/>, which opens the trade (the checks
    /// of <see cref="Request"/> again). Refused with <see cref="TradeRefusal.NoSuchRequest"/> when none waits or it expired.
    /// </summary>
    public TradeResult Accept(Trader to, long fromPlayer, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(to.PlayerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (!_requests.TryGetValue(fromPlayer, out var request) || request.To.PlayerId != to.PlayerId) return Refused(TradeRefusal.NoSuchRequest);
        if (Expired(request, context.Tick))
        {
            _requests.Remove(fromPlayer);
            return Refused(TradeRefusal.NoSuchRequest);
        }
        // From the answerer's side: the asker is the partner.
        if (CanStart(to, request.From, context) is var refusal and not TradeRefusal.None) return Refused(refusal);
        _requests.Remove(fromPlayer);
        _requests.Remove(to.PlayerId);
        var trade = new Trade(request.From, to);
        _trades[trade.A.PlayerId] = trade;
        _trades[trade.B.PlayerId] = trade;
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary><paramref name="to"/> turns down the waiting request from <paramref name="fromPlayer"/>.</summary>
    public TradeRefusal Decline(long to, long fromPlayer)
    {
        if (!_requests.TryGetValue(fromPlayer, out var request) || request.To.PlayerId != to) return TradeRefusal.NoSuchRequest;
        _requests.Remove(fromPlayer);
        return TradeRefusal.None;
    }

    /// <summary>Adds bag item <paramref name="itemId"/> to the player's offer and freezes it; both sides are unlocked.</summary>
    public TradeResult Offer(long playerId, long itemId, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(playerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (TradeOf(playerId) is not { } trade) return Refused(TradeRefusal.NotTrading);
        var side = trade.SideOf(playerId);
        var player = side.Trader.Player;
        var bag = player.Items.Inventory;
        var slot = -1;
        for (var i = 0; i < bag.Slots.Count && slot < 0; i++)
            if (bag.Slots[i]?.Id == itemId) slot = i;
        if (slot < 0)
        {
            var refusal = !player.Items.Holds(itemId) ? TradeRefusal.ItemNotHeld
                : player.Items.Inventory.IsUnusableItem(itemId) ? TradeRefusal.Unusable
                : TradeRefusal.NotInBag;
            return Refused(refusal, trade);
        }
        if (bag.IsUnusable(slot)) return Refused(TradeRefusal.Unusable, trade);
        if (side.Offered.Any(o => o.Item.Id == itemId)) return Refused(TradeRefusal.AlreadyOffered, trade);
        if (player.ItemFreeze(itemId) != FreezeReason.None) return Refused(TradeRefusal.ItemFrozen, trade);
        if (side.Offered.Count >= Limits.MaxOfferItems) return Refused(TradeRefusal.OfferFull, trade);
        side.Offered.Add(new OfferedItem(slot, bag.Slots[slot]!));
        player.FreezeItem(itemId, FreezeReason.Trade);
        OffersChanged(trade);
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>Takes item <paramref name="itemId"/> out of the player's offer and lifts its trade freeze; both sides are unlocked.</summary>
    public TradeResult Withdraw(long playerId, long itemId, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(playerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (TradeOf(playerId) is not { } trade) return Refused(TradeRefusal.NotTrading);
        var side = trade.SideOf(playerId);
        var index = side.Offered.FindIndex(o => o.Item.Id == itemId);
        if (index < 0) return Refused(TradeRefusal.NotOffered, trade);
        side.Offered.RemoveAt(index);
        side.Trader.Player.ThawItem(itemId, FreezeReason.Trade);
        OffersChanged(trade);
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>The player locks their side (again: nothing changes).</summary>
    public TradeResult Lock(long playerId, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(playerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (TradeOf(playerId) is not { } trade) return Refused(TradeRefusal.NotTrading);
        var side = trade.SideOf(playerId);
        if (!side.Locked)
        {
            side.Locked = true;
            trade.Revision++;
        }
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>
    /// The player confirms, once both sides locked; the second confirm swaps the items (<see cref="TradeResult.Swap"/>, the
    /// trade ends <see cref="TradeEnd.Completed"/>) or is refused, nothing moving: a frozen side, nothing offered, an offered
    /// item changed (it leaves the offer), a bag without room, or saves that can't take the trade (the trade ends). A refused
    /// swap unlocks both sides.
    /// </summary>
    public TradeResult Confirm(long playerId, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(playerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (TradeOf(playerId) is not { } trade) return Refused(TradeRefusal.NotTrading);
        if (!trade.A.Locked || !trade.B.Locked) return Refused(TradeRefusal.NotLocked, trade);
        var side = trade.SideOf(playerId);
        if (!side.Confirmed)
        {
            side.Confirmed = true;
            trade.Revision++;
        }
        if (!trade.PartnerOf(playerId).Confirmed) return new TradeResult(TradeRefusal.None, trade);

        var refusal = SwapProblem(trade, side);
        if (refusal == TradeRefusal.SavesBlocked)
            return Refused(refusal, trade) with { Ended = End(trade, TradeEnd.SavesBlocked, null) };
        if (refusal != TradeRefusal.None)
        {
            Unlock(trade);
            return Refused(refusal, trade);
        }
        var swap = Swap(trade);
        return new TradeResult(TradeRefusal.None, trade) { Ended = End(trade, TradeEnd.Completed, null), Swap = swap };
    }

    /// <summary>Ends the player's open trade for <paramref name="reason"/> (a cancel, a ready check); nothing moves. Null when there is none.</summary>
    public TradeEnded? Cancel(long playerId, TradeEnd reason = TradeEnd.Cancelled)
    {
        if (reason == TradeEnd.Completed) throw new ArgumentOutOfRangeException(nameof(reason), reason, "only a swap completes a trade");
        return TradeOf(playerId) is { } trade ? End(trade, reason, playerId) : null;
    }

    /// <summary>
    /// The player leaves the server: their open trade ends <see cref="TradeEnd.Disconnected"/>, and their requests (sent and
    /// received) and rate window go, so nothing of them stays behind.
    /// </summary>
    public TradeEnded? Leave(long playerId)
    {
        var ended = Cancel(playerId, TradeEnd.Disconnected);
        foreach (var (from, request) in _requests.ToList())
            if (from == playerId || request.To.PlayerId == playerId) _requests.Remove(from);
        _actions.Remove(playerId);
        return ended;
    }

    /// <summary>
    /// Once per tick or on movement: ends every open trade whose sides are no longer both in town, in the world and in range,
    /// were frozen (<see cref="TradeEnd.ReadyCheck"/> for the archway's), or can no longer be saved; drops expired requests.
    /// </summary>
    public IReadOnlyList<TradeEnded> Watch(TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var (from, request) in _requests.ToList())
            if (Expired(request, context.Tick)) _requests.Remove(from);
        var ended = new List<TradeEnded>();
        foreach (var trade in Trades)
        {
            if (WatchEnd(trade, context) is not { } end) continue;
            ended.Add(End(trade, end.Reason, end.By));
        }
        return ended;
    }

    private (TradeEnd Reason, long? By)? WatchEnd(Trade trade, TradeContext context)
    {
        foreach (var side in new[] { trade.A, trade.B })
            if (side.Trader.Player.PlayerFreeze is var freeze and not FreezeReason.None)
                return (freeze == FreezeReason.DungeonStart ? TradeEnd.ReadyCheck : TradeEnd.PlayerFrozen, side.PlayerId);
        switch (Place(trade.A.Trader, trade.B.Trader, context))
        {
            case TradeRefusal.NotInTown:
                return (TradeEnd.LeftTown, context.InTown.Contains(trade.A.PlayerId) ? trade.B.PlayerId : trade.A.PlayerId);
            case TradeRefusal.NotInWorld or TradeRefusal.OutOfRange:
                return (TradeEnd.OutOfRange, null);
        }
        return _saves.CanBeginTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId) ? null : (TradeEnd.SavesBlocked, null);
    }

    private TradeRefusal CanStart(Trader self, Trader partner, TradeContext context)
    {
        if (self.Player.PlayerFreeze != FreezeReason.None) return TradeRefusal.PlayerFrozen;
        if (_trades.ContainsKey(self.PlayerId)) return TradeRefusal.AlreadyTrading;
        if (_trades.ContainsKey(partner.PlayerId) || partner.Player.PlayerFreeze != FreezeReason.None) return TradeRefusal.PartnerBusy;
        if (Place(self, partner, context) is var place and not TradeRefusal.None) return place;
        return _saves.CanBeginTrade(self.CharacterId, partner.CharacterId) ? TradeRefusal.None : TradeRefusal.SavesBlocked;
    }

    private TradeRefusal Place(Trader a, Trader b, TradeContext context)
    {
        if (!context.InTown.Contains(a.PlayerId) || !context.InTown.Contains(b.PlayerId)) return TradeRefusal.NotInTown;
        if (!context.Positions.TryGetValue(a.PlayerId, out var pa) || !context.Positions.TryGetValue(b.PlayerId, out var pb)
            || !Finite(pa) || !Finite(pb)) return TradeRefusal.NotInWorld;
        return Vector3.DistanceSquared(pa, pb) <= Limits.Range * Limits.Range ? TradeRefusal.None : TradeRefusal.OutOfRange;

        static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }

    private bool Expired(TradeRequest request, long tick) => tick - request.Tick > Limits.RequestTimeoutTicks;

    // The confirm's checks, from the confirming side's view; a changed item leaves its offer here.
    private TradeRefusal SwapProblem(Trade trade, TradeSide confirming)
    {
        if (trade.A.Trader.Player.PlayerFreeze != FreezeReason.None || trade.B.Trader.Player.PlayerFreeze != FreezeReason.None)
            return confirming.Trader.Player.PlayerFreeze != FreezeReason.None ? TradeRefusal.PlayerFrozen : TradeRefusal.PartnerBusy;
        if (trade.A.Offered.Count == 0 && trade.B.Offered.Count == 0) return TradeRefusal.NothingOffered;
        var changed = DropChanged(trade.A) | DropChanged(trade.B);
        if (changed) return TradeRefusal.ItemChanged;
        var partner = confirming == trade.A ? trade.B : trade.A;
        if (!HasRoom(confirming, partner)) return TradeRefusal.OwnBagFull;
        if (!HasRoom(partner, confirming)) return TradeRefusal.PartnerBagFull;
        return _saves.CanBeginTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId) ? TradeRefusal.None : TradeRefusal.SavesBlocked;
    }

    private static bool DropChanged(TradeSide side)
    {
        var player = side.Trader.Player;
        var bag = player.Items.Inventory;
        var changed = side.Offered.Where(o => bag.IsUnusable(o.Slot) || !Equals(bag.Slots[o.Slot], o.Item)).ToList();
        foreach (var offered in changed)
        {
            side.Offered.Remove(offered);
            player.ThawItem(offered.Item.Id, FreezeReason.Trade);
        }
        return changed.Count > 0;
    }

    // Received items each take a slot of their own; the receiver's own offer frees its slots.
    private static bool HasRoom(TradeSide receiver, TradeSide giver) =>
        receiver.Trader.Player.Items.Inventory.FreeSlots + receiver.Offered.Count >= giver.Offered.Count;

    private TradeSwap Swap(Trade trade)
    {
        var (a, b) = (trade.A, trade.B);
        var toA = b.Offered.Select(o => Arriving(a, o.Item, b)).ToList();
        var toB = a.Offered.Select(o => Arriving(b, o.Item, a)).ToList();
        Take(a);
        Take(b);
        Place(a, toA);
        Place(b, toB);
        var itemsA = WithGiven(a);
        var itemsB = WithGiven(b);
        if (_saves.BeginTrade(a.Trader.CharacterId, b.Trader.CharacterId, itemsA, itemsB) is null)
            throw new InvalidOperationException("the saves refused a trade they accepted a moment ago");
        _saves.Save(a.Trader.CharacterId);
        _saves.Save(b.Trader.CharacterId);
        foreach (var side in new[] { a, b })
        {
            foreach (var offered in side.Offered) side.Trader.Player.ThawItem(offered.Item.Id, FreezeReason.Trade);
            side.Trader.Player.Changed();
        }
        _log?.Invoke($"trade: player {a.PlayerId} gave [{string.Join(", ", a.Offered.Select(o => o.Item.Id))}] and player {b.PlayerId} gave [{string.Join(", ", b.Offered.Select(o => o.Item.Id))}]");
        return new TradeSwap(toA, toB);
    }

    // The receiver's own items count too: a copy it already holds (a duplicate) must not land beside it with the same id.
    private ItemInstance Arriving(TradeSide receiver, ItemInstance item, TradeSide giver)
    {
        var items = receiver.Trader.Player.Items;
        if (!items.Holds(item.Id)) return _session.Arriving(receiver.PlayerId, item, giver.PlayerId, _log);
        var renewed = item with { Id = _session.Ids.Issue() };
        _log?.Invoke($"player {receiver.PlayerId}: traded item {item.Id} ({item.DefinitionId}) is also held by this player; given id {renewed.Id}");
        return renewed;
    }

    private static void Take(TradeSide side)
    {
        var bag = side.Trader.Player.Items.Inventory;
        foreach (var offered in side.Offered)
            if (bag.TryTake(offered.Slot, out _) is var refusal and not ItemRefusal.None)
                throw new InvalidOperationException($"a checked offered item couldn't be taken: {refusal}");
    }

    private static void Place(TradeSide side, IReadOnlyList<ItemInstance> received)
    {
        if (side.Trader.Player.Items.Inventory.TryPlaceWhole(received) is var refusal and not ItemRefusal.None)
            throw new InvalidOperationException($"checked received items couldn't be placed: {refusal}");
    }

    /// <summary>
    /// The side's first-phase items: its items after the swap with what it gave still present, each in its old slot when
    /// that is free, else the first free bag slot, else the first stored slot past the bag (kept aside if loaded that way).
    /// </summary>
    private StoredItems WithGiven(TradeSide side)
    {
        var stored = _session.Save(side.PlayerId);
        var inventory = stored.Inventory.ToList();
        var taken = inventory.Select(s => s.Slot).ToHashSet();
        var bagSize = side.Trader.Player.Items.Inventory.Slots.Count;
        foreach (var (slot, item) in side.Offered)
        {
            var at = !taken.Contains(slot) ? slot : FirstFree(0, bagSize) ?? FirstFree(bagSize, ItemTuning.MaxInventorySlots)
                ?? throw new InvalidOperationException("no stored slot is left for a given item's first phase");
            taken.Add(at);
            inventory.Add(new StoredSlot(at, item));
        }
        inventory.Sort((x, y) => x.Slot.CompareTo(y.Slot));
        return stored with { Inventory = inventory };

        int? FirstFree(int from, int to)
        {
            for (var i = from; i < to; i++)
                if (!taken.Contains(i)) return i;
            return null;
        }
    }

    private static void OffersChanged(Trade trade)
    {
        Unlock(trade);
        trade.Revision++;
    }

    private static void Unlock(Trade trade)
    {
        foreach (var side in new[] { trade.A, trade.B })
        {
            side.Locked = false;
            side.Confirmed = false;
        }
        trade.Revision++;
    }

    private TradeEnded End(Trade trade, TradeEnd reason, long? by)
    {
        _trades.Remove(trade.A.PlayerId);
        _trades.Remove(trade.B.PlayerId);
        if (reason != TradeEnd.Completed)
            foreach (var side in new[] { trade.A, trade.B })
                foreach (var offered in side.Offered)
                    side.Trader.Player.ThawItem(offered.Item.Id, FreezeReason.Trade);
        return new TradeEnded(trade, reason, by);
    }

    private bool TakeAction(long playerId, long tick)
    {
        if (!_actions.TryGetValue(playerId, out var ticks)) _actions[playerId] = ticks = new Queue<long>();
        // A tick below the newest (another server's clock) starts the window over.
        if (ticks.Count > 0 && tick < ticks.Last()) ticks.Clear();
        while (ticks.Count > 0 && ticks.Peek() <= tick - TradeLimits.WindowTicks) ticks.Dequeue();
        if (ticks.Count >= Limits.MaxActionsPerSecond) return false;
        ticks.Enqueue(tick);
        return true;
    }

    private static TradeResult Refused(TradeRefusal refusal, Trade? trade = null) => new(refusal, trade);
}
