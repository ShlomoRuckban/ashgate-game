using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

/// <summary>
/// An attack's or skill's committed ticks (<see cref="ActionTiming.CommitTicks"/>) from the frame data, and the dungeon holding its
/// owner to them; the movement-role flag; the rise from the movement data, the rise and commitment log lines; the fall on judged ticks.
/// </summary>
public class CommitmentTests
{
    private static readonly MotionTuning Tuning = new();
    private static readonly MovementTuning Movement = new();

    private readonly List<string> _log = [];

    private static AttackData Frames(int startup = 6, int active = 3, int recovery = 22, int cancelAt = 22,
        AttackCancels cancels = AttackCancels.Dodge | AttackCancels.Guard) => new()
    {
        Id = "a",
        StartupTicks = startup,
        ActiveTicks = active,
        RecoveryTicks = recovery,
        ChainWindow = TickWindow.None,
        CancelWindow = new TickWindow(cancelAt, startup + active + recovery - 1),
        CancelledBy = cancels,
    };

    private DungeonMotion Motion(Func<string, ActionTiming?> actions, MovementTuning? movement = null) =>
        new(Tuning, new DodgeTuning(), actions, _log.Add, movement: movement);

    private static MotionBot Walked(DungeonMotion motion)
    {
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        return bot;
    }

    // An attack "a" spaced and lasting 31 ticks, committed for 22 (the round 6 hand-off's case), and an aerial one committed to nothing.
    private static ActionTiming? Actions(string id) => id switch
    {
        "a" => new ActionTiming(31, 31, 0, CommitTicks: 22),
        "air" => new ActionTiming(20, 20, 0, CommitTicks: 0),
        _ => null,
    };

    [Fact]
    public void An_attack_commits_until_its_dodge_or_guard_cancel_window_or_its_end()
    {
        Assert.Equal(22, ActionTimings.Of(Frames(), Movement).CommitTicks);
        Assert.Equal(22, ActionTimings.Of(Frames(cancels: AttackCancels.Guard), Movement).CommitTicks);
        // Only a new start (a skill, the down attack) cancels it: it commits to its whole length.
        Assert.Equal(31, ActionTimings.Of(Frames(cancels: AttackCancels.Skill | AttackCancels.DownAttack), Movement).CommitTicks);
        Assert.Equal(31, ActionTimings.Of(Frames() with { CancelWindow = TickWindow.None }, Movement).CommitTicks);
    }

    [Fact]
    public void An_aerial_attack_commits_to_nothing_and_the_slam_to_its_recovery_after_a_first_tick_landing()
    {
        var slam = Frames(startup: 4, active: 60, recovery: 18) with { Id = "Slam", CancelWindow = TickWindow.None };
        var air = Frames() with { Id = "A1" };
        var all = ActionTimings.Build([Frames() with { Id = "L3" }], slam, [], Movement, aerial: [air]);
        Assert.Equal(22, all["L3"].CommitTicks);
        Assert.Equal(0, all["A1"].CommitTicks);
        Assert.Equal(1 + 18, all["Slam"].CommitTicks);
    }

    [Fact]
    public void A_skill_commits_to_its_cancel_window_or_end_a_halt_to_startup_plus_recovery_and_flags_the_movement_role()
    {
        var plain = new SkillData { Id = "stomp", Frames = Frames(startup: 10, active: 6, recovery: 20, cancelAt: 0, cancels: AttackCancels.None) with { CancelWindow = TickWindow.None } };
        Assert.Equal(36, ActionTimings.Of(plain, Movement).CommitTicks);
        Assert.False(ActionTimings.Of(plain, Movement).MovementSkill);

        var dodgeable = plain with { Frames = Frames(startup: 10, active: 6, recovery: 20, cancelAt: 24) };
        Assert.Equal(24, ActionTimings.Of(dodgeable, Movement).CommitTicks);

        var teleport = plain with { Id = "blink", Role = SkillRole.Movement };
        var t = ActionTimings.Of(teleport, Movement);
        Assert.Equal(10 + 20, t.CommitTicks);
        Assert.True(t.MovementSkill);
        Assert.Equal(ActionMotors.None, t.Motors);
    }

