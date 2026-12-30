using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>The loot messages' own range checks, both ways (every packet is untrusted).</summary>
public class LootMessageTests
{
    private static readonly ItemInstance Helm = new(7, "gear.helm", Rarity.Epic);

    public static TheoryData<IMessage> OutOfRange() =>
    [
        new PickUpMessage(-1, 0),
        new PickUpMessage(0, -1),
        new PickUpResultMessage(-1, PickupVerdict.Nothing, 0, 0),
        new PickUpResultMessage(1, PickupVerdict.Took, 0, 1),
        new PickUpResultMessage(1, PickupVerdict.Took, 3, 0),
        new PickUpResultMessage(1, PickupVerdict.Nothing, 3, 0),
        new PickUpResultMessage(1, PickupVerdict.InventoryFull, 0, 2),
        new PickUpResultMessage(1, (PickupVerdict)99, 0, 0),
        new DropsLandedMessage(ValueList<DropEntry>.Empty),
        new DropsLandedMessage(new ValueList<DropEntry>([new DropEntry(0, Helm, 0, 0, 0, 0, 0)])),
        new DropsLandedMessage(new ValueList<DropEntry>([new DropEntry(1, Helm, 0, 0, 0, -1, 0)])),
        new DropsLandedMessage(new ValueList<DropEntry>([new DropEntry(1, Helm, 0, 0, 0, 0, -1)])),
        new DropsLandedMessage(new ValueList<DropEntry>([new DropEntry(1, Helm, PresencePose.MaxCoordinate * 2, 0, 0, 0, 0)])),
        new DropsLandedMessage(new ValueList<DropEntry>([new DropEntry(1, Helm, 0, 0, 0, 0, 0), new DropEntry(1, Helm, 1, 0, 0, 0, 0)])),
        new DropsChangedMessage(ValueList<DropChange>.Empty),
        new DropsChangedMessage(new ValueList<DropChange>([new DropChange(0, 0, 0)])),
        new DropsChangedMessage(new ValueList<DropChange>([new DropChange(1, -1, 2)])),
        new DropsChangedMessage(new ValueList<DropChange>([new DropChange(1, 3, 0)])),
        new DropsChangedMessage(new ValueList<DropChange>([new DropChange(1, 0, 2), new DropChange(1, 0, 3)])),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_message_out_of_range_is_refused_by_the_writer_and_its_bytes_by_the_reader(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);

        // The same bytes written without the writer's checks must be refused on the way in too.
        var w = new PacketWriter();
        w.U8((byte)message.Kind);
        message.Write(w);
        var decoded = MessageCodec.Decode(w.ToArray());
        Assert.NotNull(decoded.Refusal);
        Assert.Null(decoded.Message);
    }

    [Fact]
    public void More_drops_or_changes_than_one_message_holds_are_refused_by_the_writer()
    {
        Assert.False(MessageCodec.TryEncode(new DropsLandedMessage(new ValueList<DropEntry>(
            Enumerable.Range(1, DropsLandedMessage.MaxDrops + 1).Select(i => new DropEntry(i, Helm, 0, 0, 0, 0, 0)))), out _, out var drops));
        Assert.Equal(RefusalReason.OutOfRange, drops);
        Assert.False(MessageCodec.TryEncode(new DropsChangedMessage(new ValueList<DropChange>(
            Enumerable.Range(1, DropsChangedMessage.MaxChanges + 1).Select(i => new DropChange(i, 0, 0)))), out _, out var changes));
        Assert.Equal(RefusalReason.OutOfRange, changes);
    }

    [Fact]
    public void A_pick_up_comes_from_the_client_and_the_rest_from_the_server_all_reliable_on_channel_0()
    {
        var catalog = MessageCatalog.Protocol;
        Assert.True(catalog.Find((byte)MessageKind.PickUp)!.ClientMaySend);
        Assert.False(catalog.Find((byte)MessageKind.PickUp)!.ServerMaySend);
        foreach (var kind in new[] { MessageKind.PickUpResult, MessageKind.DropsLanded, MessageKind.DropsChanged })
            Assert.False(catalog.Find((byte)kind)!.ClientMaySend);
        foreach (var kind in new[] { MessageKind.PickUp, MessageKind.PickUpResult, MessageKind.DropsLanded, MessageKind.DropsChanged })
            Assert.True(catalog.Find((byte)kind)!.ArrivedAsSent(0, PacketDelivery.Reliable));
        Assert.All(new[] { MessageKind.PickUp, MessageKind.PickUpResult, MessageKind.DropsLanded, MessageKind.DropsChanged },
            k => Assert.InRange((byte)k, 160, 169));
    }
}
