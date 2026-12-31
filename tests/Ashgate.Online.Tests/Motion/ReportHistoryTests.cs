using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

public class ReportHistoryTests
{
    private static HistoryEntry Entry(long tick, float x = 0) => new(tick, MotionBot.Pose(x), MotorKind.Walk, null, false, null);

    [Fact]
    public void A_tick_finds_its_own_report_or_the_nearest_later_one_never_an_older_one()
    {
        var history = new ReportHistory(60);
        history.Add(Entry(10, 1));
        history.Add(Entry(11, 2));
        // Tick 12's report was lost.
        history.Add(Entry(13, 3));
        Assert.Equal(2, history.At(11)!.Value.Pose.X);
        Assert.Equal(3, history.At(12)!.Value.Pose.X);
        Assert.Equal(1, history.At(5)!.Value.Pose.X);
        // Nothing at or after 14 yet: the caller waits within the hold.
        Assert.Null(history.At(14));
    }

    [Fact]
    public void The_history_is_bounded_and_a_later_report_of_the_same_tick_replaces_the_earlier()
    {
        var history = new ReportHistory(60);
        for (var t = 0; t < 200; t++) history.Add(Entry(t));
        Assert.Equal(60, history.Count);
        Assert.Equal(140, history.At(0)!.Value.OwnTick);
        Assert.True(history.Add(Entry(199, 5)));
        Assert.Equal(60, history.Count);
        Assert.Equal(5, history.Newest!.Value.Pose.X);
        Assert.False(history.Add(Entry(150)));
    }

    [Fact]
    public void Before_finds_the_newest_at_or_before_a_tick_and_newest_where_the_newest_that_matches()
    {
        var history = new ReportHistory(60);
        history.Add(Entry(10, 1));
        history.Add(Entry(13, 3) with { Motor = MotorKind.Dodge });
        Assert.Null(history.Before(9));
        Assert.Equal(1, history.Before(12)!.Value.Pose.X);
        Assert.Equal(3, history.Before(13)!.Value.Pose.X);
        Assert.Equal(3, history.Before(long.MaxValue)!.Value.Pose.X);
        Assert.Equal(10, history.NewestWhere(e => e.Motor == MotorKind.Walk)!.Value.OwnTick);
        Assert.Null(history.NewestWhere(e => e.Motor == MotorKind.Air));
    }

    [Fact]
    public void A_rollback_takes_dodges_and_guards_off_the_entries_from_its_tick_and_keeps_their_poses()
    {
        var history = new ReportHistory(60);
        history.Add(new HistoryEntry(10, MotionBot.Pose(1), MotorKind.Dodge, 9, true, null));
        history.Add(new HistoryEntry(11, MotionBot.Pose(2), MotorKind.Dodge, 9, true, null));
        history.Rollback(11);
        Assert.Equal((9L, true), (history.At(10)!.Value.DodgeStartTick!.Value, history.At(10)!.Value.Guarding));
        var rolled = history.At(11)!.Value;
        Assert.Null(rolled.DodgeStartTick);
        Assert.False(rolled.Guarding);
        Assert.Equal(2, rolled.Pose.X);
    }

    private static (DungeonMotion Motion, MotionBot Bot) Walked()
    {
        var motion = new DungeonMotion(new MotionTuning(), new DodgeTuning(), _ => null, _ => { });
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 10; i++) bot.Step(0.1f);
        return (motion, bot);
    }

    [Fact]
    public void Accepted_reports_fill_the_history_with_pose_dodge_and_guard()
    {
        var (motion, bot) = Walked();
        bot.Step(0, presses: [CommandKind.Guard], flags: MotionFlags.Guarding);
        var guardTick = bot.Own;
        bot.Step(0, flags: MotionFlags.Guarding);
        bot.Step(0, presses: [CommandKind.Dodge]);
        bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        var dodgeStart = bot.Own;
        bot.Step(0.2f, MotorKind.Dodge);
        var history = motion.HistoryOf(bot.Id)!;
        var guarding = history.At(guardTick + 1)!.Value;
        Assert.True(guarding.Guarding);
        Assert.Equal(guardTick, guarding.GuardPressTick);
        Assert.Null(guarding.DodgeStartTick);
        var dodging = history.At(bot.Own)!.Value;
        Assert.Equal(MotorKind.Dodge, dodging.Motor);
        Assert.Equal(dodgeStart, dodging.DodgeStartTick);
        Assert.Equal(bot.X, dodging.Pose.X);
        Assert.False(dodging.Guarding);
    }

    [Fact]
    public void Stale_and_limit_breaking_reports_never_add_to_the_history()
    {
        var (motion, bot) = Walked();
        var newest = motion.HistoryOf(bot.Id)!.Newest;
        var broke = bot.Step(5f);
        Assert.Equal(MotionOutcome.Forced, broke.Outcome);
        bot.Step(0.1f);
        bot.Step(0.1f);
        Assert.Equal(newest, motion.HistoryOf(bot.Id)!.Newest);
        // A claim at a tick of those reports waits for the acknowledging one, which is judged from the forced pose.
        Assert.Null(motion.HistoryOf(bot.Id)!.At(bot.Own));
        bot.Apply(broke.Forced!);
        bot.Step(0.1f);
        Assert.Equal(bot.X, motion.HistoryOf(bot.Id)!.At(bot.Own - 2)!.Value.Pose.X);
    }

    [Fact]
    public void A_report_from_a_client_ahead_of_the_server_is_kept_at_the_server_tick()
    {
        var (motion, bot) = Walked();
        bot.Own += 5;
        bot.Step(0.1f);
        Assert.Equal(bot.Server, motion.HistoryOf(bot.Id)!.Newest!.Value.OwnTick);
    }
}
