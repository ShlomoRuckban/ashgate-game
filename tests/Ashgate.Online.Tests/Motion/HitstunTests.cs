using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

public class HitstunTests
{
    private static readonly MotionTuning Tuning = new();
    private const int RoundTrip = 6;

    private readonly List<string> _log = [];
    private readonly DungeonMotion _motion;

    public HitstunTests() => _motion = new DungeonMotion(Tuning, new DodgeTuning(), Timing, _log.Add);

    private static ActionTiming? Timing(string id) => id == "l1" ? new ActionTiming(12, 30, 1f) : null;

    /// <summary>A flinch from own tick <paramref name="from"/>: 4 ticks of hit-stop, then 1.2 m over 8 ticks along +x, 30 ticks in all.</summary>
    private static ReactionState Flinch(long from, float distance = 1.2f, int knockTicks = 8, int ticks = 30, int hitStop = 4) =>
        new(ReactionKind.Flinch, from, hitStop, 1, 0, distance, knockTicks, ticks);

    private MotionBot Walked()
    {
        var bot = new MotionBot(_motion);
        bot.Join();
        _motion.SetRoundTrip(bot.Id, RoundTrip);
        for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.05f).Outcome);
        return bot;
    }

    private int HitstunLines => _log.Count(l => l.Contains(DungeonMotion.HitstunLine));

    [Fact]
    public void A_dodge_started_after_the_hit_is_ignored_and_answered_by_exactly_one_forced_state_carrying_the_reaction()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        var reaction = Flinch(hitTick);
        Assert.Null(_motion.Hitstun(bot.Id, reaction, bot.Server)!.Forced);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, presses: [CommandKind.Dodge]).Outcome);

        var dodged = bot.Step(0.3f, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Hitstun, dodged.Outcome);
        Assert.Equal(MotionLimit.None, dodged.Broken);
        var forced = Assert.IsType<ForcedStateMessage>(dodged.Forced);
        Assert.Equal(reaction, forced.Reaction);
        Assert.Equal(StartKind.Dodge, Assert.Single(dodged.RefusedStarts).Kind);
        Assert.Empty(dodged.Starts);

        // In flight before the client applied it: stale; then the client plays the reaction.
        Assert.Equal(MotionOutcome.StaleForced, bot.Step(0.3f, MotorKind.Dodge).Outcome);
        bot.Apply(forced);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Knockback).Outcome);
        Assert.Equal(0, _motion.BreaksOf(bot.Id));
        Assert.Equal(1, _motion.HitstunCorrectionsOf(bot.Id));
        Assert.Equal(1, HitstunLines);
        Assert.DoesNotContain(_log, l => l.Contains(DungeonMotion.ForcedLine));
    }

    [Fact]
    public void Sprint_poses_inside_the_window_move_the_start_point_and_send_no_forced_state()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        _motion.Hitstun(bot.Id, Flinch(hitTick), bot.Server);
        // The reports already in flight: a round trip plus the jitter margin of sprinting at 9 m/s.
        for (var i = 0; i < RoundTrip + Tuning.HitstunJitterTicks; i++)
        {
            var result = bot.Step(0.15f, MotorKind.Sprint);
            Assert.Equal(MotionOutcome.Taken, result.Outcome);
            Assert.Null(result.Forced);
        }
        Assert.Equal(bot.X, _motion.ReactionStartOf(bot.Id)!.Value.X, 3);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, MotorKind.Knockback).Outcome);
        Assert.Equal(0, _motion.HitstunCorrectionsOf(bot.Id));
        Assert.Equal(0, _motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void A_walk_state_after_the_window_gets_one_forced_state_and_later_walk_states_are_ignored_without_another()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        _motion.Hitstun(bot.Id, Flinch(hitTick, ticks: 60), bot.Server);
        ForcedStateMessage? forced = null;
        var forcedCount = 0;
        for (var i = 0; i < 40; i++)
        {
            var result = bot.Step(0.1f);
            if (result.Forced is { } f) { forced = f; forcedCount++; }
            if (i < RoundTrip + Tuning.HitstunJitterTicks) Assert.Equal(MotionOutcome.Taken, result.Outcome);
            // The modified client applies the forced state and walks on.
            if (result.Forced is not null) bot.Applied = result.Forced.Id;
        }
        Assert.Equal(1, forcedCount);
        Assert.Equal(1, _motion.HitstunCorrectionsOf(bot.Id));
        var start = _motion.ReactionStartOf(bot.Id)!.Value;
        Assert.Equal(start, forced!.Pose);
        // The server holds the start point: the walk past the window never moved it.
        Assert.Equal(start, _motion.PoseOf(bot.Id));
        Assert.True(bot.X - start.X > 2f);
    }

    [Fact]
    public void Reports_showing_the_reaction_are_taken_within_its_knockback_and_one_past_it_is_forced()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        _motion.Hitstun(bot.Id, Flinch(hitTick, distance: 1.2f, knockTicks: 8, hitStop: 0), bot.Server);
        for (var i = 0; i < 8; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.15f, MotorKind.Knockback).Outcome);
        var past = bot.Step(1.0f, MotorKind.Knockback);
        Assert.Equal(MotionOutcome.Hitstun, past.Outcome);
        Assert.NotNull(past.Forced);
        Assert.Equal(0, _motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void A_late_report_stamped_before_the_latest_taken_never_moves_the_start_point()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        _motion.Hitstun(bot.Id, Flinch(hitTick), bot.Server);
        var early = bot.Build(0.1f);
        var later = bot.Build(0.1f);
        Assert.Equal(MotionOutcome.Taken, bot.Send(later with { Sequence = early.Sequence }).Outcome);
        var start = _motion.ReactionStartOf(bot.Id);
        var late = bot.Send(early with { Sequence = later.Sequence + 1, Pose = MotionBot.Pose(bot.X + 0.05f) });
        Assert.Equal(MotionOutcome.Hitstun, late.Outcome);
        Assert.Null(late.Forced);
        Assert.Equal(start, _motion.ReactionStartOf(bot.Id));
    }

    [Fact]
    public void A_dodge_taken_after_the_hits_tick_before_it_resolved_is_rolled_back_and_the_pose_goes_back_with_one_forced_state()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        var walkedTo = bot.X;
        bot.Step(0, presses: [CommandKind.Dodge]);
        var dodge = bot.Step(0.3f, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Single(dodge.Starts);
        bot.Step(0.3f, MotorKind.Dodge);
        Assert.Equal(MotorKind.Dodge, _motion.HistoryOf(bot.Id)!.Newest!.Value.Motor);

        var result = _motion.Hitstun(bot.Id, Flinch(hitTick), bot.Server)!;
        Assert.Equal(StartKind.Dodge, Assert.Single(result.RolledBack).Start.Kind);
        var forced = Assert.IsType<ForcedStateMessage>(result.Forced);
        Assert.NotNull(forced.Reaction);
        Assert.Equal(walkedTo, forced.Pose.X, 3);
        Assert.Equal(walkedTo, _motion.PoseOf(bot.Id)!.Value.X, 3);
        Assert.Null(_motion.HistoryOf(bot.Id)!.At(hitTick + 1)!.Value.DodgeStartTick);
        Assert.Equal(1, _motion.HitstunCorrectionsOf(bot.Id));
    }

    [Fact]
    public void A_walk_report_carrying_an_attack_start_from_the_hits_tick_is_ignored_and_forced()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        _motion.Hitstun(bot.Id, Flinch(hitTick), bot.Server);
        var result = bot.Step(0, MotorKind.Walk, start: StartKind.Attack, actionId: "l1");
        Assert.Equal(MotionOutcome.Hitstun, result.Outcome);
        Assert.NotNull(result.Forced);
        Assert.Equal("l1", Assert.Single(result.RefusedStarts).ActionId);
    }

    [Fact]
    public void A_guard_raised_from_the_hits_tick_is_kept_out_of_the_history_without_a_forced_state()
    {
        var bot = Walked();
        var hitTick = bot.Own + 1;
        _motion.Hitstun(bot.Id, Flinch(hitTick), bot.Server);
        var result = bot.Step(0, flags: MotionFlags.Guarding);
        Assert.Equal(MotionOutcome.Taken, result.Outcome);
        Assert.Null(result.Forced);
        Assert.False(_motion.HistoryOf(bot.Id)!.Newest!.Value.Guarding);
    }

    [Fact]
    public void The_rollback_clears_dodges_and_guards_from_the_hits_tick_but_keeps_earlier_ones()
    {
        var bot = Walked();
        bot.Step(0, flags: MotionFlags.Guarding);
        var before = bot.Own;
        bot.Step(0, flags: MotionFlags.Guarding);
        _motion.Hitstun(bot.Id, Flinch(bot.Own), bot.Server);
        Assert.True(_motion.HistoryOf(bot.Id)!.At(before)!.Value.Guarding);
        Assert.False(_motion.HistoryOf(bot.Id)!.At(bot.Own)!.Value.Guarding);
    }

    [Fact]
    public void Once_the_reaction_ends_reports_are_judged_as_usual_again()
    {
        var bot = Walked();
        _motion.Hitstun(bot.Id, Flinch(bot.Own + 1, ticks: 20), bot.Server);
        for (var i = 0; i < 20; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Knockback).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.05f).Outcome);
        Assert.Null(_motion.ReactionOf(bot.Id));
        bot.Step(0, presses: [CommandKind.Dodge]);
        Assert.Single(bot.Step(0.3f, MotorKind.Dodge, start: StartKind.Dodge).Starts);
    }

    /// <summary>A client that ignores the reaction and keeps walking <paramref name="dx"/> a tick, applying the forced state it gets, then moves <paramref name="lastDx"/> on the first tick after it.</summary>
    private (ReactionState Reaction, List<MotionResult> During, MotionResult After) WalkedThroughAReaction(float dx, float lastDx)
    {
        var bot = Walked();
        var reaction = Flinch(bot.Own + 1, ticks: 20);
        _motion.Hitstun(bot.Id, reaction, bot.Server);
        var during = new List<MotionResult>();
        while (bot.Own + 1 < reaction.EndTick)
        {
            var r = bot.Step(dx);
            during.Add(r);
            if (r.Forced is { } f) bot.Apply(f);
        }
        return (reaction, during, bot.Step(lastDx));
    }

    [Fact]
    public void After_the_reaction_a_walker_that_applied_its_forced_state_resyncs_without_a_second_one()
    {
        var (reaction, during, after) = WalkedThroughAReaction(0.05f, 0.05f);
        var forced = Assert.Single(during, r => r.Forced is not null).Forced!;
        Assert.Equal(reaction, forced.Reaction);
        Assert.Equal(MotionOutcome.Taken, after.Outcome);
        Assert.Null(after.Forced);
        Assert.Equal(0, _motion.BreaksOf(1));
        Assert.Equal(1, _motion.HitstunCorrectionsOf(1));
        Assert.DoesNotContain(_log, l => l.Contains(DungeonMotion.ForcedLine));
    }

    [Fact]
    public void After_the_reaction_moving_past_the_limits_is_an_ordinary_limit_break()
    {
        var (_, during, after) = WalkedThroughAReaction(0.05f, 3f);
        Assert.Single(during, r => r.Forced is not null);
        Assert.Equal(MotionOutcome.Forced, after.Outcome);
        Assert.NotEqual(MotionLimit.None, after.Broken);
        Assert.Null(after.Forced!.Reaction);
        Assert.Equal(1, _motion.BreaksOf(1));
        Assert.Equal(1, _motion.HitstunCorrectionsOf(1));
        Assert.Single(_log, l => l.Contains(DungeonMotion.ForcedLine));
    }

    [Fact]
    public void A_hit_resolved_late_anchors_the_window_to_its_event_so_reports_in_flight_still_count()
    {
        var bot = Walked();
        // Resolved 15 ticks after the hit's own tick: the event goes out now, so the reports sent before it arrives still count.
        var hitTick = bot.Own - 15;
        _motion.Hitstun(bot.Id, Flinch(hitTick, ticks: 60), bot.Server);
        var windowEnd = bot.Server + (RoundTrip + 1) / 2 + Tuning.HitstunJitterTicks;
        Assert.True(windowEnd > hitTick + RoundTrip + Tuning.HitstunJitterTicks);
        while (bot.Own + 1 < windowEnd) Assert.Equal(MotionOutcome.Taken, bot.Step(0.05f).Outcome);
        Assert.NotNull(bot.Step(0.05f).Forced);
    }

    [Fact]
    public void The_window_never_lasts_past_the_view_lag_cap_after_the_event()
    {
        var bot = Walked();
        _motion.SetRoundTrip(bot.Id, Tuning.ViewLagCapTicks);
        _motion.Hitstun(bot.Id, Flinch(bot.Own + 1, ticks: 120), bot.Server);
        for (var i = 0; i < Tuning.ViewLagCapTicks - 1; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.05f).Outcome);
        Assert.NotNull(bot.Step(0.05f).Forced);
    }

    [Fact]
    public void A_fresh_client_joining_during_the_reaction_gets_one_forced_state_with_it_from_its_start_point()
    {
        var bot = Walked();
        var reaction = Flinch(bot.Own + 1, ticks: 60);
        _motion.Hitstun(bot.Id, reaction, bot.Server);
        var start = _motion.ReactionStartOf(bot.Id);
        bot.Sequence = 0;
        bot.Server += 5;
        bot.Join();
        var forced = _motion.ReactionOnJoin(bot.Id, bot.Server);
        Assert.Equal(reaction, forced!.Reaction);
        Assert.Equal(start, forced.Pose);
        bot.Server += 60;
        Assert.Null(_motion.ReactionOnJoin(bot.Id, bot.Server));
    }

    [Fact]
    public void A_limit_break_during_the_reaction_carries_it_and_counts_as_its_one_forced_state()
    {
        var bot = Walked();
        // A knockback of 5 m over 3 ticks: inside its path, but faster than the knockback's cap.
        _motion.Hitstun(bot.Id, Flinch(bot.Own + 1, distance: 5, knockTicks: 3, ticks: 60, hitStop: 0), bot.Server);
        var broke = bot.Step(1.5f, MotorKind.Knockback);
        Assert.Equal(MotionOutcome.Forced, broke.Outcome);
        Assert.Equal(MotionLimit.Speed, broke.Broken);
        bot.Applied = broke.Forced!.Id;
        Assert.NotNull(broke.Forced.Reaction);
        for (var i = 0; i < 10; i++) Assert.Null(bot.Step(0.5f).Forced);
    }

    [Fact]
    public void A_knockback_has_its_own_cap_only_during_a_reaction()
    {
        // 8.4 m/s: a boss's knockback, above the walk's cap with its slack (7.5 m/s).
        var bot = Walked();
        _motion.Hitstun(bot.Id, Flinch(bot.Own + 1, distance: 5, knockTicks: 36, ticks: 60, hitStop: 0), bot.Server);
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.14f, MotorKind.Knockback).Outcome);

        var other = new MotionBot(_motion, 2);
        other.Join();
        for (var i = 0; i < 5; i++) other.Step(0.05f);
        Assert.Equal(MotionLimit.Speed, other.Step(0.14f * 5, MotorKind.Knockback, ticks: 5).Broken);
    }

    [Fact]
    public void A_player_held_down_moves_no_more_and_back_up_its_next_report_is_judged_as_a_first_one()
    {
        var bot = Walked();
        var body = _motion.PoseOf(bot.Id);
        _motion.SetDown(bot.Id, true);
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Down, bot.Step(0.5f).Outcome);
        Assert.Equal(body, _motion.PoseOf(bot.Id));
        _motion.SetDown(bot.Id, false);
        bot.X = body!.Value.X;
        bot.Own += 600;
        bot.Server += 600;
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.05f).Outcome);
    }
}
