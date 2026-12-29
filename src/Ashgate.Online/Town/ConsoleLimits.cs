using Ashgate.Combat.Players;

namespace Ashgate.Online.Town;

/// <summary>
/// How many console lines one player may send (data). Every line costs a log line and an answer, so a player's lines past
/// the budget are refused without running. <see cref="Sanitized"/> replaces a value out of range with its fallback.
/// </summary>
public sealed record ConsoleLimits
{
    /// <summary>One second of server ticks: the window <see cref="MaxPerSecond"/> counts over.</summary>
    public const int WindowTicks = MpTuning.TicksPerSecond;

    /// <summary>5 a second (estimate): above what anyone types, low enough that a flood costs little.</summary>
    public const int DefaultMaxPerSecond = 5;
    public const int MaxMaxPerSecond = 600;

    /// <summary>Console lines one player may send in any one second; more are refused without running.</summary>
    public int MaxPerSecond { get; init; } = DefaultMaxPerSecond;

    public ConsoleLimits Sanitized() => new()
    {
        MaxPerSecond = MaxPerSecond < 1 ? DefaultMaxPerSecond : Math.Min(MaxPerSecond, MaxMaxPerSecond),
    };
}
