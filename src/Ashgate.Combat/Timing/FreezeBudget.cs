namespace Ashgate.Combat.Timing;

/// <summary>
/// How long hits a character receives may keep it frozen: at most <see cref="FrozenTicks"/>
/// world ticks in any <see cref="WindowTicks"/> consecutive world ticks, so a pack can't keep
/// a player frozen, nor a party an enemy. Freezes from hits the character deals don't count.
/// <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record FreezeBudget
{
    /// <summary>
    /// Most world ticks received hits may freeze the character within one window. The default sits just
    /// above the densest solo string the shipped Warrior data allows on one target (23 in 60), so solo hits never reach it.
    /// </summary>
    public int FrozenTicks { get; init; } = 24;

    /// <summary>Length of the sliding window, in world ticks.</summary>
    public int WindowTicks { get; init; } = 60;

    /// <summary>Longest window sanitizing allows (ten seconds at 60 ticks).</summary>
    public const int MaxWindowTicks = 600;

    public FreezeBudget Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new FreezeBudget();
        var result = this;
        if (WindowTicks < 1 || WindowTicks > MaxWindowTicks)
        {
            problems.Add($"{nameof(WindowTicks)} {WindowTicks} must be 1 to {MaxWindowTicks}; using {defaults.WindowTicks}");
            result = result with { WindowTicks = defaults.WindowTicks };
        }
        if (FrozenTicks < 0 || FrozenTicks > result.WindowTicks)
        {
            var fallback = Math.Min(defaults.FrozenTicks, result.WindowTicks);
            problems.Add($"{nameof(FrozenTicks)} {FrozenTicks} must be 0 to {nameof(WindowTicks)} ({result.WindowTicks}); using {fallback}");
            result = result with { FrozenTicks = fallback };
        }
        return result;
    }
}
