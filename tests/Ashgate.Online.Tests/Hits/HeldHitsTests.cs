using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Guards;
using Ashgate.Online.Hits;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Online.Tests.Motion;

namespace Ashgate.Online.Tests.Hits;

public class HeldHitsTests
{
    private static readonly MotionTuning Tuning = new();
    private static readonly EnemyRef Grunt = new(0, 1);
    private static readonly DodgeTuning Dodge = new();
    private static readonly GuardTuning Guard = new();
    private const int RoundTrip = 6;

    private readonly List<string> _log = [];
    private readonly DungeonMotion _motion;
    private readonly FreshPressBudget _presses = new(Guard);
    private HeldHits _held;

    public HeldHitsTests()
    {
        _motion = new DungeonMotion(Tuning, Dodge, _ => null, _log.Add);
        _held = new HeldHits(new PlayerHitTuning(), _motion, Guard, Dodge, _ => _presses);
    }

    private MotionBot Walked(int lag = 0, long id = 1)
    {
        var bot = new MotionBot(_motion, id);
        bot.Join();
        _held.Joined(bot.Id);
        _motion.SetRoundTrip(bot.Id, RoundTrip);
        for (var i = 0; i < 30; i++) Report(bot, lag, 0.05f);
        return bot;
    }

    /// <summary>One report from the bot, its view tick <paramref name="lag"/> behind its own, handed to the hold and the fresh-press budget.</summary>
    private MotionResult Report(MotionBot bot, int lag, float dx = 0, MotorKind motor = MotorKind.Walk, CommandKind[]? presses = null,
        StartKind? start = null, MotionFlags flags = MotionFlags.None, bool guardHeld = false, float yaw = 0, int ticks = 1)
    {
        var report = bot.Build(dx, motor, ticks, presses: presses, start: start, flags: flags);
        var frames = report.Frames.Select(f => f.Tick == bot.Own ? f with { CameraYaw = yaw, Held = guardHeld ? HeldButtons.Guard : HeldButtons.None } : f);
        report = report with { ViewTick = bot.Own - lag, Frames = new ValueList<ReportedInput>([.. frames]) };
        var result = bot.Send(report);
        Assert.True(result.Outcome is MotionOutcome.Taken or MotionOutcome.Hitstun, $"report {result.Outcome} {result.Broken}");
        _held.Reported(bot.Id, result);
        _presses.Frames(result.Frames);
        return result;
    }

    private static EnemyHitOnPlayer Hit(long impact, long attackStart = -1, EnemyRef? enemy = null, bool outlives = false) =>
        new(1, enemy ?? Grunt, "grunt.swing", impact, attackStart < 0 ? impact - 20 : attackStart, Vector2.Zero, outlives);

    [Fact]
    public void A_hit_is_held_until_the_players_reports_reach_the_own_tick_it_saw_the_impact_on()
    {
        var bot = Walked(lag: 6);
        var impact = bot.Own + 2;
        _held.Hold(Hit(impact), bot.Server);
        while (bot.Own < impact + 5)
        {
            Report(bot, 6);
            Assert.Empty(_held.Step(bot.Server));
        }
        Report(bot, 6);
        var ready = Assert.Single(_held.Step(bot.Server));
        Assert.Equal(impact + 6, ready.OwnTick);
        Assert.False(ready.AtDrop);
        Assert.Equal(0, _held.HeldCount);
    }

    [Fact]
    public void The_own_tick_comes_from_the_lag_of_the_first_report_whose_view_reached_the_impact()
    {
        var bot = Walked(lag: 6);
        var impact = bot.Own + 2;
        _held.Hold(Hit(impact), bot.Server);
        while (bot.Own - 6 < impact - 3) Report(bot, 6);
        Report(bot, 3);
        var ready = Assert.Single(_held.Step(bot.Server));
        Assert.Equal(impact + 3, ready.OwnTick);
    }

    [Fact]
    public void A_lag_past_the_cap_places_the_hit_at_the_cap()
    {
        var bot = Walked(lag: 30);
        var impact = bot.Own - 40;
        _held.Hold(Hit(impact), bot.Server);
        Report(bot, 30);
        Assert.Equal(impact + Tuning.ViewLagCapTicks, Assert.Single(_held.Step(bot.Server)).OwnTick);
    }

    [Fact]
    public void Without_reports_the_hit_resolves_at_the_impact_plus_the_cap_and_the_round_trip_at_the_last_lag()
    {
        var bot = Walked(lag: 5);
        var impact = bot.Server + 1;
        _held.Hold(Hit(impact), bot.Server);
        var deadline = impact + Tuning.ViewLagCapTicks + RoundTrip;
        Assert.Empty(_held.Step(deadline - 1));
        var ready = Assert.Single(_held.Step(deadline));
        Assert.Equal(impact + 5, ready.OwnTick);
        Assert.Equal(1, _held.ExpiredHits);
    }

