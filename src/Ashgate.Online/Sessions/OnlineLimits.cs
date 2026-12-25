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

    /// <summary>Connected peers the server holds at once, in any state.</summary>
    public int MaxPeers { get; init; } = DefaultMaxPeers;

    /// <summary>Connections the transport takes over <see cref="MaxPeers"/>, so a peer refused at the limit still hears "server full" (estimate).</summary>
    public int SpareConnections { get; init; } = DefaultSpareConnections;

    /// <summary>Ticks a new peer has to send its hello before it is dropped.</summary>
    public int HandshakeTimeoutTicks { get; init; } = DefaultHandshakeTimeoutTicks;

    /// <summary>Ticks a leaving peer keeps its slot before the server forgets it and the glue force-closes it.</summary>
    public int LeavingTimeoutTicks { get; init; } = DefaultLeavingTimeoutTicks;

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
        };
    }

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
