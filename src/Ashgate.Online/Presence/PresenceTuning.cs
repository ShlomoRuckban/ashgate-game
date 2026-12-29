using Ashgate.Online.Protocol;

namespace Ashgate.Online.Presence;

/// <summary>
/// Town presence numbers (data, <c>config/town_presence.tres</c>; ticks are 60 per second, speeds in m/s, distances in metres).
/// Both sides read the same file: the server its caps, range and snapshot rate, the client its interpolation delay.
/// <see cref="Sanitized"/> puts a value out of range back at its default, with one line per fix.
/// </summary>
public sealed record PresenceTuning
{
    /// <summary>Server ticks between two snapshots: 3 is 20 a second (working assumption 3, estimate).</summary>
    public int SnapshotIntervalTicks { get; init; } = 3;

    /// <summary>How far behind the newest snapshot a client shows the others: 6 ticks, 100 ms (working assumption 3, estimate).</summary>
    public int InterpolationDelayTicks { get; init; } = 6;

    /// <summary>Players within this distance of a client are in its snapshots (estimate: the whole placeholder town square).</summary>
    public float ViewRange { get; init; } = 50f;

    /// <summary>A shown player is hidden only past <see cref="ViewRange"/> plus this, so one walking on the edge doesn't blink.</summary>
    public float ViewRangeSlack { get; init; } = 5f;

    /// <summary>The most players one snapshot shows (the nearest ones), at most <see cref="TownSnapshotMessage.MaxPlayers"/>.</summary>
    public int MaxShownPlayers { get; init; } = 32;

    /// <summary>Horizontal speed cap on the ground (idle, moving, landing, other): the holstered sprint's 12 m/s.</summary>
    public float GroundSpeedCap { get; init; } = 12f;

    /// <summary>Horizontal speed cap while dodging: <c>config/dodge.tres</c>'s 4 m in 12 ticks.</summary>
    public float DodgeSpeedCap { get; init; } = 20f;

    /// <summary>Horizontal speed cap in the air: a sprint jump carries at most the sprint's 12 m/s.</summary>
    public float AirSpeedCap { get; init; } = 12f;

    /// <summary>
    /// Server ticks, counting the landing's own, during which a dodge carried off a ledge still holds moves to the dodge's cap: the
    /// ground brakes the dodge's 20 m/s below the ground cap's slack in about 5 ticks (estimate from the motor's numbers).
    /// </summary>
    public int LandingCarryTicks { get; init; } = 10;

    /// <summary>Vertical speed cap in any state: the 30 m/s fall cap (a jump starts at about 8.5 m/s).</summary>
    public float VerticalSpeedCap { get; init; } = 30f;

    /// <summary>The caps are multiplied by this before a report is judged (estimate).</summary>
    public float SpeedSlack { get; init; } = 1.25f;

    /// <summary>
    /// Metres a player may move beyond its capped distance (float rounding, a slide off a wall): one bank per player, spent by
    /// reports and refilled over a second, so it adds at most this many metres a second however many reports are sent.
    /// </summary>
    public float SlackDistance { get; init; } = 0.05f;

    /// <summary>
    /// The most server ticks of movement a player can have unclaimed (reports lost or late), and the ticks its first report
    /// is judged over; more would let a player bank a teleport.
    /// </summary>
    public int MaxGapTicks { get; init; } = 30;

    /// <summary>
    /// The unclaimed ticks a player starts with after its first report, so reports arriving bunched aren't clamped; after
    /// that, the server's own ticks refill it.
    /// </summary>
    public int ArrivalJitterTicks { get; init; } = 15;

    /// <summary>
    /// Each server tick refills this many unclaimed ticks (1 to 2), a little over one, so the budget recovers after early
    /// reports, a server stall or a client clock running fast; a client stepping faster than the server gains at most this share.
    /// </summary>
    public float BudgetRefillRate { get; init; } = 1.05f;

