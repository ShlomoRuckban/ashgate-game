using System.Collections.Generic;
using System.Linq;
using Ashgate.Online.Trading;

namespace Ashgate.UI;

/// <summary>The trade window's and the chat's text for trade refusals, prompts and ends (placeholder text, PROVENANCE.md).</summary>
public static class TradeText
{
    public const string NotInTownText = "Trades work only in town.";

    /// <summary>A refused 1-for-1 when both bags are full: each bag would fit after the swap, but the save needs a free slot first.</summary>
    public const string FreeOneSlotText = "Free one bag slot to trade: the received items need a free slot before the given ones leave.";

    public const string OwnBagFullText = "Your bag has no room for what you would receive.";

    public static string Asked(string name) => $"{name} wants to trade.";

    /// <summary>The trade opened while a menu holds the keys; the window shows once it closes.</summary>
    public static string Waiting(string name) => $"The trade with {name} is open. Close the menu to see it.";

    /// <summary>Items a note names before it counts the rest, so it stays short.</summary>
    public const int NamedTakenBack = 3;

    /// <summary>
    /// The partner changed its offer after a lock; <paramref name="takenBack"/> are the items it took back since, the first
    /// <see cref="NamedTakenBack"/> named and the rest counted.
    /// </summary>
    public static string OfferChanged(string name, IReadOnlyList<string>? takenBack = null)
    {
        var back = takenBack is not { Count: > 0 } ? ""
            : takenBack.Count <= NamedTakenBack ? $" and took back {string.Join(", ", takenBack)}"
            : $" and took back {string.Join(", ", takenBack.Take(NamedTakenBack))} and {takenBack.Count - NamedTakenBack} more";
        return $"{name} changed the offer after a lock{back}. Check the items marked new before locking again.";
    }

    /// <summary>
    /// Why the server refused a trade request, answer or action. <paramref name="freeSlotWouldDo"/>: this player's bag would take
    /// what it receives once its own offer is gone, so an own-bag refusal is the save's need for a free slot, not a full bag.
    /// </summary>
    public static string Refusal(TradeRefusal refusal, string partner = "", bool freeSlotWouldDo = false) => refusal switch
    {
        TradeRefusal.RateLimited => "Too many trade actions at once. Try again in a moment.",
        TradeRefusal.SelfTrade => "You can't trade with yourself.",
        TradeRefusal.PlayerFrozen => "You can't trade right now.",
        TradeRefusal.NotInTown => NotInTownText,
        TradeRefusal.NotInWorld => "That player can't be reached from here.",
        TradeRefusal.OutOfRange => "Too far away to trade. Stand closer.",
        TradeRefusal.AlreadyTrading => "You are trading already.",
        TradeRefusal.PartnerBusy => partner.Length > 0 ? $"{partner} is busy." : "That player is busy.",
        TradeRefusal.NoSuchRequest => "That trade request is gone.",
        TradeRefusal.NotTrading => "You aren't trading.",
        TradeRefusal.ItemNotHeld => "You no longer hold that item.",
        TradeRefusal.NotInBag => "Only bag items can be offered, not worn gear or placed runes.",
        TradeRefusal.Unusable => "That stored item can't be used with the current game data.",
        TradeRefusal.ItemFrozen => "That item is held for something else.",
        TradeRefusal.AlreadyOffered => "That item is offered already.",
        TradeRefusal.NotOffered => "That item isn't in your offer.",
        TradeRefusal.OfferFull => "Your offer holds as many items as it can.",
        TradeRefusal.NotLocked => "Both sides lock before confirming.",
        TradeRefusal.NothingOffered => "Nothing is offered.",
        TradeRefusal.ItemChanged => "An offered item changed, so it left the offer. Check the offers and lock again.",
        TradeRefusal.OwnBagFull => freeSlotWouldDo ? FreeOneSlotText : OwnBagFullText,
        TradeRefusal.PartnerBagFull => partner.Length > 0 ? $"{partner} needs to free bag slots for this trade." : "The other bag has no room for this trade.",
        TradeRefusal.SavesBlocked => "The last trade is still being saved. Try again in a moment.",
        TradeRefusal.Stale => "The offers changed. Check them and try again.",
        TradeRefusal.RecentlyDeclined => "That player turned down your request. Wait a moment before asking again.",
        TradeRefusal.AskedRecently => "You asked that player a moment ago. Wait before asking again.",
        var other => $"The trade was refused ({other}).",
    };

    public static string Ended(TradeEnd end) => end switch
    {
        TradeEnd.Completed => "Trade completed.",
        TradeEnd.Cancelled => "The trade was cancelled.",
        TradeEnd.Disconnected => "The trade ended: the other player left.",
        TradeEnd.OutOfRange => "The trade ended: you moved too far apart.",
        TradeEnd.LeftTown => "The trade ended: a player left town.",
        TradeEnd.ReadyCheck => "The trade ended: a player joined a dungeon ready check.",
        TradeEnd.PlayerFrozen => "The trade ended: a player can't trade right now.",
        TradeEnd.SavesBlocked => "The trade ended: it can't be saved now. Try again in a moment.",
        var other => $"The trade ended ({other}).",
    };
}
