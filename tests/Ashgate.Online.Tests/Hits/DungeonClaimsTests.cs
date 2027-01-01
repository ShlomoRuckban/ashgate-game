using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Hits;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Online.Tests.Motion;

namespace Ashgate.Online.Tests.Hits;

public class DungeonClaimsTests
{
    private static readonly MotionTuning Tuning = new();
    private static readonly HitTuning Hits = new();
    private static readonly EnemyRef Grunt = new(0, 1);

    private readonly List<string> _log = [];
    private readonly DungeonMotion _motion;
    private readonly TargetHistory _targets = new(Tuning.HistoryTicks);
    private DungeonClaims _claims;

    public DungeonClaimsTests()
    {
        _motion = new DungeonMotion(Tuning, new DodgeTuning(), Timing, _log.Add);
        _claims = new DungeonClaims(Hits, _motion, _targets, Actions, _log.Add);
    }

    // "l1": a basic attack, one hit; "s": a skill with three; "x": frame data but no hits.
    private static ActionTiming? Timing(string id) => id is "l1" or "s" or "x" ? new ActionTiming(12, 30) : null;

    private static ActionHits? Actions(long player, StartKind kind, string id) => id switch
    {
        "l1" => new ActionHits(["l1"], 20, 3f),
        "s" => new ActionHits(["s.h1", "s.h2", "s.h3"], 30, 3f),
        _ => null,
    };

    /// <summary>A joined bot that walked a second, with the grunt 1 m in front of it (upright since tick 0).</summary>
    private MotionBot Walked(long id = 1)
    {
        var bot = new MotionBot(_motion, id);
        bot.Join();
        for (var i = 0; i < 60; i++)
        {
            var result = bot.Step(0.1f);
            Assert.Equal(MotionOutcome.Taken, result.Outcome);
            _claims.Reported(bot.Id, result, bot.Server);
        }
        _targets.Record(Grunt, 0, TargetPosture.Upright, bot.X + 1, 0, 0);
        return bot;
    }