    /// <summary>
    /// How much faster or slower than one tick per tick (0 to 0.5) the render tick may run to get back to the interpolation
    /// delay behind the newest snapshot, instead of jumping or holding.
    /// </summary>
    public float TimelineEase { get; init; } = 0.1f;

    /// <summary>At most one clamp line per player per this many ticks (1 s); the line counts the clamps since the last one.</summary>
    public int ClampLogIntervalTicks { get; init; } = 60;

    public PresenceTuning Sanitized(out List<string> problems)
    {
        var d = new PresenceTuning();
        var found = new List<string>();

        int Ticks(int value, int fallback, int max, string name)
        {
            if (value >= 1 && value <= max) return value;
            found.Add($"{name} {value} must be 1 to {max}; using {fallback}");
            return fallback;
        }

        float Positive(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value > 0) return value;
            found.Add($"{name} {value} must be above 0; using {fallback}");
            return fallback;
        }

        float NonNegative(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= 0) return value;
            found.Add($"{name} {value} must be 0 or more; using {fallback}");
            return fallback;
        }

        var slack = SpeedSlack;
        if (!float.IsFinite(slack) || slack < 1)
        {
            found.Add($"{nameof(SpeedSlack)} {slack} must be 1 or more; using {d.SpeedSlack}");
            slack = d.SpeedSlack;
        }
        float Between(float value, float min, float max, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var result = new PresenceTuning
        {
            SnapshotIntervalTicks = Ticks(SnapshotIntervalTicks, d.SnapshotIntervalTicks, 60, nameof(SnapshotIntervalTicks)),
            InterpolationDelayTicks = Ticks(InterpolationDelayTicks, d.InterpolationDelayTicks, 60, nameof(InterpolationDelayTicks)),
            ViewRange = Positive(ViewRange, d.ViewRange, nameof(ViewRange)),
            ViewRangeSlack = NonNegative(ViewRangeSlack, d.ViewRangeSlack, nameof(ViewRangeSlack)),
            MaxShownPlayers = Ticks(MaxShownPlayers, d.MaxShownPlayers, TownSnapshotMessage.MaxPlayers, nameof(MaxShownPlayers)),
            GroundSpeedCap = Positive(GroundSpeedCap, d.GroundSpeedCap, nameof(GroundSpeedCap)),
            DodgeSpeedCap = Positive(DodgeSpeedCap, d.DodgeSpeedCap, nameof(DodgeSpeedCap)),
            AirSpeedCap = Positive(AirSpeedCap, d.AirSpeedCap, nameof(AirSpeedCap)),
            LandingCarryTicks = Ticks(LandingCarryTicks, d.LandingCarryTicks, 60, nameof(LandingCarryTicks)),
            VerticalSpeedCap = Positive(VerticalSpeedCap, d.VerticalSpeedCap, nameof(VerticalSpeedCap)),
            SpeedSlack = slack,
            SlackDistance = NonNegative(SlackDistance, d.SlackDistance, nameof(SlackDistance)),
            MaxGapTicks = Ticks(MaxGapTicks, d.MaxGapTicks, 600, nameof(MaxGapTicks)),
            ArrivalJitterTicks = Ticks(ArrivalJitterTicks, d.ArrivalJitterTicks, 600, nameof(ArrivalJitterTicks)),
            BudgetRefillRate = Between(BudgetRefillRate, 1, 2, d.BudgetRefillRate, nameof(BudgetRefillRate)),
            TimelineEase = Between(TimelineEase, 0, 0.5f, d.TimelineEase, nameof(TimelineEase)),
            ClampLogIntervalTicks = Ticks(ClampLogIntervalTicks, d.ClampLogIntervalTicks, 60 * 60, nameof(ClampLogIntervalTicks)),
        };
        problems = found;
        return result;
    }

    /// <summary>The horizontal cap of a pose state, before the slack.</summary>
    public float HorizontalCap(PoseState state) => state switch
    {
        PoseState.Dodging => DodgeSpeedCap,
        PoseState.Airborne => AirSpeedCap,
        _ => GroundSpeedCap,
    };
}
