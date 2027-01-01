using Ashgate.Online.Protocol;

namespace Ashgate.Online.Motion;

/// <summary>
/// The numbers of players' movement in a dungeon (question 1, answer (B)): the one view-lag cap, the client's tick estimate,
/// the report limits and the forced-state rules. Ticks are 60 per second, speeds m/s, distances metres. Every default is an
/// estimate from the data named on it. <see cref="Sanitized"/> puts a value out of range back at its default, with one line per fix.
/// </summary>
public sealed record MotionTuning
{
    /// <summary>
    /// How far behind the server an own or view tick may be judged (plan Decisions, "One view-lag number"): the supported 100 ms
    /// round trip (6), the interpolation delay (6), one snapshot interval (3) and a jitter margin (2).
    /// </summary>
    public int ViewLagCapTicks { get; init; } = 17;

    /// <summary>How far the client's estimate of the server's tick may stray from it under the supported lag.</summary>
    public int OwnTickToleranceTicks { get; init; } = 2;

    /// <summary>Input frames each report repeats, so a lost unreliable report loses none (at most <see cref="PlayerReportMessage.MaxFrames"/>).</summary>
    public int RedundantInputFrames { get; init; } = 4;

    /// <summary>The share of a new ping sample the client's tick estimate takes (above 0, at most 1).</summary>
    public float ClockSmoothing { get; init; } = 0.1f;

    /// <summary>A ping sample further than this from the estimate replaces it outright (a stall or a server restart), instead of easing in.</summary>
    public int ClockSnapTicks { get; init; } = 6;

    /// <summary>
    /// The client's own tick moves 1 per local tick; at most once per this many local ticks it moves 2 or holds, to slew toward
    /// the estimate. It never goes back, and jumps forward only outside a dodge or an attack.
    /// </summary>
    public int ClockSlewIntervalTicks { get; init; } = 4;

    /// <summary>Own ticks a player gains per server tick (1 to 2): its own tick may run this much faster than the server's, no more.</summary>
    public float ClockRateLimit { get; init; } = 1.05f;

    /// <summary>
    /// The most own ticks a player can have banked, spent by its own ticks as sent: a report may move its own tick this far at once
    /// (reports held back by a stall arrive together), and a client clock running fast drains the bank by its excess until a report
    /// breaks the limit. It is the longest supported client stall: one longer than about this breaks <see cref="MotionLimit.OwnTickRate"/>
    /// once. It refills with the server's ticks and the ticks the server runs late (<see cref="DungeonMotion.ServerClock"/>), so a server
    /// hitch spends none of it. An own tick more than this plus <see cref="OwnTickToleranceTicks"/> ahead of the server and its late
    /// ticks (a clock set ahead) breaks <see cref="MotionLimit.OwnTickLead"/>.
    /// </summary>
    public int ClockBankTicks { get; init; } = 60;

    /// <summary>
    /// Server ticks, after a stall's held reports start to arrive, within which the server takes a current report from the player
    /// again (one whose own tick the view-lag cap didn't clamp): the stall scenarios' bound.
    /// </summary>
    public int StallRecoveryTicks { get; init; } = 10;

    /// <summary>
    /// The most ticks the dungeon runs back to back after a hitch (the engine's physics steps per frame): a hitch up to this long is
    /// caught up, and the time past it is dropped, those ticks counted as lost (<see cref="HitchMeter"/>).
    /// </summary>
    public int ServerCatchUpTicks { get; init; } = 120;

    /// <summary>
    /// The most own ticks a player's first report after a forced state or getting back up is judged over (the town's first report has 30). The first
    /// report after a join is judged over the server ticks since the join, at least this and at most <see cref="ClockBankTicks"/>, at the
    /// sprint's cap or back-to-back dodges' speed, whichever is faster, with the teleport distance raised to what that allows.
    /// </summary>
    public int FirstReportTicks { get; init; } = 30;

    /// <summary>Walking or running on the ground: <c>MovementTuning.RunSpeed</c>.</summary>
    public float WalkSpeedCap { get; init; } = 6f;

    /// <summary><c>MovementTuning.SprintSpeed</c>.</summary>
    public float SprintSpeedCap { get; init; } = 12f;

    /// <summary>A jump carries at most the sprint.</summary>
    public float AirSpeedCap { get; init; } = 12f;

    /// <summary><c>config/dodge.tres</c>: 4 m in 12 ticks.</summary>
    public float DodgeSpeedCap { get; init; } = 20f;

