using Ashgate.Online.Presence;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// Town presence numbers as a text resource (<c>config/town_presence.tres</c>), read by the town server and the client alike.
/// Mirrors <see cref="PresenceTuning"/>, which holds the meaning of each value and the validation.
/// </summary>
public partial class TownPresenceData : Resource
{
    public const string Path = "res://config/town_presence.tres";

    private static readonly PresenceTuning Defaults = new();

    // Kept for the session, so the loaded file is never owned by its C# wrapper alone: collected, its finalizer frees the
    // resource on the GC's thread, which crashed a town server (see SceneCache).
    private static TownPresenceData? _kept;

    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int SnapshotIntervalTicks { get; set; } = Defaults.SnapshotIntervalTicks;
    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int InterpolationDelayTicks { get; set; } = Defaults.InterpolationDelayTicks;
    [Export(PropertyHint.Range, "1,500,1,suffix:m")] public float ViewRange { get; set; } = Defaults.ViewRange;
    [Export(PropertyHint.Range, "0,50,0.5,suffix:m")] public float ViewRangeSlack { get; set; } = Defaults.ViewRangeSlack;
    [Export(PropertyHint.Range, "1,40,1")] public int MaxShownPlayers { get; set; } = Defaults.MaxShownPlayers;
    [Export(PropertyHint.Range, "0.5,100,0.5,suffix:m/s")] public float GroundSpeedCap { get; set; } = Defaults.GroundSpeedCap;
    [Export(PropertyHint.Range, "0.5,100,0.5,suffix:m/s")] public float DodgeSpeedCap { get; set; } = Defaults.DodgeSpeedCap;
    [Export(PropertyHint.Range, "0.5,100,0.5,suffix:m/s")] public float AirSpeedCap { get; set; } = Defaults.AirSpeedCap;
    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int LandingCarryTicks { get; set; } = Defaults.LandingCarryTicks;
    [Export(PropertyHint.Range, "0.5,100,0.5,suffix:m/s")] public float VerticalSpeedCap { get; set; } = Defaults.VerticalSpeedCap;
    [Export(PropertyHint.Range, "1,4,0.05")] public float SpeedSlack { get; set; } = Defaults.SpeedSlack;
    [Export(PropertyHint.Range, "0,2,0.01,suffix:m")] public float SlackDistance { get; set; } = Defaults.SlackDistance;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int MaxGapTicks { get; set; } = Defaults.MaxGapTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int ArrivalJitterTicks { get; set; } = Defaults.ArrivalJitterTicks;
    [Export(PropertyHint.Range, "1,2,0.01")] public float BudgetRefillRate { get; set; } = Defaults.BudgetRefillRate;
    [Export(PropertyHint.Range, "0,0.5,0.01")] public float TimelineEase { get; set; } = Defaults.TimelineEase;
    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int ClampLogIntervalTicks { get; set; } = Defaults.ClampLogIntervalTicks;

    public PresenceTuning ToTuning() => new()
    {
        SnapshotIntervalTicks = SnapshotIntervalTicks,
        InterpolationDelayTicks = InterpolationDelayTicks,
        ViewRange = ViewRange,
        ViewRangeSlack = ViewRangeSlack,
        MaxShownPlayers = MaxShownPlayers,
        GroundSpeedCap = GroundSpeedCap,
        DodgeSpeedCap = DodgeSpeedCap,
        AirSpeedCap = AirSpeedCap,
        LandingCarryTicks = LandingCarryTicks,
        VerticalSpeedCap = VerticalSpeedCap,
        SpeedSlack = SpeedSlack,
        SlackDistance = SlackDistance,
        MaxGapTicks = MaxGapTicks,
        ArrivalJitterTicks = ArrivalJitterTicks,
        BudgetRefillRate = BudgetRefillRate,
        TimelineEase = TimelineEase,
        ClampLogIntervalTicks = ClampLogIntervalTicks,
    };

    /// <summary>
    /// The tuning from <see cref="Path"/>, sanitized, each problem logged with <paramref name="tag"/>; a missing file gives the
    /// defaults with a warning.
    /// </summary>
    public static PresenceTuning Load(string tag)
    {
        var data = ResourceLoader.Exists(Path) ? ResourceLoader.Load<TownPresenceData>(Path) : null;
        if (data is null) GD.PushWarning($"{tag} {Path} is missing; using the default town presence numbers");
        else _kept = data;
        var tuning = (data?.ToTuning() ?? new PresenceTuning()).Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"{tag} {Path}: {p}");
        return tuning;
    }
}