    /// <summary>An attack start report, its result handed to the claims; returns the start's tick as sent.</summary>
    private long Attack(MotionBot bot, string action = "l1", int expectedOpened = 1)
    {
        var result = bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: action);
        Assert.Equal(MotionOutcome.Taken, result.Outcome);
        var opened = _claims.Reported(bot.Id, result, bot.Server);
        Assert.Equal(expectedOpened, opened.Count);
        return bot.Own;
    }

    private static HitClaimMessage Claim(long start, long own, long? view = null, string attack = "l1", int hit = 0,
        TargetPosture seen = TargetPosture.Upright, params EnemyRef[] targets) =>
        new(start, hit, attack, own, view ?? own, new ValueList<ClaimTarget>(
            (targets.Length == 0 ? [Grunt] : targets).Select(t => new ClaimTarget(t.Room, t.EnemyId, seen))));

    private static ClaimVerdict Only(ClaimStep step) => Assert.Single(step.Dropped).Claim.Verdict;

    [Fact]
    public void A_taken_attack_start_opens_its_hit_and_a_claim_on_it_becomes_ready()
    {
        var bot = Walked();
        var start = Attack(bot);
        Assert.Equal(1, _claims.Submit(bot.Id, Claim(start, start), bot.Server));
        var step = _claims.Step(bot.Server);
        var ready = Assert.Single(step.Ready);
        Assert.Equal((bot.Id, start, 0, "l1", Grunt), (ready.PlayerId, ready.StartTick, ready.Hit, ready.AttackId, ready.Target));
        Assert.Equal(start, ready.AttackerAt.OwnTick);
        Assert.Empty(step.Dropped);
        Assert.Equal(1, _claims.OpenedOf(bot.Id));
    }

    [Fact]
    public void A_skill_start_opens_one_activation_per_hit_with_its_own_attack_id()
    {
        var bot = Walked();
        var result = bot.Step(0, MotorKind.Attack, start: StartKind.Skill, actionId: "s");
        var opened = _claims.Reported(bot.Id, result, bot.Server);
        Assert.Equal(["s.h1", "s.h2", "s.h3"], opened.Select(o => o.AttackId));
        Assert.Equal([0, 1, 2], opened.Select(o => o.Hit));
        Assert.Equal(3, opened.Select(o => o.ActivationId).Distinct().Count());
        _claims.Submit(bot.Id, Claim(bot.Own, bot.Own, attack: "s.h2", hit: 1), bot.Server);
        Assert.Equal("s.h2", Assert.Single(_claims.Step(bot.Server).Ready).AttackId);
    }

    [Fact]
    public void A_dodge_start_or_a_start_the_data_has_no_hits_for_opens_nothing()
    {
        var bot = Walked();
        var dodge = bot.Step(0, MotorKind.Walk, presses: [CommandKind.Dodge]);
        Assert.Empty(_claims.Reported(bot.Id, dodge, bot.Server));
        var started = bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Single(started.Starts);
        Assert.Empty(_claims.Reported(bot.Id, started, bot.Server));
        for (var i = 0; i < 30; i++) bot.Step(0);
        Attack(bot, "x", expectedOpened: 0);
        Assert.Equal(1, _claims.UnknownStarts);
        Assert.Equal(0, _claims.OpenedOf(bot.Id));
    }

    [Fact]
    public void The_lookup_is_asked_with_the_player_so_a_start_it_refuses_for_that_player_opens_nothing()
    {
        var asked = new List<long>();
        _claims = new DungeonClaims(Hits, _motion, _targets, (player, kind, id) =>
        {
            asked.Add(player);
            return player == 1 ? Actions(player, kind, id) : null;
        }, _log.Add);
        var one = Walked(1);
        var two = Walked(2);
        Attack(one);
        Attack(two, expectedOpened: 0);
        Assert.Equal([1L, 2L], asked);
    }

    [Fact]
    public void A_start_refused_inside_a_carried_spacing_opens_nothing_and_its_claims_are_dropped_and_counted()
    {
        var bot = Walked();
        Attack(bot);
        // A teleport breaks a limit; the forced state carries the attack's spacing.
        var broken = bot.Step(15);
        Assert.Equal(MotionOutcome.Forced, broken.Outcome);
        _claims.Reported(bot.Id, broken, bot.Server);
        bot.Apply(broken.Forced!);
        var refused = bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "l1");
        Assert.Single(refused.RefusedStarts);
        Assert.Empty(_claims.Reported(bot.Id, refused, bot.Server));
        var refusedTick = bot.Own;
        // A later report is in, so no start of that tick can still be on its way.
        Reported(bot, 0, MotorKind.Walk);
        _claims.Submit(bot.Id, Claim(refusedTick, refusedTick), bot.Server);
        Assert.Equal(ClaimVerdict.UnknownActivation, Only(_claims.Step(bot.Server)));
        Assert.Equal(1, _claims.Dropped(ClaimVerdict.UnknownActivation));
        Assert.Equal(1, _claims.DroppedOf(bot.Id));
    }

    [Fact]
    public void A_claim_naming_an_activation_never_opened_is_dropped_and_counted()
    {
        var bot = Walked();
        var other = Walked(2);
        var start = Attack(bot);
        // Both players' reports after that tick are in, so no claim can be waiting for a start still on its way.
        Reported(bot, 0);
        Reported(other, 0.1f, MotorKind.Walk);
        Reported(other, 0.1f, MotorKind.Walk);
        Assert.Equal(start + 1, other.Own);
        _claims.Submit(bot.Id, Claim(start - 1, start), bot.Server);
        _claims.Submit(bot.Id, Claim(start, start, hit: 1), bot.Server);
        // Another player can't claim with this player's activation.
        _claims.Submit(other.Id, Claim(start, start), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(3, step.Dropped.Count(d => d.Claim.Verdict == ClaimVerdict.UnknownActivation));
        Assert.Empty(step.Ready);
        Assert.Equal(3, _claims.Dropped(ClaimVerdict.UnknownActivation));
        Assert.Equal(1, _claims.DroppedOf(other.Id));
    }

    [Fact]
    public void A_claim_naming_another_attack_than_its_activation_s_is_dropped_and_counted()
    {
        var bot = Walked();
        var start = Attack(bot);
        _claims.Submit(bot.Id, Claim(start, start, attack: "s.h1"), bot.Server);
        Assert.Equal(ClaimVerdict.AttackMismatch, Only(_claims.Step(bot.Server)));
        Assert.Equal(1, _claims.Dropped(ClaimVerdict.AttackMismatch));
    }

    [Fact]
    public void The_owner_s_close_lets_earlier_claims_resolve_drops_later_ones_and_ends_the_activation_once_nothing_waits()
    {
        var bot = Walked();
        var start = Attack(bot);
        // This claim's tick has no report yet (it is late), so it waits.
        var late = bot.Build(0, MotorKind.Attack);
        _claims.Submit(bot.Id, Claim(start, start + 1), bot.Server);
        Assert.True(_claims.Close(bot.Id, new ActivationClosedMessage(start, 0, start + 1)));
        var step = _claims.Step(bot.Server);
        Assert.Empty(step.Ended);
        Assert.Equal(1, _claims.WaitingCount);

        _claims.Submit(bot.Id, Claim(start, start + 1), bot.Server);
        Assert.Equal(MotionOutcome.Taken, bot.Send(late).Outcome);
        step = _claims.Step(bot.Server);
        Assert.Single(step.Ready);
        Assert.Equal(ClaimVerdict.Closed, Only(step));
        Assert.Single(step.Ended);
        Assert.False(_claims.Close(bot.Id, new ActivationClosedMessage(start, 0, start + 2)));
    }

    [Fact]
    public void An_activation_never_closed_closes_at_its_cap_and_later_claims_are_dropped()
    {
        var bot = Walked();
        var start = Attack(bot);
        Reported(bot, 0);
        // Cap: the start's clamped tick plus the window (the data's 20 ticks, the hit-stop allowance, the slack), the hold and the
        // re-send allowance.
        var cap = start + 20 + Hits.HitStopAllowanceTicks + Hits.WindowSlackTicks + Tuning.ViewLagCapTicks + Hits.ResendAllowanceTicks;
        Assert.Empty(_claims.Step(cap - 1).Ended);
        Assert.Equal(1, _claims.ActivationCount);
        Assert.Single(_claims.Step(cap).Ended);
        Assert.Equal(0, _claims.ActivationCount);
        _claims.Submit(bot.Id, Claim(start, start + 10), cap);
        Assert.Equal(ClaimVerdict.Closed, Only(_claims.Step(cap)));
        // Forgotten after its cap: a claim then names nothing.
        _claims.Step(cap + 1);
        _claims.Submit(bot.Id, Claim(start, start + 10), cap + 1);
        Assert.Equal(ClaimVerdict.UnknownActivation, Only(_claims.Step(cap + 1)));
    }

    [Fact]
    public void A_claim_past_the_window_of_its_data_and_the_hit_stop_allowance_is_dropped_and_one_inside_it_waits()
    {
        var bot = Walked();
        var start = Attack(bot);
        var lastTick = start + 20 + Hits.HitStopAllowanceTicks + Hits.WindowSlackTicks;
        Assert.Equal(1, _claims.Submit(bot.Id, Claim(start, lastTick), bot.Server));
        Assert.Equal(0, _claims.Submit(bot.Id, Claim(start, lastTick + 1), bot.Server));
        Assert.Equal(ClaimVerdict.OutsideWindow, Only(_claims.Step(bot.Server)));
    }

    [Fact]
    public void Hit_stop_never_drops_a_swing_s_later_hits()
    {
        // The swing's first hit froze its owner for the longest hit-stop: its last hit lands 20 + 30 own ticks after the start.
        var bot = Walked();
        var start = Attack(bot);
        for (var i = 0; i < 20 + HitReaction.MaxHitStopTicks; i++) bot.Step(0, i < 20 ? MotorKind.Attack : MotorKind.Walk);
        _claims.Submit(bot.Id, Claim(start, bot.Own), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Single(step.Ready);
        Assert.Empty(step.Dropped);
    }

    [Fact]
    public void A_claim_waits_for_its_own_tick_s_report_within_the_hold_and_is_dropped_after_it()
    {
        var bot = Walked();
        var start = Attack(bot);
        // Two reports are late; the claim stamped with the second one's tick arrives first.
        var first = bot.Build(0, MotorKind.Attack);
        var second = bot.Build(0, MotorKind.Attack);
        _claims.Submit(bot.Id, Claim(start, start + 2), bot.Server);
        var arrival = bot.Server;
        Assert.Empty(_claims.Step(arrival).Ready);
        bot.Send(first);
        Assert.Empty(_claims.Step(bot.Server).Ready);
        bot.Send(second);
        var ready = Assert.Single(_claims.Step(bot.Server).Ready);
        Assert.Equal(start + 2, ready.AttackerAt.OwnTick);

        // Nothing reports any more: after the hold the claim is dropped.
        for (var i = 0; i < 3; i++) bot.Build(0, MotorKind.Attack);
        _claims.Submit(bot.Id, Claim(start, start + 5), bot.Server);
        arrival = bot.Server;
        Assert.Empty(_claims.Step(arrival + Tuning.ViewLagCapTicks - 1).Dropped);
        Assert.Equal(ClaimVerdict.NoPose, Only(_claims.Step(arrival + Tuning.ViewLagCapTicks)));
    }

    [Fact]
    public void A_claim_whose_own_tick_s_report_was_lost_reads_the_nearest_later_accepted_report_never_an_older_one()
    {
        var bot = Walked();
        var start = Attack(bot);
        bot.Build(0.1f, MotorKind.Attack);
        var lostTick = bot.Own;
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, MotorKind.Attack).Outcome);
        _claims.Submit(bot.Id, Claim(start, lostTick), bot.Server);
        var ready = Assert.Single(_claims.Step(bot.Server).Ready);
        Assert.Equal(lostTick + 1, ready.AttackerAt.OwnTick);
        Assert.Equal(bot.X, ready.AttackerAt.Pose.X, 4);
    }

    [Fact]
    public void A_target_out_of_the_action_s_reach_from_the_attacker_s_pose_at_its_own_tick_is_dropped()
    {
        var bot = Walked();
        var near = new EnemyRef(0, 2);
        var far = new EnemyRef(0, 3);
        // Reach 3 m plus 1.5 m of slack.
        _targets.Record(near, 0, TargetPosture.Upright, bot.X + 4.4f, 0, 0);
        _targets.Record(far, 0, TargetPosture.Upright, bot.X + 4.6f, 0, 0);
        var start = Attack(bot);
        _claims.Submit(bot.Id, Claim(start, start, targets: [near, far]), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(near, Assert.Single(step.Ready).Target);
        Assert.Equal(ClaimVerdict.OutOfReach, Only(step));
    }

    [Fact]
    public void The_reach_falls_back_to_the_default_for_data_with_no_or_a_bad_reach()
    {
        _claims = new DungeonClaims(Hits, _motion, _targets, (_, _, id) => id == "l1" ? new ActionHits(["l1"], 20, float.NaN) : null, _log.Add);
        var bot = Walked();
        var edge = new EnemyRef(0, 2);
        _targets.Record(edge, 0, TargetPosture.Upright, bot.X + Hits.DefaultReach + Hits.ReachSlack - 0.1f, 0, 0);
        var start = Attack(bot);
        _claims.Submit(bot.Id, Claim(start, start, targets: [edge]), bot.Server);
        Assert.Single(_claims.Step(bot.Server).Ready);
    }

    [Fact]
    public void A_client_that_never_acknowledges_a_forced_state_opens_nothing_and_its_claims_near_its_own_pose_deal_nothing()
    {
        // forced_state_never_acked with an L1 chain: after one over-cap report the bot reports 20 m away, next to a grunt, naming
        // applied id 0; its reports are stale, so no start is taken and no pose is accepted.
        var bot = Walked();
        var serverX = bot.X;
        var broken = bot.Step(15);
        Assert.Equal(MotionOutcome.Forced, broken.Outcome);
        _claims.Reported(bot.Id, broken, bot.Server);
        var grunt = new EnemyRef(0, 9);
        _targets.Record(grunt, 0, TargetPosture.Upright, bot.X + 5 + 1, 0, 0);
        for (var i = 0; i < 40; i++)
        {
            var result = bot.Step(i == 0 ? 5 : 0, MotorKind.Attack, start: i % 12 == 0 ? StartKind.Attack : null, actionId: "l1");
            Assert.Equal(MotionOutcome.StaleForced, result.Outcome);
            Assert.Empty(_claims.Reported(bot.Id, result, bot.Server));
            if (i % 12 == 0) _claims.Submit(bot.Id, Claim(bot.Own, bot.Own, targets: [grunt]), bot.Server);
            Assert.Empty(_claims.Step(bot.Server).Ready);
        }
        // Each claim waited the hold for a start that never came.
        Assert.Empty(_claims.Step(bot.Server + Tuning.ViewLagCapTicks).Ready);
        Assert.Equal(0, _claims.OpenedOf(bot.Id));
        Assert.Equal(4, _claims.Dropped(ClaimVerdict.UnknownActivation));
        Assert.Equal(0, _claims.WaitingCount);
        Assert.Equal(serverX, _motion.PoseOf(bot.Id)!.Value.X);
    }

    [Fact]
    public void A_forced_state_closes_the_activations_of_starts_at_or_after_its_cancel_tick_and_drops_their_waiting_claims()
    {
        var bot = Walked();
        _motion.SetRoundTrip(bot.Id, 10);
        var early = Attack(bot);
        for (var i = 0; i < 15; i++) bot.Step(0, MotorKind.Attack);
        var late = Attack(bot);
        // Waiting: no step has checked it yet.
        _claims.Submit(bot.Id, Claim(late, late), bot.Server);
        var broken = bot.Step(15);
        Assert.Equal(MotionOutcome.Forced, broken.Outcome);
        Assert.InRange(broken.Forced!.CancelFromTick, early + 1, late);
        _claims.Reported(bot.Id, broken, bot.Server);
        _claims.Submit(bot.Id, Claim(late, late + 1), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal([ClaimVerdict.Cancelled, ClaimVerdict.Cancelled], step.Dropped.Select(d => d.Claim.Verdict));
        Assert.Single(step.Ended);
        // The earlier start's activation stays open: its claims from before the cancel tick still count.
        _claims.Submit(bot.Id, Claim(early, early + 1), bot.Server);
        Assert.Single(_claims.Step(bot.Server).Ready);
    }

    [Fact]
    public void A_server_move_closes_the_activations_it_takes_back_too()
    {
        var bot = Walked();
        _motion.SetRoundTrip(bot.Id, 10);
        var start = Attack(bot);
        var forced = _motion.Force(bot.Id, MotionBot.Pose(0), bot.Server, "room sealed")!;
        _claims.Forced(bot.Id, forced);
        _claims.Submit(bot.Id, Claim(start, start), bot.Server);
        Assert.Equal(ClaimVerdict.Cancelled, Only(_claims.Step(bot.Server)));
    }

    [Fact]
    public void A_claim_stamped_inside_a_forced_state_s_window_is_held_while_unacknowledged_then_refused()
    {
        var bot = Walked();
        _motion.SetRoundTrip(bot.Id, 6);
        var start = Attack(bot);
        for (var i = 0; i < 10; i++) bot.Step(0, MotorKind.Attack);
        var broken = bot.Step(15);
        _claims.Reported(bot.Id, broken, bot.Server);
        var cancel = broken.Forced!.CancelFromTick;
        Assert.True(cancel > start);
        // One claim from before the cancel tick, one inside the window (its report was taken before the break).
        _claims.Submit(bot.Id, Claim(start, cancel - 1), bot.Server);
        _claims.Submit(bot.Id, Claim(start, cancel + 1), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Single(step.Ready);
        Assert.Equal(1, _claims.WaitingCount);
        bot.Apply(broken.Forced!);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        Assert.Equal(ClaimVerdict.ForcedWindow, Only(_claims.Step(bot.Server)));
    }

    [Theory]
    [InlineData(24)]
    [InlineData(30)]
    public void Starts_a_stall_bunched_onto_one_clamped_tick_keep_their_own_activations_and_windows(int stall)
    {
        var bot = Walked();
        var held = new List<PlayerReportMessage>();
        for (var i = 1; i <= stall; i++)
            held.Add(i % 12 == 1 ? bot.Build(0, MotorKind.Attack, start: StartKind.Attack, actionId: "l1") : bot.Build(0, MotorKind.Attack));
        var opened = new List<OpenedActivation>();
        var clamped = new Dictionary<long, long>();
        foreach (var report in held)
        {
            var result = bot.Send(report);
            Assert.Equal(MotionOutcome.Taken, result.Outcome);
            opened.AddRange(_claims.Reported(bot.Id, result, bot.Server));
            for (var i = 0; i < result.Starts.Count; i++) clamped[result.SentStarts[i].OwnTick] = result.Starts[i].OwnTick;
        }
        var sent = held.Where(r => r.Starts.Count > 0).Select(r => r.Starts[^1].OwnTick).Distinct().ToList();
        Assert.Equal(sent, opened.Select(o => o.StartTick));
        Assert.Contains(clamped, c => c.Key != c.Value);
        // Each start's claim, at its own tick as sent, is judged in its own window, 5 ticks into its start on the server's timeline.
        foreach (var s in sent) _claims.Submit(bot.Id, Claim(s, s + 5), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(sent.Count, step.Ready.Count);
        Assert.Empty(step.Dropped);
        foreach (var ready in step.Ready) Assert.Equal(clamped[ready.StartTick] + 5, ready.OwnTick);
    }

    [Fact]
    public void A_target_is_judged_at_the_claim_s_view_tick_and_a_seen_posture_that_differs_there_counts_a_mismatch()
    {
        var bot = Walked();
        var start = Attack(bot);
        // Upright until start - 1, downed from then on; the client showed it upright at start - 3.
        _targets.Record(Grunt, start - 1, TargetPosture.Downed, bot.X + 1, 0, 0);
        _claims.Submit(bot.Id, Claim(start, start, view: start - 3), bot.Server);
        var ready = Assert.Single(_claims.Step(bot.Server).Ready);
        Assert.Equal(TargetPosture.Upright, ready.PostureAtView);
        Assert.Equal(0, _claims.StateMismatches);
        var current = new TargetSnapshot(false, false, Team.Enemies, TargetPosture.Downed, HpLeft: 40);
        Assert.Equal(current with { Posture = TargetPosture.Upright }, ready.StateFor(current));
        // Death is final whatever the view tick saw.
        Assert.Equal(TargetPosture.Dead, ready.StateFor(current with { Posture = TargetPosture.Dead }).Posture);

        // A client that showed it downed while the server had it upright: resolved with the server's posture, counted.
        _claims.Submit(bot.Id, Claim(start, start, view: start - 3, seen: TargetPosture.Downed), bot.Server);
        ready = Assert.Single(_claims.Step(bot.Server).Ready);
        Assert.Equal(TargetPosture.Upright, ready.PostureAtView);
        Assert.Equal(1, _claims.StateMismatches);
        Assert.Equal(1, _claims.StateMismatchesOf(bot.Id));
    }

    [Fact]
    public void A_target_that_didn_t_exist_at_the_view_tick_is_dropped()
    {
        var bot = Walked();
        var start = Attack(bot);
        var spawned = new EnemyRef(1, 4);
        _targets.Record(spawned, start - 2, TargetPosture.Upright, bot.X + 1, 0, 0);
        _claims.Submit(bot.Id, Claim(start, start, view: start - 3, targets: [spawned]), bot.Server);
        Assert.Equal(ClaimVerdict.UnknownTarget, Only(_claims.Step(bot.Server)));
    }

    [Fact]
    public void A_player_s_claims_past_the_waiting_limit_are_dropped()
    {
        _claims = new DungeonClaims(Hits with { MaxWaitingClaims = 2 }, _motion, _targets, Actions, _log.Add);
        var bot = Walked();
        var start = Attack(bot);
        // The claim's report is late, so its targets wait.
        bot.Build(0, MotorKind.Attack);
        Assert.Equal(2, _claims.Submit(bot.Id, Claim(start, start + 1, targets: [new(0, 1), new(0, 2), new(0, 3)]), bot.Server));
        var step = _claims.Step(bot.Server);
        Assert.Equal(ClaimVerdict.TooMany, Only(step));
        Assert.Empty(step.Ready);
        Assert.Equal(2, _claims.WaitingCount);
    }

    [Fact]
    public void A_leave_closes_every_activation_of_the_player_and_drops_its_waiting_claims()
    {
        var bot = Walked();
        var other = Walked(2);
        var start = Attack(bot);
        var kept = Attack(other);
        _claims.Submit(bot.Id, Claim(start, start + 2), bot.Server);
        _claims.Left(bot.Id);
        _claims.Submit(bot.Id, Claim(start, start), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal([ClaimVerdict.Cancelled, ClaimVerdict.Cancelled], step.Dropped.Select(d => d.Claim.Verdict));
        Assert.Single(step.Ended);
        _claims.Submit(other.Id, Claim(kept, kept), other.Server);
        Assert.Single(_claims.Step(other.Server).Ready);
    }

    [Fact]
    public void Ready_claims_come_in_view_tick_order_then_by_player()
    {
        var one = Walked(1);
        var two = Walked(2);
        var a = Attack(one);
        var b = Attack(two);
        _claims.Submit(one.Id, Claim(a, a, view: a - 2), one.Server);
        _claims.Submit(two.Id, Claim(b, b, view: b - 4), two.Server);
        _claims.Submit(one.Id, Claim(a, a, view: a - 4), one.Server);
        var ready = _claims.Step(two.Server).Ready;
        Assert.Equal([(b - 4, 1L), (b - 4, 2L), (a - 2, 1L)], ready.Select(r => (r.ViewTick, r.PlayerId)));
    }

    [Fact]
    public void A_view_tick_is_kept_to_at_most_the_view_lag_cap_before_the_claim_s_own_tick()
    {
        var bot = Walked();
        var start = Attack(bot);
        _claims.Submit(bot.Id, Claim(start, start, view: start - 100), bot.Server);
        var ready = Assert.Single(_claims.Step(bot.Server).Ready);
        Assert.Equal(start - Tuning.ViewLagCapTicks, ready.ViewTick);
    }

    /// <summary>Steps the bot and hands each result to the claims, as the server does with every report.</summary>
    private MotionResult Reported(MotionBot bot, float dx, MotorKind motor = MotorKind.Attack, CommandKind[]? presses = null, StartKind? start = null,
        string actionId = "")
    {
        var result = bot.Step(dx, motor, presses: presses, start: start, actionId: actionId);
        Assert.Equal(MotionOutcome.Taken, result.Outcome);
        _claims.Reported(bot.Id, result, bot.Server);
        return result;
    }

    [Fact]
    public void Claim_after_a_later_dodge_start_is_dropped()
    {
        // A client that never closes its swing dodges out of it and keeps claiming the swing's hit from its dodge.
        var bot = Walked();
        var start = Attack(bot);
        Reported(bot, 0);
        Reported(bot, 0);
        Reported(bot, 0, presses: [CommandKind.Dodge]);
        var dodge = Reported(bot, 0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Single(dodge.Starts);
        Reported(bot, 0.1f, MotorKind.Dodge);
        _claims.Submit(bot.Id, Claim(start, bot.Own), bot.Server);
        // A claim stamped before the dodge started still counts.
        _claims.Submit(bot.Id, Claim(start, start + 2), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(ClaimVerdict.Superseded, Only(step));
        Assert.Equal(MotorKind.Attack, Assert.Single(step.Ready).AttackerAt.Motor);
        Assert.Equal(1, _claims.Dropped(ClaimVerdict.Superseded));
    }

    [Fact]
    public void Future_stamped_dodge_supersedes()
    {
        // The dodge's press, start and reports are stamped 40 ticks ahead (within the clock bank, past which a lead breaks a limit):
        // the server clamps them to its tick, where its i-frames land.
        var bot = Walked();
        var start = Attack(bot);
        Reported(bot, 0);
        bot.Own += 40;
        Reported(bot, 0, presses: [CommandKind.Dodge]);
        var dodge = Reported(bot, 0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(start + 3, Assert.Single(dodge.Starts).OwnTick);
        Assert.True(Assert.Single(dodge.SentStarts).OwnTick > start + 40);
        for (var i = 0; i < 4; i++) Reported(bot, 0.1f, MotorKind.Dodge);
        _claims.Submit(bot.Id, Claim(start, start + 6), bot.Server);
        _claims.Submit(bot.Id, Claim(start, start + 2), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(ClaimVerdict.Superseded, Only(step));
        Assert.Equal(start + 2, Assert.Single(step.Ready).OwnTick);
    }

    [Fact]
    public void Start_first_seen_in_ack_report_ends_at_cancel()
    {
        var bot = Walked();
        _motion.SetRoundTrip(bot.Id, 3);
        Reported(bot, 0, MotorKind.Walk);
        var start = bot.Own;
        for (var i = 0; i < 5; i++) Reported(bot, 0, MotorKind.Walk);
        var broken = bot.Step(15);
        Assert.Equal(MotionOutcome.Forced, broken.Outcome);
        _claims.Reported(bot.Id, broken, bot.Server);
        var cancel = broken.Forced!.CancelFromTick;
        Assert.True(cancel > start + 1);
        bot.Apply(broken.Forced!);
        // The attack start, stamped before the cancel tick, is held back until the acknowledging report.
        var ack = bot.Build(0, MotorKind.Attack) with { Starts = new ValueList<ReportedStart>([new ReportedStart(start, StartKind.Attack, "l1")]) };
        var acked = bot.Send(ack);
        Assert.Equal(MotionOutcome.Taken, acked.Outcome);
        Assert.Single(_claims.Reported(bot.Id, acked, bot.Server));
        for (var i = 0; i < 3; i++) Reported(bot, 0);
        _targets.Record(Grunt, bot.Server, TargetPosture.Upright, bot.X + 1, 0, 0);
        _claims.Submit(bot.Id, Claim(start, bot.Own), bot.Server);
        _claims.Submit(bot.Id, Claim(start, cancel - 1), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(ClaimVerdict.ForcedWindow, Only(step));
        Assert.Equal(cancel - 1, Assert.Single(step.Ready).OwnTick);
    }

    [Fact]
    public void A_claim_on_a_start_only_the_second_of_two_reports_on_the_same_tick_carries_waits_for_it()
    {
        // A slewing client's own tick holds for one tick: the walk report and the start's report carry the same tick.
        var bot = Walked();
        var held = bot.Build(0, MotorKind.Attack, ticks: 0, serverTicks: 1, start: StartKind.Attack, actionId: "l1");
        var start = bot.Own;
        Assert.Equal(1, _claims.Submit(bot.Id, Claim(start, start), bot.Server));
        Assert.Empty(_claims.Step(bot.Server).Dropped);
        var result = bot.Send(held);
        Assert.Equal(MotionOutcome.Taken, result.Outcome);
        Assert.Single(_claims.Reported(bot.Id, result, bot.Server));
        Assert.Single(_claims.Step(bot.Server).Ready);
    }

    [Fact]
    public void A_later_attack_start_ends_the_earlier_swing_unless_its_data_outlives_later_starts()
    {
        var bot = Walked();
        var first = Attack(bot);
        for (var i = 0; i < 12; i++) Reported(bot, 0);
        var second = Attack(bot);
        Reported(bot, 0);
        _claims.Submit(bot.Id, Claim(first, second + 1), bot.Server);
        _claims.Submit(bot.Id, Claim(first, second - 1), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(ClaimVerdict.Superseded, Only(step));
        Assert.Equal(second - 1, Assert.Single(step.Ready).OwnTick);

        // Hits the data keeps past later starts (a zone left behind) stay claimable.
        _claims = new DungeonClaims(Hits, _motion, _targets, (p, k, id) => Actions(p, k, id) is { } hits ? hits with { OutlivesLaterStarts = true } : null, _log.Add);
        for (var i = 0; i < 12; i++) Reported(bot, 0);
        var zone = Attack(bot);
        for (var i = 0; i < 12; i++) Reported(bot, 0);
        Attack(bot);
        _claims.Submit(bot.Id, Claim(zone, bot.Own), bot.Server);
        Assert.Single(_claims.Step(bot.Server).Ready);
    }

    [Fact]
    public void A_claim_re_sent_late_is_judged_at_its_own_tick_on_its_activation_s_timeline_not_at_its_arrival()
    {
        var bot = Walked();
        var start = Attack(bot);
        for (var i = 0; i < 5; i++) Reported(bot, 0.1f);
        var hitTick = bot.Own;
        var hitX = bot.X;
        // The claim's packet was lost; the re-send lands 25 ticks later, past the hold.
        for (var i = 0; i < 25; i++) Reported(bot, 0.1f, MotorKind.Walk);
        _claims.Submit(bot.Id, Claim(start, hitTick, view: hitTick - 6), bot.Server);
        var ready = Assert.Single(_claims.Step(bot.Server).Ready);
        Assert.Equal((hitTick, hitTick - 6, hitTick), (ready.OwnTick, ready.ViewTick, ready.AttackerAt.OwnTick));
        Assert.Equal(hitX, ready.AttackerAt.Pose.X, 4);

        // A late hit at the window's end still counts after the window and the hold, until the cap, if its owner never closed it.
        var last = start + 20 + Hits.HitStopAllowanceTicks + Hits.WindowSlackTicks;
        // Past the report history (60 own ticks), inside the cap: dropped as such, never read from the oldest pose kept.
        while (bot.Own <= hitTick + Tuning.HistoryTicks) Reported(bot, 0, MotorKind.Walk);
        var cap = start + 20 + Hits.HitStopAllowanceTicks + Hits.WindowSlackTicks + Tuning.ViewLagCapTicks + Hits.ResendAllowanceTicks;
        Assert.True(bot.Server < cap);
        _claims.Submit(bot.Id, Claim(start, hitTick), bot.Server);
        Assert.Equal(ClaimVerdict.PastHistory, Only(_claims.Step(bot.Server)));
        Assert.Equal(1, _claims.Dropped(ClaimVerdict.PastHistory));

        _claims.Submit(bot.Id, Claim(start, last), cap - 1);
        Assert.Equal(last, Assert.Single(_claims.Step(cap - 1).Ready).AttackerAt.OwnTick);
    }

    [Fact]
    public void A_claim_whose_view_tick_the_target_s_history_no_longer_keeps_is_dropped_as_past_history_not_as_an_unknown_target()
    {
        var bot = Walked();
        var targets = new TargetHistory(20);
        _claims = new DungeonClaims(Hits, _motion, targets, Actions, _log.Add);
        var start = Attack(bot);
        for (var i = 0; i < 30; i++)
        {
            Reported(bot, 0, i < 12 ? MotorKind.Attack : MotorKind.Walk);
            targets.Record(Grunt, bot.Server, TargetPosture.Upright, bot.X + 1, 0, 0);
        }
        // The grunt is kept from 20 ticks back; a view tick before that was forgotten, not forged.
        _claims.Submit(bot.Id, Claim(start, start + 25, view: start + 8), bot.Server);
        Assert.Equal(ClaimVerdict.PastHistory, Only(_claims.Step(bot.Server)));
        // An enemy the server never had is still unknown.
        _claims.Submit(bot.Id, Claim(start, start + 25, view: start + 8, targets: new EnemyRef(0, 9)), bot.Server);
        Assert.Equal(ClaimVerdict.UnknownTarget, Only(_claims.Step(bot.Server)));
    }

    [Fact]
    public void A_history_shorter_than_claims_on_the_longest_action_need_is_named_in_one_line()
    {
        // A claim counts until its start + window + hold + resend allowance; a view tick may lie the view-lag cap before its own tick.
        var report = 20 + Hits.HitStopAllowanceTicks + Hits.WindowSlackTicks + Tuning.ViewLagCapTicks + Hits.ResendAllowanceTicks;
        Assert.Equal(report, _claims.ReportHistoryNeeded(20));
        var line = _claims.HistoryProblem(20);
        Assert.NotNull(line);
        Assert.Contains($"needs {report}", line);
        Assert.Contains($"needs {report + Tuning.ViewLagCapTicks}", line);

        var motion = new DungeonMotion(Tuning with { HistoryTicks = report }, new DodgeTuning(), Timing, _log.Add);
        Assert.Null(new DungeonClaims(Hits, motion, new TargetHistory(report + Tuning.ViewLagCapTicks), Actions, _log.Add).HistoryProblem(20));
        Assert.NotNull(new DungeonClaims(Hits, motion, new TargetHistory(report + Tuning.ViewLagCapTicks - 1), Actions, _log.Add).HistoryProblem(20));
        Assert.NotNull(new DungeonClaims(Hits, new DungeonMotion(Tuning with { HistoryTicks = report - 1 }, new DodgeTuning(), Timing, _log.Add),
            new TargetHistory(report + Tuning.ViewLagCapTicks), Actions, _log.Add).HistoryProblem(20));
    }

    [Fact]
    public void A_forced_state_ends_the_swings_started_before_its_cancel_tick_so_their_claims_after_the_acknowledgement_are_dropped()
    {
        var bot = Walked();
        _motion.SetRoundTrip(bot.Id, 6);
        var start = Attack(bot);
        for (var i = 0; i < 10; i++) Reported(bot, 0);
        var broken = bot.Step(15);
        _claims.Reported(bot.Id, broken, bot.Server);
        var cancel = broken.Forced!.CancelFromTick;
        Assert.True(cancel > start);
        bot.Apply(broken.Forced!);
        for (var i = 0; i < 5; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        Assert.InRange(_motion.ForcedOf(bot.Id)!.AcknowledgedTick!.Value, cancel, bot.Own);
        // A modified client keeps claiming the swing it was told to end, from the forced pose.
        _claims.Submit(bot.Id, Claim(start, bot.Own), bot.Server);
        _claims.Submit(bot.Id, Claim(start, cancel - 1), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Equal(ClaimVerdict.ForcedWindow, Only(step));
        Assert.Equal(cancel - 1, Assert.Single(step.Ready).OwnTick);
    }

    [Fact]
    public void A_claim_that_arrives_before_its_start_s_report_waits_for_it_within_the_hold()
    {
        var bot = Walked();
        // The report carrying the start is late (another channel); the claim arrives first.
        var held = bot.Build(0, MotorKind.Attack, start: StartKind.Attack, actionId: "l1");
        var start = bot.Own;
        Assert.Equal(1, _claims.Submit(bot.Id, Claim(start, start), bot.Server));
        var step = _claims.Step(bot.Server);
        Assert.Empty(step.Dropped);
        Assert.Equal(1, _claims.WaitingCount);
        var result = bot.Send(held);
        Assert.Single(_claims.Reported(bot.Id, result, bot.Server));
        Assert.Single(_claims.Step(bot.Server).Ready);

        // A start that never comes: dropped as unknown once the hold ran out.
        _claims.Submit(bot.Id, Claim(start + 3, start + 3), bot.Server);
        var arrival = bot.Server;
        Assert.Empty(_claims.Step(arrival + Tuning.ViewLagCapTicks - 1).Dropped);
        Assert.Equal(ClaimVerdict.UnknownActivation, Only(_claims.Step(arrival + Tuning.ViewLagCapTicks)));
    }

    [Fact]
    public void A_claim_naming_a_start_already_judged_but_never_opened_is_dropped_at_once()
    {
        var bot = Walked();
        Reported(bot, 0, MotorKind.Walk);
        var tick = bot.Own;
        Reported(bot, 0, MotorKind.Walk);
        _claims.Submit(bot.Id, Claim(tick, tick), bot.Server);
        Assert.Equal(ClaimVerdict.UnknownActivation, Only(_claims.Step(bot.Server)));
    }

    [Fact]
    public void The_resolver_s_claim_and_the_event_carry_the_server_s_activation_view_tick_and_numbers()
    {
        var bot = Walked();
        var start = Attack(bot);
        _claims.Submit(bot.Id, Claim(start, start, view: start - 5), bot.Server);
        var ready = Assert.Single(_claims.Step(bot.Server).Ready);
        var current = new TargetSnapshot(false, false, Team.Enemies, HpLeft: 50);
        var claim = ready.ToHitClaim(77, current);
        Assert.Equal(((ulong)bot.Id, 77UL, "l1", ready.ActivationId, start - 5L), (claim.AttackerId, claim.TargetId, claim.AttackId, claim.ActivationId, claim.Tick));
        Assert.Equal(current, claim.SeenState);

        var hit = new HitEvent((ulong)bot.Id, 77, "l1", 12, HitOutcome.Hit, start - 5, new HitReaction(6, 0, 0), StopsAttacker: true, Kind: AttackKind.Launcher)
            { TargetHadNoHp = true };
        var entry = ready.ToEntry(hit);
        Assert.Equal(new HitEventEntry(bot.Id, start, 0, Grunt.Room, Grunt.EnemyId, "l1", start - 5, 12, HitOutcome.Hit, AttackKind.Launcher, 6,
            HitEventFlags.StopsAttacker | HitEventFlags.TargetHadNoHp), entry);
        Assert.Equal(new RefusedClaim(start, 0, Grunt.Room, Grunt.EnemyId, ClaimVerdict.PassedOver), ready.Refused(ClaimVerdict.PassedOver).Claim);
    }

    [Fact]
    public void Drops_are_logged_one_line_per_interval_with_a_count_of_the_rest()
    {
        var bot = Walked();
        var start = Attack(bot);
        _log.Clear();
        for (var i = 0; i < 3; i++) _claims.Submit(bot.Id, Claim(start, start, attack: "s.h1"), bot.Server);
        Assert.Single(_log);
        _claims.Submit(bot.Id, Claim(start, start, attack: "s.h1"), bot.Server + Hits.LogIntervalTicks);
        Assert.Equal(2, _log.Count);
        Assert.Contains(DungeonClaims.DropLine, _log[1]);
        Assert.Contains("3 since the last line", _log[1]);
    }

    [Fact]
    public void A_hit_on_the_attacker_cancels_an_activation_opened_from_its_tick_and_ends_older_ones_there()
    {
        var bot = Walked();
        var older = Attack(bot);
        for (var i = 0; i < 12; i++) bot.Step(0);
        var hitTick = bot.Own - 1;
        var newer = Attack(bot, "s", expectedOpened: 3);
        Assert.True(newer >= hitTick + 1);
        _claims.Submit(bot.Id, Claim(newer, newer, attack: "s.h1"), bot.Server);
        _claims.Submit(bot.Id, Claim(older, hitTick - 2), bot.Server);
        _claims.Submit(bot.Id, Claim(older, hitTick), bot.Server);

        _claims.Stunned(bot.Id, hitTick);
        var step = _claims.Step(bot.Server);
        Assert.Equal(older, Assert.Single(step.Ready).StartTick);
        Assert.Equal([ClaimVerdict.Cancelled, ClaimVerdict.Hitstun], step.Dropped.Select(d => d.Claim.Verdict).Order());
        _claims.Submit(bot.Id, Claim(newer, newer + 1, attack: "s.h2", hit: 1), bot.Server);
        Assert.Equal(ClaimVerdict.Cancelled, Only(_claims.Step(bot.Server)));
    }

    [Fact]
    public void A_start_from_before_a_held_reaction_seen_after_it_ends_at_the_reactions_tick()
    {
        var bot = Walked();
        var hitTick = bot.Own + 3;
        _motion.Hitstun(bot.Id, new ReactionState(ReactionKind.Flinch, hitTick, 0, 1, 0, 0.5f, 8, 30), bot.Server);
        var start = Attack(bot);
        Assert.True(start < hitTick);
        var judgedOn = Math.Max(bot.Server, hitTick);
        _claims.Submit(bot.Id, Claim(start, hitTick), judgedOn);
        Assert.Equal(ClaimVerdict.Hitstun, Only(_claims.Step(judgedOn)));
    }

    [Fact]
    public void A_reactions_forced_state_keeps_a_start_from_before_the_hit_and_its_requests()
    {
        var bot = Walked();
        _motion.SetRoundTrip(bot.Id, 6);
        var start = Attack(bot, "s", expectedOpened: 3);
        for (var i = 0; i < 3; i++) _claims.Reported(bot.Id, bot.Step(0, MotorKind.Attack), bot.Server);
        var hitTick = start + 2;
        var result = _motion.Hitstun(bot.Id, new ReactionState(ReactionKind.Flinch, hitTick, 0, 1, 0, 0.5f, 8, 30), bot.Server)!;
        var forced = Assert.IsType<ForcedStateMessage>(result.Forced);
        Assert.Equal(hitTick, forced.CancelFromTick);
        _claims.Stunned(bot.Id, hitTick);
        _claims.Forced(bot.Id, forced);

        Assert.Equal(RequestGate.Accept, _motion.ForcedOf(bot.Id)!.Judge(hitTick - 1, bot.Server));
        _claims.Submit(bot.Id, Claim(start, hitTick - 1, attack: "s.h1"), bot.Server);
        var step = _claims.Step(bot.Server);
        Assert.Empty(step.Dropped);
        Assert.Equal(start, Assert.Single(step.Ready).StartTick);
    }

    /// <summary>One report from the bot with its view tick <paramref name="lag"/> behind its own, handed to the claims and the hold.</summary>
    private MotionResult Lagged(MotionBot bot, int lag, HeldHits held, MotorKind motor = MotorKind.Walk, StartKind? start = null, string action = "")
    {
        var result = bot.Send(bot.Build(0, motor, start: start, actionId: action) with { ViewTick = bot.Own - lag });
        Assert.True(result.Outcome is MotionOutcome.Taken or MotionOutcome.Hitstun, $"report {result.Outcome} {result.Broken}");
        _claims.Reported(bot.Id, result, bot.Server);
        held.Reported(bot.Id, result);
        return result;
    }

    [Fact]
    public void A_claim_waits_for_a_held_hit_on_its_player_from_before_it_and_its_reaction_then_drops_it()
    {
        var held = new HeldHits(new PlayerHitTuning(), _motion, new GuardTuning(), new DodgeTuning(), _ => null);
        _claims = new DungeonClaims(Hits, _motion, _targets, Actions, _log.Add, held.HitPendingBefore);
        var a = Walked();
        var b = Walked(2);
        held.Joined(a.Id);
        held.Joined(b.Id);
        _motion.SetRoundTrip(a.Id, 6);
        Lagged(a, 6, held);
        Lagged(b, 14, held);

        var impact = a.Server + 2;
        held.Hold(new EnemyHitOnPlayer(a.Id, Grunt, "grunt.swing", impact, impact - 20, System.Numerics.Vector2.Zero), a.Server);
        Lagged(a, 6, held, MotorKind.Attack, StartKind.Attack, "l1");
        var start = a.Own;
        var hitTick = impact + 6;
        // Walk states after the start: the hit undoes no action state, so no forced state holds the claim.
        while (a.Own < hitTick + 2) Lagged(a, 6, held);
        _claims.Submit(a.Id, Claim(start, hitTick + 2, view: hitTick + 2 - 6), a.Server);
        Assert.Empty(held.Step(a.Server));
        var waiting = _claims.Step(a.Server);
        Assert.Empty(waiting.Ready);
        Assert.Empty(waiting.Dropped);

        while (b.Own - 14 < impact) Lagged(b, 14, held);
        var hit = Assert.Single(held.Step(a.Server));
        Assert.Equal(hitTick, hit.OwnTick);
        var reaction = new ReactionState(ReactionKind.Flinch, hitTick, 0, 1, 0, 0.5f, 8, 30);
        held.Landed(a.Id, hitTick, reaction.EndTick);
        _claims.Stunned(a.Id, hitTick);
        _motion.Hitstun(a.Id, reaction, a.Server);
        Assert.Equal(ClaimVerdict.Hitstun, Only(_claims.Step(a.Server)));
    }
}
