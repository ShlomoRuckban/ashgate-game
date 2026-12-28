using Ashgate.Combat.Items;
using Ashgate.Online.Trading;

namespace Ashgate.Online.Protocol;

/// <summary>Byte and count limits of the trade fields.</summary>
public static class TradeWire
{
    /// <summary>Character names, as in chat.</summary>
    public const int MaxNameBytes = ChatWire.MaxNameBytes;

    /// <summary>Items one side's offer can carry: the rules' highest cap.</summary>
    public const int MaxOfferItems = TradeLimits.MaxMaxOfferItems;
}

/// <summary>What a player does in their open trade. Its values are on the wire.</summary>
public enum TradeAction : byte
{
    /// <summary>No action: in a <see cref="TradeRefusedMessage"/>, the refused message was a request or an answer.</summary>
    None = 0,
    /// <summary>Adds the bag item named by the id to the offer.</summary>
    Offer = 1,
    /// <summary>Takes the item named by the id out of the offer.</summary>
    Withdraw = 2,
    Lock = 3,
    Confirm = 4,
    Cancel = 5,
}

/// <summary>The player asks the player with this character name to trade.</summary>
public sealed record TradeRequestMessage(string Name) : IMessage
{
    public const int MaxBytes = 1 + 2 + TradeWire.MaxNameBytes;

    public MessageKind Kind => MessageKind.TradeRequest;

    public void Write(PacketWriter w) => w.Text(Name, 1, TradeWire.MaxNameBytes);

    public static IMessage? Read(PacketReader r) => r.Text(1, TradeWire.MaxNameBytes, out var name) ? new TradeRequestMessage(name) : null;
}

/// <summary>
/// The player with this character name asks this client's player to trade; the request waits <see cref="TicksLeft"/> more
/// server ticks for an answer (the server's request timeout, less the time it already waited).
/// </summary>
public sealed record TradeAskedMessage(string FromName, int TicksLeft) : IMessage
{
    public const int MaxBytes = 1 + 2 + TradeWire.MaxNameBytes + 4;

    public MessageKind Kind => MessageKind.TradeAsked;

    public void Write(PacketWriter w)
    {
        if (TicksLeft is < 0 or > TradeLimits.MaxRequestTimeoutTicks) w.Fail(RefusalReason.OutOfRange);
        w.Text(FromName, 1, TradeWire.MaxNameBytes);
        w.I32(TicksLeft);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Text(1, TradeWire.MaxNameBytes, out var name) || !r.I32(out var ticks)) return null;
        if (ticks is < 0 or > TradeLimits.MaxRequestTimeoutTicks) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new TradeAskedMessage(name, ticks);
    }
}

/// <summary>The player accepts or turns down the request from the player with this character name.</summary>
public sealed record TradeAnswerMessage(string FromName, bool Accept) : IMessage
{
    public const int MaxBytes = 1 + 2 + TradeWire.MaxNameBytes + 1;

    public MessageKind Kind => MessageKind.TradeAnswer;

    public void Write(PacketWriter w)
    {
        w.Text(FromName, 1, TradeWire.MaxNameBytes);
        w.U8(Accept ? (byte)1 : (byte)0);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Text(1, TradeWire.MaxNameBytes, out var name) || !r.U8(out var accept)) return null;
        if (accept > 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new TradeAnswerMessage(name, accept == 1);
    }
}

/// <summary>
/// An action in the player's open trade: <see cref="ItemId"/> names the item for an offer or a withdraw and is 0 otherwise;
/// <see cref="Revision"/> is the view's offer revision the player acted on (a lock or confirm on an older one is refused).
/// </summary>
public sealed record TradeActionMessage(TradeAction Action, long ItemId, int Revision = 0) : IMessage
{
    public const int MaxBytes = 1 + 1 + 8 + 4;

    public MessageKind Kind => MessageKind.TradeAction;

    public void Write(PacketWriter w)
    {
        if (!Valid(Action, ItemId, Revision)) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Action);
        w.I64(ItemId);
        w.I32(Revision);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Enum8<TradeAction>(out var action) || !r.I64(out var itemId) || !r.I32(out var revision)) return null;
        if (!Valid(action, itemId, revision)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new TradeActionMessage(action, itemId, revision);
    }

    private static bool Valid(TradeAction action, long itemId, int revision) =>
        action != TradeAction.None && revision >= 0 && (action is TradeAction.Offer or TradeAction.Withdraw ? itemId >= 1 : itemId == 0);
}

