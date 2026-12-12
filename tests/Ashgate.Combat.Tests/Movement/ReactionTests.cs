using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Tests.Attacks;

namespace Ashgate.Combat.Tests.Movement;

public class ReactionTests
{
    private static readonly ReactionTuning Reactions = new()
    {
        FlinchTicks = 8,
        KnockdownTicks = 40,
        GetUpTicks = 20,
        GetUpInvulnerableTicks = 30,
        KnockdownGuardTicks = 90,
    };

    private static readonly HitReaction Swing = new(8, 0.6f, 8);
    private static readonly HitReaction Floors = new(8, 0.6f, 8, KnocksDown: true);
    private static readonly Vector2 Away = new(0, 1);

    private static AttackSim NewSim(ReactionTuning? reactions = null) =>
        new(AttackSim.Chain(), guard: new GuardTuning(), reactions: reactions ?? Reactions);

    private static MotorEvents Hit(AttackSim sim, HitReaction? reaction = null, HitOutcome outcome = HitOutcome.Hit) =>
        sim.Motor.TakeHit(outcome, Away, reaction ?? Swing, AttackSim.Dt);

    /// <summary>Ticks until the motor is free again, counting the tick it becomes free.</summary>
    private static int TicksUntilFree(AttackSim sim, int limit = 400)
    {
        for (var i = 1; i <= limit; i++)
        {
            if (sim.Tick().HasFlag(MotorEvents.ReactionEnded)) return i;
        }
        return -1;
    }