    [Fact]
    public void A_dodge_counts_by_its_phase_at_the_hits_own_tick()
    {
        var bot = Walked();
        Report(bot, 0, presses: [CommandKind.Dodge]);
        var start = Report(bot, 0, 0.3f, MotorKind.Dodge, start: StartKind.Dodge);
        var d = Assert.Single(start.Starts).OwnTick;
        for (var i = 0; i < 22; i++) Report(bot, 0, 0.2f, MotorKind.Dodge);

        foreach (var (at, invulnerable) in new[] { (d - 1, false), (d + 1, false), (d + 3, true), (d + 14, true), (d + 15, false), (d + 20, false) })
        {
            _held.Hold(Hit(at), bot.Server);
            var ready = Assert.Single(_held.Step(bot.Server));
            Assert.True(invulnerable == _held.At(ready).Dodging, $"tick d{at - d:+0;-0}");
        }
    }

    [Fact]
    public void A_lost_report_reads_the_next_one_with_the_phase_from_the_queried_tick()
    {
        var bot = Walked();
        Report(bot, 0, presses: [CommandKind.Dodge]);
        var d = Assert.Single(Report(bot, 0, 0.1f, MotorKind.Dodge, start: StartKind.Dodge).Starts).OwnTick;
        Report(bot, 0, 0.1f, MotorKind.Dodge);
        Report(bot, 0, 0.8f, MotorKind.Dodge, ticks: 4);
        _held.Hold(Hit(d + 4), bot.Server);
        var ready = Assert.Single(_held.Step(bot.Server));
        Assert.Equal(d + 5, _motion.HistoryOf(bot.Id)!.At(d + 4)!.Value.OwnTick);
        Assert.True(_held.At(ready).Dodging);
    }

    [Fact]
    public void A_raised_guard_in_a_walk_state_blocks_with_the_fresh_press_made_by_the_hits_own_tick()
    {
        var bot = Walked();
        var first = bot.Own + 1;
        Report(bot, 0, presses: [CommandKind.Guard], flags: MotionFlags.Guarding, guardHeld: true);
        for (var i = 0; i < 9; i++) Report(bot, 0, flags: MotionFlags.Guarding, guardHeld: true);
        _held.Hold(Hit(first + 3), bot.Server);
        var perfect = _held.At(Assert.Single(_held.Step(bot.Server)));
        Assert.Equal(first, perfect.Guard!.Value.FreshPressTick);
        Assert.True(GuardRules.IsPerfect(perfect.Guard.Value, first + 3));

        // Released long enough for a second fresh press; a hit before that press still reads the first.
        for (var i = 0; i < Guard.FreshPressTicks + 2; i++) Report(bot, 0);
        var second = bot.Own + 1;
        Report(bot, 0, presses: [CommandKind.Guard], flags: MotionFlags.Guarding, guardHeld: true);
        Assert.Equal(second, _presses.LastFreshPressTick);
        _held.Hold(Hit(first + 9), bot.Server);
        var late = _held.At(Assert.Single(_held.Step(bot.Server)));
        Assert.Equal(first, late.Guard!.Value.FreshPressTick);
        Assert.False(GuardRules.IsPerfect(late.Guard.Value, first + 9));
    }

    [Fact]
    public void A_guard_counts_only_at_the_guards_move_speed()
    {
        var bot = Walked();
        Report(bot, 0, 0.1f, flags: MotionFlags.Guarding, guardHeld: true);
        _held.Hold(Hit(bot.Own), bot.Server);
        Assert.Null(_held.At(Assert.Single(_held.Step(bot.Server))).Guard);

        Report(bot, 0, 0.03f, flags: MotionFlags.Guarding, guardHeld: true);
        _held.Hold(Hit(bot.Own), bot.Server);
        Assert.NotNull(_held.At(Assert.Single(_held.Step(bot.Server))).Guard);
    }

    [Fact]
    public void A_guard_flag_on_a_sprint_dodge_or_attack_state_never_guards()
    {
        var bot = Walked();
        Report(bot, 0, 0.18f, MotorKind.Sprint, flags: MotionFlags.Guarding, guardHeld: true);
        _held.Hold(Hit(bot.Own), bot.Server);
        Assert.Null(_held.At(Assert.Single(_held.Step(bot.Server))).Guard);
    }

