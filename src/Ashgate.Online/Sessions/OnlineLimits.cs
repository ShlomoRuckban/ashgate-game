namespace Ashgate.Online.Sessions;

/// <summary>Server connection limits (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record OnlineLimits
{
    /// <summary>ENet's most connections one host takes (<c>ENET_PROTOCOL_MAXIMUM_PEER_ID</c>); more fails to create the host.</summary>
    public const int EnetMaxClients = 4095;

    /// <summary>Server physics ticks per second, which the tick limits below are counted in.</summary>
    public const int TicksPerSecond = 60;

    public const int DefaultSpareConnections = 4;
    public const int MaxSpareConnections = 64;
    public const int DefaultMaxPeers = 32;
    /// <summary>The peer cap with the default spare connections; with others it is <see cref="EnetMaxClients"/> minus the spare.</summary>
    public const int MaxMaxPeers = EnetMaxClients - DefaultSpareConnections;
    /// <summary>5 s at 60 ticks per second (estimate).</summary>
    public const int DefaultHandshakeTimeoutTicks = 300;
    public const int MaxHandshakeTimeoutTicks = 60 * 60;
    /// <summary>2 s at 60 ticks per second (estimate): time for the goodbye to go out before the force-close.</summary>
    public const int DefaultLeavingTimeoutTicks = 120;
    public const int MaxLeavingTimeoutTicks = 60 * 60;
    /// <summary>Connections one address holds at once (estimate: a household's players behind one router, with a reconnect each).</summary>
    public const int DefaultMaxPeersPerAddress = 8;
    /// <summary>
    /// Packets one peer may send per window (estimate: about ten times a 60 Hz game's 65 a second, a pose report each tick with
    /// pings and requests, for bursts after a stall). Scenario servers get more: their game client runs unpaced.
    /// </summary>
    public const int DefaultMaxPacketsPerWindow = 600;
    public const int MaxMaxPacketsPerWindow = 1_000_000;
    /// <summary>1 s at 60 ticks per second.</summary>
    public const int DefaultPacketWindowTicks = TicksPerSecond;
    public const int MaxPacketWindowTicks = 60 * 60;
    /// <summary>30 s at 60 ticks per second (estimate): a game sends its join right after the welcome.</summary>
    public const int DefaultJoinDeadlineTicks = 30 * TicksPerSecond;
    public const int MaxJoinDeadlineTicks = 60 * 60 * 60;
    /// <summary>Join and leave lines logged per second (estimate: a full town reconnecting after a restart logs about twice its players).</summary>
    public const int DefaultConnectionLogLines = 30;
    public const int MaxConnectionLogLines = 10_000;

    /// <summary>Connected peers the server holds at once, in any state.</summary>
    public int MaxPeers { get; init; } = DefaultMaxPeers;

    /// <summary>Connections the transport takes over <see cref="MaxPeers"/>, so a peer refused at the limit still hears "server full" (estimate).</summary>
    public int SpareConnections { get; init; } = DefaultSpareConnections;

    /// <summary>Ticks a new peer has to send its hello before it is dropped.</summary>
    public int HandshakeTimeoutTicks { get; init; } = DefaultHandshakeTimeoutTicks;

    /// <summary>Ticks a leaving peer keeps its slot before the server forgets it and the glue force-closes it.</summary>
    public int LeavingTimeoutTicks { get; init; } = DefaultLeavingTimeoutTicks;

    /// <summary>Peers one remote address may hold at once, in any state; over it a new connection hears "server full".</summary>
    public int MaxPeersPerAddress { get; init; } = DefaultMaxPeersPerAddress;

    /// <summary>Packets a peer may send in one <see cref="PacketWindowTicks"/> window; the rest of the window's packets are refused unread.</summary>
    public int MaxPacketsPerWindow { get; init; } = DefaultMaxPacketsPerWindow;

    public int PacketWindowTicks { get; init; } = DefaultPacketWindowTicks;

    /// <summary>Ticks a welcomed peer has to send its join (to the town or a dungeon) before it is dropped.</summary>
    public int JoinDeadlineTicks { get; init; } = DefaultJoinDeadlineTicks;

    /// <summary>Join and leave lines the server logs per second; the rest are counted and the count logged.</summary>
    public int ConnectionLogLines { get; init; } = DefaultConnectionLogLines;

    /// <summary>What the transport is created with: the peer limit plus the spare connections, never over <see cref="EnetMaxClients"/> once sanitized.</summary>
    public int TransportConnections => MaxPeers + SpareConnections;

    public OnlineLimits Sanitized()
    {
        var spare = Clamp(SpareConnections, DefaultSpareConnections, MaxSpareConnections);
        return new()
        {
            SpareConnections = spare,
            MaxPeers = Clamp(MaxPeers, DefaultMaxPeers, EnetMaxClients - spare),
            HandshakeTimeoutTicks = Clamp(HandshakeTimeoutTicks, DefaultHandshakeTimeoutTicks, MaxHandshakeTimeoutTicks),
            LeavingTimeoutTicks = Clamp(LeavingTimeoutTicks, DefaultLeavingTimeoutTicks, MaxLeavingTimeoutTicks),
            MaxPeersPerAddress = Clamp(MaxPeersPerAddress, DefaultMaxPeersPerAddress, EnetMaxClients),
            MaxPacketsPerWindow = Clamp(MaxPacketsPerWindow, DefaultMaxPacketsPerWindow, MaxMaxPacketsPerWindow),
            PacketWindowTicks = Clamp(PacketWindowTicks, DefaultPacketWindowTicks, MaxPacketWindowTicks),
            JoinDeadlineTicks = Clamp(JoinDeadlineTicks, DefaultJoinDeadlineTicks, MaxJoinDeadlineTicks),
            ConnectionLogLines = Clamp(ConnectionLogLines, DefaultConnectionLogLines, MaxConnectionLogLines),
        };
    }

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
