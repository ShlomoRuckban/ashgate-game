using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

/// <summary>What the glue learns when a session ends, so "player left" reaches the game once and only for a joined peer.</summary>
public class PeerRegistryLeaveTests
{
    private const string ServerData = "data-server";
    private readonly RefusedPacketLog _log = new(_ => { });

    private PeerRegistry Registry() => new(new OnlineLimits(), ServerData, _log);

    private static byte[] Bytes(IMessage m) => MessageCodec.TryEncode(m, out var p, out _) ? p : throw new InvalidOperationException();

    private static void Join(PeerRegistry reg, int id)
    {
        reg.Connect(id, 0);
        reg.Receive(id, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 1);
        Assert.Equal(PeerState.Joined, reg.StateOf(id));
    }

    [Fact]
    public void Remove_returns_the_state_before_and_null_the_second_time()
    {
        var reg = Registry();
        Join(reg, 2);
        reg.Connect(3, 0);
        Assert.Equal(PeerState.Joined, reg.Remove(2));
        Assert.Null(reg.Remove(2));
        Assert.Equal(PeerState.Connecting, reg.Remove(3));
        Assert.Null(reg.Remove(9));
    }

    [Theory]
    [InlineData(0, PacketDelivery.Unreliable)]
    [InlineData(0, PacketDelivery.UnreliableOrdered)]
    [InlineData(1, PacketDelivery.Reliable)]
    [InlineData(7, PacketDelivery.Reliable)]
    public void A_kind_on_another_channel_or_delivery_is_refused_and_counted(int channel, PacketDelivery delivery)
    {
        var reg = Registry();
        reg.Connect(2, 0);
        var hello = Bytes(new Hello(OnlineProtocol.Version, ServerData));
        var outcome = reg.Receive(2, hello, channel, delivery, 1);
        Assert.Equal(RefusalReason.WrongChannel, outcome.Refusal);
        Assert.Null(outcome.Reply);
        Assert.Equal(1, _log.Total);
        Assert.Equal(PeerState.Connecting, reg.StateOf(2));
        // The same hello the way it is always sent joins.
        Assert.IsType<Welcome>(reg.Receive(2, hello, 0, PacketDelivery.Reliable, 2).Reply);
    }

