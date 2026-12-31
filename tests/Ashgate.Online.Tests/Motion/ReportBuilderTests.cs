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
    public void Pings_go_at_once_then_every_interval()
    {
        var b = Welcomed();
        var interval = new MotionTuning().PingIntervalTicks;
        Assert.True(b.PingDue(10));
        Assert.False(b.PingDue(10 + interval - 1));
        Assert.True(b.PingDue(10 + interval));
    }
}

public class ReportBuilderSyncTests
{
    [Fact]
    public void Reports_wait_for_the_first_pong_which_corrects_a_late_welcome_sample()
    {
        var b = new ReportBuilder(new MotionTuning(), 0);
        // The welcome's sample is 15 ticks behind (a load hitch after it): only a pong sets it right.
        b.Clock.Welcome(1000, 10);
        Assert.False(b.Synced);
        b.Pong(pingSentLocalTick: 20, replyTick: 1026, localTick: 22);
        Assert.True(b.Synced);
        Assert.Equal(1027, b.Clock.TargetTick(22));
    }
}
