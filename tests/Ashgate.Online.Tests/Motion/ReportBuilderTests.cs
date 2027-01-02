using Ashgate.Combat.Input;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

public class ReportBuilderTests
{
    private static readonly PresencePose Pose = new(1, 0, 2, 0, PoseState.Idle, PoseFlags.None);

    private static ReportedInput Frame(params CommandKind[] presses) =>
        new(0, 0, 1, 0, HeldButtons.None, 0, new ValueList<ReportedPress>(presses.Select(p => new ReportedPress(p, Direction.None, 0))));

    private static PlayerReportMessage Next(ReportBuilder b, long local, ReportedInput? frame = null, params (StartKind, string)[] started) =>
        b.Next(local, timedAction: false, viewTick: null, interpolationDelayTicks: 6, Pose, MotorKind.Walk, MotionFlags.None, frame ?? Frame(), started);

    private static ReportBuilder Welcomed(uint forcedId = 0)
    {
        var b = new ReportBuilder(new MotionTuning(), forcedId);
        // The server was on tick 1000 when this client's local tick was 10.
        b.Clock.Welcome(1000, 10);
        return b;
    }

    [Fact]
    public void Reports_are_numbered_from_1_stamped_with_own_ticks_and_carry_the_last_frames_and_their_starts()
    {
        var b = Welcomed();
        var first = Next(b, 10, started: (StartKind.Dodge, "ignored"));
        Assert.Equal(1u, first.Sequence);
        Assert.Equal(1000, first.OwnTick);
        Assert.Equal(994, first.ViewTick);
        Assert.Equal([1000L], first.Frames.Select(f => f.Tick));
        Assert.Equal([new ReportedStart(1000, StartKind.Dodge, "")], first.Starts);
        PlayerReportMessage last = first;
        for (var local = 11; local <= 15; local++) last = Next(b, local, started: local == 12 ? [(StartKind.Attack, "L1")] : []);
        Assert.Equal(6u, last.Sequence);
        // The last 4 frames, oldest first; the dodge's tick is no longer among them, the attack's is.
        Assert.Equal([1002L, 1003, 1004, 1005], last.Frames.Select(f => f.Tick));
        Assert.Equal([new ReportedStart(1002, StartKind.Attack, "L1")], last.Starts);
        Assert.True(MessageCodec.TryEncode(last, out _, out _));
    }

    [Fact]
    public void A_repeated_own_tick_folds_its_frame_into_the_last_keeping_both_presses()
    {
        var b = Welcomed();
        Next(b, 10, Frame(CommandKind.Dodge));
        // The same local tick again (no tick passed): the own tick repeats.
        var again = Next(b, 10, Frame(CommandKind.Jump));
        Assert.Single(again.Frames);
        Assert.Equal([CommandKind.Dodge, CommandKind.Jump], again.Frames[0].Presses.Select(p => p.Kind));
        Assert.True(MessageCodec.TryEncode(again, out _, out _));
    }

    [Fact]
    public void The_view_tick_is_the_snapshot_shown_and_never_after_the_own_tick()
    {
        var b = Welcomed();
        Assert.Equal(990, b.Next(10, false, 990.7, 6, Pose, MotorKind.Walk, MotionFlags.None, Frame(), []).ViewTick);
        Assert.Equal(1001, b.Next(11, false, 1500, 6, Pose, MotorKind.Walk, MotionFlags.None, Frame(), []).ViewTick);
    }

    [Fact]
    public void A_forced_state_is_applied_once_named_from_then_on_and_takes_back_the_starts_from_its_cancel_tick()
    {
        var b = Welcomed(forcedId: 2);
        Assert.Equal(2u, Next(b, 10).AppliedForcedId);
        Next(b, 11, started: (StartKind.Dodge, ""));
        Next(b, 12, started: (StartKind.Attack, "L1"));
        Assert.False(b.Apply(new ForcedStateMessage(2, 1001, 990, Pose)));
        Assert.True(b.Apply(new ForcedStateMessage(3, 1002, 1002, Pose)));
        Assert.False(b.Apply(new ForcedStateMessage(3, 1002, 1002, Pose)));
        var after = Next(b, 13);
        Assert.Equal(3u, after.AppliedForcedId);
        Assert.Equal(1, b.ForcedApplied);
        Assert.Equal([new ReportedStart(1001, StartKind.Dodge, "")], after.Starts);
    }