    [Fact]
    public void The_channel_check_keeps_the_other_reasons()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        // A server-only kind is unexpected and an unknown kind unknown, on any channel; an empty packet is empty.
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Receive(2, new byte[] { (byte)MessageKind.HelloRefused }, 3, PacketDelivery.Unreliable, 1).Refusal);
        Assert.Equal(RefusalReason.UnknownKind, reg.Receive(2, new byte[] { 255 }, 3, PacketDelivery.Unreliable, 1).Refusal);
        Assert.Equal(RefusalReason.Empty, reg.Receive(2, Array.Empty<byte>(), 3, PacketDelivery.Unreliable, 1).Refusal);
        Assert.Equal(3, _log.Total);
    }

    [Fact]
    public void Every_kind_of_this_protocol_travels_reliable_on_channel_0_but_the_poses_chat_and_hits_on_their_own_channels()
    {
        var poses = new Dictionary<MessageKind, int>
        {
            [MessageKind.PoseReport] = PresenceChannels.Reports,
            [MessageKind.PlayerReport] = PresenceChannels.Reports,
            [MessageKind.TownSnapshot] = PresenceChannels.Snapshots,
            [MessageKind.EnemySnapshot] = RoomWire.SnapshotChannel,
        };
        MessageKind[] chat = [MessageKind.ChatSend, MessageKind.ChatLine, MessageKind.ChatRefused, MessageKind.ChatSetup];
        MessageKind[] hits = [MessageKind.HitClaim, MessageKind.ActivationClosed, MessageKind.HitEvents, MessageKind.ClaimsRefused, MessageKind.PlayerHits];
        foreach (var type in MessageCatalog.Protocol.Types)
        {
            if (poses.TryGetValue(type.Kind, out var channel))
            {
                Assert.Equal(PacketDelivery.UnreliableOrdered, type.Delivery);
                Assert.Equal(channel, type.Channel);
                continue;
            }
            Assert.Equal(PacketDelivery.Reliable, type.Delivery);
            Assert.Equal(chat.Contains(type.Kind) ? ChatWire.Channel : hits.Contains(type.Kind) ? HitWire.Channel : 0, type.Channel);
        }
        Assert.Equal(5, new[] { PresenceChannels.Reports, PresenceChannels.Snapshots, ChatWire.Channel, RoomWire.SnapshotChannel, HitWire.Channel }
            .Distinct().Count());
        Assert.DoesNotContain(0, new[] { ChatWire.Channel, HitWire.Channel });
        Assert.InRange(HitWire.Channel, 1, MessageCatalog.MaxChannel);
    }

    [Fact]
    public void A_chat_line_sent_on_channel_0_is_refused_as_the_wrong_channel()
    {
        var reg = Registry();
        Join(reg, 2);
        Assert.True(MessageCodec.TryEncode(new ChatSendMessage(Ashgate.Online.Chat.ChatChannel.Nearby, "hi"), out var line, out _));
        Assert.Equal(RefusalReason.WrongChannel, reg.Receive(2, line, 0, PacketDelivery.Reliable, 3).Refusal);
        Assert.IsType<ChatSendMessage>(reg.Receive(2, line, ChatWire.Channel, PacketDelivery.Reliable, 3).Message);
    }

    [Fact]
    public void A_pose_report_sent_reliable_or_on_channel_0_is_refused_as_the_wrong_channel()
    {
        var reg = Registry();
        Join(reg, 2);
        Assert.True(MessageCodec.TryEncode(new PoseReportMessage(1, default(PresencePose) with { State = PoseState.Idle },
            new ReportedInput(0, 0, 0, 0, Ashgate.Combat.Input.HeldButtons.None, 0, ValueList<ReportedPress>.Empty)), out var report, out _));
        Assert.Equal(RefusalReason.WrongChannel, reg.Receive(2, report, PresenceChannels.Reports, PacketDelivery.Reliable, 3).Refusal);
        Assert.Equal(RefusalReason.WrongChannel, reg.Receive(2, report, 0, PacketDelivery.UnreliableOrdered, 3).Refusal);
        Assert.IsType<PoseReportMessage>(reg.Receive(2, report, PresenceChannels.Reports, PacketDelivery.UnreliableOrdered, 3).Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(MessageCatalog.MaxChannel + 1)]
    public void A_kind_on_a_channel_the_transport_does_not_open_is_a_setup_error(int channel)
    {
        Assert.Throws<ArgumentException>(() => MessageCatalog.Protocol.With(
            new MessageType((MessageKind)50, 8, MessageDirection.Both, _ => null, PacketDelivery.Unreliable, channel)));
    }

    [Fact]
    public void Remove_after_a_goodbye_reports_leaving()
    {
        var reg = Registry();
        Join(reg, 2);
        reg.Receive(2, Bytes(new Disconnect(DisconnectReason.ClientQuit, "")), 2);
        Assert.Equal(PeerState.Leaving, reg.Remove(2));
    }

    [Fact]
    public void A_duplicate_connect_names_the_dropped_sessions_state()
    {
        var reg = Registry();
        Join(reg, 2);
        Assert.Equal(PeerState.Joined, reg.Connect(2, 5).Dropped);
        reg.Connect(3, 0);
        Assert.Equal(PeerState.Connecting, reg.Connect(3, 5).Dropped);
        Assert.Null(reg.Connect(1, 5).Dropped);
    }

    [Fact]
    public void A_server_leave_sends_the_goodbye_once_and_names_the_state()
    {
        var reg = Registry();
        Join(reg, 2);
        var outcome = reg.Leave(2, DisconnectReason.ServerShutdown, 10);
        Assert.Equal(new Disconnect(DisconnectReason.ServerShutdown, ""), outcome.Reply);
        Assert.True(outcome.Close);
        Assert.Equal(PeerState.Joined, outcome.Dropped);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
        Assert.Equal(PeerOutcome.None, reg.Leave(2, DisconnectReason.ServerShutdown, 11));
        Assert.Equal(PeerOutcome.None, reg.Leave(9, DisconnectReason.ServerShutdown, 11));
        // The leaving peer is forgotten after the leaving timeout like any other.
        var expired = reg.Expire(10 + new OnlineLimits().LeavingTimeoutTicks);
        Assert.Equal([new PeerExpiry(2, null, true)], expired);
    }

    [Theory]
    [InlineData(DisconnectReason.Unknown)]
    [InlineData(DisconnectReason.ClientQuit)]
    public void The_server_never_leaves_with_a_client_or_unknown_reason(DisconnectReason reason)
    {
        var reg = Registry();
        Join(reg, 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => reg.Leave(2, reason, 1));
    }

    [Fact]
    public void The_held_ids_are_listed()
    {
        var reg = Registry();
        Join(reg, 2);
        reg.Connect(5, 0);
        Assert.Equal([2, 5], reg.PeerIds.Order());
    }

    [Fact]
    public void A_peer_ended_quietly_is_leaving_ignores_later_packets_and_is_freed_by_the_leaving_timeout()
    {
        var reg = new PeerRegistry(new OnlineLimits { LeavingTimeoutTicks = 30 }, ServerData, _log);
        Join(reg, 2);

        Assert.True(reg.EndQuietly(2, 10));
        Assert.False(reg.EndQuietly(2, 11));
        Assert.False(reg.EndQuietly(9, 11));

        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
        Assert.Equal(PeerOutcome.None, reg.Receive(2, Bytes(new Ping(1, 1)), 12));
        Assert.Empty(reg.Expire(39));
        Assert.Equal([new PeerExpiry(2, null, true)], reg.Expire(40));
        Assert.Null(reg.StateOf(2));
    }
}

