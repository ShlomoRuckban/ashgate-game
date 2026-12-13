using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Targets;

/// <summary>
/// How long a launched target can stay up, from its <see cref="TargetTuning"/>.
/// After the launch and after each pop the target rises at most that pop's
/// rise and then falls from at most that pop's highest peak, so each of those
/// stretches is bounded; pops run out after <see cref="TargetTuning.PopCount"/>,
/// so the whole airtime is bounded without a hit counter. Hit-stop (frozen
/// ticks) is not counted here.
/// </summary>
public static class JuggleMath
{
    /// <summary>Seconds to rise <paramref name="rise"/> metres and stop (the launch speed's arc).</summary>
    public static double RiseSeconds(TargetTuning t, double rise) => rise > 0 ? Math.Sqrt(2 * rise / t.Gravity) : 0;

    /// <summary>Seconds to fall <paramref name="height"/> metres from rest, with the fall speed capped at <see cref="TargetTuning.MaxFallSpeed"/>.</summary>
    public static double FallSeconds(TargetTuning t, double height)
    {
        if (height <= 0) return 0;
        var capTime = t.MaxFallSpeed / t.Gravity;
        var capDistance = t.MaxFallSpeed * capTime / 2;
        return height <= capDistance ? Math.Sqrt(2 * height / t.Gravity) : capTime + (height - capDistance) / t.MaxFallSpeed;
    }

    /// <summary>
    /// How high a launch with <paramref name="heightFactor"/> (an attack's <see cref="AttackSpec.LaunchHeightFactor"/>, kept inside its
    /// limits) peaks above its floor, metres: the launch height times the factor and <paramref name="scale"/> (a killing blow's),
    /// at most <see cref="TargetTuning.MaxLaunchHeight"/>.
    /// </summary>
    public static float LaunchPeakHeight(TargetTuning t, float heightFactor = 1f, float scale = 1f) =>
        MathF.Min(t.LaunchHeight * AttackSpec.ClampLaunchHeightFactor(heightFactor) * scale, TargetTuning.MaxLaunchHeight);

    /// <summary>Airtime of a launch from the floor with no further hits, in seconds.</summary>
    public static double LaunchAirtimeSeconds(TargetTuning t, float heightFactor = 1f)
    {
        var height = LaunchPeakHeight(t, heightFactor);
        return RiseSeconds(t, height) + FallSeconds(t, height);
    }

    /// <summary>
    /// Highest pop <paramref name="index"/> (0-based) can peak above the launch floor, metres: each
    /// pop peaks at least <see cref="TargetTuning.PopPeakDrop"/> below the launch or pop before it,
    /// and a hit that wouldn't lift the target isn't a pop and leaves its motion alone.
    /// </summary>
    public static double PopPeakHeight(TargetTuning t, int index, float heightFactor = 1f) =>
        Math.Max(0, LaunchPeakHeight(t, heightFactor) - (index + 1) * (double)t.PopPeakDrop);

    /// <summary>Longest airtime pop <paramref name="index"/> can leave: its rise, then a fall from its highest peak.</summary>
    public static double PopAirtimeSeconds(TargetTuning t, int index, float heightFactor = 1f)
    {
        var peak = PopPeakHeight(t, index, heightFactor);
        return peak > 0 ? RiseSeconds(t, Math.Min(t.PopRise(index), peak)) + FallSeconds(t, peak) : 0;
    }

    /// <summary>
    /// Most ticks of the target's own clock from a launch to landing, whatever
    /// basic hits land in between: the launch's airtime plus each pop's, each
    /// rounded up to whole ticks plus one tick of slack. <paramref name="heightFactor"/> is the launching attack's.
    /// </summary>
    public static int AirtimeBoundTicks(TargetTuning t, double tickSeconds = TargetStateMachine.DefaultTickSeconds, float heightFactor = 1f)
    {
        int Ticks(double seconds) => (int)Math.Ceiling(seconds / tickSeconds - 1e-9) + 1;
        var total = Ticks(LaunchAirtimeSeconds(t, heightFactor));
        for (var i = 0; i < t.PopCount; i++) total += Ticks(PopAirtimeSeconds(t, i, heightFactor));
        return total;
    }
}
