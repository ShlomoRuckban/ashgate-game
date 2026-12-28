using Ashgate.Online.Protocol;
using Ashgate.Online.Trading;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>The trade messages' own field rules (round trips and sizes are in <see cref="MessageCodecTests"/>).</summary>
public class TradeMessageTests
{
    public static TheoryData<IMessage> Unsendable() =>
    [
        new TradeActionMessage(TradeAction.Offer, 0),
        new TradeActionMessage(TradeAction.Withdraw, -1),
        new TradeActionMessage(TradeAction.Lock, 5),
        new TradeActionMessage(TradeAction.Confirm, 0, -1),
        new TradeActionMessage(TradeAction.None, 0),
        new TradeRefusedMessage(TradeRefusal.None),
        new TradeAskedMessage("Anna", -1),
        new TradeAskedMessage("Anna", TradeLimits.MaxRequestTimeoutTicks + 1),
        new TradeRequestMessage(""),
        new TradeRequestMessage(new string('n', TradeWire.MaxNameBytes + 1)),
        new TradeViewMessage(-1, 0, "Bram", ValueList<Ashgate.Combat.Items.ItemInstance>.Empty, ValueList<Ashgate.Combat.Items.ItemInstance>.Empty, false, false, false, false),
        new TradeViewMessage(0, -1, "Bram", ValueList<Ashgate.Combat.Items.ItemInstance>.Empty, ValueList<Ashgate.Combat.Items.ItemInstance>.Empty, false, false, false, false),
    ];

    [Theory]
    [MemberData(nameof(Unsendable))]
    public void A_message_breaking_its_field_rules_is_refused_on_encode(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    public static TheoryData<string> Unreadable() =>
    [
        "49 05 01 00 00 00 00 00 00 00 00 00 00 00",       // TradeAction Cancel with an item id
        "49 01 00 00 00 00 00 00 00 00 00 00 00 00",       // Offer with item id 0
        "49 06 00 00 00 00 00 00 00 00 00 00 00 00",       // an unknown action
        "49 04 00 00 00 00 00 00 00 00 FF FF FF FF",       // Confirm at a negative revision
        "49 00 00 00 00 00 00 00 00 00 00 00 00 00",       // an action of None
        "48 01 00 61 02",                                  // an answer that is neither 0 nor 1
        "47 01 00 61 FF FF FF FF",                         // a prompt with a negative time left
        "4B 00 00",                                        // a refusal of None
        "4B 01 06",                                        // a refusal echoing an unknown action
        "4A 00 00 00 00 00 00 00 00 01 00 62 00 00 10",    // view flags above the four defined bits
        "4A 00 00 00 00 00 00 00 00 01 00 62 33 00 00",    // more items than an offer can hold
        "4A 00 00 00 00 FF FF FF FF 01 00 62 00 00 00",    // a negative offer revision
    ];

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void A_packet_breaking_a_trade_field_rule_is_refused_out_of_range(string hex)
    {
        var decoded = MessageCodec.Decode(Convert.FromHexString(hex.Replace(" ", "")));
        Assert.Equal(RefusalReason.OutOfRange, decoded.Refusal);
    }

    [Fact]
    public void Trade_kinds_have_ids_70_to_79_and_go_the_right_way()
    {
        var kinds = Enum.GetValues<MessageKind>().Where(k => k.ToString().StartsWith("Trade", StringComparison.Ordinal)).ToList();
        Assert.Equal(8, kinds.Count);
        Assert.All(kinds, k => Assert.InRange((byte)k, 70, 79));
        var fromClient = new[] { MessageKind.TradeRequest, MessageKind.TradeAnswer, MessageKind.TradeAction };
        foreach (var kind in kinds)
            Assert.Equal(fromClient.Contains(kind), MessageCatalog.Protocol.Find((byte)kind)!.ClientMaySend);
    }
}