public class RefusedPacketLogFlushTests
{
    [Fact]
    public void Flush_logs_the_last_window_of_a_flood()
    {
        var lines = new List<string>();
        var log = new RefusedPacketLog(lines.Add);
        for (var tick = 0; tick < 30; tick++) log.Report(RefusalReason.UnknownKind, 2, tick);
        Assert.Single(lines);

        log.Flush(59); // the window isn't over yet
        Assert.Single(lines);
        log.Flush(60);
        Assert.Equal(2, lines.Count);
        Assert.Contains("29 more refusals not logged", lines[1]);
        Assert.Contains("30 in all", lines[1]);

        // Nothing skipped since: no more lines, and the next refusal reports none skipped.
        log.Flush(500);
        Assert.Equal(2, lines.Count);
        log.Report(RefusalReason.Empty, 2, 600);
        Assert.Contains("(0 more not logged", lines[2]);
    }

    [Fact]
    public void A_flush_starts_a_new_window()
    {
        var lines = new List<string>();
        var log = new RefusedPacketLog(lines.Add);
        log.Report(RefusalReason.Empty, 2, 0);
        log.Report(RefusalReason.Empty, 2, 1);
        log.Flush(60);
        log.Report(RefusalReason.Empty, 2, 61); // inside the flush's window: counted, not logged
        Assert.Equal(2, lines.Count);
        log.Flush(120);
        Assert.Contains("1 more refusals not logged", lines[2]);
        Assert.Equal(3, log.Total);
    }
}

public class LogTextTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("two\nlines", "two?lines")]
    [InlineData("esc\u001b[31mred", "esc?[31mred")]
    [InlineData("rtl‮override", "rtl?override")]
    [InlineData(null, "")]
    public void Control_and_format_characters_are_replaced(string? text, string expected)
    {
        Assert.Equal(expected, LogText.Clean(text));
    }

    [Fact]
    public void Long_text_is_cut()
    {
        Assert.Equal(new string('a', 10) + "...", LogText.Clean(new string('a', 50), 10));
    }
}