    /// <summary>The longest lunge: Lunge's 3 m plus a 1 m modifier in its 12 active ticks.</summary>
    public float AttackSpeedCap { get; init; } = 20f;

    /// <summary>The shield charge's run: 5 m in 19 ticks.</summary>
    public float ChargeRunSpeedCap { get; init; } = 16f;

    /// <summary>The launcher's rise carries at most the sprint sideways.</summary>
    public float LaunchSpeedCap { get; init; } = 12f;

    /// <summary>A hovering skill moves at most at a run.</summary>
    public float HoverSpeedCap { get; init; } = 6f;

    /// <summary>
    /// The longest knockback: 1.4 m in 10 ticks (the boss, the mid-boss). Unused until M8.6e sends hit events: a knockback
    /// state is held to the walk cap until then.
    /// </summary>
    public float KnockbackSpeedCap { get; init; } = 10f;

    /// <summary>Knocked down, getting up or dead: the boss's knockdown push is 1.5 m in 12 ticks (7.5 m/s).</summary>
    public float OtherSpeedCap { get; init; } = 8f;

    /// <summary>Downward speed in any state: the 30 m/s fall cap.</summary>
    public float VerticalSpeedCap { get; init; } = 30f;

    /// <summary>Upward speed in any state: a full jump's take-off, <c>MoveMath.JumpSpeed</c> of gravity 28 and 1.3 m (8.5 m/s).</summary>
    public float UpwardSpeedCap { get; init; } = 9f;

    /// <summary>
    /// How fast a cap falls when the motor state changes to a slower one (m/s²): the ground's slower rate,
    /// <c>MovementTuning.GroundAcceleration</c> (drawing the weapon mid-sprint eases 12 to 6 m/s at it).
    /// </summary>
    public float CapFallRate { get; init; } = 45f;

    /// <summary>Own ticks a fast move carried into the air keeps its speed after the first take-off: a full jump's 33 with room for a drop.</summary>
    public int MaxAirCarryTicks { get; init; } = 60;

    /// <summary>The caps are multiplied by this before a report is judged.</summary>
    public float SpeedSlack { get; init; } = 1.25f;

    /// <summary>Metres a player may move past its capped distance (float rounding, a slide off a wall), refilled over a second.</summary>
    public float SlackDistance { get; init; } = 0.05f;

    /// <summary>
    /// Own ticks, counting the landing's, during which a fast move carried into the air (a dodge or a charge off a ledge) still
    /// holds its speed on the ground, and a jump in them carries it on: the ground brakes it in about 5 ticks.
    /// </summary>
    public int LandingCarryTicks { get; init; } = 10;

    /// <summary>No one report may move a player further than this, whatever its ticks allow: twice and a half a dodge (the first report after a join
    /// may go as far as its allowance, <see cref="FirstReportTicks"/>).</summary>
    public float TeleportDistance { get; init; } = 10f;

    /// <summary>Ticks of rounding a dodge's length and spacing get: a dodge may last its data's ticks plus this, and start this much early.</summary>
    public int DodgeSlackTicks { get; init; } = 1;

    /// <summary>The fewest own ticks between two attack or skill starts when the attack data doesn't name the earlier one.</summary>
    public int MinAttackSpacingTicks { get; init; } = 6;

    /// <summary>Ticks of rounding an attack's or skill's spacing and duration get, like <see cref="DodgeSlackTicks"/> for the dodge.</summary>
    public int AttackSlackTicks { get; init; } = 1;

    /// <summary>Server ticks a forced state waits for its acknowledgement before it is sent again: the view-lag cap plus 2.</summary>
    public int ForcedAckLimitTicks { get; init; } = 19;

    /// <summary>Re-sends of one forced state before the player is dropped as a dead connection.</summary>
    public int ForcedResendCap { get; init; } = 5;

    /// <summary>
    /// The fewest ticks a forced state takes to reach its client; the acknowledging own tick is never earlier than its send tick plus
    /// this, and a measured round trip is never shorter than twice this.
    /// </summary>
    public int MinOneWayDelayTicks { get; init; } = 1;

    /// <summary>Own ticks of accepted reports each player's history keeps: the hold (the view-lag cap) with room to spare.</summary>
    public int HistoryTicks { get; init; } = 60;

    /// <summary>At most one line per player and kind (limit, clamp) per this many server ticks; the line counts the rest.</summary>
    public int LogIntervalTicks { get; init; } = 60;

    /// <summary>Local ticks between the client's pings in a dungeon, which keep its estimate of the server's tick.</summary>
    public int PingIntervalTicks { get; init; } = 30;