    [Fact]
    public void A_dodge_before_the_attacks_cancel_window_breaks_the_commitment_and_one_inside_it_is_taken()
    {
        var early = Walked(Motion(Actions));
        Assert.Equal(MotionOutcome.Taken, early.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
        for (var i = 1; i < 12; i++) Assert.Equal(MotionOutcome.Taken, early.Step(0, MotorKind.Attack).Outcome);
        Assert.Equal(MotionOutcome.Taken, early.Step(0, MotorKind.Attack, presses: [CommandKind.Dodge]).Outcome);
        var dodge = early.Step(0.3f, MotorKind.Dodge, start: StartKind.Dodge);
        Assert.Equal(MotionLimit.Committed, dodge.Broken);
        Assert.Contains(_log, l => l.Contains("Committed (13 ticks after its start, committed for 22)"));

        var late = Walked(Motion(Actions));
        Assert.Equal(MotionOutcome.Taken, late.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
        for (var i = 1; i < 21; i++) Assert.Equal(MotionOutcome.Taken, late.Step(0, MotorKind.Attack).Outcome);
        Assert.Equal(MotionOutcome.Taken, late.Step(0, MotorKind.Attack, presses: [CommandKind.Dodge]).Outcome);
        Assert.Equal(MotionOutcome.Taken, late.Step(0.3f, MotorKind.Dodge, start: StartKind.Dodge).Outcome);
    }

    [Theory]
    [InlineData(MotorKind.Walk)]
    [InlineData(MotorKind.Sprint)]
    [InlineData(MotorKind.Air)]
    public void Walking_sprinting_or_jumping_out_of_an_attacks_startup_breaks_the_commitment(MotorKind motor)
    {
        var bot = Walked(Motion(Actions));
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack).Outcome);
        Assert.Equal(MotionLimit.Committed, bot.Step(0.05f, motor).Broken);
    }

