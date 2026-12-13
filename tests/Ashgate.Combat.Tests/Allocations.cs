namespace Ashgate.Combat.Tests;

/// <summary>Measures what a call allocates on this thread, steady state.</summary>
internal static class Allocations
{
    /// <summary>
    /// Bytes <paramref name="action"/> allocates over <paramref name="calls"/> calls on the current thread, the fewest of
    /// <paramref name="rounds"/> rounds after a warm-up. The runtime's own one-off work (tiered JIT promoting a method after
    /// its first calls) can land in one round; code that allocates per call allocates in every round.
    /// </summary>
    public static long PerRun(Action action, int calls = 1000, int rounds = 5, int warmUp = 2000)
    {
        for (var i = 0; i < warmUp; i++) action();
        var fewest = long.MaxValue;
        for (var r = 0; r < rounds && fewest > 0; r++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < calls; i++) action();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return fewest;
    }
}
