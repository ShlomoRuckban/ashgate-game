using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Trading;

/// <summary>Why the server refused a trade request, answer or action. Its values are on the wire.</summary>
public enum TradeRefusal : byte
{
    None = 0,
    /// <summary>More trade messages than the limit within one second.</summary>
    RateLimited = 1,
    /// <summary>A player can't trade with themselves.</summary>
    SelfTrade = 2,
    /// <summary>The player is frozen (the archway's ready check, for example).</summary>
    PlayerFrozen = 3,
    /// <summary>A side isn't in town: trades are town only.</summary>
    NotInTown = 4,
    /// <summary>The server has no position for a side.</summary>
    NotInWorld = 5,
    /// <summary>
    /// The two players are farther apart than the trade range: <see cref="TradeLimits.Range"/> (5 m) to start a trade,
    /// <see cref="TradeLimits.KeepRange"/> (8 m) at the swap check of an open one.
    /// </summary>
    OutOfRange = 6,
    /// <summary>The player is in a trade already.</summary>
    AlreadyTrading = 7,
    /// <summary>The other player is in a trade or frozen.</summary>
    PartnerBusy = 8,
    /// <summary>No open request from that player to this one (never sent, answered, withdrawn or expired).</summary>
    NoSuchRequest = 9,
    /// <summary>The player is in no trade.</summary>
    NotTrading = 10,
    /// <summary>The player holds no item with that id.</summary>
    ItemNotHeld = 11,
    /// <summary>The item is worn or placed on the rune board; only bag items can be offered.</summary>
    NotInBag = 12,
    /// <summary>The item is a stored item the current data can't use (the load rule).</summary>
    Unusable = 13,
    /// <summary>The item is frozen for something else (a thrown item's reserved slot, for example).</summary>
    ItemFrozen = 14,
    /// <summary>The item is offered already.</summary>
    AlreadyOffered = 15,
    /// <summary>The item isn't in the player's offer.</summary>
    NotOffered = 16,
    /// <summary>The offer holds the most items one side may offer.</summary>
    OfferFull = 17,
    /// <summary>A confirm before both sides locked.</summary>
    NotLocked = 18,
    /// <summary>Neither side offers anything.</summary>
    NothingOffered = 19,
    /// <summary>An offered item changed or moved since it was offered; it left the offer and both sides are unlocked.</summary>
    ItemChanged = 20,
    /// <summary>The confirming player's bag has no room for what they would receive, even with their offer gone.</summary>
    OwnBagFull = 21,
    /// <summary>The other player's bag has no room for what they would receive, even with their offer gone.</summary>
    PartnerBagFull = 22,
    /// <summary>
    /// The server can't save a side's trade now: most often a side's last trade's saves haven't finished yet (it passes in a
    /// few ticks); else a side's saves stopped, or wait behind an earlier trade that can't finish.
    /// </summary>
    SavesBlocked = 23,
    /// <summary>A lock or confirm for an offer revision older than the current one (an offer changed since).</summary>
    Stale = 24,
    /// <summary>The other player declined this player's request within the cooldown.</summary>
    RecentlyDeclined = 25,
    /// <summary>This player already asked the same player within the prompt cooldown (<see cref="TradeLimits.PromptCooldownTicks"/>).</summary>
    AskedRecently = 26,
}

/// <summary>How a trade ended. Its values are on the wire.</summary>
public enum TradeEnd : byte
{
    /// <summary>Both confirmed and the items were swapped.</summary>
    Completed = 1,
    /// <summary>A side cancelled.</summary>
    Cancelled = 2,
    /// <summary>A side left the server.</summary>
    Disconnected = 3,
    /// <summary>The players moved farther apart than <see cref="TradeLimits.KeepRange"/> (8 m), or the server lost a side's position.</summary>
    OutOfRange = 4,
    /// <summary>A side left town.</summary>
    LeftTown = 5,
    /// <summary>A side joined the archway's ready check.</summary>
    ReadyCheck = 6,
    /// <summary>A side was frozen for another reason.</summary>
    PlayerFrozen = 7,
    /// <summary>The server can't save a side's trade (<see cref="TradeRefusal.SavesBlocked"/>).</summary>
    SavesBlocked = 8,
}

