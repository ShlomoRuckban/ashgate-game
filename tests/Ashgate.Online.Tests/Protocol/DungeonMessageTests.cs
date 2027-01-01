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

    [Fact]
    public void Only_the_server_sends_a_start_pose_reliably_on_the_join_channel_and_it_keeps_the_life_state()
    {
        var type = MessageCatalog.Protocol.Find((byte)MessageKind.StartPose)!;
        Assert.False(type.ClientMaySend);
        Assert.True(type.ServerMaySend);
        Assert.Equal(PacketDelivery.Reliable, type.Delivery);
        Assert.Equal(MessageCatalog.Protocol.Find((byte)MessageKind.ItemState)!.Channel, type.Channel);

        var pose = new PresencePose(1, 0, 19.5f, 1.2f, PoseState.Idle, PoseFlags.None);
        foreach (var sent in new[] { new StartPoseMessage(pose, StartLife.Dead, 2), new StartPoseMessage(pose, StartLife.Living, null), new StartPoseMessage(pose, StartLife.Dead, 0),
            new StartPoseMessage(pose, StartLife.Out, 0), new StartPoseMessage(pose, StartLife.Out, null), new StartPoseMessage(pose, StartLife.Living, null, 7),
            new StartPoseMessage(pose, StartLife.Dead, 1, uint.MaxValue) })
        {
            Assert.True(MessageCodec.TryEncode(sent, out var bytes, out _));
            Assert.Equal(sent, MessageCodec.Decode(bytes).Message);
        }
    }

    [Fact]
    public void A_start_pose_life_byte_above_out_is_refused_when_read()
    {
        Assert.True(MessageCodec.TryEncode(new StartPoseMessage(new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), StartLife.Out, 0), out var bytes, out _));
        Assert.Equal(2, bytes[1 + PresencePose.Bytes]);
        bytes[1 + PresencePose.Bytes] = 3;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(bytes).Refusal);
    }

    [Fact]
    public void A_start_pose_out_with_revives_left_is_refused_when_read()
    {
        Assert.True(MessageCodec.TryEncode(new StartPoseMessage(new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), StartLife.Dead, 1), out var bytes, out _));
        bytes[1 + PresencePose.Bytes] = (byte)StartLife.Out;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(bytes).Refusal);
    }

    public static TheoryData<IMessage> OutOfRange() =>
    [
        new StartPoseMessage(new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), StartLife.Dead, -1),
        new StartPoseMessage(new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), StartLife.Dead, StartPoseMessage.MaxRevives + 1),
        new StartPoseMessage(new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), StartLife.Out, 1),
        new StartPoseMessage(new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), (StartLife)3, null),
        new StartPoseMessage(new PresencePose(PresencePose.MaxCoordinate * 2, 0, 0, 0, PoseState.Idle, PoseFlags.None), StartLife.Living, null),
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
