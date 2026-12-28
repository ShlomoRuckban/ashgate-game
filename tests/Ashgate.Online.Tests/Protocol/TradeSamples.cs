using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Trading;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Trade messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class TradeSamples
{
    private static ItemInstance Item(long id, string definition = "gear.sword", int count = 1, int level = 0) =>
        new(id, definition, Rarity.Epic) { Count = count, Level = level };

    public static IMessage[] Ordinary =>
    [
        new TradeRequestMessage("Bram"),
        new TradeAskedMessage("Anna", 1800),
        new TradeAskedMessage("Anna", 0),
        new TradeAnswerMessage("Anna", true),
        new TradeAnswerMessage("Anna", false),
        new TradeActionMessage(TradeAction.Offer, 42),
        new TradeActionMessage(TradeAction.Withdraw, long.MaxValue),
        new TradeActionMessage(TradeAction.Lock, 0, 3),
        new TradeActionMessage(TradeAction.Confirm, 0, int.MaxValue),
        new TradeActionMessage(TradeAction.Cancel, 0),
        new TradeViewMessage(0, 0, "Bram", ValueList<ItemInstance>.Empty, ValueList<ItemInstance>.Empty, false, false, false, false),
        new TradeViewMessage(7, 3, "Bram", new([Item(1), Item(2, "material.ore", 9)]), new([Item(3, level: 4)]), true, false, true, true),
        new TradeRefusedMessage(TradeRefusal.OutOfRange),
        new TradeRefusedMessage(TradeRefusal.SavesBlocked),
        new TradeRefusedMessage(TradeRefusal.Stale, TradeAction.Lock),
        new TradeRefusedMessage(TradeRefusal.OwnBagFull, TradeAction.Confirm),
        new TradeEndedMessage(TradeEnd.Completed),
        new TradeEndedMessage(TradeEnd.SavesBlocked),
        new TradeWithdrawnMessage("Anna"),
    ];

    public static IMessage[] Largest
    {
        get
        {
            var name = new string('n', TradeWire.MaxNameBytes);
            var offer = new ValueList<ItemInstance>(Enumerable.Range(1, TradeWire.MaxOfferItems)
                .Select(i => Item(i, new string('d', ItemWire.MaxIdBytes), int.MaxValue, EnhancementTuning.MaxMaxLevel)));
            return
            [
                new TradeRequestMessage(name),
                new TradeAskedMessage(name, TradeLimits.MaxRequestTimeoutTicks),
                new TradeAnswerMessage(name, true),
                new TradeActionMessage(TradeAction.Offer, long.MaxValue, int.MaxValue),
                new TradeViewMessage(int.MaxValue, int.MaxValue, name, offer, offer, true, true, true, true),
                new TradeRefusedMessage(TradeRefusal.SavesBlocked, TradeAction.Withdraw),
                new TradeEndedMessage(TradeEnd.SavesBlocked),
                new TradeWithdrawnMessage(name),
            ];
        }
    }
}
