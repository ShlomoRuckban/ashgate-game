using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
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
        var t = ActionTimings.Of(Attack("L1"), Movement, hitStopAllowanceTicks: 0);
        Assert.Equal(new ActionTiming(9, 24 + 4, 0.3f, CommitTicks: 9), t);
    }

    [Fact]
    public void Every_duration_also_covers_the_hit_stop_cap_for_the_freezes_it_takes_or_repeats()
    {
        Assert.Equal(24 + 4 + HitReaction.MaxHitStopTicks, ActionTimings.Of(Attack("L1"), Movement).DurationTicks);
        Assert.Equal(24 + 4 + 7, ActionTimings.Of(Attack("L1"), Movement, hitStopAllowanceTicks: 7).DurationTicks);
        Assert.Equal(42 + 10 + HitReaction.MaxHitStopTicks, ActionTimings.Of(Charge, Movement).DurationTicks);
    }

    [Fact]
    public void The_slam_is_spaced_by_its_recovery_after_a_landing_on_its_first_tick_and_lasts_its_whole_drop()
    {
        var slam = Attack("Slam", startup: 4, active: 60, recovery: 18) with { ChainWindow = TickWindow.None, CancelWindow = TickWindow.None, HitStopTicks = 6 };
        var all = ActionTimings.Build([Attack("A1")], slam, [], Movement, hitStopAllowanceTicks: 0);
        // It hangs through its startup, then drops at the chain's slam speed through its active ticks.
        var fall = new AirFall(4, 60, new AttackChainTuning().SlamFallSpeed, 0, 1f, 0f);
        Assert.Equal(new ActionTiming(1 + 18, 82 + 6, 0.3f, Motors: ActionMotors.Aerial, CommitTicks: 1 + 18, Fall: fall), all["Slam"]);
        Assert.Equal(9, all["A1"].SpacingTicks);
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
        Assert.Equal(new ActionTiming(1, 1, 0), ActionTimings.Of(bad, Movement, hitStopAllowanceTicks: -5));
    }

    [Fact]
    public void An_attack_that_lets_its_user_run_counts_that_share_of_the_run_speed()
    {
        var t = ActionTimings.Of(Attack("walk") with { MoveSpeedFactor = 0.5f, LungeDistance = 0 }, Movement);
        Assert.Equal(0.5f * Movement.RunSpeed * 24 / 60f, t.Distance, 4);
    }

    private static readonly SkillData Charge = new()
    {
        Id = "warrior.charge",
        Role = SkillRole.Movement,
        Frames = Attack("frames", startup: 10, active: 20, recovery: 12) with { ChainWindow = TickWindow.None, CancelWindow = TickWindow.None, LungeDistance = 0.5f },
        Hits = [new SkillHit { HitStopTicks = 3 }, new SkillHit { HitStopTicks = 5 }],
        Moves = [new SkillMove { Ticks = new TickWindow(10, 29), Distance = 4 }],
        RunBlast = new SkillHit { HitStopTicks = 2 },
    };

    private static readonly SkillData Lunge = new()
    {
        Id = "warrior.lunge",
        Frames = Attack("frames", startup: 8, active: 6, recovery: 16) with { LungeDistance = 3 },
        Hits = [new SkillHit { HitStopTicks = 4 }],
        Milestones = [new SkillMilestone { Rank = 3, Options = [new SkillModifier { Id = "far", LungeDistance = 1 }, new SkillModifier { Id = "flurry", ExtraHits = [new SkillHit { HitStopTicks = 6 }, new SkillHit { HitStopTicks = 6 }] }] }],
    };

    [Fact]
    public void A_skill_counts_its_moves_and_every_hit_stop_and_its_run_raises_the_charge_cap()
    {
        var skill = Charge;
        var t = ActionTimings.Of(skill, Movement, hitStopAllowanceTicks: 0);
        // A halt skips to the recovery: startup plus recovery is the soonest the next start can come.
        Assert.Equal(22, t.SpacingTicks);
        Assert.Equal(42 + 10, t.DurationTicks);
        Assert.Equal(4.5f, t.Distance, 4);
        Assert.Equal(ActionMotors.ChargeRun, t.Motors);
        Assert.Equal(ActionMotors.Hover, ActionTimings.Of(skill with { Role = SkillRole.Normal, RunBlast = null, HoversInAir = true }, Movement).Motors);
    }

    [Fact]
    public void A_skill_takes_its_farthest_pick_and_the_extra_hits_of_its_picks_since_the_use_that_runs_is_resolved_from_them()
    {
        var t = ActionTimings.Of(Lunge, Movement, hitStopAllowanceTicks: 0);
        Assert.Equal(3 + 1, t.Distance, 4);
        Assert.Equal(30 + 4 + 6 + 6, t.DurationTicks);
    }

    [Fact]
    public void A_rune_copy_under_the_skills_id_widens_its_timing()
    {
        var runed = Lunge.WithRune("rune.epic", new SkillModifier { Id = "rune", ExtraHits = [new SkillHit { HitStopTicks = 9 }] });
        var all = ActionTimings.Build([], null, [Lunge, runed], Movement, hitStopAllowanceTicks: 0);
        Assert.Equal(30 + 4 + 12 + 9, all["warrior.lunge"].DurationTicks);
        Assert.Equal(3 + 1, all["warrior.lunge"].Distance, 4);
    }

    [Fact]
    public void The_lookup_names_attacks_and_skills_by_their_ids_and_leaves_passives_out()
    {
        var all = ActionTimings.Build([Attack("L1"), Attack("R1")], null, [new SkillData { Id = "warrior.lunge" }, new SkillData { Id = "warrior.tough", Role = SkillRole.Passive }], Movement);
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