    /// <summary>Local ticks between the client's pings in a dungeon until its reports start (<see cref="SyncSpanTicks"/>).</summary>
    public int SyncPingIntervalTicks { get; init; } = 3;

    /// <summary>
    /// The client's reports start once its ping samples over at least this many local ticks agree within
    /// <see cref="OwnTickToleranceTicks"/>: a span its ticks still catch up on a load's hitch over doesn't agree.
    /// </summary>
    public int SyncSpanTicks { get; init; } = 20;

    /// <summary>How far apart the client's ping samples may be and still agree on the server's tick (<see cref="SyncSpanTicks"/>).</summary>
    public int SyncToleranceTicks { get; init; } = 2;

    /// <summary>
    /// Local ticks after the first pong when the client's reports start even though no samples agreed (a link whose round trip
    /// swings too much), from the lowest sample: the first report after a join then still comes within the
    /// clock bank on a supported link.
    /// </summary>
    public int SyncTimeoutTicks { get; init; } = 30;

    /// <summary>
    /// Ticks of jitter margin on a hit reaction's window, after the reports already in flight (the player's round trip) when the
    /// hit's event went out: walk and sprint poses inside it still move the reaction's start point (plan M8.6e, "Hitstun").
    /// </summary>
    public int HitstunJitterTicks { get; init; } = 2;

    /// <summary>
    /// Metres a walk or sprint report may stand above the highest floor below it (the server's floor query): the capsule's rim on
    /// a ledge or a slope, the floor snap, rounding. A coyote tick off a ledge is an air report.
    /// </summary>
    public float FloorToleranceM { get; init; } = 0.4f;

    /// <summary>
    /// Metres above the floor below it within which a report is on the floor: a dodge, charge run, attack or reaction there is on the
    /// ground, further up airborne; an air report there loses the air cap after <see cref="AirOnFloorTicks"/>. A jump's first tick is 0.14 m up.
    /// </summary>
    public float OnFloorToleranceM { get; init; } = 0.1f;

    /// <summary>Own ticks air reports may stay on the floor in a row (a step down, the last ticks of a fall) before they are judged as a walk.</summary>
    public int AirOnFloorTicks { get; init; } = 8;

    /// <summary>Own ticks of rounding on an air span's fall: it may rise at the upward cap this long after its first air report before its gravity counts.</summary>
    public int FallSlackTicks { get; init; } = 3;

    /// <summary>
    /// Own ticks a dodge may outlast its data by (<c>HitClaim.MaxHitStopTicks</c>): the hit-stop of a hit the player deals during its
    /// own dodge (a lingering hitbox, a projectile) holds its motor while its own ticks run on.
    /// </summary>
    public int DodgeHitStopTicks { get; init; } = 30;

    /// <summary>Metres a report on the ground may rise above the last ground report besides the floor's slope: a step, the floor snap, rounding.</summary>
    public float ClimbToleranceM { get; init; } = 0.4f;

    /// <summary>Metres of rise per horizontal metre of the steepest floor a player walks up (the player body's floor angle, 45 degrees).</summary>
    public float MaxFloorSlope { get; init; } = 1f;

    /// <summary>Aerial starts (the aerial chain's attacks and the slam) that may hang in the air in one span off the ground: the chain's two and the slam.</summary>
    public int AirHangStarts { get; init; } = 3;

    /// <summary>How far below a pose the server's floor query looks: deeper, the pose has no floor known below it and nothing is judged against one.</summary>
    public float FloorProbeDepthM { get; init; } = 50f;

