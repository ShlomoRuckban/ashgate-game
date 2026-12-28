using Ashgate.Online.Protocol;

namespace Ashgate.Online.Sessions;

/// <summary>How an Enter world attempt ended before the town loaded, for <see cref="JoinRetry.ShouldRetry"/>.</summary>
public enum JoinEnd
{
    /// <summary>The server couldn't be reached, or didn't answer the hello in time.</summary>
    CouldNotConnect,

    /// <summary>The server refused the hello (another protocol or data version).</summary>
    HelloRefused,

    /// <summary>The server said goodbye before or after the welcome, before the town loaded (<see cref="JoinRetry.ShouldRetry"/> reads the reason).</summary>
    Goodbye,

    /// <summary>The town refused the join (the refusal is read).</summary>
    JoinRefused,

    /// <summary>The town didn't answer the join in time.</summary>
    JoinTimedOut,

    /// <summary>The connection dropped without a goodbye or refusal.</summary>
    Lost,
}

/// <summary>
/// Which failed Enter world attempts the client tries again by itself, and when. Only outcomes that can pass on their own a
/// moment later are retried: a server not reachable, starting, stopping (a restart may follow), full or slow to check the
/// login. Never a refusal that says something about the account or character, never a version refusal, and never a
/// <see cref="DisconnectReason.ReplacedByNewerJoin"/> goodbye or a <see cref="JoinRefusal.Replaced"/> refusal: two clients
/// of one account retrying would take the character from each other for good.
/// </summary>
public static class JoinRetry
{
    /// <summary>Attempts per Enter world press, the first included (estimate).</summary>
    public const int MaxAttempts = 3;

    /// <summary>Seconds before the second and third attempts (estimate: long enough for a restart's item id start, short enough to wait through).</summary>
    public static readonly double[] DelaysSeconds = [1.0, 2.0];

    /// <summary>
    /// Whether attempt <paramref name="attempt"/> (1 for the first) that ended as <paramref name="end"/> is tried again, with
    /// at most <paramref name="maxAttempts"/> attempts. <paramref name="goodbye"/> is read for <see cref="JoinEnd.Goodbye"/>,
    /// <paramref name="refusal"/> for <see cref="JoinEnd.JoinRefused"/>.
    /// </summary>
    public static bool ShouldRetry(int attempt, JoinEnd end, DisconnectReason goodbye = DisconnectReason.Unknown, JoinRefusal refusal = JoinRefusal.None,
        int maxAttempts = MaxAttempts) =>
        attempt >= 1 && attempt < Math.Clamp(maxAttempts, 1, MaxAttempts) && IsTransient(end, goodbye, refusal);

    /// <summary>Seconds to wait before attempt <paramref name="attempt"/> + 1.</summary>
    public static double DelayAfter(int attempt) => DelaysSeconds[Math.Clamp(attempt - 1, 0, DelaysSeconds.Length - 1)];

    public static bool IsTransient(JoinEnd end, DisconnectReason goodbye, JoinRefusal refusal) => end switch
    {
        JoinEnd.CouldNotConnect => true,
        JoinEnd.Goodbye => goodbye is DisconnectReason.ServerShutdown or DisconnectReason.ServerFull or DisconnectReason.HandshakeTimeout,
        JoinEnd.JoinRefused => refusal is JoinRefusal.ServerStarting or JoinRefusal.ServerStopping or JoinRefusal.CheckUnavailable
            or JoinRefusal.CharacterUnavailable or JoinRefusal.InDungeon,
        // A timed-out join already waited its 30 s; a version refusal needs an update; a drop mid-join is left to the player.
        _ => false,
    };
}

/// <summary>
/// The time one Enter world press may take, its attempts and the waits between them included
/// (<see cref="Hosting.ClientConfig.EnterWorldBudgetMs"/>). Counted from frame deltas, never the wall clock.
/// </summary>
public sealed class JoinBudget
{
    /// <param name="milliseconds">The budget; not positive means it has run out at once.</param>
    public JoinBudget(int milliseconds) => TotalSeconds = Math.Max(0, milliseconds) / 1000.0;

    public double TotalSeconds { get; }

    /// <summary>Seconds counted so far.</summary>
    public double SpentSeconds { get; private set; }

    public bool RunOut => SpentSeconds >= TotalSeconds;

    /// <summary>Counts one frame's <paramref name="delta"/> (a negative or non-finite one counts as 0) and answers <see cref="RunOut"/>.</summary>
    public bool Advance(double delta)
    {
        if (double.IsFinite(delta) && delta > 0) SpentSeconds += delta;
        return RunOut;
    }
}
