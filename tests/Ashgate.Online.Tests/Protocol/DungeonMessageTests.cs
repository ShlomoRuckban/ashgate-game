using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Protocol;

public class DungeonMessageTests
{
    private static readonly string Token = JoinSamples.Token;

    [Fact]
    public void Only_the_server_hands_a_dungeon_over_and_only_a_client_joins_one()
    {
        var handoff = MessageCatalog.Protocol.Find((byte)MessageKind.DungeonHandoff)!;
        var join = MessageCatalog.Protocol.Find((byte)MessageKind.JoinDungeon)!;
        Assert.False(handoff.ClientMaySend);
        Assert.True(handoff.ServerMaySend);
        Assert.True(join.ClientMaySend);
        Assert.False(join.ServerMaySend);
        Assert.Equal(PacketDelivery.Reliable, handoff.Delivery);
        Assert.Equal(PacketDelivery.Reliable, join.Delivery);
    }

    public static TheoryData<IMessage> OutOfRange() =>
    [
        new DungeonHandoffMessage("", 0, Token),
        new DungeonHandoffMessage("", 65536, Token),
        new DungeonHandoffMessage(new string('h', DungeonHandoffMessage.MaxAddressBytes + 1), 1, Token),
        new DungeonHandoffMessage("", 1, "short"),
        new JoinDungeonMessage(Guid.Empty, Token),
        new JoinDungeonMessage(JoinSamples.Character, Token + "x"),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_value_out_of_range_is_refused_when_sent(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    [Fact]
    public void Port_zero_and_an_empty_character_are_refused_when_read()
    {
        Assert.True(MessageCodec.TryEncode(new DungeonHandoffMessage("", 1, Token), out var handoff, out _));
        // The port follows the empty address's two length bytes.
        handoff[3] = 0;
        handoff[4] = 0;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(handoff).Refusal);

        Assert.True(MessageCodec.TryEncode(new JoinDungeonMessage(JoinSamples.Character, Token), out var join, out _));
        Array.Clear(join, 1, 16);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(join).Refusal);
    }

    [Fact]
    public void Printing_a_handoff_or_a_dungeon_join_never_shows_the_token()
    {
        foreach (var text in new[] { new DungeonHandoffMessage("host", 5, Token).ToString(), new JoinDungeonMessage(JoinSamples.Character, Token).ToString() })
        {
            Assert.DoesNotContain(Token, text);
            Assert.Contains("(hidden)", text);
        }
        Assert.Contains("host", new DungeonHandoffMessage("host", 5, Token).ToString());
    }

    [Fact]
    public void A_character_still_in_a_dungeon_is_retried_and_a_bad_token_is_not()
    {
        Assert.True(JoinRetry.IsTransient(JoinEnd.JoinRefused, DisconnectReason.Unknown, JoinRefusal.InDungeon));
        Assert.False(JoinRetry.IsTransient(JoinEnd.JoinRefused, DisconnectReason.Unknown, JoinRefusal.BadToken));
        Assert.NotEmpty(ConnectionText.JoinRefused(JoinRefusal.InDungeon));
        Assert.NotEqual(ConnectionText.JoinRefused(JoinRefusal.InDungeon), ConnectionText.JoinRefused(JoinRefusal.BadToken));
    }

    [Fact]
    public void A_character_the_dungeon_gave_back_is_never_retried_and_has_its_own_text()
    {
        Assert.False(JoinRetry.IsTransient(JoinEnd.JoinRefused, DisconnectReason.Unknown, JoinRefusal.BackToTown));
        Assert.DoesNotContain(ConnectionText.JoinRefused(JoinRefusal.BackToTown), Enum.GetValues<JoinRefusal>()
            .Where(r => r != JoinRefusal.BackToTown).Select(ConnectionText.JoinRefused));
    }
}
