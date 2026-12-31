namespace Ashgate.Online.Instances;

/// <summary>
/// Dungeon instance limits (data; code defaults until the server's configuration carries them). <see cref="Sanitized"/>
/// replaces a value out of range with its fallback. Ticks are the server's physics ticks, 60 per second.
/// </summary>
public sealed record InstanceLimits
{
    /// <summary>Estimate: unused by common local services. The town's own ports must stay outside this range.</summary>
    public const int DefaultFirstPort = 24651;
    public const int DefaultLastPort = 24670;
    /// <summary>
    /// Measured on SR's PC with no dungeon scene yet: one dungeon process takes about 230 MB (working set), so 16 stay within
    /// a 4 GB budget for dungeons (the budget is a working assumption); checked again once the process loads the scene.
    /// </summary>
    public const int DefaultMaxInstances = 16;
    public const int MaxMaxInstances = 64;
    /// <summary>
    /// 30 s (estimate): how long a dungeon whose link dropped without the town's shutdown keeps its run and tries to link again (a
    /// town restarted on the same PC is back within it).
    /// </summary>
    public const int DefaultRelinkTicks = 30 * 60;
    /// <summary>1 s (estimate): the wait between a dungeon's relink attempts.</summary>
    public const int DefaultRelinkRetryTicks = 60;
    /// <summary>30 s (estimate): a headless Godot boot plus loading the dungeon scene.</summary>
    public const int DefaultStartTimeoutTicks = 30 * 60;
    /// <summary>60 s (estimate).</summary>
    public const int DefaultTokenExpiryTicks = 60 * 60;
    /// <summary>
    /// 45 s (estimate): from the shutdown announcement to the process being gone. It outlasts the dungeon's worst save
    /// chain, a thrower flush plus the thrower's save, each up to the 15 s save-settle limit.
    /// </summary>
    public const int DefaultExitTimeoutTicks = 45 * 60;
    /// <summary>
    /// 10 s (estimate): how long a town join waits for a dungeon's fresh token or for it to let another character of the account
    /// go; a few link round trips plus the dungeon's last save, which settles well inside the 15 s save-settle limit on a working store.
    /// </summary>
    public const int DefaultRouteWaitTicks = 10 * 60;
    /// <summary>1 s (estimate): how often the town pings each running dungeon over its control link.</summary>
    public const int DefaultLinkPingTicks = 60;
    /// <summary>
    /// 10 s (estimate): how long a running dungeon's link may stay silent (no pong, no message) before the town counts it as not
    /// answering, kills its process and gives its characters back once it is gone; matches the players' dead-connection timeout.
    /// </summary>
    public const int DefaultLinkSilenceTicks = 10 * 60;
    public const int MaxTicks = 10 * 60 * 60;
    /// <summary>
    /// The silence limit spans at least this many ping intervals: a quiet dungeon sends nothing between pongs, so a shorter limit
    /// would fail healthy dungeons.
    /// </summary>
    public const int MinSilencePings = 2;
    /// <summary>The most characters one instance may hold (a full party is 4; room for a larger party size in data).</summary>
    public const int MaxRoster = 16;
    /// <summary>Item ids handed to a dungeon at a time (plan Decisions: estimate, far more than one run makes).</summary>
    public const int DefaultIdRangeSize = 100_000;
    public const int MaxIdRangeSize = 1_000_000_000;
    /// <summary>A dungeon asks for its next range once this share (percent) of its last one is left (plan: estimate).</summary>
    public const int DefaultIdRefillPercent = 10;
    public const int MaxIdRefillPercent = 90;

    /// <summary>The first port of the dungeon range (inclusive).</summary>
    public int FirstPort { get; init; } = DefaultFirstPort;

    /// <summary>The last port of the dungeon range (inclusive).</summary>
    public int LastPort { get; init; } = DefaultLastPort;

    /// <summary>Live instances at once (starting, ready, running, ended, or failed and not yet confirmed gone); at most one per port.</summary>
    public int MaxInstances { get; init; } = DefaultMaxInstances;

    /// <summary>Ticks a starting instance has to report ready before it counts as failed.</summary>
    public int StartTimeoutTicks { get; init; } = DefaultStartTimeoutTicks;

    /// <summary>Ticks a join token stays valid after it is issued.</summary>
    public int TokenExpiryTicks { get; init; } = DefaultTokenExpiryTicks;

