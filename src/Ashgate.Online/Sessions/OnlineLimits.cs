namespace Ashgate.Online.Sessions;

/// <summary>Server connection limits (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record OnlineLimits
{
    public const int DefaultMaxPeers = 32;
    public const int MaxMaxPeers = 4096;
    /// <summary>5 s at 60 ticks per second (estimate).</summary>
    public const int DefaultHandshakeTimeoutTicks = 300;
    public const int MaxHandshakeTimeoutTicks = 60 * 60;

    /// <summary>Connected peers the server holds at once, in any state.</summary>
    public int MaxPeers { get; init; } = DefaultMaxPeers;

    /// <summary>Ticks a new peer has to send its hello before it is dropped.</summary>
    public int HandshakeTimeoutTicks { get; init; } = DefaultHandshakeTimeoutTicks;

    public OnlineLimits Sanitized() => new()
    {
        MaxPeers = MaxPeers < 1 ? DefaultMaxPeers : Math.Min(MaxPeers, MaxMaxPeers),
        HandshakeTimeoutTicks = HandshakeTimeoutTicks < 1 ? DefaultHandshakeTimeoutTicks : Math.Min(HandshakeTimeoutTicks, MaxHandshakeTimeoutTicks),
    };
}