    [Fact]
    public void Every_report_after_a_forced_state_names_the_own_tick_of_the_first_one_built_after_it()
    {
        var b = Welcomed();
        Assert.Equal(0, Next(b, 10).AppliedTick);
        b.Apply(new ForcedStateMessage(1, 1000, 995, Pose));
        Assert.Equal(1001, Next(b, 11).AppliedTick);
        // A re-send of the one applied changes nothing; later reports keep naming it, so a lost first one costs nothing.
        b.Apply(new ForcedStateMessage(1, 1000, 995, Pose));
        var later = Next(b, 12);
        Assert.Equal(1001, later.AppliedTick);
        Assert.True(MessageCodec.TryEncode(later, out _, out _));
        b.Apply(new ForcedStateMessage(2, 1005, 1000, Pose));
        Assert.Equal(1003, Next(b, 13).AppliedTick);
    }

    [Fact]
    public void Pings_go_at_once_then_quickly_until_the_reports_start_then_every_interval()
    {
        var tuning = new MotionTuning();
        var b = new ReportBuilder(tuning, 0);
        b.Clock.Welcome(1000, 0);
        Assert.True(b.PingDue(10));
        Assert.False(b.PingDue(10 + tuning.SyncPingIntervalTicks - 1));
        Assert.True(b.PingDue(10 + tuning.SyncPingIntervalTicks));
        b.Pong(10, 1010, 10);
        b.Pong(40, 1040, 40);
        Assert.True(b.Synced);
        Assert.True(b.PingDue(50));
        Assert.False(b.PingDue(50 + tuning.PingIntervalTicks - 1));
        Assert.True(b.PingDue(50 + tuning.PingIntervalTicks));
    }

    // Synced on an exact estimate (server tick = local + 1000), with a first report on local tick 40.
    private static ReportBuilder Reporting(MotionTuning tuning)
    {
        var b = new ReportBuilder(tuning, 0);
        b.Clock.Welcome(1000, 0);
        b.Pong(9, 1010, 11);
        b.Pong(9 + tuning.SyncSpanTicks, 1010 + tuning.SyncSpanTicks, 11 + tuning.SyncSpanTicks);
        Assert.True(b.Synced);
        Assert.Equal(1040, Next(b, 40).OwnTick);
        return b;
    }

    [Fact]
    public void A_client_that_lost_30_local_ticks_pings_at_once_and_its_own_tick_catches_up_on_that_pong()
    {
        var tuning = new MotionTuning();
        var b = Reporting(tuning);
        // An honest own tick is never behind the newest snapshot by more than the tolerance: no resync.
        Assert.False(b.ResyncDue(41, 1040 + tuning.OwnTickToleranceTicks, steady: true));
        // The client's frame stalled and 30 local ticks were lost: local 41 is server tick 1071, and a snapshot of 1069 came.
        Assert.Equal(1041, Next(b, 41).OwnTick);
        Assert.True(b.ResyncDue(41, 1069, steady: true));
        Assert.Equal(1, b.Resyncs);
        // At once at least the snapshot's tick plus half the round trip of 2: the server sent it a one-way delay ago.
        Assert.Equal(1071, Next(b, 42).OwnTick);
        // One at a time: none while its pong is out.
        Assert.False(b.ResyncDue(42, 1070, steady: true));
        Assert.False(b.PingDue(42));
        // The pong, answered on 1073, is back on local 43 (round trip 2): it eases the last ticks in.
        b.Pong(41, 1073, 43);
        Assert.Equal(1072, Next(b, 43).OwnTick);
    }

    [Fact]
    public void A_resync_within_the_snap_distance_catches_up_at_once_with_no_snap_and_never_on_an_unsteady_tick()
    {
        var tuning = new MotionTuning();
        var b = Reporting(tuning);
        // 7 local ticks lost: the newest snapshot came from 1045 while the own tick says 1041.
        Next(b, 41);
        // Among ticks the engine runs back to back (or right after a long frame) it waits: those ticks may still catch up.
        Assert.False(b.ResyncDue(41, 1045, steady: false));
        Assert.Equal(1041, b.Clock.TargetTick(41));
        Assert.True(b.ResyncDue(41, 1045, steady: true));
        Assert.Equal(1046, b.Clock.TargetTick(41));
        Assert.Equal(1047, Next(b, 42).OwnTick);
        Assert.Equal(0, b.Clock.Snaps);
    }

