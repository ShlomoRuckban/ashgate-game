using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

public class ForcedStateTests
{
    private static readonly MotionTuning Tuning = new();

    private readonly List<string> _log = [];

    private DungeonMotion Motion() => new(Tuning, new DodgeTuning(), _ => null, _log.Add);

    [Fact]
    public void A_hits_cancel_tick_takes_back_from_the_hit_when_earlier_than_the_round_trip_but_never_past_the_cap()
    {
        // A fresh record each: an unacknowledged earlier forced state would keep its own cancel tick in force.
        ForcedStates Forced() => new(Tuning);
        var pose = MotionBot.Pose(0);
        Assert.Equal(94, Forced().Force(pose, 100, 6).CancelFromTick);
        Assert.Equal(94, Forced().Force(pose, 100, 6, cancelFrom: 98).CancelFromTick);
        Assert.Equal(90, Forced().Force(pose, 100, 6, cancelFrom: 90).CancelFromTick);
        Assert.Equal(100 - Tuning.ViewLagCapTicks, Forced().Force(pose, 100, 6, cancelFrom: 10).CancelFromTick);
        var reaction = new ReactionState(ReactionKind.Flinch, 95, 0, 1, 0, 1, 8, 20);
        Assert.Equal(reaction, Forced().Force(pose, 100, 6, reaction: reaction).Reaction);
    }

    [Fact]
    public void A_reactions_forced_state_cancels_from_exactly_its_tick_within_the_cap_and_the_send_tick()
    {
        ForcedStates Forced() => new(Tuning);
        var pose = MotionBot.Pose(0);
        ReactionState At(long from) => new(ReactionKind.Flinch, from, 0, 1, 0, 1, 8, 20);
        Assert.Equal(98, Forced().Force(pose, 100, 6, reaction: At(98)).CancelFromTick);
        Assert.Equal(98, Forced().Force(pose, 100, 6, cancelFrom: 98, reaction: At(98)).CancelFromTick);
        Assert.Equal(90, Forced().Force(pose, 100, 6, reaction: At(90)).CancelFromTick);
        Assert.Equal(100, Forced().Force(pose, 100, 6, reaction: At(103)).CancelFromTick);
        Assert.Equal(100 - Tuning.ViewLagCapTicks, Forced().Force(pose, 100, 6, reaction: At(10)).CancelFromTick);
    }

