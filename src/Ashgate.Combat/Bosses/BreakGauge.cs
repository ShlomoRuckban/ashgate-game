using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Bosses;

/// <summary>
/// A boss's break gauge. Landed hits lower it (<see cref="TakeBreak"/>); at 0 it is broken for
/// <see cref="BrokenTicks"/> steps of the boss's clock, and it stays broken after that until the body is
/// <see cref="TargetState.Standing"/> again, when it refills to full (<see cref="Step"/>).
/// </summary>
public sealed class BreakGauge
{
    /// <param name="max">The full gauge; at least 1.</param>
    /// <param name="brokenTicks">How long it stays broken; at least 1.</param>
    public BreakGauge(int max, int brokenTicks)
    {
        Max = Math.Max(1, max);
        BrokenTicks = Math.Max(1, brokenTicks);
        Current = Max;
    }

    public int Max { get; }

    public int BrokenTicks { get; }

    public int Current { get; private set; }

    /// <summary>Broken: from the tick it emptied until it refills.</summary>
    public bool IsBroken { get; private set; }

    /// <summary>Broken-time steps left (0 once the time is over, even while it waits for the body to stand).</summary>
    public int BrokenTicksLeft { get; private set; }

    /// <summary>Broken and its broken time still running.</summary>
    public bool BrokenTimeRunning => IsBroken && BrokenTicksLeft > 0;

    /// <summary>Lowers the gauge by <paramref name="amount"/> (never below 0) unless it is broken; returns true when this emptied it.</summary>
    public bool TakeBreak(int amount)
    {
        if (IsBroken || amount <= 0) return false;
        Current = Math.Max(0, Current - amount);
        if (Current > 0) return false;
        IsBroken = true;
        BrokenTicksLeft = BrokenTicks;
        return true;
    }

    /// <summary>
    /// One step of the boss's clock with its body in <paramref name="body"/>: counts the broken time down, and once it
    /// is over and the body is standing, refills to full. Returns true on the step it refilled.
    /// </summary>
    public bool Step(TargetState body)
    {
        if (!IsBroken) return false;
        if (BrokenTicksLeft > 0) BrokenTicksLeft--;
        if (BrokenTicksLeft > 0 || body != TargetState.Standing) return false;
        IsBroken = false;
        Current = Max;
        return true;
    }
}
