namespace Ashgate.Online.Sessions;

/// <summary>Server connection limits (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record OnlineLimits
{
    public const int DefaultMaxPeers = 32;
    public const int MaxMaxPeers = 4096;
    /// <summary>5 s at 60 ticks per second (estimate).</summary>
    public const int DefaultHandshakeTimeoutTicks = 300;
    public const int MaxHandshakeTimeoutTicks = 60 * 60;
    /// <summary>2 s at 60 ticks per second (estimate): time for the goodbye to go out before the force-close.</summary>
    public const int DefaultLeavingTimeoutTicks = 120;
    public const int MaxLeavingTimeoutTicks = 60 * 60;

    /// <summary>Connected peers the server holds at once, in any state.</summary>
    public int MaxPeers { get; init; } = DefaultMaxPeers;

    /// <summary>Ticks a new peer has to send its hello before it is dropped.</summary>
    public int HandshakeTimeoutTicks { get; init; } = DefaultHandshakeTimeoutTicks;

    /// <summary>Ticks a leaving peer keeps its slot before the server forgets it and the glue force-closes it.</summary>
    public int LeavingTimeoutTicks { get; init; } = DefaultLeavingTimeoutTicks;

    public OnlineLimits Sanitized() => new()
    {
        MaxPeers = Clamp(MaxPeers, DefaultMaxPeers, MaxMaxPeers),
        HandshakeTimeoutTicks = Clamp(HandshakeTimeoutTicks, DefaultHandshakeTimeoutTicks, MaxHandshakeTimeoutTicks),
        LeavingTimeoutTicks = Clamp(LeavingTimeoutTicks, DefaultLeavingTimeoutTicks, MaxLeavingTimeoutTicks),
    };

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