    /// <summary>
    /// A bot with a 6-tick round trip that walked a second, then broke the speed cap once: forced state 1 is out, unacknowledged.
    /// </summary>
    private (DungeonMotion Motion, MotionBot Bot, ForcedStateMessage Forced) Broken()
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        motion.SetRoundTrip(bot.Id, 6);
        for (var i = 0; i < 60; i++) bot.Step(0.1f);
        var result = bot.Step(5f);
        Assert.Equal(MotionOutcome.Forced, result.Outcome);
        return (motion, bot, result.Forced!);
    }

    [Fact]
    public void A_client_that_never_acknowledges_stays_frozen_on_the_server_and_its_reports_are_judged_by_nothing()
    {
        var (motion, bot, forced) = Broken();
        // It keeps reporting applied id 0, from 20 m away: every report is stale, none moves the server pose or breaks a limit.
        bot.X += 20;
        for (var i = 0; i < 10; i++)
        {
            var result = bot.Step(0.1f, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge);
            Assert.Equal(MotionOutcome.StaleForced, result.Outcome);
            Assert.Empty(result.Starts);
        }
        Assert.Equal(forced.Pose, motion.PoseOf(bot.Id));
        Assert.Equal(1, motion.BreaksOf(bot.Id));
        Assert.True(motion.ForcedOf(bot.Id)!.Pending);
    }

    [Fact]
    public void An_unacknowledged_forced_state_is_sent_again_within_the_limit_with_the_same_id_and_pose_then_the_player_is_dropped()
    {
        var (motion, bot, forced) = Broken();
        var resends = new List<(long Tick, IMessage Message)>();
        long? dropped = null;
        for (var t = bot.Server + 1; t <= bot.Server + 200 && dropped is null; t++)
        {
            var step = motion.Step(t);
            resends.AddRange(step.Sends.Select(s => (t, s.Message)));
            if (step.Drops.Count > 0) dropped = t;
        }
        Assert.Equal(Tuning.ForcedResendCap, resends.Count);
        Assert.Equal(bot.Server + Tuning.ForcedAckLimitTicks, resends[0].Tick);
        Assert.All(resends, r => Assert.Equal(forced, r.Message));
        Assert.Equal(bot.Server + (Tuning.ForcedResendCap + 1) * Tuning.ForcedAckLimitTicks, dropped);
        Assert.Equal(Tuning.ForcedResendCap, _log.Count(l => l.Contains(DungeonMotion.ResendLine)));
        Assert.Single(_log, l => l.Contains(DungeonMotion.DropLine));

        // The drop comes once: no more re-sends, drops or lines while the player is away, and its record stays.
        for (var t = dropped!.Value + 1; t <= dropped.Value + 10 * Tuning.ForcedAckLimitTicks; t++)
        {
            var step = motion.Step(t);
            Assert.Empty(step.Sends);
            Assert.Empty(step.Drops);
        }
        Assert.Single(_log, l => l.Contains(DungeonMotion.DropLine));
        Assert.True(motion.ForcedOf(bot.Id)!.Dropped);

        // Its reconnect inside the window gets the same id in its welcome, and the next forced state goes on from it.
        bot.Server = dropped.Value + 300;
        bot.Own = bot.Server;
        Assert.Equal(forced.Id, bot.Join());
        Assert.False(motion.ForcedOf(bot.Id)!.Dropped);
        Assert.Equal(forced.Id + 1, motion.Force(bot.Id, MotionBot.Pose(0), bot.Server, "test")!.Id);
    }

    [Fact]
    public void The_resends_outlast_a_30_tick_stall_without_a_drop()
    {
        var (motion, bot, forced) = Broken();
        // About 1.6 to 1.9 s before a drop (the plan's estimate), far over a 30-tick stall.
        Assert.InRange((Tuning.ForcedResendCap + 1) * Tuning.ForcedAckLimitTicks, 96, 114);
        for (var t = bot.Server + 1; t <= bot.Server + 30; t++) Assert.Empty(motion.Step(t).Drops);
        bot.Server += 30;
        bot.Apply(forced);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
    }

    [Fact]
    public void A_report_naming_an_id_above_the_latest_sent_is_refused_and_counted_and_the_player_stays()
    {
        var (motion, bot, _) = Broken();
        bot.Applied = 2;
        Assert.Equal(MotionOutcome.Refused, bot.Step(0.1f).Outcome);
        Assert.Equal(1, motion.RefusedReports);
        Assert.NotNull(motion.PoseOf(bot.Id));
    }

    [Fact]
    public void The_first_report_naming_the_latest_id_acknowledges_it_and_is_judged_from_the_forced_pose()
    {
        var (motion, bot, forced) = Broken();
        for (var i = 0; i < 3; i++) bot.Step(0.1f);
        bot.Apply(forced);
        var ack = bot.Step(0.1f);
        Assert.Equal(MotionOutcome.Taken, ack.Outcome);
        var state = motion.ForcedOf(bot.Id)!;
        Assert.False(state.Pending);
        Assert.Equal(bot.Own, state.AcknowledgedTick);
        Assert.Equal(MotionBot.Pose(forced.Pose.X + 0.1f), motion.PoseOf(bot.Id));
        Assert.Empty(motion.Step(bot.Server + Tuning.ForcedAckLimitTicks * 2).Sends);
    }

    [Fact]
    public void An_acknowledgement_after_a_long_unacknowledged_window_is_judged_afresh_from_the_forced_pose()
    {
        var (motion, bot, forced) = Broken();
        for (var i = 0; i < 90; i++) Assert.Equal(MotionOutcome.StaleForced, bot.Step(0.1f).Outcome);
        bot.Apply(forced);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        Assert.Equal(1, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void The_acknowledging_own_tick_is_never_earlier_than_the_send_tick_plus_the_minimum_delay()
    {
        var (motion, bot, forced) = Broken();
        bot.Apply(forced);
        var report = bot.Build(0) with { OwnTick = forced.ServerTick - 5 };
        report = report with { Frames = new ValueList<ReportedInput>([MotionBot.Frame(report.OwnTick)]), Starts = ValueList<ReportedStart>.Empty };
        Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(forced.ServerTick + Tuning.MinOneWayDelayTicks, motion.ForcedOf(bot.Id)!.AcknowledgedTick);
    }

    [Fact]
    public void Starts_and_presses_stamped_inside_the_window_before_the_acknowledgement_are_refused()
    {
        var (motion, bot, forced) = Broken();
        // The acknowledging report repeats a dodge press and an attack start of the two ticks before it (the client
        // started them before it applied the move): refused, so the press can't back a dodge either.
        bot.Build(0, presses: [CommandKind.Dodge]);
        bot.Build(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a");
        bot.Apply(forced);
        var ack = bot.Step(0);
        Assert.Equal(MotionOutcome.Taken, ack.Outcome);
        Assert.Single(ack.RefusedStarts);
        Assert.Empty(ack.Starts);
        Assert.Equal(1, ack.RefusedPresses);
        Assert.Equal(2, motion.RefusedActionsOf(bot.Id));
        // A dodge the client's buffer fires from that press is refused, not broken: it keeps its movement but has no i-frames.
        var dodge = bot.Step(0.2f, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, dodge.Outcome);
        Assert.Single(dodge.RefusedStarts);
        Assert.Null(motion.HistoryOf(bot.Id)!.Newest!.Value.DodgeStartTick);
        Assert.Equal(1, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void Starts_after_the_acknowledgement_are_taken()
    {
        var (_, bot, forced) = Broken();
        bot.Apply(forced);
        bot.Step(0);
        bot.Step(0, presses: [CommandKind.Dodge]);
        var dodge = bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, dodge.Outcome);
        Assert.Single(dodge.Starts);
    }

    [Fact]
    public void A_request_is_held_while_unacknowledged_refused_past_the_limit_or_before_the_acknowledgement_and_accepted_otherwise()
    {
        var (motion, bot, forced) = Broken();
        Assert.Equal(RequestGate.Accept, motion.JudgeRequest(bot.Id, forced.CancelFromTick - 1, bot.Server));
        Assert.Equal(RequestGate.Hold, motion.JudgeRequest(bot.Id, forced.CancelFromTick, bot.Server));
        Assert.Equal(RequestGate.Hold, motion.JudgeRequest(bot.Id, bot.Server, bot.Server + Tuning.ForcedAckLimitTicks - 1));
        Assert.Equal(RequestGate.Refuse, motion.JudgeRequest(bot.Id, bot.Server, bot.Server + Tuning.ForcedAckLimitTicks));

        bot.Server += 5;
        bot.Own += 5;
        bot.Apply(forced);
        bot.Step(0);
        var ackTick = motion.ForcedOf(bot.Id)!.AcknowledgedTick!.Value;
        Assert.Equal(RequestGate.Refuse, motion.JudgeRequest(bot.Id, ackTick - 1, bot.Server));
        Assert.Equal(RequestGate.Accept, motion.JudgeRequest(bot.Id, ackTick, bot.Server));
        Assert.Equal(RequestGate.Refuse, motion.JudgeRequest(99, ackTick, bot.Server));
    }

    [Fact]
    public void With_two_unacknowledged_forced_states_only_the_higher_id_needs_acknowledging_and_both_are_logged()
    {
        var (motion, bot, first) = Broken();
        var second = motion.Force(bot.Id, MotionBot.Pose(-3), bot.Server + 2, "room sealed")!;
        Assert.Equal(first.Id + 1, second.Id);
        Assert.Equal(MotionBot.Pose(-3), motion.PoseOf(bot.Id));
        Assert.Equal(2, _log.Count(l => l.Contains("forced state")));
        bot.Server += 2;
        bot.Apply(first);
        Assert.Equal(MotionOutcome.StaleForced, bot.Step(0).Outcome);
        bot.Apply(second);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        Assert.False(motion.ForcedOf(bot.Id)!.Pending);
    }

    [Fact]
    public void A_fresh_client_process_gets_the_latest_id_in_its_welcome_and_its_first_report_is_taken()
    {
        var (motion, bot, forced) = Broken();
        var reconnect = new MotionBot(motion) { Server = bot.Server + 120, Own = bot.Server + 120, X = forced.Pose.X };
        var latest = reconnect.Join();
        Assert.Equal(forced.Id, latest);
        Assert.False(motion.ForcedOf(bot.Id)!.Pending);
        reconnect.Applied = latest;
        Assert.Equal(MotionOutcome.Taken, reconnect.Step(0.1f).Outcome);
        Assert.Empty(motion.Step(reconnect.Server + 100).Drops);
    }

    [Fact]
    public void Forced_state_ids_count_per_player_and_go_on_across_joins()
    {
        var (motion, bot, forced) = Broken();
        var other = new MotionBot(motion, id: 2);
        Assert.Equal(0u, other.Join());
        bot.Join();
        Assert.Equal(forced.Id + 1, motion.Force(bot.Id, MotionBot.Pose(0), bot.Server, "teleport")!.Id);
        Assert.Equal(1u, motion.Force(other.Id, MotionBot.Pose(0), bot.Server, "teleport")!.Id);
        Assert.Null(motion.Force(99, MotionBot.Pose(0), bot.Server, "teleport"));
    }

    [Fact]
    public void The_cancel_window_is_the_measured_round_trip_at_most_the_view_lag_cap()
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        motion.SetRoundTrip(bot.Id, 6);
        Assert.Equal(bot.Server - 6, motion.Force(bot.Id, MotionBot.Pose(0), bot.Server, "test")!.CancelFromTick);
        motion.SetRoundTrip(bot.Id, 500);
        Assert.Equal(bot.Server - Tuning.ViewLagCapTicks, motion.Force(bot.Id, MotionBot.Pose(0), bot.Server, "test")!.CancelFromTick);
    }

    [Fact]
    public void The_acknowledging_report_is_judged_over_the_ticks_since_the_forced_state_went_out()
    {
        var (_, bot, forced) = Broken();
        bot.Apply(forced);
        // One server tick after the forced state, a report that moved 30 ticks' walk is over what one tick allows.
        Assert.Equal(MotionLimit.Speed, bot.Step(30 * 0.1f).Broken);

        var (_, late, lateForced) = Broken();
        for (var i = 0; i < 9; i++) late.Step(0.1f);
        late.Apply(lateForced);
        Assert.Equal(MotionOutcome.Taken, late.Step(10 * 0.1f).Outcome);
    }

    [Fact]
    public void A_forced_state_keeps_the_clock_bank()
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) bot.Step(0.1f);
        // Two reports a server tick drain the bank (each is judged over at least one tick), then one breaks the speed cap.
        for (var i = 0; i < 80; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, serverTicks: i % 2).Outcome);
        var forced = bot.Step(5f).Forced!;
        bot.Apply(forced);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        // The drained bank is still drained: a burst of 30 reports on one server tick breaks the clock's rate.
        MotionResult? burst = null;
        for (var i = 0; i < 30 && burst is not { Outcome: MotionOutcome.Forced }; i++) burst = bot.Step(0.1f, serverTicks: 0);
        Assert.Equal(MotionLimit.OwnTickRate, burst!.Broken);
    }

    [Fact]
    public void A_start_in_a_breaking_report_is_judged_once_and_the_forced_state_ends_every_action()
    {
        var (motion, bot, forced) = Broken();
        bot.Apply(forced);
        // Past the dodge buffer after the acknowledgement, so no press the window refused could back a start.
        for (var i = 0; i < 12; i++) bot.Step(0);
        // A dodge start with no press breaks the limit. Its report arrives 3 server ticks on, and with no round trip measured
        // the cancel window starts after the start, so the window doesn't refuse it.
        motion.SetRoundTrip(bot.Id, 0);
        var noPress = bot.Step(0, MotorKind.Dodge, serverTicks: 3, start: StartKind.Dodge);
        Assert.Equal(MotionLimit.DodgeWithoutPress, noPress.Broken);
        bot.Apply(noPress.Forced!);
        // The acknowledging report still repeats that start with its redundant frames: seen, not judged again.
        var ack = bot.Step(0);
        Assert.Equal(MotionOutcome.Taken, ack.Outcome);
        Assert.Empty(ack.Starts);
        Assert.Empty(ack.RefusedStarts);

        // A dodge running when a forced state comes is ended: a new dodge right after the acknowledgement isn't too soon.
        var (dodging, dodger, _) = Broken();
        var first = dodging.ForcedOf(dodger.Id)!.Latest!;
        dodger.Apply(first);
        dodger.Step(0);
        dodger.Step(0, presses: [CommandKind.Dodge]);
        dodger.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        var moved = dodging.Force(dodger.Id, MotionBot.Pose(dodger.X), dodger.Server, "room sealed")!;
        dodger.Apply(moved);
        dodger.Step(0);
        dodger.Step(0, presses: [CommandKind.Dodge]);
        Assert.Equal(MotionOutcome.Taken, dodger.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Outcome);
    }

    [Fact]
    public void A_forced_state_in_mid_air_keeps_the_rise_base_so_breaks_cant_climb()
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) bot.Step(0.1f);
        // Launch states: a steady climb, which an air span's fall under gravity wouldn't allow.
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Launch, dy: 0.15f).Outcome);
        var forced = bot.Step(5f, MotorKind.Air).Forced!;
        Assert.Equal(1.5f, forced.Pose.Y, 3);
        bot.Apply(forced);
        // From the forced pose 1.5 m up, still airborne: the jump's rise counts from the ground it left, not from there.
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Launch, dy: 0.15f).Outcome);
        Assert.Equal(MotionLimit.Rise, bot.Step(0, MotorKind.Launch, dy: 0.15f).Broken);

        // A move by the server puts it somewhere new: the rise counts afresh from there.
        var moved = new MotionBot(motion, id: 2);
        moved.Join();
        for (var i = 0; i < 60; i++) moved.Step(0.1f);
        for (var i = 0; i < 10; i++) moved.Step(0, MotorKind.Launch, dy: 0.15f);
        moved.Apply(motion.Force(moved.Id, MotionBot.Pose(moved.X, 5), moved.Server, "room sealed")!);
        for (var i = 0; i < 8; i++) Assert.Equal(MotionOutcome.Taken, moved.Step(0, MotorKind.Launch, dy: 0.15f).Outcome);
    }

    [Fact]
    public void Presses_in_a_breaking_report_dont_come_back_with_the_next_reports_redundant_frames()
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) bot.Step(0.1f);
        // No round trip measured: the window starts at the break, after the press.
        motion.SetRoundTrip(bot.Id, 0);
        var broken = bot.Step(5f, presses: [CommandKind.Guard]);
        var press = bot.Own;
        Assert.Equal(MotionOutcome.Forced, broken.Outcome);
        bot.Apply(broken.Forced!);
        var ack = bot.Step(0);
        Assert.Equal(MotionOutcome.Taken, ack.Outcome);
        Assert.DoesNotContain(ack.Frames, f => f.Tick == press);
        Assert.Null(motion.HistoryOf(bot.Id)!.Newest!.Value.GuardPressTick);
    }

    [Fact]
    public void Newer_forced_states_before_an_acknowledgement_dont_put_off_the_drop()
    {
        var (motion, bot, _) = Broken();
        var start = bot.Server;
        long? dropped = null;
        // A room seals every 10 ticks, sooner than the acknowledgement limit, while the client never answers.
        for (var t = start + 1; t <= start + 400 && dropped is null; t++)
        {
            if ((t - start) % 10 == 0) motion.Force(bot.Id, MotionBot.Pose(0), t, "room sealed");
            if (motion.Step(t).Drops.Count > 0) dropped = t;
        }
        Assert.Equal(start + (Tuning.ForcedResendCap + 1) * Tuning.ForcedAckLimitTicks, dropped);
    }

    [Fact]
    public void A_client_applying_each_forced_state_of_a_fast_chain_is_not_dropped()
    {
        var (motion, bot, first) = Broken();
        var start = bot.Server;
        var sent = new Dictionary<long, ForcedStateMessage> { [start] = first };
        var dropped = new List<long>();
        // A forced state every 10 ticks; the client applies each 12 ticks after its send, so its reports always name the one before the latest.
        for (var t = start + 1; t <= start + 400; t++)
        {
            if ((t - start) % 10 == 0 && t <= start + 200) sent[t] = motion.Force(bot.Id, MotionBot.Pose(0), t, "room sealed")!;
            if (sent.TryGetValue(t - 12, out var applying))
            {
                bot.Apply(applying);
                bot.Server = t - 1;
                var result = bot.Step(0);
                Assert.Equal(applying.Id == motion.ForcedOf(bot.Id)!.LatestId ? MotionOutcome.Taken : MotionOutcome.StaleForced, result.Outcome);
            }
            if (motion.Step(t).Drops.Count > 0) dropped.Add(t);
        }
        Assert.Empty(dropped);
        Assert.False(motion.ForcedOf(bot.Id)!.Pending);
    }

    [Fact]
    public void A_newer_forced_state_keeps_the_earliest_cancel_tick_still_in_force()
    {
        var (motion, bot, first) = Broken();
        // Unacknowledged: the client may only ever apply the second, so it takes back from the first's cancel tick.
        motion.SetRoundTrip(bot.Id, 0);
        var second = motion.Force(bot.Id, MotionBot.Pose(0), bot.Server + 5, "room sealed")!;
        Assert.Equal(first.CancelFromTick, second.CancelFromTick);

        // Acknowledged: its window still refuses a start held back in it after another forced state is acknowledged.
        var (held, heldBot, heldFirst) = Broken();
        heldBot.Apply(heldFirst);
        heldBot.Step(0);
        held.SetRoundTrip(heldBot.Id, 0);
        heldBot.Server += 5;
        heldBot.Own += 5;
        heldBot.Apply(held.Force(heldBot.Id, MotionBot.Pose(heldBot.X), heldBot.Server, "room sealed")!);
        heldBot.Step(0);
        var report = heldBot.Build(0);
        report = report with { Starts = new ValueList<ReportedStart>([new ReportedStart(heldFirst.CancelFromTick + 1, StartKind.Attack, "a")]) };
        var result = heldBot.Send(report);
        Assert.Equal(MotionOutcome.Taken, result.Outcome);
        Assert.Empty(result.Starts);
        Assert.Single(result.RefusedStarts);
        Assert.Equal(RequestGate.Refuse, held.JudgeRequest(heldBot.Id, heldFirst.CancelFromTick + 1, heldBot.Server));
    }

    [Fact]
    public void A_lost_acknowledging_report_doesnt_refuse_what_the_client_started_after_applying()
    {
        var (motion, bot, forced) = Broken();
        bot.Apply(forced);
        // The report built right after applying carries a dodge press, and is lost; the next one starts the dodge.
        bot.Build(0, presses: [CommandKind.Dodge]);
        var applied = bot.Own;
        var dodge = bot.Step(0.2f, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, dodge.Outcome);
        Assert.Equal(applied, motion.ForcedOf(bot.Id)!.AcknowledgedTick);
        Assert.Single(dodge.Starts);
        Assert.Empty(dodge.RefusedStarts);
    }

    [Fact]
    public void An_interaction_after_the_client_applied_the_move_waits_for_the_acknowledgement_then_stands()
    {
        var (motion, bot, forced) = Broken();
        bot.Apply(forced);
        // Stamped on the tick the client applied the move, arriving before any report naming it: held, not judged at a pose
        // the client is taking back.
        var applied = bot.Own + 1;
        Assert.Equal(RequestGate.Hold, motion.JudgeRequest(bot.Id, applied, bot.Server + 1));
        bot.Build(0);
        bot.Step(0);
        Assert.Equal(RequestGate.Accept, motion.JudgeRequest(bot.Id, applied, bot.Server));
        Assert.Equal(RequestGate.Refuse, motion.JudgeRequest(bot.Id, applied - 1, bot.Server));
        // One stamped before the cancel tick stands all along, as the client's actions from then do.
        Assert.Equal(RequestGate.Accept, motion.JudgeRequest(bot.Id, forced.CancelFromTick - 1, bot.Server));
    }
}