    /// <summary>Ticks an instance that announced its shutdown has to be confirmed gone before it counts as failed.</summary>
    public int ExitTimeoutTicks { get; init; } = DefaultExitTimeoutTicks;

    /// <summary>Ticks a town join waits for a dungeon's token or release (<see cref="Town.TownJoins.RouteWaitTicks"/>).</summary>
    public int RouteWaitTicks { get; init; } = DefaultRouteWaitTicks;

    /// <summary>Ticks a dungeon whose link dropped keeps its run and tries to link again before it saves everyone and exits.</summary>
    public int RelinkTicks { get; init; } = DefaultRelinkTicks;

    /// <summary>Ticks between a dungeon's relink attempts.</summary>
    public int RelinkRetryTicks { get; init; } = DefaultRelinkRetryTicks;

    /// <summary>Ticks between the town's pings to each linked dungeon past its start (at most <see cref="MaxTicks"/> / <see cref="MinSilencePings"/>).</summary>
    public int LinkPingTicks { get; init; } = DefaultLinkPingTicks;

    /// <summary>
    /// Ticks a linked dungeon past its start may send nothing before it fails as not answering (<see cref="InstanceFailure.NotAnswering"/>);
    /// sanitized to at least <see cref="MinSilencePings"/> times <see cref="LinkPingTicks"/>.
    /// </summary>
    public int LinkSilenceTicks { get; init; } = DefaultLinkSilenceTicks;

    /// <summary>
    /// Ticks a restarted town waits for an adopted instance to relink: the dungeon's own relink window, then the exit timeout for the
    /// saves it makes once it gives up. After it the town stops the process and waits for it to be gone.
    /// </summary>
    public int AdoptedRelinkWaitTicks => RelinkTicks + ExitTimeoutTicks;

    /// <summary>Item ids the town hands a dungeon in one range.</summary>
    public int IdRangeSize { get; init; } = DefaultIdRangeSize;

    /// <summary>The share (percent) of its last range a dungeon has left when it asks for the next one.</summary>
    public int IdRefillPercent { get; init; } = DefaultIdRefillPercent;

    /// <summary>Ids left at which a dungeon whose last range held <paramref name="lastRange"/> ids asks for the next (at least 1).</summary>
    public long RefillAt(long lastRange) => Math.Max(1, lastRange * IdRefillPercent / 100);

    public InstanceLimits Sanitized()
    {
        var rangeOk = FirstPort is >= 1 and <= 65535 && LastPort is >= 1 and <= 65535 && FirstPort <= LastPort;
        var first = rangeOk ? FirstPort : DefaultFirstPort;
        var last = rangeOk ? LastPort : DefaultLastPort;
        var ping = Clamp(LinkPingTicks, DefaultLinkPingTicks, MaxTicks / MinSilencePings);
        return new()
        {
            FirstPort = first,
            LastPort = last,
            MaxInstances = Math.Min(Clamp(MaxInstances, DefaultMaxInstances, MaxMaxInstances), last - first + 1),
            StartTimeoutTicks = Clamp(StartTimeoutTicks, DefaultStartTimeoutTicks, MaxTicks),
            TokenExpiryTicks = Clamp(TokenExpiryTicks, DefaultTokenExpiryTicks, MaxTicks),
            ExitTimeoutTicks = Clamp(ExitTimeoutTicks, DefaultExitTimeoutTicks, MaxTicks),
            RouteWaitTicks = Clamp(RouteWaitTicks, DefaultRouteWaitTicks, MaxTicks),
            RelinkTicks = Clamp(RelinkTicks, DefaultRelinkTicks, MaxTicks),
            RelinkRetryTicks = Clamp(RelinkRetryTicks, DefaultRelinkRetryTicks, MaxTicks),
            LinkPingTicks = ping,
            LinkSilenceTicks = Math.Max(Clamp(LinkSilenceTicks, DefaultLinkSilenceTicks, MaxTicks), MinSilencePings * ping),
            IdRangeSize = Clamp(IdRangeSize, DefaultIdRangeSize, MaxIdRangeSize),
            IdRefillPercent = Clamp(IdRefillPercent, DefaultIdRefillPercent, MaxIdRefillPercent),
        };
    }

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