    [Fact]
    public void The_guard_faces_the_camera_yaw_of_the_frame_at_the_hits_own_tick()
    {
        var bot = Walked();
        Report(bot, 0, flags: MotionFlags.Guarding, guardHeld: true, yaw: 1.5f);
        Report(bot, 0, flags: MotionFlags.Guarding, guardHeld: true, yaw: 2.5f);
        _held.Hold(Hit(bot.Own - 1), bot.Server);
        var at = _held.At(Assert.Single(_held.Step(bot.Server)));
        Assert.Equal(1.5f, at.Pose.Yaw);

        Report(bot, 0, yaw: 3f);
        _held.Hold(Hit(bot.Own), bot.Server);
        Assert.Equal(0f, _held.At(Assert.Single(_held.Step(bot.Server))).Pose.Yaw);
    }

    [Fact]
    public void A_reaction_over_the_hits_own_tick_voids_guard_and_dodge_and_a_knockdown_floors_the_player()
    {
        var bot = Walked();
        Report(bot, 0, presses: [CommandKind.Guard], flags: MotionFlags.Guarding, guardHeld: true);
        var hitTick = bot.Own;
        _motion.Hitstun(bot.Id, new ReactionState(ReactionKind.Knockdown, hitTick, 4, 1, 0, 1.2f, 8, 70), bot.Server);
        for (var i = 0; i < 5; i++) Report(bot, 0, motor: MotorKind.Other);
        _held.Hold(Hit(hitTick + 5), bot.Server);
        var at = _held.At(Assert.Single(_held.Step(bot.Server)));
        Assert.Null(at.Guard);
        Assert.False(at.Dodging);
        Assert.True(at.InReaction);
        Assert.True(at.Floored);
        var state = at.StateFor(new TargetSnapshot(false, false, Team.Players, HpLeft: 100));
        Assert.Equal(TargetPosture.Floored, state.Posture);
        Assert.Equal(TargetPosture.Dead, at.StateFor(new TargetSnapshot(false, false, Team.Players, TargetPosture.Dead)).Posture);
    }

    [Fact]
    public void At_a_drop_held_hits_resolve_at_once_and_later_hits_land_on_the_pose_it_left_with_no_guard()
    {
        var bot = Walked(lag: 4);
        Report(bot, 4, presses: [CommandKind.Guard], flags: MotionFlags.Guarding, guardHeld: true);
        _held.Hold(Hit(bot.Server + 2), bot.Server);
        Assert.Empty(_held.Step(bot.Server));
        _held.Dropped(bot.Id);
        var atDrop = Assert.Single(_held.Step(bot.Server + 1));
        Assert.True(atDrop.AtDrop);
        Assert.Equal(bot.Server + 2 + 4, atDrop.OwnTick);
        Assert.NotNull(_held.At(atDrop).Guard);

        _held.Hold(Hit(bot.Server + 10), bot.Server + 10);
        var after = Assert.Single(_held.Step(bot.Server + 10));
        Assert.True(after.AfterDrop);
        var at = _held.At(after);
        Assert.Null(at.Guard);
        Assert.Equal(bot.X, at.Pose.Position.X, 3);
    }

    [Fact]
    public void A_player_that_left_has_its_held_hits_forgotten()
    {
        var bot = Walked();
        _held.Hold(Hit(bot.Server + 2), bot.Server);
        _held.Left(bot.Id);
        Assert.Equal(0, _held.HeldCount);
        Assert.Empty(_held.Step(bot.Server + 100));
    }

    [Fact]
    public void An_earlier_interrupt_voids_the_held_hits_of_the_attack_it_stopped_but_not_a_later_attack_or_a_flying_projectile()
    {
        var bot = Walked();
        var now = bot.Server;
        _held.Hold(Hit(now + 5, attackStart: now - 10), now);
        _held.Hold(Hit(now + 8, attackStart: now - 2), now);
        _held.Hold(Hit(now + 5, attackStart: now - 10, outlives: true), now);
        _held.Hold(Hit(now + 5, attackStart: now - 10, enemy: new EnemyRef(0, 2)), now);
        _held.Interrupted(Grunt, now - 4);
        _held.Dropped(bot.Id);
        var ready = _held.Step(now);
        Assert.Equal(3, ready.Count);
        Assert.Equal(1, _held.VoidedHits);
        Assert.DoesNotContain(ready, r => r.Hit.Attacker == Grunt && !r.Hit.OutlivesInterrupt && r.Hit.ImpactTick == now + 5);

        // An interrupt found later in the same step's order voids a ready hit too, but only a strictly earlier one.
        _held.Interrupted(Grunt, now + 7);
        Assert.True(_held.Voided(ready.Single(r => r.Hit.ImpactTick == now + 8)));
        _held.Interrupted(new EnemyRef(0, 2), now + 5);
        Assert.False(_held.Voided(ready.Single(r => r.Hit.Attacker == new EnemyRef(0, 2))));
    }

