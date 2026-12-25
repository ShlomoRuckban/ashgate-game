using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

public class PeerRegistryTests
{
    private const string ServerData = "data-server";
    private readonly List<string> _lines = [];
    private readonly RefusedPacketLog _log;

    public PeerRegistryTests() => _log = new RefusedPacketLog(_lines.Add);

    private PeerRegistry Registry(OnlineLimits? limits = null) => new(limits ?? new OnlineLimits(), ServerData, _log);

    private static byte[] Bytes(IMessage m) => MessageCodec.TryEncode(m, out var p, out _) ? p : throw new InvalidOperationException();

    [Fact]
    public void A_matching_hello_is_welcomed_and_the_peer_joins()
    {
        var reg = Registry();
        Assert.Equal(PeerOutcome.None, reg.Connect(2, 10));
        Assert.Equal(PeerState.Connecting, reg.StateOf(2));

        var outcome = reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 12);
        Assert.Equal(new Welcome(2, 12), outcome.Reply);
        Assert.False(outcome.Close);
        Assert.Equal(PeerState.Joined, reg.StateOf(2));
        Assert.Equal(0, _log.Total);
    }

    [Fact]
    public void A_hello_with_another_protocol_version_is_refused_naming_both_values()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        var outcome = reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version + 1, ServerData)), 1);

        var refused = Assert.IsType<HelloRefused>(outcome.Reply);
        Assert.Equal(HandshakeRefusal.ProtocolVersion, refused.Reason);
        Assert.Equal(OnlineProtocol.Version, refused.ServerProtocolVersion);
        Assert.Equal(OnlineProtocol.Version + 1, refused.ClientProtocolVersion);
        Assert.Equal(ServerData, refused.ServerDataVersion);
        Assert.Equal(ServerData, refused.ClientDataVersion);
        Assert.True(outcome.Close);
        Assert.Equal(RefusalReason.WrongProtocolVersion, outcome.Refusal);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
        Assert.Equal(1, _log.Count(RefusalReason.WrongProtocolVersion));
    }

    [Fact]
    public void A_hello_with_another_data_version_is_refused_naming_both_values()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        var outcome = reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, "data-client")), 1);

        var refused = Assert.IsType<HelloRefused>(outcome.Reply);
        Assert.Equal(new HelloRefused(HandshakeRefusal.DataVersion, OnlineProtocol.Version, OnlineProtocol.Version, ServerData, "data-client"), refused);
        Assert.True(outcome.Close);
        Assert.Equal(1, _log.Count(RefusalReason.WrongDataVersion));
        // The refusal must reach the client intact.
        Assert.Equal(refused, MessageCodec.Decode(Bytes(refused)).Message);
    }

    [Fact]
    public void A_peer_that_does_not_say_hello_within_the_timeout_is_dropped()
    {
        var reg = Registry(new OnlineLimits { HandshakeTimeoutTicks = 60, LeavingTimeoutTicks = 1000 });
        reg.Connect(2, 100);
        reg.Connect(3, 100);
        reg.Receive(3, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 101);

        Assert.Empty(reg.Expire(159));
        var expiry = Assert.Single(reg.Expire(160));
        Assert.Equal(new PeerExpiry(2, new Disconnect(DisconnectReason.HandshakeTimeout, ""), false), expiry);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
        Assert.Equal(PeerState.Joined, reg.StateOf(3));
        Assert.Empty(reg.Expire(500));
        Assert.Equal(1, _log.Count(RefusalReason.HandshakeTimeout));

        // A hello after the timeout no longer joins.
        Assert.Equal(PeerOutcome.None, reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 501));
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
    }

    [Fact]
    public void A_leaving_peer_the_transport_never_drops_frees_its_slot_after_the_leaving_timeout()
    {
        var reg = Registry(new OnlineLimits { MaxPeers = 1, LeavingTimeoutTicks = 30 });
        reg.Connect(2, 0);
        Assert.True(reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version + 1, ServerData)), 10).Close);
        // No Remove: the transport never reported the drop.
        Assert.Equal(RefusalReason.PeerLimit, reg.Connect(3, 20).Refusal);

        Assert.Empty(reg.Expire(39));
        Assert.Equal(new PeerExpiry(2, null, true), Assert.Single(reg.Expire(40)));
        Assert.Null(reg.StateOf(2));
        Assert.Equal(1, _log.Count(RefusalReason.LeavingTimeout));

        Assert.Equal(PeerOutcome.None, reg.Connect(3, 41));
        Assert.Equal(PeerState.Connecting, reg.StateOf(3));
    }

    [Fact]
    public void A_later_hello_with_a_full_data_version_and_extra_fields_is_refused_for_its_protocol_version()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        var data = new string('f', OnlineProtocol.MaxDataVersionBytes);
        var hello = Bytes(new Hello(OnlineProtocol.Version + 1, data)).Concat(new byte[40]).ToArray();

        var outcome = reg.Receive(2, hello, 1);
        Assert.Equal(RefusalReason.WrongProtocolVersion, outcome.Refusal);
        Assert.Equal(new HelloRefused(HandshakeRefusal.ProtocolVersion, OnlineProtocol.Version, OnlineProtocol.Version + 1, ServerData, data), outcome.Reply);
        Assert.True(outcome.Close);
    }

    [Fact]
    public void A_data_version_the_hello_cannot_carry_is_a_setup_error()
    {
        // Built here, not in InlineData: a lone surrogate given as InlineData didn't reach the test intact.
        Assert.Throws<ArgumentException>(() => new PeerRegistry(new OnlineLimits(), "", _log));
        Assert.Throws<ArgumentException>(() => new PeerRegistry(new OnlineLimits(), new string('\uD800', 1), _log));
        Assert.Throws<ArgumentException>(() => new PeerRegistry(new OnlineLimits(), new string('a', OnlineProtocol.MaxDataVersionBytes + 1), _log));
    }

    [Fact]
    public void The_peer_limit_refuses_the_next_peer()
    {
        var reg = Registry(new OnlineLimits { MaxPeers = 2 });
        Assert.Equal(PeerOutcome.None, reg.Connect(2, 0));
        Assert.Equal(PeerOutcome.None, reg.Connect(3, 0));
        var full = reg.Connect(4, 0);
        Assert.Equal(new Disconnect(DisconnectReason.ServerFull, ""), full.Reply);
        Assert.True(full.Close);
        Assert.Equal(RefusalReason.PeerLimit, full.Refusal);
        Assert.Null(reg.StateOf(4));
        Assert.Equal(2, reg.Count);

        reg.Remove(2);
        Assert.Equal(PeerOutcome.None, reg.Connect(4, 1));
    }

    [Fact]
    public void The_default_peer_limit_is_32()
    {
        var reg = Registry();
        for (var id = 2; id < 34; id++) Assert.Equal(PeerOutcome.None, reg.Connect(id, 0));
        Assert.Equal(RefusalReason.PeerLimit, reg.Connect(34, 0).Refusal);
    }

    [Fact]
    public void Before_the_hello_only_a_hello_or_a_goodbye_is_taken()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Receive(2, Bytes(new Ping(1, 0)), 1).Refusal);
        Assert.Equal(PeerState.Connecting, reg.StateOf(2));

        // The game never heard of this peer, so it doesn't hear the goodbye either.
        var bye = reg.Receive(2, Bytes(new Disconnect(DisconnectReason.ClientQuit, "")), 2);
        Assert.Null(bye.Message);
        Assert.Null(bye.Refusal);
        Assert.True(bye.Close);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
    }

    [Fact]
    public void A_joined_peers_goodbye_reaches_the_game()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 1);
        var bye = reg.Receive(2, Bytes(new Disconnect(DisconnectReason.ClientQuit, "")), 2);
        Assert.Equal(new Disconnect(DisconnectReason.ClientQuit, ""), bye.Message);
        Assert.True(bye.Close);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
    }

    [Fact]
    public void A_joined_peer_gets_a_pong_for_a_ping_and_a_second_hello_is_refused()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 1);

        Assert.Equal(new Pong(9, 40, 50), reg.Receive(2, Bytes(new Ping(9, 40)), 50).Reply);
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 51).Refusal);
        Assert.Equal(PeerState.Joined, reg.StateOf(2));

        var pong = new Pong(1, 2, 3);
        Assert.Equal(pong, reg.Receive(2, Bytes(pong), 52).Message);
    }

    [Fact]
    public void A_bad_packet_is_refused_counted_and_leaves_the_peer_connected()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        var outcome = reg.Receive(2, new byte[] { 250 }, 1);
        Assert.Equal(RefusalReason.UnknownKind, outcome.Refusal);
        Assert.False(outcome.Close);
        Assert.Equal(1, _log.Count(RefusalReason.UnknownKind));
        Assert.Equal(PeerState.Connecting, reg.StateOf(2));
    }

    [Fact]
    public void A_packet_from_an_unknown_peer_a_second_connect_or_a_peer_id_below_one_is_refused()
    {
        var reg = Registry();
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Receive(7, Bytes(new Ping(1, 0)), 0).Refusal);
        reg.Connect(2, 0);
        reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 1);
        var again = reg.Connect(2, 2);
        Assert.Equal(RefusalReason.BadPeerId, again.Refusal);
        Assert.True(again.Close); // the connection is closed and the old session dropped
        Assert.Null(reg.StateOf(2));

        foreach (var id in new[] { 0, 1, -3 })
        {
            var bad = reg.Connect(id, 3);
            Assert.Equal(RefusalReason.BadPeerId, bad.Refusal);
            Assert.True(bad.Close);
            Assert.Null(reg.StateOf(id));
        }
        Assert.Equal(0, reg.Count);
        Assert.Equal(4, _log.Count(RefusalReason.BadPeerId));
    }

    [Fact]
    public void A_joined_peer_may_not_send_what_only_the_server_sends()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 1);

        foreach (var serverOnly in new IMessage[] { new Welcome(2, 5), new HelloRefused(HandshakeRefusal.DataVersion, 1, 1, "a", "b") })
        {
            var outcome = reg.Receive(2, Bytes(serverOnly), 2);
            Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
            Assert.Null(outcome.Message);
        }
        // A malformed server-only kind counts as unexpected too, not as a codec refusal.
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Receive(2, new[] { (byte)MessageKind.Welcome }, 2).Refusal);
        Assert.Equal(0, _log.Count(RefusalReason.Truncated));
        Assert.Equal(new Pong(1, 2, 3), reg.Receive(2, Bytes(new Pong(1, 2, 3)), 3).Message);
        Assert.Equal(PeerState.Joined, reg.StateOf(2));
    }

    [Fact]
    public void A_client_goodbye_with_a_reason_other_than_quitting_is_refused()
    {
        var reg = Registry();
        reg.Connect(2, 0);
        var outcome = reg.Receive(2, Bytes(new Disconnect(DisconnectReason.ServerShutdown, "")), 1);
        Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
        Assert.False(outcome.Close);
        Assert.Equal(PeerState.Connecting, reg.StateOf(2));

        // A reason this build doesn't know (read as Unknown) is refused the same way.
        var unknown = Bytes(new Disconnect(DisconnectReason.ClientQuit, ""));
        unknown[1] = 200;
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Receive(2, unknown, 2).Refusal);
        Assert.Equal(PeerState.Connecting, reg.StateOf(2));
    }

    [Theory]
    [InlineData(0, 300, 0, OnlineLimits.DefaultMaxPeers, 300, OnlineLimits.DefaultLeavingTimeoutTicks)]
    [InlineData(-5, -1, -1, OnlineLimits.DefaultMaxPeers, OnlineLimits.DefaultHandshakeTimeoutTicks, OnlineLimits.DefaultLeavingTimeoutTicks)]
    [InlineData(100000, 1000000, 1000000, OnlineLimits.MaxMaxPeers, OnlineLimits.MaxHandshakeTimeoutTicks, OnlineLimits.MaxLeavingTimeoutTicks)]
    [InlineData(8, 30, 15, 8, 30, 15)]
    public void Limits_out_of_range_fall_back(int peers, int timeout, int leaving, int expectedPeers, int expectedTimeout, int expectedLeaving)
    {
        var s = new OnlineLimits { MaxPeers = peers, HandshakeTimeoutTicks = timeout, LeavingTimeoutTicks = leaving }.Sanitized();
        Assert.Equal(expectedPeers, s.MaxPeers);
        Assert.Equal(expectedTimeout, s.HandshakeTimeoutTicks);
        Assert.Equal(expectedLeaving, s.LeavingTimeoutTicks);
    }

    [Theory]
    [InlineData(4091, 4, 4091)]
    [InlineData(4092, 4, 4091)]
    [InlineData(4095, 4, 4091)]
    [InlineData(4096, 4, 4091)]
    [InlineData(5000, 64, 4031)]
    [InlineData(4095, 1, 4094)]
    [InlineData(4095, 0, 4091)]   // spare below 1 takes its default (4)
    [InlineData(4095, 100, 4031)] // spare capped at 64
    public void The_transport_never_asks_ENet_for_more_than_4095_connections(int peers, int spare, int expectedPeers)
    {
        var s = new OnlineLimits { MaxPeers = peers, SpareConnections = spare }.Sanitized();
        Assert.Equal(expectedPeers, s.MaxPeers);
        Assert.True(s.TransportConnections <= OnlineLimits.EnetMaxClients, $"{s.TransportConnections} connections");
        Assert.InRange(s.SpareConnections, 1, OnlineLimits.MaxSpareConnections);
    }
}
