using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

public class DungeonMotionTests
{
    private static readonly MotionTuning Tuning = new();
    private static readonly DodgeTuning Dodge = new();

    private readonly List<string> _log = [];

    private DungeonMotion Motion(Func<string, ActionTiming?>? actions = null, MovementTuning? movement = null) =>
        new(Tuning, Dodge, actions ?? (_ => null), _log.Add, movement: movement);

    /// <summary>A joined bot that has walked for a second, so its banks are in their steady state.</summary>
    private MotionBot Walked(DungeonMotion motion)
    {
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        return bot;
    }

    private static float Distance(float speed, int ticks) => speed * ticks / 60f;

    /// <summary>A skill "s" with every skill state, a budget no step here uses up and no rise.</summary>
    private static ActionTiming? Skill(string id) =>
        id == "s" ? new ActionTiming(10, 60, 100, 0, ActionMotors.ChargeRun | ActionMotors.Launch | ActionMotors.Hover) : null;

    [Fact]
    public void The_first_report_after_a_join_is_judged_over_the_server_ticks_since_the_join_up_to_the_clock_bank_never_under_the_fixed_span()
    {
        // A client moving while its clock settles: 50 ticks of walking since the join is more than the fixed 30 would allow.
        var bot = new MotionBot(Motion());
        bot.Join();
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(Tuning.WalkSpeedCap, 50), ticks: 50).Outcome);

        var late = new MotionBot(Motion(), id: 2);
        late.Join();
        // A quick first report keeps the fixed span: 10 ticks after the join, 30 ticks' walk is taken.
        var quick = new MotionBot(Motion(), id: 3);
        quick.Join();
        Assert.Equal(MotionOutcome.Taken, quick.Step(Distance(Tuning.WalkSpeedCap, Tuning.FirstReportTicks), ticks: 10).Outcome);

        // Past the bank, only the bank's ticks count.
        Assert.Equal(MotionOutcome.Forced, late.Step(Distance(Tuning.SprintSpeedCap, Tuning.ClockBankTicks + 60), ticks: Tuning.ClockBankTicks + 60).Outcome);
    }

    [Fact]
    public void The_first_report_after_a_join_covers_sprints_dodges_and_charge_runs_since_the_join_and_only_it_goes_past_the_teleport_distance()
    {
        // Sprinting 52 ticks before the first report, reported as a walk once the client synced: 10.4 m, past the teleport distance.
        var sprint = new MotionBot(Motion());
        sprint.Join();
        Assert.Equal(MotionOutcome.Taken, sprint.Step(Distance(Tuning.SprintSpeedCap, 52), ticks: 52).Outcome);

        // Two dodges and some walking, 8 m in 50 own ticks, 70 server ticks after the join.
        var dodges = new MotionBot(Motion(), id: 2);
        dodges.Join();
        Assert.Equal(MotionOutcome.Taken, dodges.Step(2 * Dodge.Distance, ticks: 50, serverTicks: 70).Outcome);

        // A dodge into a shield charge run for the bank's ticks, reported as a walk once it ended: 15.33 m, more than a sprint allows.
        var charge = new MotionBot(Motion(), id: 4);
        charge.Join();
        Assert.Equal(MotionOutcome.Taken, charge.Step(15.33f, ticks: Tuning.ClockBankTicks, serverTicks: 70).Outcome);

        // More than a charge run allows over the bank's ticks still breaks (the raised teleport distance is that allowance).
        var over = new MotionBot(Motion(), id: 3);
        over.Join();
        var result = over.Step(Distance(Tuning.ChargeRunSpeedCap * Tuning.SpeedSlack, Tuning.ClockBankTicks) + 0.5f, ticks: Tuning.ClockBankTicks);
        Assert.Equal(MotionOutcome.Forced, result.Outcome);

        // The next report has the usual teleport distance again.
        Assert.Equal(MotionLimit.Teleport, sprint.Step(Tuning.TeleportDistance + 0.5f, MotorKind.Sprint, ticks: 60).Broken);
    }

    [Fact]
    public void Reports_within_the_limits_are_taken_and_become_the_server_pose()
    {
        var motion = Motion();
        var bot = Walked(motion);
        Assert.Equal(MotionBot.Pose(bot.X), motion.PoseOf(bot.Id));
        Assert.Equal(0, motion.BreaksOf(bot.Id));
        Assert.Equal(0, motion.ClampsOf(bot.Id));
        Assert.Empty(_log);
    }

    public static TheoryData<MotorKind> CappedKinds() =>
    [
        MotorKind.Walk, MotorKind.Sprint, MotorKind.Air, MotorKind.Attack, MotorKind.ChargeRun, MotorKind.Launch,
        MotorKind.Hover, MotorKind.Knockback, MotorKind.Other,
    ];

    [Theory]
    [MemberData(nameof(CappedKinds))]
    public void Each_motor_state_is_held_to_its_own_speed_cap_over_its_own_ticks(MotorKind kind)
    {
        var motion = Motion(Skill);
        var bot = Walked(motion);
        // A raised cap needs a skill start behind it; a knockback or other state has the walk's with no reaction the server holds.
        var raised = kind is MotorKind.Attack or MotorKind.ChargeRun or MotorKind.Launch or MotorKind.Hover;
        var cap = kind is MotorKind.Knockback or MotorKind.Other ? Tuning.WalkSpeedCap : Tuning.CapOf(kind);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, kind, ticks: 10, start: raised ? StartKind.Skill : null, actionId: "s").Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(cap * 1.2f, 10), kind, ticks: 10).Outcome);
        var over = bot.Step(Distance(cap * 1.4f, 10), kind, ticks: 10);
        Assert.Equal(MotionOutcome.Forced, over.Outcome);
        Assert.Equal(MotionLimit.Speed, over.Broken);
    }

    [Fact]
    public void A_sprint_speed_is_over_the_walk_cap_but_within_the_sprint_cap()
    {
        var motion = Motion();
        var bot = Walked(motion);
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(12, 10), MotorKind.Sprint, ticks: 10).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(12, 10), MotorKind.Sprint, ticks: 10).Outcome);
        // The report that stops sprinting may ease down from the sprint at the ground's rate, which a whole sprint step is over.
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(9, 10), MotorKind.Walk, ticks: 10).Outcome);
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(12, 10), MotorKind.Walk, ticks: 10).Broken);
    }

    [Fact]
    public void A_report_over_the_speed_cap_moves_the_owner_back_to_the_server_pose_with_a_forced_state_and_a_line()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var kept = motion.PoseOf(bot.Id);
        var result = bot.Step(1f);
        Assert.Equal(MotionOutcome.Forced, result.Outcome);
        Assert.Equal(MotionLimit.Speed, result.Broken);
        Assert.NotNull(result.Forced);
        Assert.Equal(1u, result.Forced!.Id);
        Assert.Equal(kept, result.Forced.Pose);
        Assert.Equal(kept, motion.PoseOf(bot.Id));
        Assert.Equal(bot.Server, result.Forced.ServerTick);
        Assert.Equal(bot.Server - Tuning.ViewLagCapTicks, result.Forced.CancelFromTick);
        Assert.Single(_log, l => l.Contains(DungeonMotion.ForcedLine) && l.Contains("Speed"));
        Assert.Equal(1, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void A_vertical_move_faster_than_the_fall_cap_breaks_the_speed_limit()
    {
        var motion = Motion();
        var bot = Walked(motion);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Air, ticks: 10, dy: -Distance(30 * 1.2f, 10)).Outcome);
        Assert.Equal(MotionLimit.Speed, bot.Step(0, MotorKind.Air, ticks: 10, dy: -Distance(30 * 1.4f, 10)).Broken);
    }

    [Fact]
    public void One_report_moving_past_the_teleport_distance_is_a_teleport_even_when_its_ticks_would_allow_it()
    {
        var motion = Motion();
        var bot = Walked(motion);
        // 60 own ticks of sprint allow 15 m, but no one report may cover more than 10.
        var result = bot.Step(Tuning.TeleportDistance + 1, MotorKind.Sprint, ticks: 60);
        Assert.Equal(MotionLimit.Teleport, result.Broken);
        Assert.Equal(MotionOutcome.Forced, result.Outcome);
    }

    [Fact]
    public void A_client_clock_running_one_and_a_half_times_fast_breaks_an_own_tick_limit()
    {
        var motion = Motion();
        var bot = Walked(motion);
        MotionResult? result = null;
        var serverTicks = 0;
        for (var i = 0; i < 600 && result is not { Outcome: MotionOutcome.Forced }; i++)
        {
            // Three own ticks every two server ticks, each moving a walk's step.
            var advance = i % 3 == 2 ? 0 : 1;
            serverTicks += advance;
            result = bot.Step(0.1f, serverTicks: advance);
        }
        // Its lead grows by 0.5 a server tick and passes the bank plus the tolerance (62) after about 124 server ticks, before the
        // 60-tick bank, draining by 0.45 a server tick, is empty after about 133 (the arithmetic of the defaults).
        Assert.Equal(MotionLimit.OwnTickLead, result!.Broken);
        Assert.InRange(serverTicks, 110, 160);
    }

    [Fact]
    public void Reports_held_back_by_a_30_tick_stall_arrive_together_and_are_all_taken()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var held = new List<PlayerReportMessage>();
        for (var i = 0; i < 30; i++) held.Add(bot.Build(0.1f));
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
        // They are 30 ticks old on arrival: judged at the cap, never refused.
        Assert.True(motion.ClampsOf(bot.Id) > 0);
    }

    [Fact]
    public void A_dodge_after_its_press_is_taken_and_lasts_at_most_its_data_and_the_hit_stop_allowance()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Step(0, presses: [CommandKind.Dodge]);
        var start = bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, start.Outcome);
        Assert.Single(start.Starts);
        // A dodge covers its 4 m in its invulnerable ticks, within the dodge cap (the hit-stop it deals may hold it longer).
        for (var i = 1; i < Dodge.TotalTicks + Tuning.DodgeSlackTicks + Tuning.DodgeHitStopTicks; i++)
        {
            var dx = i > Dodge.StartupTicks && i <= Dodge.StartupTicks + Dodge.InvulnerableTicks ? Dodge.DistancePerTick : 0;
            Assert.Equal(MotionOutcome.Taken, bot.Step(dx, MotorKind.Dodge).Outcome);
        }
        var tooLong = bot.Step(0, MotorKind.Dodge);
        Assert.Equal(MotionLimit.DodgeLength, tooLong.Broken);
        Assert.Equal(MotionOutcome.Forced, tooLong.Outcome);
    }

    [Fact]
    public void A_dodge_start_needs_a_dodge_press_within_the_dodge_buffer()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Step(0, presses: [CommandKind.Dodge]);
        for (var i = 0; i < Dodge.BufferTicks + Tuning.DodgeSlackTicks - 1; i++) bot.Step(0);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Outcome);

        var late = Walked(Motion());
        late.Step(0, presses: [CommandKind.Dodge]);
        for (var i = 0; i < Dodge.BufferTicks + Tuning.DodgeSlackTicks; i++) late.Step(0);
        Assert.Equal(MotionLimit.DodgeWithoutPress, late.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Broken);

        var never = Walked(Motion());
        Assert.Equal(MotionLimit.DodgeWithoutPress, never.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Broken);
    }

    [Fact]
    public void A_dodge_state_without_a_dodge_start_breaks_the_limit()
    {
        var motion = Motion();
        var bot = Walked(motion);
        Assert.Equal(MotionLimit.DodgeWithoutStart, bot.Step(0, MotorKind.Dodge).Broken);
    }

    [Fact]
    public void Dodge_starts_every_4_ticks_get_a_forced_state_and_a_line()
    {
        var motion = Motion();
        var bot = Walked(motion);
        MotionResult? result = null;
        for (var i = 0; i < 3 && result?.Outcome != MotionOutcome.Forced; i++)
        {
            bot.Step(0, presses: [CommandKind.Dodge], ticks: 3);
            result = bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        }
        Assert.Equal(MotionLimit.DodgeTooSoon, result!.Broken);
        Assert.Contains(_log, l => l.Contains(DungeonMotion.ForcedLine) && l.Contains(nameof(MotionLimit.DodgeTooSoon)));
    }

    [Fact]
    public void A_dodge_may_start_again_once_the_last_one_has_ended()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Step(0, presses: [CommandKind.Dodge]);
        bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        for (var i = 1; i < Dodge.TotalTicks - Tuning.DodgeSlackTicks - 1; i++) bot.Step(0, MotorKind.Dodge);
        bot.Step(0, MotorKind.Dodge, presses: [CommandKind.Dodge]);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Outcome);
    }

    [Fact]
    public void A_dodge_carried_off_a_ledge_keeps_its_speed_in_the_air_through_the_landing_and_a_jump_right_after()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var fast = Distance(18, 1);
        bot.Step(0, presses: [CommandKind.Dodge]);
        Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Dodge, start: StartKind.Dodge).Outcome);
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Air, dy: -0.05f).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Walk).Outcome);
        for (var i = 0; i < 20; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Air, dy: i < 12 ? 0.05f : -0.05f).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));

        // Without the dodge, the same air speed is over the air cap.
        var plain = Walked(Motion());
        plain.Step(0, MotorKind.Air);
        Assert.Equal(MotionLimit.Speed, plain.Step(Distance(18 * 1.2f, 10), MotorKind.Air, ticks: 10).Broken);
    }

    [Fact]
    public void The_dodge_carry_ends_with_the_landing_window()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var fast = Distance(18, 1);
        bot.Step(0, presses: [CommandKind.Dodge]);
        bot.Step(fast, MotorKind.Dodge, start: StartKind.Dodge);
        bot.Step(fast, MotorKind.Air, dy: -0.05f);
        bot.Step(0, MotorKind.Walk);
        for (var i = 0; i < Tuning.LandingCarryTicks; i++) bot.Step(0, MotorKind.Walk);
        bot.Step(0, MotorKind.Air, dy: 0.05f);
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(18 * 1.2f, 10), MotorKind.Air, ticks: 10, dy: 0.1f).Broken);
    }

    [Fact]
    public void Attack_starts_no_closer_together_than_the_frame_data_allows()
    {
        var motion = Motion(id => id == "warrior.l1" ? new ActionTiming(20, 30) : null);
        var bot = Walked(motion);
        Assert.Single(bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "warrior.l1").Starts);
        Assert.Single(bot.Step(0, MotorKind.Attack, ticks: 20, start: StartKind.Attack, actionId: "warrior.l1").Starts);
        // The spacing gets the attack slack's tick of rounding, as the dodge does.
        Assert.Single(bot.Step(0, MotorKind.Attack, ticks: 20 - Tuning.AttackSlackTicks, start: StartKind.Attack, actionId: "warrior.l1").Starts);
        var soon = bot.Step(0, MotorKind.Attack, ticks: 20 - Tuning.AttackSlackTicks - 1, start: StartKind.Skill, actionId: "Launcher");
        Assert.Equal(MotionLimit.AttackTooSoon, soon.Broken);
        Assert.Empty(soon.Starts);
    }

    [Fact]
    public void An_attack_the_frame_data_does_not_know_is_spaced_by_the_fallback()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "unknown");
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, ticks: Tuning.MinAttackSpacingTicks, start: StartKind.Attack, actionId: "unknown").Outcome);
        Assert.Equal(MotionLimit.AttackTooSoon,
            bot.Step(0, MotorKind.Attack, ticks: Tuning.MinAttackSpacingTicks - Tuning.AttackSlackTicks - 1, start: StartKind.Attack, actionId: "x").Broken);
    }

    [Fact]
    public void Starts_and_presses_repeated_by_later_reports_are_taken_once()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var first = bot.Step(0, MotorKind.Attack, presses: [CommandKind.AttackLeft], start: StartKind.Attack, actionId: "a");
        Assert.Single(first.Starts);
        Assert.Single(first.Frames);
        var next = bot.Step(0, MotorKind.Attack);
        Assert.Empty(next.Starts);
        Assert.Single(next.Frames);
        Assert.Empty(next.Frames[0].Presses);
    }

    [Fact]
    public void A_lost_report_loses_no_input_frame_or_start()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Build(0, MotorKind.Attack, presses: [CommandKind.AttackLeft], start: StartKind.Attack, actionId: "a");
        bot.Build(0, MotorKind.Attack);
        var after = bot.Step(0, MotorKind.Attack);
        Assert.Equal(3, after.Frames.Count);
        Assert.Equal([CommandKind.AttackLeft], after.Frames[0].Presses.Select(p => p.Kind));
        Assert.Single(after.Starts);
    }

    [Fact]
    public void A_report_with_an_old_view_tick_is_clamped_counted_and_logged_once_a_second()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var report = bot.Build(0.1f) with { ViewTick = bot.Own - 30 };
        var result = bot.Send(report);
        Assert.Equal(MotionOutcome.Taken, result.Outcome);
        Assert.Equal(new ClampedTick(bot.Server - Tuning.ViewLagCapTicks, true), result.ViewTick);
        Assert.Equal(new ClampedTick(bot.Own, false), result.OwnTick);
        bot.Send(bot.Build(0.1f) with { ViewTick = bot.Own + 5 });
        Assert.Equal(2, motion.ClampsOf(bot.Id));
        Assert.Single(_log, l => l.Contains(DungeonMotion.ClampLine));
    }

    [Fact]
    public void A_report_numbered_at_or_below_the_last_taken_is_stale()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var report = bot.Build(0.1f);
        Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(MotionOutcome.Stale, bot.Send(report).Outcome);
        Assert.Equal(MotionOutcome.NotHere, motion.Report(99, report, bot.Server).Outcome);
    }

    public static TheoryData<MotorKind> RaisedKinds() => [MotorKind.Attack, MotorKind.ChargeRun, MotorKind.Launch, MotorKind.Hover];

    [Theory]
    [MemberData(nameof(RaisedKinds))]
    public void A_raised_motor_state_with_no_start_behind_it_has_the_walk_cap(MotorKind kind)
    {
        var bot = Walked(Motion());
        // 25 m/s reported as an attack or a skill's state with no start taken is over the walk's cap.
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(25, 10), kind, ticks: 10).Broken);
        // A skill state needs a skill start: an attack start doesn't raise it.
        var attacked = Walked(Motion(Skill));
        var result = attacked.Step(Distance(Tuning.WalkSpeedCap * 1.4f, 10), kind, ticks: 10, start: StartKind.Attack, actionId: "s");
        Assert.Equal(kind == MotorKind.Attack ? MotionOutcome.Taken : MotionOutcome.Forced, result.Outcome);
    }

    [Fact]
    public void A_raised_cap_ends_with_its_action_s_duration_and_an_action_s_speed_does_not_fall()
    {
        var bot = Walked(Motion(id => id == "s" ? new ActionTiming(10, 20, 100) : null));
        var fast = Distance(Tuning.AttackSpeedCap * 1.2f, 10);
        bot.Step(0, MotorKind.Attack, start: StartKind.Skill, actionId: "s");
        Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Attack, ticks: 10).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Attack, ticks: 10).Outcome);
        // Past the duration the state has the walk's cap, the attack's speed covering one tick of it; an action's speed doesn't fall.
        Assert.Equal(MotionLimit.Speed, bot.Step(fast, MotorKind.Attack, ticks: 10).Broken);
    }

    [Fact]
    public void An_air_carry_ends_after_the_longest_air_time()
    {
        var bot = Walked(Motion());
        // Over the air cap with its slack, within the dodge's.
        var fast = Distance(19, 1);
        bot.Step(0, presses: [CommandKind.Dodge]);
        bot.Step(fast, MotorKind.Dodge, start: StartKind.Dodge);
        // Falling off a ledge, at the motor's falling gravity (28 times 1.5) up to its 30 m/s cap.
        var fall = 0;
        float Drop() => -Math.Min(42f * ++fall / 60f, 30f) / 60f;
        for (var i = 0; i <= Tuning.MaxAirCarryTicks; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Air, dy: Drop()).Outcome);
        // Then the speed falls at the ground's rate, as any speed outside an action does.
        Assert.Equal(MotionLimit.Speed, FirstForced(10, _ => bot.Step(fast, MotorKind.Air, dy: Drop()))?.Broken);
    }

    [Fact]
    public void Rising_faster_than_a_jump_s_take_off_breaks_the_speed_limit()
    {
        var bot = Walked(Motion());
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Air, ticks: 5, dy: Distance(Tuning.UpwardSpeedCap * 1.2f, 5)).Outcome);
        Assert.Equal(MotionLimit.Speed, bot.Step(0, MotorKind.Air, ticks: 5, dy: Distance(Tuning.UpwardSpeedCap * 1.4f, 5)).Broken);
    }

    [Theory]
    [InlineData(MotorKind.Sprint, 12f)]
    [InlineData(MotorKind.ChargeRun, 16f)]
    public void Easing_down_to_the_walk_at_the_ground_s_rate_is_never_forced(MotorKind fastKind, float speed)
    {
        var motion = Motion(id => id == "charge" ? new ActionTiming(30, 20, 5, 0, ActionMotors.ChargeRun) : null);
        var bot = Walked(motion);
        bot.Step(0, fastKind, start: fastKind == MotorKind.ChargeRun ? StartKind.Skill : null, actionId: "charge");
        for (var i = 0; i < 18; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(speed, 1), fastKind).Outcome);
        // Drawing the weapon mid-sprint, or the charge's run ending: the motor eases to the walk at 45 m/s².
        for (var k = 1; k <= 30; k++)
        {
            var v = Math.Max(speed - 45f * k / 60f, Tuning.WalkSpeedCap);
            Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(v, 1), MotorKind.Walk).Outcome);
        }
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void Own_ticks_that_repeat_are_judged_over_one_tick()
    {
        var motion = Motion();
        var bot = Walked(motion);
        // The client's clock held for a tick to slew back: the report's own tick repeats while it moved a tick's walk.
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, ticks: 0, serverTicks: 1).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void A_client_far_ahead_of_the_server_is_judged_and_kept_at_the_server_s_ticks()
    {
        var motion = Motion();
        var bot = Walked(motion);
        // 25 own ticks in one server tick: judged over the one server tick, not the 25 it claims.
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(12, 25), MotorKind.Sprint, ticks: 25, serverTicks: 1).Broken);

        var ahead = Walked(Motion());
        ahead.Own += 30;
        ahead.Step(0, presses: [CommandKind.Dodge]);
        var dodge = ahead.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, dodge.Outcome);
        Assert.Equal(ahead.Server, dodge.Starts.Single().OwnTick);
        Assert.Equal(ahead.Server, dodge.Frames[^1].Tick);
    }

    [Fact]
    public void An_own_tick_ahead_within_the_tolerance_is_clamped_but_not_counted()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Own += Tuning.OwnTickToleranceTicks;
        // Its view tick is a snapshot's, never ahead of the server.
        var report = bot.Build(0.1f);
        var result = bot.Send(report with { ViewTick = bot.Server });
        Assert.Equal(new ClampedTick(bot.Server, true), result.OwnTick);
        Assert.Equal(0, motion.ClampsOf(bot.Id));
        Assert.DoesNotContain(_log, l => l.Contains(DungeonMotion.ClampLine));
        bot.Own += 1;
        bot.Send(bot.Build(0.1f) with { ViewTick = bot.Server });
        Assert.Equal(1, motion.ClampsOf(bot.Id));
    }

    private static ActionTiming? Charge(string id) => id == "charge" ? new ActionTiming(30, 20, 5, 0, ActionMotors.ChargeRun, MovementSkill: true) : null;

    /// <summary>Steps a bot until a report isn't taken (or <paramref name="steps"/> run out) and returns that report's result.</summary>
    private static MotionResult? FirstForced(int steps, Func<int, MotionResult> step)
    {
        for (var i = 0; i < steps; i++)
        {
            var result = step(i);
            if (result.Outcome != MotionOutcome.Taken) return result;
        }
        return null;
    }

    [Fact]
    public void A_shield_charge_held_well_past_any_duration_is_not_forced()
    {
        var motion = Motion(Charge);
        var bot = Walked(motion);
        var run = Distance(Tuning.ChargeRunSpeedCap, 1);
        Assert.Equal(MotionOutcome.Taken, bot.Step(run, MotorKind.ChargeRun, start: StartKind.Skill, actionId: "charge").Outcome);
        for (var i = 0; i < 600; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(run, MotorKind.ChargeRun).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
        // A break in the run ends it: back in the run without a new start, it has the walk's cap.
        for (var i = 0; i < 30; i++) bot.Step(Distance(Tuning.WalkSpeedCap, 1));
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(Tuning.ChargeRunSpeedCap, 10), MotorKind.ChargeRun, ticks: 10).Broken);
    }

    [Fact]
    public void Dodge_chain_at_the_cap_is_forced()
    {
        var cycle = Dodge.TotalTicks - Tuning.DodgeSlackTicks;
        MotionResult Chain(MotionBot bot, int i, Func<int, float> dx) => i % cycle == 0
            ? bot.Step(dx(0), MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge)
            : bot.Step(dx(i % cycle), MotorKind.Dodge);

        // Dodges back to back at the dodge's data (4 m in its invulnerable ticks) are taken.
        var honest = Walked(Motion());
        float Data(int k) => k > Dodge.StartupTicks && k <= Dodge.StartupTicks + Dodge.InvulnerableTicks ? Dodge.DistancePerTick : 0;
        Assert.Null(FirstForced(cycle * 10, i => Chain(honest, i, Data)));

        // At the dodge cap with its slack on every tick, each dodge runs out of its budget.
        var bot = Walked(Motion());
        var result = FirstForced(cycle * 10, i => Chain(bot, i, _ => Distance(24.5f, 1)));
        Assert.Equal(MotionLimit.Speed, result?.Broken);

        // Within the cap on every tick but 1.5 times the dodge's distance each time: the budget doesn't cover it.
        var far = Walked(Motion());
        float Far(int k) => k >= Dodge.StartupTicks && k < Dodge.StartupTicks + 15 ? Dodge.Distance * 1.5f / 15 : 0;
        Assert.Equal(MotionLimit.Speed, FirstForced(cycle * 10, i => Chain(far, i, Far))?.Broken);
    }

    [Fact]
    public void Unknown_action_id_raises_no_cap()
    {
        var bot = Walked(Motion());
        Assert.Equal(MotionLimit.Speed,
            bot.Step(Distance(Tuning.WalkSpeedCap * 1.4f, 10), MotorKind.Attack, ticks: 10, start: StartKind.Attack, actionId: "nope").Broken);
        var skill = Walked(Motion());
        Assert.Equal(MotionLimit.Speed,
            skill.Step(Distance(Tuning.WalkSpeedCap * 1.4f, 10), MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: "any").Broken);
    }

    [Theory]
    [InlineData(MotorKind.ChargeRun)]
    [InlineData(MotorKind.Launch)]
    [InlineData(MotorKind.Hover)]
    public void A_skill_state_its_data_does_not_have_raises_no_cap(MotorKind kind)
    {
        // A known skill with a lunge but none of the skill states; the hover's cap is the walk's, so it is judged at a run.
        var bot = Walked(Motion(id => id == "slash" ? new ActionTiming(20, 30, 3) : null));
        var speed = kind == MotorKind.Hover ? Tuning.WalkSpeedCap * 1.4f : Tuning.CapOf(kind);
        var result = bot.Step(Distance(speed, 10), kind, ticks: 10, start: StartKind.Skill, actionId: "slash");
        Assert.Equal(MotionLimit.Speed, result.Broken);
    }

    [Fact]
    public void Attack_chain_cannot_outrun_its_lunges()
    {
        static ActionTiming? L1(string id) => id == "l1" ? new ActionTiming(20, 30, 3) : null;
        MotionResult Chain(MotionBot bot, int i, float dx) => i % 20 == 0
            ? bot.Step(dx, MotorKind.Attack, start: StartKind.Attack, actionId: "l1")
            : bot.Step(i % 20 < 12 ? dx : 0, MotorKind.Attack);

        // Each attack's 3 m lunge in its first 12 ticks is taken, chain after chain.
        var honest = Walked(Motion(L1));
        Assert.Null(FirstForced(200, i => Chain(honest, i, 3f / 12)));

        // At the attack cap with its slack on every tick, the chain runs out of each lunge's budget.
        var bot = Walked(Motion(L1));
        Assert.Equal(MotionLimit.Speed, FirstForced(200, i => Chain(bot, i, Distance(24.5f, 1)))?.Broken);
    }

    [Fact]
    public void A_slow_report_after_a_dodge_gets_one_tick_of_its_cap()
    {
        var bot = Walked(Motion());
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.4f, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge).Outcome);
        // 30 own ticks at the dodge's cap would allow 12.5 m; one tick of it and the walk's for the rest don't allow 9.9.
        Assert.Equal(MotionLimit.Speed, bot.Step(9.9f, MotorKind.Walk, ticks: 30).Broken);
    }

    [Fact]
    public void Flat_air_after_a_dodge_keeps_no_dodge_speed()
    {
        var fast = Distance(24.5f, 1);
        var bot = Walked(Motion());
        Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge).Outcome);
        Assert.Equal(MotionLimit.Speed, FirstForced(60, _ => bot.Step(fast, MotorKind.Air))?.Broken);

        // Nor does the landing after an air span that never left the take-off height.
        var landed = Walked(Motion());
        landed.Step(fast, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge);
        landed.Step(fast, MotorKind.Air);
        Assert.Equal(MotionLimit.Speed, FirstForced(10, _ => landed.Step(fast, MotorKind.Walk))?.Broken);

        // A dodge carried off a ledge keeps the speed it moved at, not the dodge's cap.
        var slow = Walked(Motion());
        slow.Step(Distance(Tuning.WalkSpeedCap, 1), MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge);
        Assert.Equal(MotionLimit.Speed, FirstForced(10, _ => slow.Step(Distance(18, 1), MotorKind.Air, dy: -0.05f))?.Broken);
    }

    [Fact]
    public void Air_rise_past_a_jump_apex_is_forced()
    {
        // A steady climb under a light gravity, so only the rise holds it (not the fall under gravity).
        var light = new MovementTuning { Gravity = 1f };
        var up = Distance(8, 1);
        var motion = Motion(movement: light);
        var bot = Walked(motion);
        var result = FirstForced(600, _ => bot.Step(0, MotorKind.Air, dy: up));
        Assert.Equal(MotionLimit.Rise, result?.Broken);
        Assert.InRange(bot.Y, motion.JumpBudget, motion.JumpBudget + 2 * up);

        // A launch adds its data's rise to the jump's.
        var launched = Walked(Motion(id => id == "launcher" ? new ActionTiming(30, 40, 0, 3, ActionMotors.Launch) : null, light));
        Assert.Equal(MotionOutcome.Taken, launched.Step(0, MotorKind.Launch, dy: up, start: StartKind.Skill, actionId: "launcher").Outcome);
        for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, launched.Step(0, MotorKind.Launch, dy: up).Outcome);
        Assert.Equal(MotionLimit.Rise, FirstForced(600, _ => launched.Step(0, MotorKind.Air, dy: up))?.Broken);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(12)]
    public void Honest_ledge_dodge_keeps_recovery_drift(int airborneFrom)
    {
        // One report a tick, following CharacterMotor.StepDodge: the invulnerable ticks at the dodge's speed, then in mid-air the
        // recovery keeps it, braking at the air's 4 m/s², while falling at 1.5 times gravity 28; a 3 m drop, then the ground's 45 m/s².
        var motion = Motion();
        var bot = Walked(motion);
        float v = 6, vy = 0, dropped = 0;
        var air = false;
        long? airborneInvulnerableTick = null;
        void Send(float dx, MotorKind motor, bool start = false) =>
            bot.Step(dx, motor, presses: start ? [CommandKind.Dodge] : null, start: start ? StartKind.Dodge : null, dy: air ? vy / 60f : 0);
        for (var d = 0; d < Dodge.TotalTicks; d++)
        {
            // Airborne from the dodge's invulnerable tick airborneFrom (1 to 12).
            if (d == Dodge.StartupTicks + airborneFrom - 1) air = true;
            if (d < Dodge.StartupTicks) v = Math.Max(v - 1f, 0);
            else if (d < Dodge.StartupTicks + Dodge.InvulnerableTicks) v = Dodge.DistancePerTick * 60f;
            else v = air ? v - 4f / 60f : 0;
            if (air) { vy = Math.Max(vy - 42f / 60f, -30); dropped -= vy / 60f; }
            Send(v / 60f, MotorKind.Dodge, start: d == 0);
            if (air && d < Dodge.StartupTicks + Dodge.InvulnerableTicks) airborneInvulnerableTick = bot.Own;
        }
        while (dropped < 3f)
        {
            v -= 4f / 60f;
            vy = Math.Max(vy - 42f / 60f, -30);
            dropped -= vy / 60f;
            Send(v / 60f, MotorKind.Air);
        }
        air = false;
        for (var i = 0; i < 30; i++)
        {
            v = Math.Max(v - 45f / 60f, Tuning.WalkSpeedCap);
            Send(v / 60f, MotorKind.Walk);
        }
        Assert.Equal(0, motion.BreaksOf(bot.Id));
        // The client reports the airborne dodge as a dodge, so its invulnerable ticks stay in the history.
        Assert.NotNull(motion.HistoryOf(bot.Id)!.At(airborneInvulnerableTick!.Value)?.DodgeStartTick);
    }

    [Fact]
    public void Forced_state_does_not_reset_spacing()
    {
        // An attack with a 3 m lunge, a break 2 ticks later, the acknowledgement, and another attack 4 own ticks after the first.
        var motion = Motion(id => id == "a" ? new ActionTiming(30, 30, 3) : null);
        var bot = Walked(motion);
        motion.SetRoundTrip(bot.Id, 1);
        Assert.Single(bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Starts);
        var forced = bot.Step(9f, ticks: 2);
        Assert.Equal(MotionOutcome.Forced, forced.Outcome);
        bot.Apply(forced.Forced!);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        // The client plays the new attack and its lunge: the start is refused, its movement isn't forced again.
        var again = bot.Step(0.25f, MotorKind.Attack, start: StartKind.Attack, actionId: "a");
        Assert.Equal(MotionOutcome.Taken, again.Outcome);
        Assert.Empty(again.Starts);
        Assert.Single(again.RefusedStarts);
        for (var i = 1; i < 12; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.25f, MotorKind.Attack).Outcome);
        Assert.Equal(1, motion.BreaksOf(bot.Id));
        // Once the old spacing has passed, a start is taken again.
        Assert.Single(bot.Step(0, MotorKind.Attack, ticks: 30, start: StartKind.Attack, actionId: "a").Starts);

        // The same with dodges: a break 1 tick after the start, and a whole new dodge played after the acknowledgement.
        var dodgeMotion = Motion();
        var dodging = Walked(dodgeMotion);
        dodgeMotion.SetRoundTrip(dodging.Id, 1);
        dodging.Step(0, presses: [CommandKind.Dodge]);
        Assert.Single(dodging.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Starts);
        var broke = dodging.Step(9f, MotorKind.Dodge);
        Assert.Equal(MotionOutcome.Forced, broke.Outcome);
        dodging.Apply(broke.Forced!);
        dodging.Step(0);
        dodging.Step(0, presses: [CommandKind.Dodge]);
        float Data(int k) => k > Dodge.StartupTicks && k <= Dodge.StartupTicks + Dodge.InvulnerableTicks ? Dodge.DistancePerTick : 0;
        var second = dodging.Step(Data(0), MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, second.Outcome);
        Assert.Empty(second.Starts);
        Assert.Single(second.RefusedStarts);
        for (var k = 1; k < Dodge.TotalTicks; k++)
        {
            Assert.Equal(MotionOutcome.Taken, dodging.Step(Data(k), MotorKind.Dodge).Outcome);
            // A refused dodge grants no i-frames.
            Assert.Null(dodgeMotion.HistoryOf(dodging.Id)!.At(dodging.Own)?.DodgeStartTick);
        }
        Assert.Equal(1, dodgeMotion.BreaksOf(dodging.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void A_stall_over_the_cap_at_the_supported_lag_gets_no_forced_state(int delay)
    {
        // Reports stamped at their send tick arrive delay ticks late; a stall's worth of them, with attacks at their 12-tick spacing
        // from the first held report on, are held back and delivered in one server tick.
        foreach (var stall in new[] { 18, 20, 24, 30, 45 })
        {
            var motion = Motion(id => id == "a" ? new ActionTiming(12, 12) : null);
            var bot = new MotionBot(motion);
            bot.Join();
            bot.Own -= delay;
            for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
            var held = new List<PlayerReportMessage>();
            for (var i = 0; i < stall; i++)
                held.Add(i % 12 == 0 ? bot.Build(0.1f, MotorKind.Attack, start: StartKind.Attack, actionId: "a") : bot.Build(0.1f));
            foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
            for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
            Assert.Equal(0, motion.BreaksOf(bot.Id));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public void A_server_hitch_handling_its_reports_on_one_tick_gets_no_forced_state(int delay)
    {
        // The server's tick stops for the hitch; every report that arrived meanwhile is handled on its first tick after (which runs
        // hitch - 1 ticks late), and the ticks it missed then run back to back with nothing to handle.
        foreach (var hitch in new[] { 6, 7, 8 })
        {
            var motion = Motion();
            var bot = new MotionBot(motion);
            bot.Join();
            bot.Own -= delay;
            for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
            var held = new List<PlayerReportMessage>();
            for (var i = 0; i < hitch; i++) held.Add(bot.Build(0.1f, serverTicks: 0));
            bot.Server += 1;
            bot.ServerLate(hitch - 1);
            foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
            bot.Server += hitch - 1;
            bot.ServerLate(0);
            for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
            Assert.Equal(0, motion.BreaksOf(bot.Id));
        }
    }

    [Theory]
    [InlineData(24)]
    [InlineData(30)]
    public void Starts_held_back_by_a_stall_over_the_cap_keep_their_spacing(int stall)
    {
        // Attacks every 12 own ticks (their spacing), held back by the stall and delivered in one server tick.
        var motion = Motion(id => id == "a" ? new ActionTiming(12, 12) : null);
        var bot = Walked(motion);
        var held = new List<PlayerReportMessage>();
        for (var i = 1; i <= stall; i++)
            held.Add(i % 12 == 1 ? bot.Build(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a") : bot.Build(0, MotorKind.Attack));
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void Stale_packets_arriving_during_a_stall_dont_shorten_its_credit()
    {
        // The link repeats the last taken report through the stall (a duplicate, stale by its number); the held reports, with
        // attacks at their spacing, still keep their gaps.
        var motion = Motion(id => id == "a" ? new ActionTiming(12, 12) : null);
        var bot = Walked(motion);
        var last = bot.Build(0);
        Assert.Equal(MotionOutcome.Taken, bot.Send(last).Outcome);
        var held = new List<PlayerReportMessage>();
        for (var i = 1; i <= 30; i++)
        {
            held.Add(i % 12 == 1 ? bot.Build(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a") : bot.Build(0, MotorKind.Attack));
            Assert.Equal(MotionOutcome.Stale, bot.Send(last).Outcome);
        }
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void A_rejoin_forgets_the_old_clients_presses()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Step(0, presses: [CommandKind.Dodge, CommandKind.Guard]);
        Assert.NotNull(motion.HistoryOf(bot.Id)!.Newest!.Value.GuardPressTick);
        // A fresh client process joins two ticks later and reports a dodge start with no press of its own.
        var fresh = new MotionBot(motion) { Server = bot.Server + 2, Own = bot.Own + 2, X = bot.X };
        fresh.Join();
        Assert.Equal(MotionLimit.DodgeWithoutPress, fresh.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Broken);

        var guard = new MotionBot(motion) { Server = fresh.Server + 60, Own = fresh.Own + 60, X = fresh.X };
        guard.Applied = guard.Join();
        guard.Step(0, flags: MotionFlags.Guarding);
        Assert.Null(motion.HistoryOf(bot.Id)!.Newest!.Value.GuardPressTick);
    }

    [Fact]
    public void Taken_starts_a_stall_bunched_onto_one_clamped_tick_come_back_with_their_ticks_as_sent_too()
    {
        var motion = Motion(id => id == "a" ? new ActionTiming(12, 12) : null);
        var bot = Walked(motion);
        var held = new List<PlayerReportMessage>();
        for (var i = 1; i <= 30; i++)
            held.Add(i % 12 == 1 ? bot.Build(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a") : bot.Build(0, MotorKind.Attack));
        var starts = new List<ReportedStart>();
        var sent = new List<ReportedStart>();
        foreach (var report in held)
        {
            var result = bot.Send(report);
            starts.AddRange(result.Starts);
            sent.AddRange(result.SentStarts);
        }
        // The first two clamp to the cap's floor, while as sent they are 12 apart; the third isn't clamped.
        var floor = bot.Server - Tuning.ViewLagCapTicks;
        Assert.Equal([floor, floor, bot.Own - 5], starts.Select(s => s.OwnTick));
        Assert.Equal([bot.Own - 29, bot.Own - 17, bot.Own - 5], sent.Select(s => s.OwnTick));
        Assert.Equal(starts.Select(s => s with { OwnTick = 0 }), sent.Select(s => s with { OwnTick = 0 }));
    }

    [Fact]
    public void Stall_30_with_chain_and_dodge_gets_no_forced_state()
    {
        var motion = Motion(id => id == "a" ? new ActionTiming(12, 12) : null);
        var bot = Walked(motion);
        var held = new List<PlayerReportMessage>();
        // A dodge on +2 and +26 (each after its press), all 30 reports delivered in one server tick.
        for (var i = 1; i <= 30; i++)
        {
            held.Add(i switch
            {
                1 or 25 => bot.Build(0, i == 1 ? MotorKind.Walk : MotorKind.Dodge, presses: [CommandKind.Dodge]),
                2 or 26 => bot.Build(0, MotorKind.Dodge, start: StartKind.Dodge),
                _ => bot.Build(0, MotorKind.Dodge),
            });
        }
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));

        // Then, after the dodge, an attack chain at its spacing behind another 30-tick stall.
        for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        held.Clear();
        for (var i = 1; i <= 30; i++)
            held.Add(i % 12 == 1 ? bot.Build(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a") : bot.Build(0, MotorKind.Attack));
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public void Starts_claiming_far_past_ticks_still_bunch_on_the_clamp(int stall)
    {
        // Starts 12 own ticks apart as sent but far older than the cap and any stall's credit: judged together, so too soon.
        var motion = Motion(id => id == "a" ? new ActionTiming(12, 12) : null);
        var bot = Walked(motion);
        for (var i = 0; i < stall; i++) bot.Build(0);
        var report = bot.Build(0, MotorKind.Attack);
        var past = report.OwnTick - 1000;
        report = report with
        {
            Starts = new ValueList<ReportedStart>([new ReportedStart(past, StartKind.Attack, "a"), new ReportedStart(past + 12, StartKind.Attack, "a")]),
        };
        var result = bot.Send(report);
        Assert.Equal(MotionLimit.AttackTooSoon, result.Broken);
        Assert.Empty(result.Starts);
    }

    [Fact]
    public void Repeated_own_tick_burst_is_bounded()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var startX = motion.PoseOf(bot.Id)!.Value.X;
        // A sprint step, then 29 sprint reports repeating its own tick in the same server tick, a sprint tick's 0.25 m each: the
        // step and one repeat are taken.
        for (var i = 0; i < 30; i++) bot.Step(0.25f, MotorKind.Sprint, ticks: i == 0 ? 1 : 0, serverTicks: i == 0 ? 1 : 0);
        var moved = motion.PoseOf(bot.Id)!.Value.X - startX;
        Assert.InRange(moved, 0, Distance(Tuning.SprintSpeedCap * Tuning.SpeedSlack, 2) + Tuning.SlackDistance);
        Assert.True(motion.BreaksOf(bot.Id) > 0);
    }

    [Fact]
    public void An_own_tick_repeated_once_per_slew_interval_is_judged_over_one_tick()
    {
        var motion = Motion();
        var bot = Walked(motion);
        // The client's slew holds its own tick at most once per interval: a walk tick each time, never forced.
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, ticks: 0, serverTicks: 1).Outcome);
            // The next tick moves 2 to catch up with the server, as the slew forward does.
            for (var k = 0; k < Tuning.ClockSlewIntervalTicks - 1; k++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, ticks: k == 0 ? 2 : 1, serverTicks: 1).Outcome);
        }
        Assert.Equal(0, motion.BreaksOf(bot.Id));
        // A second hold sooner is judged over no tick.
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, ticks: 0, serverTicks: 1).Outcome);
        Assert.Equal(MotionLimit.OwnTickRate, bot.Step(0.1f, ticks: 0, serverTicks: 1).Broken);
    }

    [Fact]
    public void Attack_start_inside_dodge_is_forced()
    {
        var motion = Motion(id => id == "a" ? new ActionTiming(20, 30) : null);
        var bot = Walked(motion);
        bot.Step(0, presses: [CommandKind.Dodge]);
        Assert.Single(bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge).Starts);
        for (var i = 0; i < 3; i++) bot.Step(0, MotorKind.Dodge);
        var attack = bot.Step(0, MotorKind.Dodge, start: StartKind.Attack, actionId: "a");
        Assert.Equal(MotionLimit.AttackTooSoon, attack.Broken);
        Assert.Empty(attack.Starts);

        // A skill without a run is the same.
        var skill = Walked(Motion(id => id == "slash" ? new ActionTiming(20, 30, 3) : null));
        skill.Step(0, presses: [CommandKind.Dodge]);
        skill.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionLimit.AttackTooSoon, skill.Step(0, MotorKind.Dodge, ticks: 4, start: StartKind.Skill, actionId: "slash").Broken);

        // Once the dodge has ended, an attack is taken.
        var after = Walked(Motion(id => id == "a" ? new ActionTiming(20, 30) : null));
        after.Step(0, presses: [CommandKind.Dodge]);
        after.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Single(after.Step(0, MotorKind.Attack, ticks: Dodge.TotalTicks - Tuning.DodgeSlackTicks, start: StartKind.Attack, actionId: "a").Starts);
    }

    [Fact]
    public void Shield_charge_start_out_of_a_dodge_is_taken()
    {
        // The movement skill's long press cuts the dodge short (CharacterMotor.TryLongPress from the dodge).
        var motion = Motion(Charge);
        var bot = Walked(motion);
        bot.Step(0, presses: [CommandKind.Dodge]);
        bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        for (var i = 0; i < 3; i++) bot.Step(0, MotorKind.Dodge);
        var charge = bot.Step(Distance(Tuning.ChargeRunSpeedCap, 1), MotorKind.ChargeRun, start: StartKind.Skill, actionId: "charge");
        Assert.Equal(MotionOutcome.Taken, charge.Outcome);
        Assert.Single(charge.Starts);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    /// <summary>A bot that has walked for a second with its reports arriving <paramref name="delay"/> ticks after they were stamped.</summary>
    private static MotionBot Lagged(DungeonMotion motion, int delay)
    {
        var bot = new MotionBot(motion);
        bot.Join();
        bot.Own -= delay;
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        return bot;
    }

    /// <summary>Sends <paramref name="build"/>'s report for k = 1 to <paramref name="last"/>, holding those from <paramref name="holdFrom"/> for <paramref name="stall"/> reports and delivering them on one server tick.</summary>
    private static void PlayWithStall(MotionBot bot, int last, int holdFrom, int stall, Func<int, PlayerReportMessage> build)
    {
        var held = new List<PlayerReportMessage>();
        for (var k = 1; k <= last; k++)
        {
            var report = build(k);
            if (k >= holdFrom && k < holdFrom + stall) held.Add(report);
            else
            {
                foreach (var h in held) Assert.Equal(MotionOutcome.Taken, bot.Send(h).Outcome);
                held.Clear();
                Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(6)]
    public void A_stall_starting_inside_a_dodge_gets_no_forced_state(int delay)
    {
        // The start arrives on time; the reports from the dodge's 15th tick on are held back by the stall.
        foreach (var stall in new[] { 20, 30, 40 })
        {
            var motion = Motion();
            var bot = Lagged(motion, delay);
            var start = 11;
            PlayWithStall(bot, 90, 26, stall, k =>
            {
                var d = k - start;
                if (k == 10) return bot.Build(0.1f, presses: [CommandKind.Dodge]);
                if (d < 0 || d >= Dodge.TotalTicks) return bot.Build(0.1f);
                var dx = d > Dodge.StartupTicks && d <= Dodge.StartupTicks + Dodge.InvulnerableTicks ? 1f / 3 : 0;
                return bot.Build(dx, MotorKind.Dodge, start: d == 0 ? StartKind.Dodge : null);
            });
            Assert.Equal(0, motion.BreaksOf(bot.Id));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(6)]
    public void A_stall_starting_inside_a_lunge_gets_no_forced_state(int delay)
    {
        // A 3 m lunge over its 12 ticks; the reports from its 4th tick on are held back by the stall.
        foreach (var stall in new[] { 20, 30, 40 })
        {
            var motion = Motion(id => id == "lunge" ? new ActionTiming(24, 12, 3) : null);
            var bot = Lagged(motion, delay);
            PlayWithStall(bot, 90, 13, stall, k =>
            {
                var d = k - 10;
                if (d < 0 || d >= 12) return bot.Build(0.1f);
                return bot.Build(0.25f, MotorKind.Attack, start: d == 0 ? StartKind.Attack : null, actionId: "lunge");
            });
            Assert.Equal(0, motion.BreaksOf(bot.Id));
        }
    }

    [Fact]
    public void A_second_start_inside_a_refused_one_is_forced()
    {
        var motion = Motion();
        var bot = Walked(motion);
        motion.SetRoundTrip(bot.Id, 1);
        bot.Step(0, presses: [CommandKind.Dodge]);
        bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        var broke = bot.Step(9f, MotorKind.Dodge);
        bot.Apply(broke.Forced!);
        bot.Step(0);
        var refused = bot.Step(0.3f, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, refused.Outcome);
        Assert.Single(refused.RefusedStarts);
        bot.Step(0.3f, MotorKind.Dodge);
        var second = bot.Step(0.3f, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge);
        Assert.Equal(MotionLimit.DodgeTooSoon, second.Broken);

        // The same with attacks.
        var attacks = Motion(id => id == "a" ? new ActionTiming(30, 30, 3) : null);
        var attacker = Walked(attacks);
        attacks.SetRoundTrip(attacker.Id, 1);
        attacker.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a");
        var hit = attacker.Step(9f, MotorKind.Attack);
        attacker.Apply(hit.Forced!);
        attacker.Step(0);
        Assert.Single(attacker.Step(0.25f, MotorKind.Attack, start: StartKind.Attack, actionId: "a").RefusedStarts);
        attacker.Step(0.25f, MotorKind.Attack);
        Assert.Equal(MotionLimit.AttackTooSoon, attacker.Step(0.25f, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Broken);
    }

    [Theory]
    [InlineData(StartKind.Dodge)]
    [InlineData(StartKind.Attack)]
    public void Refused_starts_cannot_chain_their_budgets(StartKind kind)
    {
        // A cheat: a start every tick at the state's cap with its slack, acknowledging each forced state at once.
        var motion = Motion(id => id == "a" ? new ActionTiming(30, 30, 3) : null);
        var bot = Walked(motion);
        motion.SetRoundTrip(bot.Id, 1);
        var motor = kind == StartKind.Dodge ? MotorKind.Dodge : MotorKind.Attack;
        var fast = Distance(Tuning.CapOf(motor) * Tuning.SpeedSlack, 1);
        var fromX = motion.PoseOf(bot.Id)!.Value.X;
        var fromServer = bot.Server;
        for (var i = 0; i < 1200; i++)
        {
            var result = bot.Step(fast, motor, presses: kind == StartKind.Dodge ? [CommandKind.Dodge] : null, start: kind, actionId: "a");
            if (result.Forced is { } forced)
            {
                bot.Apply(forced);
                bot.Step(0);
            }
        }
        var speed = (motion.PoseOf(bot.Id)!.Value.X - fromX) * 60f / (bot.Server - fromServer);
        Assert.InRange(speed, 0, 15);
    }

    /// <summary>History ticks in [<paramref name="from"/>, <paramref name="to"/>] whose own entry is in a dodge's invulnerable ticks.</summary>
    private static int InvulnerableTicks(DungeonMotion motion, long id, long from, long to)
    {
        var count = 0;
        for (var t = from; t <= to; t++)
        {
            if (motion.HistoryOf(id)!.At(t) is not { } e || e.OwnTick != t || e.DodgeStartTick is not { } s) continue;
            var d = t - s;
            if (d >= Dodge.StartupTicks && d < Dodge.StartupTicks + Dodge.InvulnerableTicks) count++;
        }
        return count;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dodge_starts_bunched_by_stall_credit(bool secondPress)
    {
        // Walked to server tick w, then silent for 30 ticks; on w + 30: a press and a dodge start at w + 1 (judged there, clamped to
        // w + 13), dodge reports, and a second start at w + 24: 23 judged ticks after the first, 11 clamped.
        var motion = Motion();
        var bot = Walked(motion);
        var w = bot.Server;
        var seq = bot.Sequence;
        var server = w + 30;
        MotionResult Send(long own, MotorKind motor, ReportedInput[] frames, ReportedStart[] starts) =>
            motion.Report(bot.Id, new PlayerReportMessage(++seq, own, Math.Min(own, server), 0, MotionBot.Pose(bot.X), motor, MotionFlags.None,
                new ValueList<ReportedInput>(frames), new ValueList<ReportedStart>(starts)), Math.Max(server, own));
        var first = Send(w + 2, MotorKind.Dodge, [MotionBot.Frame(w + 1, CommandKind.Dodge)], [new ReportedStart(w + 1, StartKind.Dodge, "")]);
        Assert.Single(first.Starts);
        for (var own = w + 16; own <= w + 23; own++) Assert.Equal(MotionOutcome.Taken, Send(own, MotorKind.Dodge, [], []).Outcome);
        ReportedInput[] press = secondPress ? [MotionBot.Frame(w + 23, CommandKind.Dodge)] : [];
        var second = Send(w + 24, MotorKind.Dodge, press, [new ReportedStart(w + 24, StartKind.Dodge, "")]);
        if (!secondPress)
        {
            // One press backs one start.
            Assert.Equal(MotionLimit.DodgeWithoutPress, second.Broken);
            return;
        }
        Assert.Equal(MotionOutcome.Taken, second.Outcome);
        Assert.Empty(second.Starts);
        Assert.Single(second.RefusedStarts);
        for (var own = w + 25; own <= w + 47; own++) Assert.Equal(MotionOutcome.Taken, Send(own, MotorKind.Dodge, [], []).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
        Assert.InRange(InvulnerableTicks(motion, bot.Id, w + 13, w + 38), 0, Dodge.InvulnerableTicks);
    }

    [Fact]
    public void An_honest_stall_with_two_dodges_loses_only_the_bunched_dodge_s_i_frames()
    {
        // Dodges sent on +2 and +26, a 30-tick stall at no delay: the first clamps to +13, so the second is 13 ticks after it.
        var motion = Motion();
        var bot = Walked(motion);
        var w = bot.Server;
        var held = new List<PlayerReportMessage>();
        for (var i = 1; i <= 30; i++)
        {
            held.Add(i switch
            {
                1 or 25 => bot.Build(0, i == 1 ? MotorKind.Walk : MotorKind.Dodge, presses: [CommandKind.Dodge]),
                2 or 26 => bot.Build(0, MotorKind.Dodge, start: StartKind.Dodge),
                _ => bot.Build(0, MotorKind.Dodge),
            });
        }
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, i < 20 ? MotorKind.Dodge : MotorKind.Walk).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
        // The second dodge's 12 i-frame ticks are lost; the first keeps the 10 the clamp left it (+16 to +25).
        Assert.Equal(0, InvulnerableTicks(motion, bot.Id, w + 26, w + 60));
        Assert.Equal(10, InvulnerableTicks(motion, bot.Id, w + 13, w + 25));
    }
}
