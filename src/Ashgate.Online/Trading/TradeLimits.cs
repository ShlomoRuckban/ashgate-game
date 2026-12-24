using Ashgate.Combat.Players;

namespace Ashgate.Online.Trading;

/// <summary>Trade limits (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record TradeLimits
{
    /// <summary>Metres (plan assumption 11, estimate).</summary>
    public const float DefaultRange = 5f;
    public const float MaxRange = 100f;
    /// <summary>Items one side may offer at once (estimate).</summary>
    public const int DefaultMaxOfferItems = 12;
    /// <summary>The wire carries at most this many items per side (<see cref="Protocol.TradeWire.MaxOfferItems"/>).</summary>
    public const int MaxMaxOfferItems = 50;
    /// <summary>30 s (estimate): an unanswered request is dropped after this.</summary>
    public const int DefaultRequestTimeoutTicks = 30 * MpTuning.TicksPerSecond;
    public const int MaxRequestTimeoutTicks = 10 * 60 * MpTuning.TicksPerSecond;
    /// <summary>10 s (estimate): after a decline, the asker can't ask the same player again for this long.</summary>
    public const int DefaultDeclineCooldownTicks = 10 * MpTuning.TicksPerSecond;
    public const int MaxDeclineCooldownTicks = 10 * 60 * MpTuning.TicksPerSecond;
    /// <summary>One second of server ticks: the window <see cref="MaxActionsPerSecond"/> counts over.</summary>
    public const int WindowTicks = MpTuning.TicksPerSecond;
    /// <summary>10 a second (estimate): above what a player clicks, low enough that a flood of offer changes costs little.</summary>
    public const int DefaultMaxActionsPerSecond = 10;
    public const int MaxMaxActionsPerSecond = 600;

    /// <summary>Both players are at most this far apart (3D, the edge included) to start a trade and to keep it open.</summary>
    public float Range { get; init; } = DefaultRange;

    public int MaxOfferItems { get; init; } = DefaultMaxOfferItems;

    public int RequestTimeoutTicks { get; init; } = DefaultRequestTimeoutTicks;

    public int DeclineCooldownTicks { get; init; } = DefaultDeclineCooldownTicks;

    /// <summary>Requests, answers and trade actions (refused ones included) one player may send in any one second; a cancel always goes through.</summary>
    public int MaxActionsPerSecond { get; init; } = DefaultMaxActionsPerSecond;

    public TradeLimits Sanitized() => new()
    {
        Range = float.IsFinite(Range) && Range > 0f ? Math.Min(Range, MaxRange) : DefaultRange,
        MaxOfferItems = Clamp(MaxOfferItems, DefaultMaxOfferItems, MaxMaxOfferItems),
        RequestTimeoutTicks = Clamp(RequestTimeoutTicks, DefaultRequestTimeoutTicks, MaxRequestTimeoutTicks),
        DeclineCooldownTicks = Clamp(DeclineCooldownTicks, DefaultDeclineCooldownTicks, MaxDeclineCooldownTicks),
        MaxActionsPerSecond = Clamp(MaxActionsPerSecond, DefaultMaxActionsPerSecond, MaxMaxActionsPerSecond),
    };

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
