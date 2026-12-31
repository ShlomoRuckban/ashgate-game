using Ashgate.Combat.Attacks;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

public class ActionTimingsTests
{
    private static readonly MovementTuning Movement = new();

    private static AttackData Attack(string id, int startup = 6, int active = 3, int recovery = 15) => new()
    {
        Id = id,
        StartupTicks = startup,
        ActiveTicks = active,
        RecoveryTicks = recovery,
        ChainWindow = new TickWindow(9, 23),
        CancelWindow = new TickWindow(9, 23),
        CancelledBy = AttackCancels.Dodge | AttackCancels.Guard,
        LungeDistance = 0.3f,
        HitStopTicks = 4,
    };

    [Fact]
    public void A_chain_step_is_spaced_by_its_chain_window_and_lasts_its_length_plus_its_hit_stop()
    {
        var t = ActionTimings.Of(Attack("L1"), Movement);
        Assert.Equal(new ActionTiming(9, 24 + 4, 0.3f), t);
    }

    [Fact]
    public void A_chain_ender_is_spaced_by_its_length_unless_a_skill_may_cancel_it_sooner()
    {
        var ender = Attack("L3") with { ChainWindow = TickWindow.None, CancelWindow = new TickWindow(22, 33) };
        Assert.Equal(24, ActionTimings.Of(ender, Movement).SpacingTicks);
        Assert.Equal(22, ActionTimings.Of(ender with { CancelledBy = AttackCancels.Skill }, Movement).SpacingTicks);
    }

    [Fact]
    public void Bad_data_never_turns_the_spacing_off_or_adds_distance()
    {
        var bad = Attack("x", startup: 0, active: 0, recovery: 0) with { ChainWindow = new TickWindow(0, 5), LungeDistance = float.NaN, HitStopTicks = -9 };
        Assert.Equal(new ActionTiming(1, 1, 0), ActionTimings.Of(bad, Movement));
    }

    [Fact]
    public void An_attack_that_lets_its_user_run_counts_that_share_of_the_run_speed()
    {
        var t = ActionTimings.Of(Attack("walk") with { MoveSpeedFactor = 0.5f, LungeDistance = 0 }, Movement);
        Assert.Equal(0.5f * Movement.RunSpeed * 24 / 60f, t.Distance, 4);
    }

    [Fact]
    public void A_skill_counts_its_moves_and_every_hit_stop_and_its_run_raises_the_charge_cap()
    {
        var skill = new SkillData
        {
            Id = "warrior.charge",
            Role = SkillRole.Movement,
            Frames = Attack("frames", startup: 10, active: 20, recovery: 12) with { ChainWindow = TickWindow.None, CancelWindow = TickWindow.None, LungeDistance = 0.5f },
            Hits = [new SkillHit { HitStopTicks = 3 }, new SkillHit { HitStopTicks = 5 }],
            Moves = [new SkillMove { Ticks = new TickWindow(10, 29), Distance = 4 }],
            RunBlast = new SkillHit { HitStopTicks = 2 },
        };
        var t = ActionTimings.Of(skill, Movement);
        // A halt skips to the recovery: startup plus recovery is the soonest the next start can come.
        Assert.Equal(22, t.SpacingTicks);
        Assert.Equal(42 + 10, t.DurationTicks);
        Assert.Equal(4.5f, t.Distance, 4);
        Assert.Equal(ActionMotors.ChargeRun, t.Motors);
        Assert.Equal(ActionMotors.Hover, ActionTimings.Of(skill with { Role = SkillRole.Normal, RunBlast = null, HoversInAir = true }, Movement).Motors);
    }

    [Fact]
    public void The_lookup_names_attacks_and_skills_by_their_ids_and_leaves_passives_out()
    {
        var all = ActionTimings.Build([Attack("L1"), Attack("R1")], [new SkillData { Id = "warrior.lunge" }, new SkillData { Id = "warrior.tough", Role = SkillRole.Passive }], Movement);
        Assert.Equal(["L1", "R1", "warrior.lunge"], all.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(MotorState.Grounded, false, MotorKind.Walk)]
    [InlineData(MotorState.Landing, false, MotorKind.Walk)]
    [InlineData(MotorState.Guarding, false, MotorKind.Walk)]
    [InlineData(MotorState.Grounded, true, MotorKind.Sprint)]
    [InlineData(MotorState.Airborne, false, MotorKind.Air)]
    [InlineData(MotorState.Dodging, false, MotorKind.Dodge)]
    [InlineData(MotorState.Attacking, false, MotorKind.Attack)]
    [InlineData(MotorState.Flinching, false, MotorKind.Knockback)]
    [InlineData(MotorState.KnockedDown, false, MotorKind.Other)]
    [InlineData(MotorState.GettingUp, false, MotorKind.Other)]
    [InlineData(MotorState.Dead, false, MotorKind.Other)]
    public void A_report_names_the_motor_state_behind_its_cap(MotorState state, bool holstered, MotorKind kind) =>
        Assert.Equal(kind, ReportKinds.KindOf(state, holstered, running: false, hovering: false));

    [Fact]
    public void A_run_and_a_hover_are_their_own_states_inside_an_attack()
    {
        Assert.Equal(MotorKind.ChargeRun, ReportKinds.KindOf(MotorState.Attacking, false, running: true, hovering: false));
        Assert.Equal(MotorKind.Hover, ReportKinds.KindOf(MotorState.Attacking, false, running: false, hovering: true));
    }
}