    [Fact]
    public void A_resync_ping_with_no_pong_is_retried_after_the_ping_interval()
    {
        var tuning = new MotionTuning();
        var b = Reporting(tuning);
        Next(b, 41);
        Assert.True(b.ResyncDue(41, 1050, steady: true));
        Assert.False(b.ResyncDue(41 + tuning.PingIntervalTicks - 1, 1100, steady: true));
        Assert.True(b.ResyncDue(41 + tuning.PingIntervalTicks, 1100, steady: true));
        Assert.Equal(2, b.Resyncs);
    }

    [Fact]
    public void The_view_floor_is_the_newest_snapshot_plus_the_round_trip_less_the_view_lag_cap_with_a_tick_to_spare()
    {
        var tuning = new MotionTuning();
        var waiting = new ReportBuilder(tuning, 0);
        waiting.Clock.Welcome(1000, 0);
        Assert.Null(waiting.ViewFloor(1000));
        var b = Reporting(tuning);
        Assert.Null(b.ViewFloor(null));
        Assert.Equal(1040 + 2 - tuning.ViewLagCapTicks + 1, b.ViewFloor(1040));
    }

    [Fact]
    public void A_resync_catches_the_own_tick_up_only_after_a_timed_action()
    {
        var tuning = new MotionTuning();
        var b = Reporting(tuning);
        Next(b, 41);
        Assert.True(b.ResyncDue(41, 1069, steady: true));
        var during = b.Next(43, timedAction: true, viewTick: null, 6, Pose, MotorKind.Dodge, MotionFlags.None, Frame(), []);
        Assert.Equal(1043, during.OwnTick);
        Assert.Equal(1073, Next(b, 44).OwnTick);
    }
}

public class ReportBuilderSyncTests
{
    [Fact]
    public void Reports_wait_for_two_pongs_that_agree_which_correct_a_late_welcome_sample()
    {
        var b = new ReportBuilder(new MotionTuning(), 0);
        // The welcome's sample is 15 ticks behind (a load hitch after it): only pongs set it right.
        b.Clock.Welcome(1000, 10);
        Assert.False(b.Synced);
        b.Pong(pingSentLocalTick: 20, replyTick: 1026, localTick: 22);
        Assert.False(b.Synced);
        Assert.Equal(1027, b.Clock.TargetTick(22));
        b.Pong(pingSentLocalTick: 50, replyTick: 1056, localTick: 52);
        Assert.True(b.Synced);
    }

