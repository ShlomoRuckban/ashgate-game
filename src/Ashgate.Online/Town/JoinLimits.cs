namespace Ashgate.Online.Town;

/// <summary>
/// How many joins the town takes (data). Each join check costs backend calls, and anyone can connect and send a join with
/// a made-up token, so the joins being checked at once and the joins from one address are capped. <see cref="Sanitized"/>
/// replaces a value out of range with its fallback.
/// </summary>
public sealed record JoinLimits
{
    /// <summary>Joins checked or read at once, town-wide (estimate: a full town's 32 players joining in one second at half of them).</summary>
    public const int DefaultMaxPendingJoins = 16;
    public const int MaxMaxPendingJoins = 4096;

    /// <summary>Joins one address may send per window (estimate: a few retries of a household's players).</summary>
    public const int DefaultJoinsPerAddress = 10;
    public const int MaxJoinsPerAddress = 10_000;

    /// <summary>10 s at 60 ticks per second (estimate).</summary>
    public const int DefaultJoinWindowTicks = 600;
    public const int MaxJoinWindowTicks = 60 * 60 * 60;

    public int MaxPendingJoins { get; init; } = DefaultMaxPendingJoins;

    public int JoinsPerAddress { get; init; } = DefaultJoinsPerAddress;

    public int JoinWindowTicks { get; init; } = DefaultJoinWindowTicks;

    public JoinLimits Sanitized() => new()
    {
        MaxPendingJoins = Clamp(MaxPendingJoins, DefaultMaxPendingJoins, MaxMaxPendingJoins),
        JoinsPerAddress = Clamp(JoinsPerAddress, DefaultJoinsPerAddress, MaxJoinsPerAddress),
        JoinWindowTicks = Clamp(JoinWindowTicks, DefaultJoinWindowTicks, MaxJoinWindowTicks),
    };

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
