using Ashgate.Combat.Players;

namespace Ashgate.Online.Requests;

/// <summary>Request limits (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record RequestLimits
{
    /// <summary>One second of server ticks: the window <see cref="MaxPerSecond"/> counts over.</summary>
    public const int WindowTicks = MpTuning.TicksPerSecond;

    /// <summary>20 a second (estimate): far above what a player clicks, low enough that a flood costs little.</summary>
    public const int DefaultMaxPerSecond = 20;
    public const int MaxMaxPerSecond = 600;

    /// <summary>Requests one player may send in any one second; more are refused as rate limited.</summary>
    public int MaxPerSecond { get; init; } = DefaultMaxPerSecond;

    public RequestLimits Sanitized() => new()
    {
        MaxPerSecond = MaxPerSecond < 1 ? DefaultMaxPerSecond : Math.Min(MaxPerSecond, MaxMaxPerSecond),
    };
}
