using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

/// <summary>The connection limits: the per-peer packet rate, the per-address connection limit and the join deadline.</summary>
public class PeerRegistryLimitsTests
{
    private const string ServerData = "data-server";
    private readonly List<string> _lines = [];
    private readonly RefusedPacketLog _log;

    public PeerRegistryLimitsTests() => _log = new RefusedPacketLog(_lines.Add);

    private PeerRegistry Registry(OnlineLimits limits) => new(limits, ServerData, _log);

    private static byte[] Bytes(IMessage m) => MessageCodec.TryEncode(m, out var p, out _) ? p : throw new InvalidOperationException();

    private static readonly byte[] PingPacket = Bytes(new Ping(1, 0));

    private static void Welcome(PeerRegistry reg, int peerId, long tick, string? address = null)
    {
        Assert.Equal(PeerOutcome.None, reg.Connect(peerId, tick, address));
        Assert.IsType<Welcome>(reg.Receive(peerId, Bytes(new Hello(OnlineProtocol.Version, ServerData)), tick).Reply);
    }

    [Fact]
    public void Packets_over_the_rate_limit_are_refused_unread_until_the_window_ends()
    {
        var reg = Registry(new OnlineLimits { MaxPacketsPerWindow = 5, PacketWindowTicks = 60 });
        reg.Connect(2, 100);
        // The hello is the window's first packet.
        reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 100);
        for (var i = 0; i < 4; i++) Assert.IsType<Pong>(reg.Receive(2, PingPacket, 110).Reply);

        var over = reg.Receive(2, PingPacket, 120);
        Assert.Equal(new PeerOutcome(null, null, false, RefusalReason.PacketRate), over);
        // Even a packet that wouldn't decode is refused for the rate, not read.
        Assert.Equal(RefusalReason.PacketRate, reg.Receive(2, new byte[] { 0xFF }, 159).Refusal);
        Assert.Equal(2, _log.Count(RefusalReason.PacketRate));
        Assert.Equal(PeerState.Joined, reg.StateOf(2));

        // A new window starts 60 ticks after the first packet of the last one.
        Assert.IsType<Pong>(reg.Receive(2, PingPacket, 160).Reply);
    }

    [Fact]
    public void Each_peer_has_its_own_packet_window()
    {
        var reg = Registry(new OnlineLimits { MaxPacketsPerWindow = 3, PacketWindowTicks = 60 });
        Welcome(reg, 2, 0);
        Welcome(reg, 3, 0);
        for (var i = 0; i < 5; i++) reg.Receive(2, PingPacket, 1);

        Assert.Equal(3, _log.Count(RefusalReason.PacketRate));
        Assert.IsType<Pong>(reg.Receive(3, PingPacket, 1).Reply);
        Assert.IsType<Pong>(reg.Receive(3, PingPacket, 1).Reply);
    }

    [Fact]
    public void A_flood_is_logged_once_per_log_window()
    {
        var reg = Registry(new OnlineLimits { MaxPacketsPerWindow = 2, PacketWindowTicks = 60 });
        Welcome(reg, 2, 0);
        for (var tick = 1; tick <= 180; tick++)
            for (var i = 0; i < 4; i++) reg.Receive(2, PingPacket, tick);

        var rateLines = _lines.Where(l => l.Contains("refused PacketRate from peer 2", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, rateLines.Count);
        Assert.True(_log.Count(RefusalReason.PacketRate) > 600);
    }

    [Fact]
    public void A_connection_over_the_address_limit_hears_server_full_and_is_not_held()
    {
        var reg = Registry(new OnlineLimits { MaxPeersPerAddress = 2 });
        Assert.Equal(PeerOutcome.None, reg.Connect(2, 0, "10.0.0.5"));
        Welcome(reg, 3, 0, "10.0.0.5");

        var refused = reg.Connect(4, 1, "10.0.0.5");
        Assert.Equal(new PeerOutcome(null, new Disconnect(DisconnectReason.ServerFull, ""), true, RefusalReason.AddressLimit), refused);
        Assert.Null(reg.StateOf(4));
        Assert.Equal(1, _log.Count(RefusalReason.AddressLimit));
        // Another address, and a connection whose address is unknown, aren't counted against it.
        Assert.Equal(PeerOutcome.None, reg.Connect(5, 1, "10.0.0.6"));
        Assert.Equal(PeerOutcome.None, reg.Connect(6, 1));
        Assert.Equal(2, reg.PeersAt("10.0.0.5"));
    }

    [Fact]
    public void A_leaving_peer_still_counts_for_its_address_until_it_is_gone()
    {
        var reg = Registry(new OnlineLimits { MaxPeersPerAddress = 1, LeavingTimeoutTicks = 30 });
        Welcome(reg, 2, 0, "10.0.0.5");
        reg.Leave(2, DisconnectReason.ServerShutdown, 1);

        Assert.Equal(RefusalReason.AddressLimit, reg.Connect(3, 2, "10.0.0.5").Refusal);
        reg.Remove(2);
        Assert.Equal(PeerOutcome.None, reg.Connect(4, 3, "10.0.0.5"));
    }

    [Fact]
    public void A_welcomed_peer_that_never_joins_is_dropped_at_the_join_deadline()
    {
        var reg = Registry(new OnlineLimits { JoinDeadlineTicks = 120, LeavingTimeoutTicks = 1000 });
        Welcome(reg, 2, 10);
        Welcome(reg, 3, 10);
        Assert.True(reg.StartJoin(3));
        // Pings keep the connection open but are no join.
        reg.Receive(2, PingPacket, 100);

        Assert.Empty(reg.Expire(129));
        var expiry = Assert.Single(reg.Expire(130));
        Assert.Equal(new PeerExpiry(2, new Disconnect(DisconnectReason.HandshakeTimeout, ""), false), expiry);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
        Assert.Equal(1, _log.Count(RefusalReason.JoinTimeout));
        Assert.Equal(PeerState.Joined, reg.StateOf(3));
        Assert.DoesNotContain(reg.Expire(100_000), e => e.PeerId == 3);
        Assert.Equal(PeerState.Joined, reg.StateOf(3));
    }

    [Fact]
    public void The_join_deadline_counts_from_the_welcome_not_the_connect()
    {
        var reg = Registry(new OnlineLimits { HandshakeTimeoutTicks = 300, JoinDeadlineTicks = 120 });
        reg.Connect(2, 0);
        reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 200);

        Assert.Empty(reg.Expire(319));
        Assert.Single(reg.Expire(320));
    }

    [Fact]
    public void A_join_can_only_start_for_a_welcomed_peer()
    {
        var reg = Registry(new OnlineLimits { JoinDeadlineTicks = 60 });
        reg.Connect(2, 0);
        Assert.False(reg.StartJoin(2));
        Assert.False(reg.StartJoin(9));
        reg.Receive(2, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 0);
        reg.Leave(2, DisconnectReason.ServerShutdown, 1);
        Assert.False(reg.StartJoin(2));
    }
}
