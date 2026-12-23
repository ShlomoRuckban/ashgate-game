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
        var reg = Registry(new OnlineLimits { HandshakeTimeoutTicks = 60 });
        reg.Connect(2, 100);
        reg.Connect(3, 100);
        reg.Receive(3, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 101);

        Assert.Empty(reg.Expire(159));
        var expired = reg.Expire(160);
        var (peer, message) = Assert.Single(expired);
        Assert.Equal(2, peer);
        Assert.Equal(DisconnectReason.HandshakeTimeout, message.Reason);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
        Assert.Equal(PeerState.Joined, reg.StateOf(3));
        Assert.Empty(reg.Expire(500));
        Assert.Equal(1, _log.Count(RefusalReason.HandshakeTimeout));

        // A hello after the timeout no longer joins.
        Assert.Equal(PeerOutcome.None, reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 161));
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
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

        var bye = reg.Receive(2, Bytes(new Disconnect(DisconnectReason.ClientQuit, "")), 2);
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
    public void A_packet_from_an_unknown_peer_or_a_second_connect_is_refused()
    {
        var reg = Registry();
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Receive(7, Bytes(new Ping(1, 0)), 0).Refusal);
        reg.Connect(2, 0);
        Assert.Equal(RefusalReason.UnexpectedMessage, reg.Connect(2, 1).Refusal);
        Assert.Equal(1, reg.Count);
    }

    [Theory]
    [InlineData(0, 300, OnlineLimits.DefaultMaxPeers, 300)]
    [InlineData(-5, -1, OnlineLimits.DefaultMaxPeers, OnlineLimits.DefaultHandshakeTimeoutTicks)]
    [InlineData(100000, 1000000, OnlineLimits.MaxMaxPeers, OnlineLimits.MaxHandshakeTimeoutTicks)]
    [InlineData(8, 30, 8, 30)]
    public void Limits_out_of_range_fall_back(int peers, int timeout, int expectedPeers, int expectedTimeout)
    {
        var s = new OnlineLimits { MaxPeers = peers, HandshakeTimeoutTicks = timeout }.Sanitized();
        Assert.Equal(expectedPeers, s.MaxPeers);
        Assert.Equal(expectedTimeout, s.HandshakeTimeoutTicks);
    }
}