/// <summary>A player as the trade rules see them: the server's own state, the stored character it saves, and the name others see.</summary>
public sealed record Trader(ServerPlayer Player, Guid CharacterId, string Name)
{
    public long PlayerId => Player.PlayerId;
}

/// <summary>An offered item, as it was in the bag slot it was offered from.</summary>
public sealed record OfferedItem(int Slot, ItemInstance Item);

/// <summary>
/// What the server knows about where the players are, filled by the server from its own state, never from a message:
/// the players in town and each player's position (a player missing from it isn't in the world).
/// </summary>
/// <param name="Tick">The server's tick (the rate limit and a request's age).</param>
public sealed record TradeContext(long Tick)
{
    public IReadOnlySet<long> InTown { get; init; } = new HashSet<long>();

    public IReadOnlyDictionary<long, Vector3> Positions { get; init; } = new Dictionary<long, Vector3>();
}

/// <summary>A trade request waiting for its answer.</summary>
public sealed record TradeRequest(Trader From, Trader To, long Tick);

/// <summary>One side of an open trade: its offer, and whether it locked and confirmed.</summary>
public sealed class TradeSide
{
    internal readonly List<OfferedItem> Offered = [];

    internal TradeSide(Trader trader)
    {
        Trader = trader;
    }

    public Trader Trader { get; }

    public long PlayerId => Trader.PlayerId;

    public IReadOnlyList<OfferedItem> Offer => Offered;

    public bool Locked { get; internal set; }

    public bool Confirmed { get; internal set; }
}

/// <summary>An open trade between two players (<see cref="A"/> asked, <see cref="B"/> accepted).</summary>
public sealed class Trade
{
    internal Trade(Trader a, Trader b)
    {
        A = new TradeSide(a);
        B = new TradeSide(b);
    }

    public TradeSide A { get; }

    public TradeSide B { get; }

    /// <summary>
    /// Goes up by one for each call that changed what either side can see (an offer, a withdraw, a lock, a confirm, a refused
    /// swap unlocking both), so a client can order the views it gets.
    /// </summary>
    public int Revision { get; internal set; }

    /// <summary>
    /// Goes up by one for each change to either offer (an offer, a withdraw, a changed item leaving its offer); a lock or
    /// confirm names the offer revision its player saw, so the partner's own lock or confirm doesn't make it stale.
    /// </summary>
    public int OfferRevision { get; internal set; }

    /// <exception cref="ArgumentException"><paramref name="playerId"/> isn't in this trade.</exception>
    public TradeSide SideOf(long playerId) =>
        A.PlayerId == playerId ? A : B.PlayerId == playerId ? B : throw new ArgumentException($"player {playerId} isn't in this trade", nameof(playerId));

    /// <exception cref="ArgumentException"><paramref name="playerId"/> isn't in this trade.</exception>
    public TradeSide PartnerOf(long playerId) => SideOf(playerId) == A ? B : A;
}

/// <summary>A trade that ended: how, and the player whose action or state ended it (null when neither did, for example a swap).</summary>
public sealed record TradeEnded(Trade Trade, TradeEnd Reason, long? By);

/// <summary>
/// The items each side received in a completed trade, with the ids they have now (an item gets a new id only when its id
/// was held by someone else already: the duplicate-id rule).
/// </summary>
public sealed record TradeSwap(IReadOnlyList<ItemInstance> ReceivedByA, IReadOnlyList<ItemInstance> ReceivedByB);

/// <summary>
/// What a trade call did: refused (<see cref="Refusal"/>) or done; the trade it acted on (null when there was none), and
/// when the call ended it, how (<see cref="Ended"/>) and for a swap what moved (<see cref="Swap"/>).
/// </summary>
public sealed record TradeResult(TradeRefusal Refusal, Trade? Trade)
{
    public bool Done => Refusal == TradeRefusal.None;

    /// <summary>
    /// A request the same player already sent to the same player within the prompt cooldown and is still waiting on: nothing
    /// changed, no new prompt.
    /// </summary>
    public bool Repeat { get; init; }

    public TradeEnded? Ended { get; init; }

    public TradeSwap? Swap { get; init; }
}
