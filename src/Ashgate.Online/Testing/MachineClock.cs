using System.Diagnostics;

namespace Ashgate.Online.Testing;

/// <summary>
/// Test measurements only: a monotonic clock every process on the PC reads alike (the performance counter on Windows,
/// <c>CLOCK_MONOTONIC</c> on Linux), so a bot's send and a server's receipt can be compared. Godot's own ticks count from each
/// process's start. Never for gameplay or network timing, which count ticks.
/// </summary>
public static class MachineClock
{
    public static long NowUs() => (long)(Stopwatch.GetTimestamp() * (1_000_000.0 / Stopwatch.Frequency));
}
