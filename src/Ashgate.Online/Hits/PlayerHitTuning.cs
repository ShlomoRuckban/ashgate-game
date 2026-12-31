namespace Ashgate.Online.Hits;

/// <summary>
/// The dungeon server's numbers for enemy hits held for players (plan M8.6e), engine-free; part 2 loads them from data. The hold's
/// length is <see cref="Motion.MotionTuning.ViewLagCapTicks"/> (the one view-lag number). <see cref="Sanitized"/> puts a value out of
/// range back at its default, with one line per fix.
/// </summary>
public sealed record PlayerHitTuning
{
    /// <summary>The most hits one player may have held; a hit past it resolves at once (estimate: a crowded room's swings and bolts in one hold).</summary>
    public int MaxHeldHits { get; init; } = 64;

    /// <summary>
    /// The own and view tick pairs kept per player from its reports, which place a held hit on its own timeline: two seconds of
    /// reports, well past the hold.
    /// </summary>
    public int LagSamples { get; init; } = 120;

    /// <summary>Input frames kept per player for the guard's facing (its camera yaw at the hit's own tick): as many as the samples.</summary>
    public int FramesKept { get; init; } = 120;

    public PlayerHitTuning Sanitized(out List<string> problems)
    {
        var d = new PlayerHitTuning();
        var found = new List<string>();

        int Count(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var result = new PlayerHitTuning
        {
            MaxHeldHits = Count(MaxHeldHits, 1, 4096, d.MaxHeldHits, nameof(MaxHeldHits)),
            LagSamples = Count(LagSamples, 1, 6000, d.LagSamples, nameof(LagSamples)),
            FramesKept = Count(FramesKept, 1, 6000, d.FramesKept, nameof(FramesKept)),
        };
        problems = found;
        return result;
    }
}