    [Fact]
    public void A_pong_taken_while_the_client_catches_up_on_a_hitch_doesnt_start_the_reports()
    {
        // As measured in a dungeon scenario on one core: the first pong came while the client's ticks were 9 behind its schedule,
        // the next ones after it caught up (30 local ticks in 356 ms). These pongs come 30 ticks apart, so no timeout may start them.
        var b = new ReportBuilder(new MotionTuning { SyncTimeoutTicks = 600 }, 0);
        b.Clock.Welcome(40, 5);
        b.Pong(pingSentLocalTick: 20, replyTick: 59, localTick: 21);
        b.Pong(pingSentLocalTick: 50, replyTick: 80, localTick: 51);
        Assert.False(b.Synced);
        b.Pong(pingSentLocalTick: 80, replyTick: 110, localTick: 81);
        Assert.True(b.Synced);
        Assert.Equal(3, b.Pongs);
        var own = b.Next(82, false, null, 6, new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), MotorKind.Walk, MotionFlags.None,
            new ReportedInput(0, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>([])), []).OwnTick;
        Assert.InRange(own - 111, -2, 2);
    }

    [Fact]
    public void The_first_report_waits_while_a_dodge_or_attack_runs_and_later_ones_dont()
    {
        var tuning = new MotionTuning();
        var b = new ReportBuilder(tuning, 0);
        b.Clock.Welcome(1000, 0);
        Assert.False(b.ReportDue(timedAction: false));
        b.Pong(9, 1009, 10);
        b.Pong(9 + tuning.SyncSpanTicks, 1009 + tuning.SyncSpanTicks, 10 + tuning.SyncSpanTicks);
        Assert.True(b.Synced);
        Assert.False(b.ReportDue(timedAction: true));
        Assert.True(b.ReportDue(timedAction: false));
        b.Next(11 + tuning.SyncSpanTicks, false, null, 6, new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), MotorKind.Walk, MotionFlags.None,
            new ReportedInput(0, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>([])), []);
        Assert.True(b.ReportDue(timedAction: true));
    }

    [Fact]
    public void Pongs_closer_together_than_the_span_dont_start_the_reports_even_when_they_agree()
    {
        var tuning = new MotionTuning();
        var b = new ReportBuilder(tuning, 0);
        b.Clock.Welcome(1000, 0);
        for (var local = 10; local < 10 + tuning.SyncSpanTicks; local += tuning.SyncPingIntervalTicks)
        {
            b.Pong(local - 1, 1000 + local - 1, local);
            Assert.False(b.Synced);
        }
        b.Pong(9 + tuning.SyncSpanTicks, 1009 + tuning.SyncSpanTicks, 10 + tuning.SyncSpanTicks);
        Assert.True(b.Synced);
    }

    [Fact]
    public void Once_the_samples_agree_the_estimate_takes_them_whole_so_a_first_pong_a_few_ticks_over_leaves_nothing_behind()
    {
        // The first pong is 5 ticks over, inside the snap distance, so the later exact samples would only ease in.
        var b = new ReportBuilder(new MotionTuning(), 0);
        b.Clock.Welcome(1000, 0);
        b.Pong(9, 1014, 10);
        for (var local = 13; !b.Synced && local < 100; local += 3) b.Pong(local - 1, 1000 + local - 1, local);
        Assert.True(b.Synced);
        var own = b.Next(100, false, null, 6, new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), MotorKind.Walk, MotionFlags.None,
            new ReportedInput(0, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>([])), []).OwnTick;
        Assert.InRange(own - 1000, 100 - 1, 100 + 1);
    }

    [Fact]
    public void Of_the_samples_that_agree_a_lopsided_newest_one_isnt_taken()
    {
        // All within the tolerance of the newest; the first two are exact, the newest (a 4-tick round trip whose out leg took 3) is 2 over.
        var tuning = new MotionTuning();
        var b = new ReportBuilder(tuning, 0);
        b.Clock.Welcome(1000, 0);
        b.Pong(pingSentLocalTick: 2, replyTick: 1006, localTick: 10);
        b.Pong(pingSentLocalTick: 18, replyTick: 1019, localTick: 20);
        b.Pong(pingSentLocalTick: 26, replyTick: 1030, localTick: 10 + tuning.SyncSpanTicks);
        Assert.True(b.Synced);
        Assert.False(b.SyncTimedOut);
        Assert.Equal(1040, b.Clock.TargetTick(40));
    }

    [Fact]
    public void Samples_that_never_agree_start_the_reports_at_the_timeout_from_the_lowest_estimate()
    {
        // A link whose round trip swings between 2 ticks (exact samples) and 14 (a slow out leg: 4 over), so no run of samples agrees.
        var tuning = new MotionTuning();
        var b = new ReportBuilder(tuning, 0);
        b.Clock.Welcome(1000, 0);
        var first = 10L;
        var local = first;
        for (var i = 0; !b.Synced && local < 200; i++, local += tuning.SyncPingIntervalTicks)
        {
            var exact = i % 2 == 1;
            b.Pong(local - (exact ? 2 : 14), exact ? 999 + local : 997 + local, local);
        }
        Assert.True(b.Synced);
        Assert.True(b.SyncTimedOut);
        Assert.InRange(local - tuning.SyncPingIntervalTicks - first, tuning.SyncTimeoutTicks, tuning.SyncTimeoutTicks + tuning.SyncPingIntervalTicks);
        // The 2-tick samples are exact.
        Assert.Equal(1300, b.Clock.TargetTick(300));
    }

    [Fact]
    public void Of_the_samples_that_agree_the_lowest_estimate_is_taken_even_when_an_older_one_had_as_short_a_round_trip()
    {
        // As measured in a dungeon scenario under CPU load: every sample agrees, the oldest is the highest (52.5), the lowest 51.
        // Taking 52.5 put the own tick ahead of the server and clamped its reports.
        var b = new ReportBuilder(new MotionTuning(), 0);
        b.Clock.Welcome(60, 20);
        (long Sent, long Reply, long Local)[] pongs = [(35, 88, 36), (38, 90, 39), (41, 93, 42), (44, 97, 46), (47, 99, 48), (50, 103, 53), (53, 105, 55), (56, 108, 57)];
        foreach (var (sent, reply, local) in pongs) b.Pong(sent, reply, local);
        Assert.True(b.Synced);
        Assert.False(b.SyncTimedOut);
        Assert.Equal(57 + 51, b.Clock.TargetTick(57));
    }
}