    public MotionTuning Sanitized(out List<string> problems)
    {
        var d = new MotionTuning();
        var found = new List<string>();

        int Ticks(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        float Between(float value, float min, float max, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        float Positive(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value > 0) return value;
            found.Add($"{name} {value} must be above 0; using {fallback}");
            return fallback;
        }

        var smoothing = ClockSmoothing;
        if (!float.IsFinite(smoothing) || smoothing <= 0 || smoothing > 1)
        {
            found.Add($"{nameof(ClockSmoothing)} {smoothing} must be above 0 and at most 1; using {d.ClockSmoothing}");
            smoothing = d.ClockSmoothing;
        }

        var result = new MotionTuning
        {
            ViewLagCapTicks = Ticks(ViewLagCapTicks, 1, 600, d.ViewLagCapTicks, nameof(ViewLagCapTicks)),
            OwnTickToleranceTicks = Ticks(OwnTickToleranceTicks, 0, 60, d.OwnTickToleranceTicks, nameof(OwnTickToleranceTicks)),
            RedundantInputFrames = Ticks(RedundantInputFrames, 1, PlayerReportMessage.MaxFrames, d.RedundantInputFrames, nameof(RedundantInputFrames)),
            ClockSmoothing = smoothing,
            ClockSnapTicks = Ticks(ClockSnapTicks, 1, 600, d.ClockSnapTicks, nameof(ClockSnapTicks)),
            ClockSlewIntervalTicks = Ticks(ClockSlewIntervalTicks, 1, 600, d.ClockSlewIntervalTicks, nameof(ClockSlewIntervalTicks)),
            ClockRateLimit = Between(ClockRateLimit, 1, 2, d.ClockRateLimit, nameof(ClockRateLimit)),
            ClockBankTicks = Ticks(ClockBankTicks, 1, 600, d.ClockBankTicks, nameof(ClockBankTicks)),
            StallRecoveryTicks = Ticks(StallRecoveryTicks, 0, 600, d.StallRecoveryTicks, nameof(StallRecoveryTicks)),
            ServerCatchUpTicks = Ticks(ServerCatchUpTicks, 1, 600, d.ServerCatchUpTicks, nameof(ServerCatchUpTicks)),
            FirstReportTicks = Ticks(FirstReportTicks, 1, 600, d.FirstReportTicks, nameof(FirstReportTicks)),
            WalkSpeedCap = Positive(WalkSpeedCap, d.WalkSpeedCap, nameof(WalkSpeedCap)),
            SprintSpeedCap = Positive(SprintSpeedCap, d.SprintSpeedCap, nameof(SprintSpeedCap)),
            AirSpeedCap = Positive(AirSpeedCap, d.AirSpeedCap, nameof(AirSpeedCap)),
            DodgeSpeedCap = Positive(DodgeSpeedCap, d.DodgeSpeedCap, nameof(DodgeSpeedCap)),
            AttackSpeedCap = Positive(AttackSpeedCap, d.AttackSpeedCap, nameof(AttackSpeedCap)),
            ChargeRunSpeedCap = Positive(ChargeRunSpeedCap, d.ChargeRunSpeedCap, nameof(ChargeRunSpeedCap)),
            LaunchSpeedCap = Positive(LaunchSpeedCap, d.LaunchSpeedCap, nameof(LaunchSpeedCap)),
            HoverSpeedCap = Positive(HoverSpeedCap, d.HoverSpeedCap, nameof(HoverSpeedCap)),
            KnockbackSpeedCap = Positive(KnockbackSpeedCap, d.KnockbackSpeedCap, nameof(KnockbackSpeedCap)),
            OtherSpeedCap = Positive(OtherSpeedCap, d.OtherSpeedCap, nameof(OtherSpeedCap)),
            VerticalSpeedCap = Positive(VerticalSpeedCap, d.VerticalSpeedCap, nameof(VerticalSpeedCap)),
            UpwardSpeedCap = Positive(UpwardSpeedCap, d.UpwardSpeedCap, nameof(UpwardSpeedCap)),
            CapFallRate = Positive(CapFallRate, d.CapFallRate, nameof(CapFallRate)),
            MaxAirCarryTicks = Ticks(MaxAirCarryTicks, 0, 600, d.MaxAirCarryTicks, nameof(MaxAirCarryTicks)),
            SpeedSlack = Between(SpeedSlack, 1, 4, d.SpeedSlack, nameof(SpeedSlack)),
            SlackDistance = Between(SlackDistance, 0, 10, d.SlackDistance, nameof(SlackDistance)),
            LandingCarryTicks = Ticks(LandingCarryTicks, 0, 600, d.LandingCarryTicks, nameof(LandingCarryTicks)),
            TeleportDistance = Positive(TeleportDistance, d.TeleportDistance, nameof(TeleportDistance)),
            DodgeSlackTicks = Ticks(DodgeSlackTicks, 0, 60, d.DodgeSlackTicks, nameof(DodgeSlackTicks)),
            MinAttackSpacingTicks = Ticks(MinAttackSpacingTicks, 1, 600, d.MinAttackSpacingTicks, nameof(MinAttackSpacingTicks)),
            AttackSlackTicks = Ticks(AttackSlackTicks, 0, 60, d.AttackSlackTicks, nameof(AttackSlackTicks)),
            ForcedAckLimitTicks = Ticks(ForcedAckLimitTicks, 1, 600, d.ForcedAckLimitTicks, nameof(ForcedAckLimitTicks)),
            ForcedResendCap = Ticks(ForcedResendCap, 0, 100, d.ForcedResendCap, nameof(ForcedResendCap)),
            MinOneWayDelayTicks = Ticks(MinOneWayDelayTicks, 0, 60, d.MinOneWayDelayTicks, nameof(MinOneWayDelayTicks)),
            HistoryTicks = Ticks(HistoryTicks, 1, 6000, d.HistoryTicks, nameof(HistoryTicks)),
            LogIntervalTicks = Ticks(LogIntervalTicks, 1, 60 * 60, d.LogIntervalTicks, nameof(LogIntervalTicks)),
            PingIntervalTicks = Ticks(PingIntervalTicks, 1, 600, d.PingIntervalTicks, nameof(PingIntervalTicks)),
            SyncPingIntervalTicks = Ticks(SyncPingIntervalTicks, 1, 600, d.SyncPingIntervalTicks, nameof(SyncPingIntervalTicks)),
            SyncSpanTicks = Ticks(SyncSpanTicks, 1, 600, d.SyncSpanTicks, nameof(SyncSpanTicks)),
            SyncToleranceTicks = Ticks(SyncToleranceTicks, 0, 60, d.SyncToleranceTicks, nameof(SyncToleranceTicks)),
            SyncTimeoutTicks = Ticks(SyncTimeoutTicks, 1, 6000, d.SyncTimeoutTicks, nameof(SyncTimeoutTicks)),
            HitstunJitterTicks = Ticks(HitstunJitterTicks, 0, 60, d.HitstunJitterTicks, nameof(HitstunJitterTicks)),
            FloorToleranceM = Between(FloorToleranceM, 0, 10, d.FloorToleranceM, nameof(FloorToleranceM)),
            OnFloorToleranceM = Between(OnFloorToleranceM, 0, 10, d.OnFloorToleranceM, nameof(OnFloorToleranceM)),
            AirOnFloorTicks = Ticks(AirOnFloorTicks, 0, 600, d.AirOnFloorTicks, nameof(AirOnFloorTicks)),
            FallSlackTicks = Ticks(FallSlackTicks, 0, 60, d.FallSlackTicks, nameof(FallSlackTicks)),
            DodgeHitStopTicks = Ticks(DodgeHitStopTicks, 0, 600, d.DodgeHitStopTicks, nameof(DodgeHitStopTicks)),
            ClimbToleranceM = Between(ClimbToleranceM, 0, 10, d.ClimbToleranceM, nameof(ClimbToleranceM)),
            MaxFloorSlope = Between(MaxFloorSlope, 0, 10, d.MaxFloorSlope, nameof(MaxFloorSlope)),
            AirHangStarts = Ticks(AirHangStarts, 0, 100, d.AirHangStarts, nameof(AirHangStarts)),
            FloorProbeDepthM = Between(FloorProbeDepthM, 1, 1000, d.FloorProbeDepthM, nameof(FloorProbeDepthM)),
        };
        // Shorter than these, a re-send would come before any report could acknowledge, and the hold would read ticks the history lost.
        if (result.ForcedAckLimitTicks < result.ViewLagCapTicks + 2)
        {
            found.Add($"{nameof(ForcedAckLimitTicks)} {result.ForcedAckLimitTicks} must be at least {nameof(ViewLagCapTicks)} plus 2; using {result.ViewLagCapTicks + 2}");
            result = result with { ForcedAckLimitTicks = result.ViewLagCapTicks + 2 };
        }
        if (result.HistoryTicks < result.ViewLagCapTicks)
        {
            found.Add($"{nameof(HistoryTicks)} {result.HistoryTicks} must be at least {nameof(ViewLagCapTicks)}; using {result.ViewLagCapTicks}");
            result = result with { HistoryTicks = result.ViewLagCapTicks };
        }
        problems = found;
        return result;
    }

    /// <summary>The horizontal cap of a motor state, before the slack.</summary>
    public float CapOf(MotorKind kind) => kind switch
    {
        MotorKind.Sprint => SprintSpeedCap,
        MotorKind.Air => AirSpeedCap,
        MotorKind.Dodge => DodgeSpeedCap,
        MotorKind.Attack => AttackSpeedCap,
        MotorKind.ChargeRun => ChargeRunSpeedCap,
        MotorKind.Launch => LaunchSpeedCap,
        MotorKind.Hover => HoverSpeedCap,
        MotorKind.Knockback => KnockbackSpeedCap,
        MotorKind.Other => OtherSpeedCap,
        _ => WalkSpeedCap,
    };
}
