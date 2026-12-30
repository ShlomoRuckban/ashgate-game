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

    private DungeonMotion Motion(Func<string, int?>? spacing = null) => new(Tuning, Dodge, spacing ?? (_ => null), _log.Add);

    /// <summary>A joined bot that has walked for a second, so its banks are in their steady state.</summary>
    private MotionBot Walked(DungeonMotion motion)
    {
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        return bot;
    }

    private static float Distance(float speed, int ticks) => speed * ticks / 60f;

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
        var motion = Motion();
        var bot = Walked(motion);
        var cap = Tuning.CapOf(kind);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, kind, ticks: 10).Outcome);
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
        // The report that stops sprinting is held to the faster of the two states, the next one to the walk's.
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(12, 10), MotorKind.Walk, ticks: 10).Outcome);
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
    public void A_client_clock_running_one_and_a_half_times_fast_breaks_the_own_tick_rate_limit()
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
        Assert.Equal(MotionLimit.OwnTickRate, result!.Broken);
        // The 60-tick bank drains by 0.45 a server tick: about 133 server ticks (the arithmetic of the defaults).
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
    public void A_dodge_after_its_press_is_taken_and_lasts_at_most_its_data()
    {
        var motion = Motion();
        var bot = Walked(motion);
        bot.Step(0, presses: [CommandKind.Dodge]);
        var start = bot.Step(0, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionOutcome.Taken, start.Outcome);
        Assert.Single(start.Starts);
        // A dodge covers its 4 m in its invulnerable ticks, within the dodge cap.
        for (var i = 1; i < Dodge.TotalTicks + Tuning.DodgeSlackTicks; i++)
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
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Air).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Walk).Outcome);
        for (var i = 0; i < 20; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(fast, MotorKind.Air).Outcome);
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
        bot.Step(fast, MotorKind.Air);
        bot.Step(0, MotorKind.Walk);
        for (var i = 0; i < Tuning.LandingCarryTicks; i++) bot.Step(0, MotorKind.Walk);
        bot.Step(0, MotorKind.Air);
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(18 * 1.2f, 10), MotorKind.Air, ticks: 10).Broken);
    }

    [Fact]
    public void Attack_starts_no_closer_together_than_the_frame_data_allows()
    {
        var motion = Motion(id => id == "warrior.l1" ? 20 : null);
        var bot = Walked(motion);
        Assert.Single(bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "warrior.l1").Starts);
        Assert.Single(bot.Step(0, MotorKind.Attack, ticks: 20, start: StartKind.Attack, actionId: "warrior.l1").Starts);
        var soon = bot.Step(0, MotorKind.Attack, ticks: 19, start: StartKind.Skill, actionId: "Launcher");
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
        Assert.Equal(MotionLimit.AttackTooSoon, bot.Step(0, MotorKind.Attack, ticks: Tuning.MinAttackSpacingTicks - 1, start: StartKind.Attack, actionId: "x").Broken);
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
}
