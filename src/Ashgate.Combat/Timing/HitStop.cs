namespace Ashgate.Combat.Timing;

/// <summary>
/// One character's hit-stop, kept as "frozen through world tick <see cref="Until"/>".
/// A hit resolved on world tick W with N hit-stop ticks freezes the character
/// on world ticks W + 1 to W + N. Overlapping hit-stops take the longest
/// remaining one, never the sum (ADR 0004), whatever their source (dealt or taken).
/// </summary>
public sealed class HitStop
{
    /// <summary>The last frozen world tick (<see cref="long.MinValue"/> when none was ever started).</summary>
    public long Until { get; private set; } = long.MinValue;

    /// <summary>Freezes for the <paramref name="ticks"/> world ticks after <paramref name="hitTick"/>, unless a longer freeze is already running.</summary>
    public void Start(long hitTick, int ticks)
    {
        if (ticks <= 0) return;
        Until = Math.Max(Until, hitTick + ticks);
    }

    /// <summary>Whether the character is frozen on world tick <paramref name="worldTick"/>.</summary>
    public bool Holds(long worldTick) => worldTick <= Until;

    /// <summary>Frozen world ticks still to come after <paramref name="worldTick"/>.</summary>
    public long TicksLeftAfter(long worldTick) => Until == long.MinValue ? 0 : Math.Max(0, Until - worldTick);

    /// <summary>Ends any freeze now (teleports, respawns).</summary>
    public void Clear() => Until = long.MinValue;
}