/// <summary>
/// The open trade as one side sees it: the partner's name, both offers (the items as offered) and both sides' lock and
/// confirm; <see cref="Revision"/> goes up with each change, so the client can tell a new view from an old one, and
/// <see cref="OfferRevision"/> with each offer change (a lock or confirm names it).
/// </summary>
public sealed record TradeViewMessage(
    int Revision, int OfferRevision, string PartnerName, ValueList<ItemInstance> Mine, ValueList<ItemInstance> Theirs,
    bool MineLocked, bool MineConfirmed, bool TheirsLocked, bool TheirsConfirmed) : IMessage
{
    public const int MaxBytes = 1 + 4 + 4 + 2 + TradeWire.MaxNameBytes + 2 * (1 + TradeWire.MaxOfferItems * ItemWire.ItemBytes) + 1;

    public MessageKind Kind => MessageKind.TradeView;

    /// <summary>The view of <paramref name="trade"/> for <paramref name="playerId"/>.</summary>
    public static TradeViewMessage For(Trade trade, long playerId)
    {
        ArgumentNullException.ThrowIfNull(trade);
        var mine = trade.SideOf(playerId);
        var theirs = trade.PartnerOf(playerId);
        return new TradeViewMessage(trade.Revision, trade.OfferRevision, theirs.Trader.Name, new(mine.Offer.Select(o => o.Item)), new(theirs.Offer.Select(o => o.Item)),
            mine.Locked, mine.Confirmed, theirs.Locked, theirs.Confirmed);
    }

    public void Write(PacketWriter w)
    {
        if (Revision < 0 || OfferRevision < 0) w.Fail(RefusalReason.OutOfRange);
        w.I32(Revision);
        w.I32(OfferRevision);
        w.Text(PartnerName, 1, TradeWire.MaxNameBytes);
        Items(w, Mine);
        Items(w, Theirs);
        w.U8((byte)((MineLocked ? 1 : 0) | (MineConfirmed ? 2 : 0) | (TheirsLocked ? 4 : 0) | (TheirsConfirmed ? 8 : 0)));
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I32(out var revision) || !r.I32(out var offerRevision) || !r.Text(1, TradeWire.MaxNameBytes, out var name)) return null;
        if (revision < 0 || offerRevision < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        if (Items(r) is not { } mine || Items(r) is not { } theirs || !r.U8(out var flags)) return null;
        if (flags > 15) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new TradeViewMessage(revision, offerRevision, name, mine, theirs, (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0);
    }

    private static void Items(PacketWriter w, ValueList<ItemInstance> items)
    {
        ItemWire.Count(w, items.Count, TradeWire.MaxOfferItems);
        foreach (var item in items.Take(TradeWire.MaxOfferItems)) ItemWire.Item(w, item);
    }

    private static ValueList<ItemInstance>? Items(PacketReader r)
    {
        if (!ItemWire.Count(r, TradeWire.MaxOfferItems, out var count)) return null;
        var items = new List<ItemInstance>(count);
        for (var i = 0; i < count; i++)
        {
            if (ItemWire.Item(r) is not { } item) return null;
            items.Add(item);
        }
        return new ValueList<ItemInstance>(items);
    }
}

/// <summary>
/// The server refused the player's last trade request, answer or action, saying why; <see cref="Action"/> is the refused
/// action (<see cref="TradeAction.None"/> for a request or an answer), so the client knows which click failed.
/// </summary>
public sealed record TradeRefusedMessage(TradeRefusal Reason, TradeAction Action = TradeAction.None) : IMessage
{
    public const int MaxBytes = 1 + 1 + 1;

    public MessageKind Kind => MessageKind.TradeRefused;

    public void Write(PacketWriter w)
    {
        if (Reason == TradeRefusal.None) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Reason);
        w.Enum8(Action);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Enum8<TradeRefusal>(out var reason) || !r.Enum8<TradeAction>(out var action)) return null;
        if (reason == TradeRefusal.None) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new TradeRefusedMessage(reason, action);
    }
}

/// <summary>
/// The request from the player with this character name is gone (replaced by a request to someone else, expired, or its sender
/// left), so its prompt goes too.
/// </summary>
public sealed record TradeWithdrawnMessage(string FromName) : IMessage
{
    public const int MaxBytes = 1 + 2 + TradeWire.MaxNameBytes;

    public MessageKind Kind => MessageKind.TradeWithdrawn;

    public void Write(PacketWriter w) => w.Text(FromName, 1, TradeWire.MaxNameBytes);

    public static IMessage? Read(PacketReader r) => r.Text(1, TradeWire.MaxNameBytes, out var name) ? new TradeWithdrawnMessage(name) : null;
}

/// <summary>The player's open trade ended, and how (a completed one is followed by the new item state).</summary>
public sealed record TradeEndedMessage(TradeEnd Reason) : IMessage
{
    public const int MaxBytes = 1 + 1;

    public MessageKind Kind => MessageKind.TradeEnded;

    public void Write(PacketWriter w) => w.Enum8(Reason);

    public static IMessage? Read(PacketReader r) => r.Enum8<TradeEnd>(out var reason) ? new TradeEndedMessage(reason) : null;
}
