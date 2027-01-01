using Ashgate.Online.Motion;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The dungeon's movement limits and tick mapping as a text resource (<c>config/dungeon_motion.tres</c>), read by the dungeon server
/// and the client alike. Mirrors <see cref="MotionTuning"/>, which holds the meaning of each value and the validation.
/// </summary>
public partial class DungeonMotionData : Resource
{
    public const string Path = "res://config/dungeon_motion.tres";

    private static readonly MotionTuning Defaults = new();

    // Kept for the session, as TownPresenceData's: a collected wrapper's finalizer would free the resource on the GC's thread.
    private static DungeonMotionData? _kept;

    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int ViewLagCapTicks { get; set; } = Defaults.ViewLagCapTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int OwnTickToleranceTicks { get; set; } = Defaults.OwnTickToleranceTicks;
    [Export(PropertyHint.Range, "0,100,1")] public int RedundantInputFrames { get; set; } = Defaults.RedundantInputFrames;
    [Export(PropertyHint.Range, "0,100,0.01")] public float ClockSmoothing { get; set; } = Defaults.ClockSmoothing;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int ClockSnapTicks { get; set; } = Defaults.ClockSnapTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int ClockSlewIntervalTicks { get; set; } = Defaults.ClockSlewIntervalTicks;
    [Export(PropertyHint.Range, "0,100,0.01")] public float ClockRateLimit { get; set; } = Defaults.ClockRateLimit;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int ClockBankTicks { get; set; } = Defaults.ClockBankTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int StallRecoveryTicks { get; set; } = Defaults.StallRecoveryTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int ServerCatchUpTicks { get; set; } = Defaults.ServerCatchUpTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int FirstReportTicks { get; set; } = Defaults.FirstReportTicks;
    [Export(PropertyHint.Range, "0,100,0.01")] public float WalkSpeedCap { get; set; } = Defaults.WalkSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float SprintSpeedCap { get; set; } = Defaults.SprintSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float AirSpeedCap { get; set; } = Defaults.AirSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float DodgeSpeedCap { get; set; } = Defaults.DodgeSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float AttackSpeedCap { get; set; } = Defaults.AttackSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float ChargeRunSpeedCap { get; set; } = Defaults.ChargeRunSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float LaunchSpeedCap { get; set; } = Defaults.LaunchSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float HoverSpeedCap { get; set; } = Defaults.HoverSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float KnockbackSpeedCap { get; set; } = Defaults.KnockbackSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float OtherSpeedCap { get; set; } = Defaults.OtherSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float VerticalSpeedCap { get; set; } = Defaults.VerticalSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float UpwardSpeedCap { get; set; } = Defaults.UpwardSpeedCap;
    [Export(PropertyHint.Range, "0,100,0.01")] public float CapFallRate { get; set; } = Defaults.CapFallRate;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int MaxAirCarryTicks { get; set; } = Defaults.MaxAirCarryTicks;
    [Export(PropertyHint.Range, "0,100,0.01")] public float SpeedSlack { get; set; } = Defaults.SpeedSlack;
    [Export(PropertyHint.Range, "0,100,0.01")] public float SlackDistance { get; set; } = Defaults.SlackDistance;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int LandingCarryTicks { get; set; } = Defaults.LandingCarryTicks;
    [Export(PropertyHint.Range, "0,100,0.01")] public float TeleportDistance { get; set; } = Defaults.TeleportDistance;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int DodgeSlackTicks { get; set; } = Defaults.DodgeSlackTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int MinAttackSpacingTicks { get; set; } = Defaults.MinAttackSpacingTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int AttackSlackTicks { get; set; } = Defaults.AttackSlackTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int ForcedAckLimitTicks { get; set; } = Defaults.ForcedAckLimitTicks;
    [Export(PropertyHint.Range, "0,100,1")] public int ForcedResendCap { get; set; } = Defaults.ForcedResendCap;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int MinOneWayDelayTicks { get; set; } = Defaults.MinOneWayDelayTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int HistoryTicks { get; set; } = Defaults.HistoryTicks;
    [Export(PropertyHint.Range, "0,6000,1,suffix:ticks")] public int LogIntervalTicks { get; set; } = Defaults.LogIntervalTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int PingIntervalTicks { get; set; } = Defaults.PingIntervalTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int SyncPingIntervalTicks { get; set; } = Defaults.SyncPingIntervalTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int SyncSpanTicks { get; set; } = Defaults.SyncSpanTicks;
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int SyncToleranceTicks { get; set; } = Defaults.SyncToleranceTicks;
    [Export(PropertyHint.Range, "1,6000,1,suffix:ticks")] public int SyncTimeoutTicks { get; set; } = Defaults.SyncTimeoutTicks;
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int HitstunJitterTicks { get; set; } = Defaults.HitstunJitterTicks;
    [Export(PropertyHint.Range, "0,10,0.01,suffix:m")] public float FloorToleranceM { get; set; } = Defaults.FloorToleranceM;
    [Export(PropertyHint.Range, "0,10,0.01,suffix:m")] public float OnFloorToleranceM { get; set; } = Defaults.OnFloorToleranceM;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int AirOnFloorTicks { get; set; } = Defaults.AirOnFloorTicks;
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int FallSlackTicks { get; set; } = Defaults.FallSlackTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int DodgeHitStopTicks { get; set; } = Defaults.DodgeHitStopTicks;
    [Export(PropertyHint.Range, "0,10,0.01,suffix:m")] public float ClimbToleranceM { get; set; } = Defaults.ClimbToleranceM;
    [Export(PropertyHint.Range, "0,10,0.01")] public float MaxFloorSlope { get; set; } = Defaults.MaxFloorSlope;
    [Export(PropertyHint.Range, "0,100,1")] public int AirHangStarts { get; set; } = Defaults.AirHangStarts;
    [Export(PropertyHint.Range, "1,1000,0.1,suffix:m")] public float FloorProbeDepthM { get; set; } = Defaults.FloorProbeDepthM;