    [Fact]
    public void A_hit_waits_for_every_connected_players_view_so_a_laggier_players_earlier_interrupt_voids_it()
    {
        var a = Walked();
        var b = Walked(lag: 6, id: 2);
        var impact = a.Server + 3;
        _held.Hold(Hit(impact), a.Server);
        while (a.Own < impact + 2) Report(a, 0);
        while (b.Own - 6 < impact - 1)
        {
            Report(b, 6);
            Assert.Empty(_held.Step(a.Server));
        }

        // B's claim seen at view impact - 3 interrupts the grunt; it arrives after A's reports covered the hit.
        _held.Interrupted(Grunt, impact - 3);
        Report(b, 6);
        Assert.Empty(_held.Step(a.Server));
        Assert.Equal(1, _held.VoidedHits);
    }

    [Fact]
    public void A_down_player_or_one_with_no_report_yet_doesnt_hold_the_others_hits()
    {
        var a = Walked();
        var b = Walked(lag: 6, id: 2);
        _motion.SetDown(b.Id, true);
        var c = new MotionBot(_motion, 3);
        c.Join();
        _held.Joined(c.Id);
        var impact = a.Server + 3;
        _held.Hold(Hit(impact), a.Server);
        while (a.Own < impact - 1)
        {
            Report(a, 0);
            Assert.Empty(_held.Step(a.Server));
        }
        Report(a, 0);
        Assert.Equal(impact, Assert.Single(_held.Step(a.Server)).OwnTick);
        Assert.Equal(0, _held.ExpiredHits);
    }

    [Fact]
    public void A_dropped_player_doesnt_hold_the_others_hits()
    {
        var a = Walked();
        var b = Walked(lag: 6, id: 2);
        var impact = a.Server + 3;
        _held.Hold(Hit(impact), a.Server);
        while (a.Own < impact + 2) Report(a, 0);
        Assert.Empty(_held.Step(a.Server));
        _held.Dropped(b.Id);
        Assert.Single(_held.Step(a.Server));
    }

    [Fact]
    public void A_reaction_or_a_death_voids_the_players_claims_inside_it_until_the_revive()
    {
        var bot = Walked();
        ReadyClaim Claim(long own) => new(bot.Id, 1, 990, 0, "l1", Grunt, own, own, TargetPosture.Upright, TargetPosture.Upright, default);
        _held.Landed(bot.Id, 1000, 1030);
        Assert.False(_held.Voids(Claim(999)));
        Assert.True(_held.Voids(Claim(1000)));
        Assert.True(_held.Voids(Claim(1029)));
        Assert.False(_held.Voids(Claim(1030)));
        _held.Landed(bot.Id, 1100, long.MaxValue);
        Assert.True(_held.Voids(Claim(5000)));
        _held.Revived(bot.Id, 1200);
        Assert.True(_held.Voids(Claim(1150)));
        Assert.False(_held.Voids(Claim(1250)));
        Assert.False(_held.Voids(Claim(1000) with { PlayerId = 2 }));
    }

    [Fact]
    public void A_player_with_too_many_held_has_the_next_resolve_at_once()
    {
        _held = new HeldHits(new PlayerHitTuning { MaxHeldHits = 2 }, _motion, Guard, Dodge, _ => _presses);
        var bot = Walked();
        for (var i = 0; i < 3; i++) _held.Hold(Hit(bot.Server + 5), bot.Server);
        Assert.Single(_held.Step(bot.Server));
        Assert.Equal(1, _held.OverflowHits);
        Assert.Equal(2, _held.HeldCount);
    }

    [Fact]
    public void The_resolvers_claim_is_ticked_at_the_players_own_tick()
    {
        var bot = Walked(lag: 3);
        _held.Hold(Hit(bot.Server - 5), bot.Server);
        var ready = Assert.Single(_held.Step(bot.Server));
        var state = new TargetSnapshot(false, false, Team.Players);
        var claim = ready.ToHitClaim(77, 1, 9, state);
        Assert.Equal((77ul, 1ul, "grunt.swing", 9L, ready.OwnTick), (claim.AttackerId, claim.TargetId, claim.AttackId, claim.ActivationId, claim.Tick));
        Assert.Equal(bot.Server - 5 + 3, ready.OwnTick);
    }

    [Fact]
    public void The_tuning_puts_bad_values_back_at_their_defaults()
    {
        var fixedUp = new PlayerHitTuning { MaxHeldHits = 0, LagSamples = -1, FramesKept = 7000 }.Sanitized(out var problems);
        Assert.Equal(new PlayerHitTuning(), fixedUp);
        Assert.Equal(3, problems.Count);
    }
}