    [Fact]
    public void A_landed_hit_flinches_for_exactly_the_flinch_ticks()
    {
        var sim = NewSim();
        var e = Hit(sim);
        Assert.True(e.HasFlag(MotorEvents.Flinched));
        Assert.Equal(MotorState.Flinching, sim.Motor.State);
        for (var i = 0; i < Reactions.FlinchTicks; i++)
        {
            Assert.False(sim.Tick().HasFlag(MotorEvents.ReactionEnded));
            Assert.Equal(MotorState.Flinching, sim.Motor.State);
        }
        Assert.True(sim.Tick().HasFlag(MotorEvents.ReactionEnded));
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void The_flinch_length_is_data(int ticks)
    {
        var sim = NewSim(Reactions with { FlinchTicks = ticks });
        Hit(sim, new HitReaction(0, 0f, 0));
        Assert.Equal(ticks + 1, TicksUntilFree(sim));
    }

    [Fact]
    public void A_knockback_longer_than_the_flinch_holds_the_flinch_and_pushes_its_whole_distance()
    {
        var sim = NewSim();
        var start = sim.Position;
        Hit(sim, new HitReaction(0, 1.0f, 10));
        Assert.Equal(10 + 1, TicksUntilFree(sim));
        Assert.Equal(1.0f, sim.Position.Z - start.Z, 4);
    }

    [Fact]
    public void A_hit_cancels_an_attack_into_a_flinch()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.AttackLeft);
        sim.Tick();
        Assert.Equal(MotorState.Attacking, sim.Motor.State);
        var e = Hit(sim);
        Assert.True(e.HasFlag(MotorEvents.AttackEnded));
        Assert.False(sim.Motor.Chain.IsAttacking);
        Assert.Equal(MotorState.Flinching, sim.Motor.State);
        // The cancelled chain doesn't come back after the flinch.
        TicksUntilFree(sim);
        Assert.Empty(sim.Log.Where(r => r.Events.HasFlag(MotorEvents.AttackStarted)).Skip(1));
    }

    [Fact]
    public void A_hit_cancels_a_raised_guard_and_holding_Q_raises_it_again_on_the_first_free_tick_without_a_fresh_press()
    {
        var sim = NewSim();
        sim.GuardHeld = true;
        sim.Tick(Vector2.Zero, 0f, CommandKind.Guard);
        Assert.True(sim.Motor.IsGuarding);
        sim.Log.Clear();

        var e = Hit(sim, outcome: HitOutcome.GuardBroken);
        Assert.True(e.HasFlag(MotorEvents.GuardEnded));
        Assert.Equal(MotorState.Flinching, sim.Motor.State);
        for (var i = 0; i < Reactions.FlinchTicks; i++)
        {
            sim.Tick();
            Assert.False(sim.Motor.IsGuarding);
        }
        var free = sim.Tick();
        Assert.True(free.HasFlag(MotorEvents.ReactionEnded));
        Assert.True(free.HasFlag(MotorEvents.GuardStarted));
        Assert.True(sim.Motor.IsGuarding);
        // No fresh press anywhere: the guard came back from the held button, so no perfect-guard window opened.
        Assert.DoesNotContain(sim.Log, r => r.Events.HasFlag(MotorEvents.FreshGuardPress));
    }

    [Fact]
    public void After_a_flinch_out_of_a_guard_an_attack_is_not_held_back_by_the_guard_release_lock()
    {
        var sim = NewSim();
        sim.GuardHeld = true;
        sim.Tick(Vector2.Zero, 0f, CommandKind.Guard);
        sim.GuardHeld = false;
        Hit(sim);
        for (var i = 0; i < Reactions.FlinchTicks; i++) sim.Tick();
        Assert.True(sim.Tick(CommandKind.AttackLeft).HasFlag(MotorEvents.AttackStarted));
    }

    [Fact]
    public void A_hit_stops_the_holstered_sprint_and_the_sprint_picks_up_again_after_the_flinch()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Holster);
        for (var i = 0; i < 30; i++) sim.Tick(new Vector2(0, 1), 0f);
        Assert.True(sim.Motor.Holstered);
        Assert.True(new Vector2(sim.Motor.Velocity.X, sim.Motor.Velocity.Z).Length() > sim.Motor.Tuning.RunSpeed);

        Hit(sim, new HitReaction(0, 0f, 0));
        Assert.Equal(MotorState.Flinching, sim.Motor.State);
        // Holding forward through the flinch doesn't move the body.
        var start = sim.Position;
        for (var i = 0; i < Reactions.FlinchTicks; i++) sim.Tick(new Vector2(0, 1), 0f);
        Assert.Equal(0f, Vector2.Distance(new Vector2(start.X, start.Z), new Vector2(sim.Position.X, sim.Position.Z)), 4);
        Assert.True(sim.Motor.Holstered);
        for (var i = 0; i < 60; i++) sim.Tick(new Vector2(0, 1), 0f);
        Assert.Equal(sim.Motor.Tuning.SprintSpeed, new Vector2(sim.Motor.Velocity.X, sim.Motor.Velocity.Z).Length(), 3);
    }

    [Fact]
    public void A_hit_in_a_dodges_startup_cancels_the_dodge_into_a_flinch()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Dodge);
        Assert.Equal(DodgePhase.Startup, sim.Motor.DodgePhase);
        var e = Hit(sim);
        Assert.True(e.HasFlag(MotorEvents.DodgeEnded));
        Assert.True(e.HasFlag(MotorEvents.Flinched));
        Assert.Equal(MotorState.Flinching, sim.Motor.State);
        Assert.Equal(DodgePhase.None, sim.Motor.DodgePhase);
        Assert.Equal(-1, sim.Motor.DodgeTick);
        // The dodge's travel doesn't resume after the flinch.
        TicksUntilFree(sim);
        var at = sim.Position;
        for (var i = 0; i < 10; i++) Assert.False(sim.Tick().HasFlag(MotorEvents.DodgeEnded));
        Assert.Equal(0f, Vector3.Distance(at, sim.Position), 4);
    }

    [Fact]
    public void A_knocks_down_hit_in_a_dodges_recovery_floors_the_player()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Dodge);
        while (sim.Motor.DodgePhase != DodgePhase.Recovery) sim.Tick();
        var e = Hit(sim, Floors);
        Assert.True(e.HasFlag(MotorEvents.DodgeEnded));
        Assert.True(e.HasFlag(MotorEvents.KnockedDown));
        Assert.Equal(MotorState.KnockedDown, sim.Motor.State);
    }

    [Theory]
    [InlineData(CommandKind.AttackLeft, MotorEvents.AttackStarted)]
    [InlineData(CommandKind.Dodge, MotorEvents.DodgeStarted)]
    [InlineData(CommandKind.Guard, MotorEvents.GuardStarted)]
    public void Acting_after_the_get_up_ends_its_invulnerability(CommandKind press, MotorEvents started)
    {
        var sim = NewSim();
        Hit(sim, Floors);
        TicksUntilFree(sim);
        Assert.True(sim.Motor.IsInvulnerable);
        sim.Tick();
        Assert.True(sim.Motor.GetUpInvulnerableTicksLeft > 1);
        sim.GuardHeld = press == CommandKind.Guard;
        Assert.True(sim.Tick(Vector2.Zero, 0f, press).HasFlag(started));
        Assert.Equal(0, sim.Motor.GetUpInvulnerableTicksLeft);
    }

    [Fact]
    public void A_dodge_pressed_on_the_flinchs_first_tick_fires_on_its_first_free_tick()
    {
        var sim = NewSim();
        Hit(sim);
        Assert.False(sim.Tick(CommandKind.Dodge).HasFlag(MotorEvents.DodgeStarted));
        for (var i = 1; i < Reactions.FlinchTicks; i++) Assert.False(sim.Tick().HasFlag(MotorEvents.DodgeStarted));
        var free = sim.Tick();
        Assert.True(free.HasFlag(MotorEvents.ReactionEnded));
        Assert.True(free.HasFlag(MotorEvents.DodgeStarted));
    }

    [Fact]
    public void The_shipped_reactions_are_valid()
    {
        var reactions = Numbers("player_reactions.tres");
        var shipped = new ReactionTuning
        {
            FlinchTicks = reactions["FlinchTicks"],
            KnockdownTicks = reactions["KnockdownTicks"],
            GetUpTicks = reactions["GetUpTicks"],
            GetUpInvulnerableTicks = reactions["GetUpInvulnerableTicks"],
            KnockdownGuardTicks = reactions["KnockdownGuardTicks"],
        };
        Assert.Equal(shipped, shipped.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    /// <summary>The whole-number fields of a config file's main resource.</summary>
    private static Dictionary<string, int> Numbers(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Ashgate.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var numbers = new Dictionary<string, int>();
        var inResource = false;
        foreach (var line in File.ReadAllLines(Path.Combine(dir.FullName, "config", file)))
        {
            if (line.StartsWith('[')) inResource = line.StartsWith("[resource]");
            var parts = line.Split(" = ");
            if (inResource && parts.Length == 2 && int.TryParse(parts[1], out var n)) numbers[parts[0]] = n;
        }
        return numbers;
    }

    [Fact]
    public void A_click_made_during_the_flinch_waits_and_fires_on_the_first_free_tick()
    {
        var sim = NewSim();
        Hit(sim);
        for (var i = 0; i < Reactions.FlinchTicks; i++)
            Assert.False(sim.Tick(i == Reactions.FlinchTicks - 3 ? [CommandKind.AttackLeft] : []).HasFlag(MotorEvents.AttackStarted));
        Assert.True(sim.Tick().HasFlag(MotorEvents.AttackStarted));
    }

    [Fact]
    public void The_knockback_pushes_its_distance_along_away_over_its_ticks()
    {
        var sim = NewSim();
        var start = sim.Position;
        Hit(sim, new HitReaction(0, 0.6f, 6));
        for (var i = 0; i < 6; i++)
        {
            sim.Tick();
            Assert.Equal(0.1f * (i + 1), sim.Position.Z - start.Z, 4);
        }
        for (var i = 0; i < 4; i++) sim.Tick();
        Assert.Equal(0.6f, sim.Position.Z - start.Z, 4);
        Assert.Equal(0f, sim.Position.X - start.X, 4);
    }

    [Fact]
    public void A_second_hit_during_the_flinch_replaces_the_push_but_does_not_restart_the_flinch()
    {
        var sim = NewSim();
        Hit(sim);
        for (var i = 0; i < 5; i++) sim.Tick();
        var start = sim.Position;
        Assert.Equal(MotorEvents.None, Hit(sim, new HitReaction(0, 0.3f, 3)));
        // 5 of the 8 flinch ticks are gone: 3 more, then free.
        Assert.Equal(Reactions.FlinchTicks - 5 + 1, TicksUntilFree(sim));
        Assert.Equal(0.3f, sim.Position.Z - start.Z, 4);
    }

    [Fact]
    public void Hits_every_tick_never_keep_the_player_flinching_past_the_first_flinch()
    {
        var sim = NewSim();
        Hit(sim);
        var flinching = 0;
        while (sim.Motor.State == MotorState.Flinching && flinching < 100)
        {
            sim.Tick();
            if (sim.Motor.State == MotorState.Flinching) Hit(sim);
            flinching++;
        }
        Assert.Equal(Reactions.FlinchTicks + 1, flinching);
    }

    [Fact]
    public void A_knocks_down_hit_during_a_flinch_still_floors()
    {
        var sim = NewSim();
        Hit(sim);
        sim.Tick();
        Assert.True(Hit(sim, Floors).HasFlag(MotorEvents.KnockedDown));
        Assert.Equal(MotorState.KnockedDown, sim.Motor.State);
    }

    [Theory]
    [InlineData(HitOutcome.Blocked)]
    [InlineData(HitOutcome.PerfectGuard)]
    [InlineData(HitOutcome.Invulnerable)]
    [InlineData(HitOutcome.GodMode)]
    public void A_hit_that_does_not_land_causes_no_flinch_knockback_or_knockdown(HitOutcome outcome)
    {
        var sim = NewSim();
        sim.GuardHeld = true;
        sim.Tick(Vector2.Zero, 0f, CommandKind.Guard);
        var start = sim.Position;
        Assert.Equal(MotorEvents.None, Hit(sim, Floors, outcome));
        Assert.Equal(MotorState.Guarding, sim.Motor.State);
        for (var i = 0; i < 20; i++)
        {
            sim.Tick();
            Assert.Equal(MotorState.Guarding, sim.Motor.State);
        }
        Assert.Equal(0f, sim.Motor.KnockbackTicksLeft);
        Assert.Equal(0f, Vector3.Distance(start, sim.Position), 4);
    }

    [Fact]
    public void A_knocks_down_hit_floors_then_the_get_up_follows_with_its_invulnerable_window()
    {
        var sim = NewSim();
        var e = Hit(sim, Floors);
        Assert.True(e.HasFlag(MotorEvents.KnockedDown));
        Assert.Equal(MotorState.KnockedDown, sim.Motor.State);
        Assert.Equal(TargetPosture.Floored, sim.Motor.Posture);

        for (var i = 0; i < Reactions.KnockdownTicks; i++)
        {
            sim.Tick();
            Assert.Equal(MotorState.KnockedDown, sim.Motor.State);
            Assert.False(sim.Motor.IsInvulnerable);
        }
        Assert.True(sim.Tick().HasFlag(MotorEvents.GetUpStarted));
        Assert.Equal(MotorState.GettingUp, sim.Motor.State);
        Assert.Equal(TargetPosture.GettingUp, sim.Motor.Posture);
        Assert.True(sim.Motor.IsInvulnerable);

        var invulnerable = 1;
        var gettingUp = 1;
        MotorEvents free;
        while (!(free = sim.Tick()).HasFlag(MotorEvents.ReactionEnded))
        {
            gettingUp++;
            if (sim.Motor.IsInvulnerable) invulnerable++;
        }
        Assert.Equal(Reactions.GetUpTicks, gettingUp);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.Equal(TargetPosture.Upright, sim.Motor.Posture);
        // The window is longer than the get-up, so the player stands up still invulnerable for the rest.
        if (sim.Motor.IsInvulnerable) invulnerable++;
        while (sim.Motor.IsInvulnerable)
        {
            sim.Tick();
            if (sim.Motor.IsInvulnerable) invulnerable++;
        }
        Assert.Equal(Reactions.GetUpInvulnerableTicks, invulnerable);
    }

    [Fact]
    public void Hits_on_a_floored_or_getting_up_player_change_nothing()
    {
        var sim = NewSim();
        Hit(sim, Floors);
        for (var i = 0; i < 10; i++) sim.Tick();
        Assert.Equal(MotorEvents.None, Hit(sim, Floors));
        Assert.Equal(MotorEvents.None, Hit(sim));
        Assert.Equal(MotorState.KnockedDown, sim.Motor.State);
        // The floored time keeps counting from the first hit.
        for (var i = 10; i < Reactions.KnockdownTicks; i++) sim.Tick();
        Assert.True(sim.Tick().HasFlag(MotorEvents.GetUpStarted));
        Assert.Equal(MotorEvents.None, Hit(sim));
        Assert.Equal(MotorState.GettingUp, sim.Motor.State);
    }

    [Fact]
    public void The_knockdown_loop_guard_turns_a_knocks_down_hit_into_a_flinch_for_its_ticks()
    {
        var sim = NewSim();
        Hit(sim, Floors);
        TicksUntilFree(sim);
        Assert.Equal(Reactions.KnockdownGuardTicks, sim.Motor.KnockdownGuardTicksLeft);

        // Right after the get-up, and on the guard's last tick: a flinch.
        var e = Hit(sim, Floors);
        Assert.True(e.HasFlag(MotorEvents.Flinched));
        Assert.Equal(MotorState.Flinching, sim.Motor.State);
        var ticks = TicksUntilFree(sim);
        for (var i = ticks; i < Reactions.KnockdownGuardTicks - 1; i++) sim.Tick();
        Assert.Equal(1, sim.Motor.KnockdownGuardTicksLeft);
        Assert.True(Hit(sim, Floors).HasFlag(MotorEvents.Flinched));
        TicksUntilFree(sim);

        // Once it ran out: floored again.
        while (sim.Motor.KnockdownGuardTicksLeft > 0) sim.Tick();
        Assert.True(Hit(sim, Floors).HasFlag(MotorEvents.KnockedDown));
    }

    [Fact]
    public void Presses_made_while_floored_are_dropped_but_a_dodge_pressed_during_the_get_up_fires_when_free()
    {
        var sim = NewSim();
        Hit(sim, Floors);
        for (var i = 0; i < Reactions.KnockdownTicks; i++)
            sim.Tick(i == Reactions.KnockdownTicks - 2 ? [CommandKind.Dodge, CommandKind.AttackLeft, CommandKind.Jump] : []);
        sim.Tick();
        Assert.Equal(MotorState.GettingUp, sim.Motor.State);
        for (var i = 1; i < Reactions.GetUpTicks; i++) Assert.False(sim.Tick().HasFlag(MotorEvents.ReactionEnded));
        var free = sim.Tick();
        Assert.True(free.HasFlag(MotorEvents.ReactionEnded));
        Assert.False(free.HasFlag(MotorEvents.DodgeStarted));
        Assert.False(free.HasFlag(MotorEvents.AttackStarted));
        Assert.False(free.HasFlag(MotorEvents.Jumped));

        var sim2 = NewSim();
        Hit(sim2, Floors);
        for (var i = 0; i <= Reactions.KnockdownTicks; i++) sim2.Tick();
        for (var i = 1; i < Reactions.GetUpTicks; i++) sim2.Tick(i == Reactions.GetUpTicks - 2 ? [CommandKind.Dodge] : []);
        free = sim2.Tick();
        Assert.True(free.HasFlag(MotorEvents.ReactionEnded));
        Assert.True(free.HasFlag(MotorEvents.DodgeStarted));
    }

    [Fact]
    public void No_movement_input_moves_a_floored_player()
    {
        var sim = NewSim();
        Hit(sim, Floors with { KnockbackDistance = 0f });
        var start = sim.Position;
        var yaw = sim.Motor.Yaw;
        for (var i = 0; i < Reactions.KnockdownTicks; i++) sim.Tick(new Vector2(1, 0), 1f);
        Assert.Equal(0f, Vector3.Distance(start, sim.Position), 4);
        Assert.Equal(yaw, sim.Motor.Yaw);
    }

    [Fact]
    public void A_hit_in_the_air_flinches_and_the_body_keeps_falling()
    {
        var sim = NewSim();
        sim.Tick(CommandKind.Jump);
        for (var i = 0; i < 5; i++) sim.Tick();
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Hit(sim, new HitReaction(0, 0f, 0));
        var heights = new List<float>();
        for (var i = 0; i < 60 && sim.Motor.IsReacting; i++)
        {
            sim.Tick();
            heights.Add(sim.Position.Y);
        }
        Assert.False(sim.Motor.IsReacting);
        // It rose a little on its jump speed, then fell; it never hung in the air.
        Assert.True(heights[^1] < heights.Max());
    }

    [Fact]
    public void Reset_clears_a_reaction()
    {
        var sim = NewSim();
        Hit(sim, Floors);
        sim.Motor.Reset(0f);
        Assert.False(sim.Motor.IsReacting);
        Assert.Equal(0, sim.Motor.KnockbackTicksLeft);
        Assert.Equal(0, sim.Motor.KnockdownGuardTicksLeft);
        Assert.False(sim.Motor.IsInvulnerable);
    }

    [Fact]
    public void Sanitizing_replaces_bad_values()
    {
        var bad = new ReactionTuning
        {
            FlinchTicks = 0,
            KnockdownTicks = -1,
            GetUpTicks = -2,
            GetUpInvulnerableTicks = ReactionTuning.MaxTicks + 1,
            KnockdownGuardTicks = -3,
        }.Sanitized(out var problems);
        Assert.Equal(new ReactionTuning(), bad);
        Assert.Equal(5, problems.Count);
        Assert.Equal(new ReactionTuning(), new ReactionTuning().Sanitized(out problems));
        Assert.Empty(problems);
        var zeros = new ReactionTuning { GetUpTicks = 0, GetUpInvulnerableTicks = 0, KnockdownGuardTicks = 0 };
        Assert.Equal(zeros, zeros.Sanitized(out problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void A_get_up_of_zero_ticks_frees_the_player_when_the_floored_time_ends()
    {
        var sim = NewSim(Reactions with { GetUpTicks = 0 });
        Hit(sim, Floors);
        for (var i = 0; i < Reactions.KnockdownTicks; i++) sim.Tick();
        var e = sim.Tick();
        Assert.True(e.HasFlag(MotorEvents.GetUpStarted) && e.HasFlag(MotorEvents.ReactionEnded));
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.Equal(Reactions.KnockdownGuardTicks, sim.Motor.KnockdownGuardTicksLeft);
    }
}