    public MotionTuning ToTuning() => new()
    {
        ViewLagCapTicks = ViewLagCapTicks,
        OwnTickToleranceTicks = OwnTickToleranceTicks,
        RedundantInputFrames = RedundantInputFrames,
        ClockSmoothing = ClockSmoothing,
        ClockSnapTicks = ClockSnapTicks,
        ClockSlewIntervalTicks = ClockSlewIntervalTicks,
        ClockRateLimit = ClockRateLimit,
        ClockBankTicks = ClockBankTicks,
        StallRecoveryTicks = StallRecoveryTicks,
        ServerCatchUpTicks = ServerCatchUpTicks,
        FirstReportTicks = FirstReportTicks,
        WalkSpeedCap = WalkSpeedCap,
        SprintSpeedCap = SprintSpeedCap,
        AirSpeedCap = AirSpeedCap,
        DodgeSpeedCap = DodgeSpeedCap,
        AttackSpeedCap = AttackSpeedCap,
        ChargeRunSpeedCap = ChargeRunSpeedCap,
        LaunchSpeedCap = LaunchSpeedCap,
        HoverSpeedCap = HoverSpeedCap,
        KnockbackSpeedCap = KnockbackSpeedCap,
        OtherSpeedCap = OtherSpeedCap,
        VerticalSpeedCap = VerticalSpeedCap,
        UpwardSpeedCap = UpwardSpeedCap,
        CapFallRate = CapFallRate,
        MaxAirCarryTicks = MaxAirCarryTicks,
        SpeedSlack = SpeedSlack,
        SlackDistance = SlackDistance,
        LandingCarryTicks = LandingCarryTicks,
        TeleportDistance = TeleportDistance,
        DodgeSlackTicks = DodgeSlackTicks,
        MinAttackSpacingTicks = MinAttackSpacingTicks,
        AttackSlackTicks = AttackSlackTicks,
        ForcedAckLimitTicks = ForcedAckLimitTicks,
        ForcedResendCap = ForcedResendCap,
        MinOneWayDelayTicks = MinOneWayDelayTicks,
        HistoryTicks = HistoryTicks,
        LogIntervalTicks = LogIntervalTicks,
        PingIntervalTicks = PingIntervalTicks,
        SyncPingIntervalTicks = SyncPingIntervalTicks,
        SyncSpanTicks = SyncSpanTicks,
        SyncToleranceTicks = SyncToleranceTicks,
        SyncTimeoutTicks = SyncTimeoutTicks,
        HitstunJitterTicks = HitstunJitterTicks,
        FloorToleranceM = FloorToleranceM,
        OnFloorToleranceM = OnFloorToleranceM,
        AirOnFloorTicks = AirOnFloorTicks,
        FallSlackTicks = FallSlackTicks,
        DodgeHitStopTicks = DodgeHitStopTicks,
        ClimbToleranceM = ClimbToleranceM,
        MaxFloorSlope = MaxFloorSlope,
        AirHangStarts = AirHangStarts,
        FloorProbeDepthM = FloorProbeDepthM,
    };

    /// <summary>
    /// The tuning from <see cref="Path"/>, sanitized, each problem logged with <paramref name="tag"/>; a missing file gives the
    /// defaults with a warning.
    /// </summary>
    public static MotionTuning Load(string tag)
    {
        var data = ResourceLoader.Exists(Path) ? ResourceLoader.Load<DungeonMotionData>(Path) : null;
        if (data is null) GD.PushWarning($"{tag} {Path} is missing; using the default dungeon motion numbers");
        else _kept = data;
        var tuning = (data?.ToTuning() ?? new MotionTuning()).Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"{tag} {Path}: {p}");
        return tuning;
    }
}