    [Fact]
    public void A_dodge_state_back_out_of_a_movement_skill_started_from_a_dodge_with_no_new_dodge_start_breaks_the_commitment()
    {
        var bot = Walked(Motion(id => id == "blink" ? new ActionTiming(20, 20, 3, CommitTicks: 15, MovementSkill: true) : null));
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.2f, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, MotorKind.Attack, start: StartKind.Skill, actionId: "blink").Outcome);
        Assert.Equal(MotionLimit.Committed, bot.Step(0.05f, MotorKind.Dodge).Broken);
    }

    [Fact]
    public void A_walk_after_the_commitment_a_hit_reaction_or_a_chain_start_in_it_is_taken()
    {
        var after = Walked(Motion(Actions));
        Assert.Equal(MotionOutcome.Taken, after.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
        for (var i = 1; i < 21; i++) Assert.Equal(MotionOutcome.Taken, after.Step(0, MotorKind.Attack).Outcome);
        Assert.Equal(MotionOutcome.Taken, after.Step(0.05f, MotorKind.Walk).Outcome);

        foreach (var shown in new[] { MotorKind.Knockback, MotorKind.Other })
        {
            var motion = Motion(Actions);
            var hit = Walked(motion);
            Assert.Equal(MotionOutcome.Taken, hit.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
            motion.Hitstun(hit.Id, new ReactionState(ReactionKind.Flinch, hit.Own + 1, 0, 1, 0, 1.2f, 8, 30), hit.Server);
            Assert.Equal(MotionOutcome.Taken, hit.Step(0.05f, shown).Outcome);
        }

        var aerial = Walked(Motion(Actions));
        Assert.Equal(MotionOutcome.Taken, aerial.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "air").Outcome);
        Assert.Equal(MotionOutcome.Taken, aerial.Step(0.05f, MotorKind.Walk).Outcome);
    }

    [Fact]
    public void A_movement_skill_with_no_run_may_start_out_of_a_dodge_and_any_other_skill_may_not()
    {
        ActionTiming? Skills(string id) => id switch
        {
            "blink" => new ActionTiming(20, 20, 3, MovementSkill: true),
            "stomp" => new ActionTiming(20, 20, 0),
            _ => null,
        };
        foreach (var (id, expected) in new[] { ("blink", MotionLimit.None), ("stomp", MotionLimit.AttackTooSoon) })
        {
            var bot = Walked(Motion(Skills));
            Assert.Equal(MotionOutcome.Taken, bot.Step(0.2f, MotorKind.Dodge, presses: [CommandKind.Dodge], start: StartKind.Dodge).Outcome);
            Assert.Equal(MotionOutcome.Taken, bot.Step(0.2f, MotorKind.Dodge).Outcome);
            Assert.Equal(expected, bot.Step(0.1f, MotorKind.Attack, start: StartKind.Skill, actionId: id).Broken);
        }
    }

    [Fact]
    public void The_rise_limit_is_the_movement_datas_jump_and_its_break_logs_the_height_and_allowance()
    {
        // A steady climb under a light gravity, so only the rise holds it (not the fall under gravity).
        var up = 7f / 60f;
        var high = new MovementTuning { JumpHeight = 3f, Gravity = 1f };
        var jumper = Walked(Motion(Actions, high));
        for (var i = 0; i < 22; i++) Assert.Equal(MotionOutcome.Taken, jumper.Step(0, MotorKind.Air, dy: up).Outcome);

        var plain = Walked(Motion(Actions, new MovementTuning { Gravity = 1f }));
        MotionResult? broken = null;
        for (var i = 0; i < 22 && broken is null; i++)
            if (plain.Step(0, MotorKind.Air, dy: up) is { Outcome: MotionOutcome.Forced } r) broken = r;
        Assert.Equal(MotionLimit.Rise, broken?.Broken);
        // The allowance is the default jump's 1.3 m times the 1.25 slack plus the 0.05 m slack distance.
        var line = Assert.Single(_log, l => l.Contains(": Rise ("));
        Assert.Matches(@"Rise \(1\.\d\d m above the last ground report, allowed 1\.6[78]\)", line);
    }

    [Fact]
    public void A_falling_speed_is_judged_on_the_reports_judged_ticks_so_a_client_running_ahead_gets_no_extra_fall()
    {
        // Sprinting at the cap, then a walk report 3 own ticks on but 1 server tick (the client now 2 ahead, within the clock's tolerance):
        // the sprint's speed falls over 3 ticks (cap 11.25 m/s, 0.75 m allowed), not over the 1 its clamped tick would give (0.78 m).
        var bot = Walked(Motion(Actions));
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(Tuning.SprintSpeedCap / 60f, MotorKind.Sprint).Outcome);
        Assert.Equal(MotionLimit.Speed, bot.Step(0.77f, MotorKind.Walk, ticks: 3, serverTicks: 1).Broken);

        var honest = Walked(Motion(Actions));
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, honest.Step(Tuning.SprintSpeedCap / 60f, MotorKind.Sprint).Outcome);
        Assert.Equal(MotionOutcome.Taken, honest.Step(0.74f, MotorKind.Walk, ticks: 3, serverTicks: 1).Outcome);
    }
    // An honest client: an attack at T (commitment 22, length 31), then a dodge at T + dodgeAt or a walk at T + 31; a server hitch
    // covers the last `hitch` ticks before it, so those reports are handled together on one server tick, which runs as many ticks late as
    // they span (as in DungeonMotionTests' hitch test); `delay` ticks of one-way delay. Returns the first limit broken.
    private MotionLimit Hitched(int delay, int hitch, int leaveAt, bool dodge)
    {
        var motion = Motion(id => id == "a" ? new ActionTiming(31, 31, 0, CommitTicks: dodge ? 22 : 31) : null);
        var bot = new MotionBot(motion);
        bot.Join();
        bot.Own -= delay;
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
        var normal = leaveAt - Math.Max(hitch, 1);
        for (var i = 1; i < normal; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack).Outcome);
        var held = new List<PlayerReportMessage>();
        for (var i = Math.Max(normal, 1); i < leaveAt; i++)
            held.Add(bot.Build(0, MotorKind.Attack, serverTicks: 0, presses: dodge && i == leaveAt - 1 ? [CommandKind.Dodge] : null));
        held.Add(dodge ? bot.Build(0.3f, MotorKind.Dodge, serverTicks: 0, start: StartKind.Dodge) : bot.Build(0.1f, MotorKind.Walk, serverTicks: 0));
        bot.Server += 1;
        bot.ServerLate(held.Count - 1);
        foreach (var r in held)
            if (bot.Send(r).Broken is not MotionLimit.None and var broken) return broken;
        return MotionLimit.None;
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(0, 6)]
    [InlineData(0, 8)]
    [InlineData(3, 6)]
    [InlineData(3, 8)]
    public void A_server_hitch_before_a_dodge_at_the_cancel_window_breaks_no_commitment(int delay, int hitch) =>
        Assert.Equal(MotionLimit.None, Hitched(delay, hitch, 22, dodge: true));

    [Theory]
    [InlineData(0, 8)]
    [InlineData(3, 8)]
    public void A_server_hitch_over_an_attacks_end_breaks_no_commitment_with_the_walk_after(int delay, int hitch) =>
        Assert.Equal(MotionLimit.None, Hitched(delay, hitch, 31, dodge: false));

    [Theory]
    [InlineData(0, 2)]
    [InlineData(3, 2)]
    public void A_dodge_two_ticks_into_an_attack_still_breaks_the_commitment_under_a_server_hitch(int delay, int hitch) =>
        Assert.Equal(MotionLimit.Committed, Hitched(delay, hitch, 2, dodge: true));
    // A modified client dates the report carrying its dodge start `jump` own ticks ahead over one server tick, or sends a walk 25 own
    // ticks after the last report on the same server tick, 2 ticks into an attack committed for 22; twice, the server walked back
    // to its own rate between them.
    private MotionLimit[] ForwardDated(bool dodge, int jump)
    {
        var motion = Motion(id => id == "a" ? new ActionTiming(31, 31, 0, CommitTicks: 22) : null);
        var bot = Walked(motion);
        var broken = new MotionLimit[2];
        for (var round = 0; round < 2; round++)
        {
            Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
            var r = dodge
                ? bot.Step(0, MotorKind.Attack, presses: [CommandKind.Dodge]) is { Outcome: MotionOutcome.Taken }
                    ? bot.Step(0.05f, MotorKind.Dodge, ticks: jump, serverTicks: 1, start: StartKind.Dodge) : throw new Xunit.Sdk.XunitException("press refused")
                : bot.Step(0, MotorKind.Attack) is { Outcome: MotionOutcome.Taken }
                    ? bot.Step(0.1f, MotorKind.Walk, ticks: jump, serverTicks: 0) : throw new Xunit.Sdk.XunitException("attack report refused");
            broken[round] = r.Broken;
            if (r.Forced is { } f) bot.Apply(f);
            for (var i = 0; i < 60; i++)
                if (bot.Step(0.05f) is { Forced: { } g }) bot.Apply(g);
        }
        return broken;
    }

    [Theory]
    [InlineData(25)]
    [InlineData(30)]
    [InlineData(60)]
    public void Forward_dated_dodge_start_keeps_its_commitment(int jump) =>
        Assert.Equal([MotionLimit.Committed, MotionLimit.Committed], ForwardDated(dodge: true, jump));

    [Fact]
    public void A_walk_dated_ahead_on_the_same_server_tick_keeps_the_commitment() =>
        Assert.Equal([MotionLimit.Committed, MotionLimit.Committed], ForwardDated(dodge: false, 25));
}
