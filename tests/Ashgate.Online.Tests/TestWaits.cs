namespace Ashgate.Online.Tests;

/// <summary>The wall-clock cap on the tests' waits for work on other threads (store calls, held writes released).</summary>
public static class TestWaits
{
    /// <summary>
    /// A wait ends as soon as its condition holds; this only ends one that never would. 5 s ran out on CI when a whole test
    /// process stalled: three waits that take milliseconds here each timed out at 5 s within 2 s of each other in one run.
    /// </summary>
    public const int DeadlineMs = 30_000;
}
