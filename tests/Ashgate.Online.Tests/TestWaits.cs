namespace Ashgate.Online.Tests;

/// <summary>The wall-clock cap on the tests' waits for work on other threads (store calls, held writes released).</summary>
public static class TestWaits
{
    /// <summary>
    /// A wait ends as soon as its condition holds; this only ends one that never would. 5 s ran out on CI: three waits that take
    /// milliseconds here (40 to 296 ms under load) each timed out at 5 s within 2 s of each other in one run, likely a stall of
    /// the whole test process or thread-pool starvation by the tests themselves (not measured). 15 s (3 times that) is an
    /// estimate, kept low so a broken shared wait can't push the unit job toward CI's timeout.
    /// </summary>
    public const int DeadlineMs = 15_000;
}
