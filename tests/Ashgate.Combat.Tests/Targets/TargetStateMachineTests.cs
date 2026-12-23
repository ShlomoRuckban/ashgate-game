using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Targets;

public class TargetStateMachineTests
{
    private static TargetStateMachine Machine(int flinch = 12) => new(new TargetTuning { FlinchTicks = flinch });

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(30)]
    public void A_hit_flinches_for_exactly_the_flinch_ticks(int flinch)
    {
        var m = Machine(flinch);
        m.TakeHit(HitOutcome.Hit);
        Assert.Equal(TargetState.Flinch, m.State);
        for (var i = 1; i < flinch; i++)
        {
            m.Step();
            Assert.Equal(TargetState.Flinch, m.State);
        }
        m.Step();
        Assert.Equal(TargetState.Standing, m.State);
        Assert.Equal(0, m.StateTicksLeft);
    }

    [Theory]
    [InlineData(HitOutcome.Invulnerable)]
    [InlineData(HitOutcome.GodMode)]
    public void An_avoided_hit_does_not_flinch(HitOutcome outcome)
    {
        var m = Machine();
        m.TakeHit(outcome);
        Assert.Equal(TargetState.Standing, m.State);
    }

    [Fact]
    public void A_hit_while_flinching_restarts_the_flinch()
    {
        var m = Machine(10);
        m.TakeHit(HitOutcome.Hit);
        for (var i = 0; i < 6; i++) m.Step();
        m.TakeHit(HitOutcome.Hit);
        Assert.Equal(10, m.StateTicksLeft);
    }

    [Fact]
    public void Zero_flinch_ticks_never_flinches()
    {
        var m = Machine(0);
        m.TakeHit(HitOutcome.Hit);
        Assert.Equal(TargetState.Standing, m.State);
    }

    [Fact]
    public void Each_step_advances_the_targets_own_tick()
    {
        var m = Machine();
        for (var i = 0; i < 5; i++) m.Step();
        Assert.Equal(5, m.Tick);
    }

    [Fact]
    public void Frozen_pauses_the_tick_and_the_flinch_and_both_resume_after()
    {
        var m = Machine(10);
        m.TakeHit(HitOutcome.Hit);
        m.Step();
        m.Step();
        m.Frozen = true;
        for (var i = 0; i < 50; i++) m.Step();
        Assert.Equal((TargetState.Flinch, 8, 2L), (m.State, m.StateTicksLeft, m.Tick));
        m.Frozen = false;
        for (var i = 0; i < 8; i++) m.Step();
        Assert.Equal((TargetState.Standing, 10L), (m.State, m.Tick));
    }

    [Fact]
    public void A_hit_while_frozen_still_flinches()
    {
        var m = Machine(4);
        m.Frozen = true;
        m.TakeHit(HitOutcome.Hit);
        m.Step();
        Assert.Equal((TargetState.Flinch, 4), (m.State, m.StateTicksLeft));
    }

    [Fact]
    public void Sanitized_replaces_a_negative_flinch()
    {
        var t = new TargetTuning { FlinchTicks = -1 }.Sanitized(out var problems);
        Assert.Equal(new TargetTuning().FlinchTicks, t.FlinchTicks);
        Assert.Single(problems);
        new TargetTuning { FlinchTicks = 0 }.Sanitized(out var none);
        Assert.Empty(none);
    }

    private static TargetStateMachine Staggerable(int stagger, int flinch = 12) =>
        new(new TargetTuning { FlinchTicks = flinch, StaggerTicks = stagger });

    [Theory]
    [InlineData(1)]
    [InlineData(45)]
    [InlineData(90)]
    public void A_stagger_lasts_exactly_the_stagger_ticks(int stagger)
    {
        var m = Staggerable(stagger);
        m.Stagger();
        Assert.Equal((TargetState.Staggered, stagger), (m.State, m.StateTicksLeft));
        for (var i = 1; i < stagger; i++)
        {
            m.Step();
            Assert.Equal(TargetState.Staggered, m.State);
        }
        m.Step();
        Assert.Equal((TargetState.Standing, 0), (m.State, m.StateTicksLeft));
    }

    [Fact]
    public void A_stagger_replaces_a_flinch_and_a_second_stagger_restarts_it()
    {
        var m = Staggerable(30, flinch: 10);
        m.TakeHit(HitOutcome.Hit);
        m.Stagger();
        Assert.Equal((TargetState.Staggered, 30), (m.State, m.StateTicksLeft));
        for (var i = 0; i < 20; i++) m.Step();
        m.Stagger();
        Assert.Equal(30, m.StateTicksLeft);
    }

    [Fact]
    public void A_hit_does_not_cut_a_stagger_short()
    {
        var m = Staggerable(30, flinch: 10);
        m.Stagger();
        m.Step();
        m.TakeHit(HitOutcome.Hit);
        Assert.Equal((TargetState.Staggered, 29), (m.State, m.StateTicksLeft));
    }

    [Fact]
    public void Frozen_pauses_the_stagger()
    {
        var m = Staggerable(5);
        m.Stagger();
        m.Frozen = true;
        for (var i = 0; i < 20; i++) m.Step();
        Assert.Equal((TargetState.Staggered, 5), (m.State, m.StateTicksLeft));
    }

    [Fact]
    public void Zero_stagger_ticks_never_staggers_and_a_negative_value_is_replaced()
    {
        var m = Staggerable(0);
        m.Stagger();
        Assert.Equal(TargetState.Standing, m.State);

        var t = new TargetTuning { StaggerTicks = -4 }.Sanitized(out var problems);
        Assert.Equal(new TargetTuning().StaggerTicks, t.StaggerTicks);
        Assert.Single(problems);
    }

    [Fact]
    public void Sanitized_replaces_bad_gravity_and_fall_speed()
    {
        var t = new TargetTuning { Gravity = 0f, MaxFallSpeed = float.NaN }.Sanitized(out var problems);
        Assert.Equal((new TargetTuning().Gravity, new TargetTuning().MaxFallSpeed), (t.Gravity, t.MaxFallSpeed));
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void A_drive_moves_at_its_velocity_for_exactly_its_ticks_then_stops()
    {
        var m = Grounded();
        m.Drive(new Vector3(3f, 5f, -1f), 4);
        for (var i = 0; i < 4; i++)
        {
            m.Step();
            Assert.Equal(new Vector3(3f, 0f, -1f), m.Velocity);
            m.SyncAfterMove(m.Velocity, onFloor: true);
        }
        m.Step();
        Assert.Equal(Vector3.Zero, m.Velocity);
    }

    [Fact]
    public void With_no_drive_a_target_on_the_floor_stays_still()
    {
        var m = Grounded();
        for (var i = 0; i < 30; i++)
        {
            m.Step();
            Assert.Equal(Vector3.Zero, m.Velocity);
            m.SyncAfterMove(m.Velocity, onFloor: true);
        }
    }

    [Fact]
    public void Off_the_floor_gravity_pulls_each_tick_up_to_the_max_fall_speed()
    {
        var m = new TargetStateMachine(new TargetTuning { Gravity = 10f, MaxFallSpeed = 2.5f });
        Assert.False(m.OnFloor);
        m.Step(0.1f);
        Assert.Equal(-1f, m.Velocity.Y, 4);
        m.SyncAfterMove(m.Velocity, onFloor: false);
        m.Step(0.1f);
        Assert.Equal(-2f, m.Velocity.Y, 4);
        m.SyncAfterMove(m.Velocity, onFloor: false);
        m.Step(0.1f);
        Assert.Equal(-2.5f, m.Velocity.Y, 4);
        m.SyncAfterMove(m.Velocity, onFloor: true);
        m.Step(0.1f);
        Assert.Equal(0f, m.Velocity.Y);
    }

    [Fact]
    public void A_wall_that_stops_the_body_stops_the_rest_of_the_drive()
    {
        var m = Grounded();
        m.Drive(new Vector3(0f, 0f, -3f), 10);
        m.Step();
        m.SyncAfterMove(Vector3.Zero, onFloor: true);
        m.Step();
        Assert.Equal(Vector3.Zero, m.Velocity);
        Assert.Equal(8, m.DriveTicksLeft);
    }

    [Fact]
    public void A_wall_at_an_angle_leaves_the_part_along_it_for_the_rest_of_the_drive()
    {
        var m = Grounded();
        m.Drive(new Vector3(2f, 0f, -2f), 10);
        m.Step();
        m.SyncAfterMove(new Vector3(2f, 0f, 0f), onFloor: true);
        m.Step();
        Assert.Equal(new Vector3(2f, 0f, 0f), m.Velocity);
    }

    [Fact]
    public void Frozen_pauses_the_drive_and_gravity()
    {
        var m = Grounded();
        m.Drive(new Vector3(2f, 0f, 0f), 3);
        m.Step();
        m.SyncAfterMove(m.Velocity with { Y = 1f }, onFloor: false);
        var before = m.Velocity;
        m.Frozen = true;
        for (var i = 0; i < 20; i++) m.Step();
        Assert.Equal((before, 2), (m.Velocity, m.DriveTicksLeft));
    }

    [Fact]
    public void Drive_with_zero_ticks_or_a_bad_velocity_stops()
    {
        var m = Grounded();
        m.Drive(new Vector3(2f, 0f, 0f), 5);
        m.Drive(new Vector3(float.NaN, 0f, 0f), 5);
        m.Step();
        Assert.Equal(Vector3.Zero, m.Velocity);
        m.Drive(new Vector3(2f, 0f, 0f), 0);
        m.Step();
        Assert.Equal(Vector3.Zero, m.Velocity);
    }

    [Fact]
    public void Stop_ends_the_drive_and_leaves_the_target_airborne()
    {
        var m = Grounded();
        m.Drive(new Vector3(2f, 0f, 0f), 5);
        m.Stop();
        Assert.Equal((Vector3.Zero, 0, false), (m.Velocity, m.DriveTicksLeft, m.OnFloor));
    }

    private const float Dt = TargetStateMachine.DefaultTickSeconds;

    /// <summary>Steps on the floor with no walls, returning the horizontal distance moved.</summary>
    private static float Travel(TargetStateMachine m, int steps)
    {
        var moved = Vector3.Zero;
        for (var i = 0; i < steps; i++)
        {
            m.Step(Dt);
            if (!m.Frozen) moved += m.Velocity with { Y = 0 } * Dt;
            m.SyncAfterMove(m.Velocity, onFloor: true);
        }
        return moved.Length();
    }

    [Theory]
    [InlineData(0.25f, 6)]
    [InlineData(0.8f, 10)]
    [InlineData(1.5f, 1)]
    public void Knockback_covers_its_distance_in_its_ticks_away_from_the_attacker(float distance, int ticks)
    {
        var m = Grounded();
        var away = new Vector3(3f, 0.7f, -4f);
        m.TakeHit(HitOutcome.Hit, away, new HitReaction(0, distance, ticks), Dt);
        Assert.Equal(TargetState.Flinch, m.State);
        var direction = Vector3.Normalize(m.Velocity with { Y = 0 });
        Assert.Equal(0.6f, direction.X, 4);
        Assert.Equal(-0.8f, direction.Z, 4);
        Assert.Equal(distance, Travel(m, ticks), 4);
        Assert.Equal(0f, Travel(m, 5), 5);
    }

    [Fact]
    public void A_frozen_target_starts_its_knockback_after_the_freeze_with_the_full_distance()
    {
        var m = Grounded();
        m.TakeHit(HitOutcome.Hit, new Vector3(0f, 0f, -1f), new HitReaction(4, 0.8f, 10), Dt);
        m.Frozen = true;
        Assert.Equal(0f, Travel(m, 4));
        Assert.Equal(10, m.DriveTicksLeft);
        m.Frozen = false;
        Assert.Equal(0.8f, Travel(m, 20), 4);
    }

    [Theory]
    [InlineData(HitOutcome.Invulnerable)]
    [InlineData(HitOutcome.GodMode)]
    public void An_avoided_hit_is_not_knocked_back(HitOutcome outcome)
    {
        var m = Grounded();
        m.TakeHit(outcome, new Vector3(1f, 0f, 0f), new HitReaction(4, 1f, 8), Dt);
        Assert.Equal((TargetState.Standing, 0), (m.State, m.DriveTicksLeft));
    }

    [Fact]
    public void A_staggered_target_keeps_its_stagger_and_is_not_knocked_back()
    {
        var m = Staggerable(30);
        m.SyncAfterMove(Vector3.Zero, onFloor: true);
        m.Stagger();
        m.TakeHit(HitOutcome.Hit, new Vector3(1f, 0f, 0f), new HitReaction(4, 1f, 8), Dt);
        Assert.Equal((TargetState.Staggered, 30, 0), (m.State, m.StateTicksLeft, m.DriveTicksLeft));
    }

    [Fact]
    public void Last_hit_pushed_is_this_hits_push_not_an_older_drive_still_running()
    {
        var m = Grounded();
        Assert.Equal(TargetReaction.Moved, m.TakeHit(HitOutcome.Hit, new Vector3(1f, 0f, 0f), new HitReaction(0, 2f, 8), Dt));
        Assert.True(m.LastHitPushed);
        m.Step(Dt);
        m.SyncAfterMove(m.Velocity, onFloor: true);

        m.Unflinchable = true;
        Assert.Equal(TargetReaction.Absorbed, m.TakeHit(HitOutcome.Hit, new Vector3(0f, 0f, 1f), new HitReaction(0, 2f, 8), Dt));
        Assert.True(m.DriveTicksLeft > 0);
        Assert.False(m.LastHitPushed);

        m.Unflinchable = false;
        Assert.Equal(TargetReaction.Ignored, m.TakeHit(HitOutcome.Invulnerable, new Vector3(0f, 0f, 1f), new HitReaction(0, 2f, 8), Dt));
        Assert.False(m.LastHitPushed);
    }

    [Fact]
    public void A_hit_on_a_staggered_target_moves_it_but_does_not_push_it()
    {
        var m = Staggerable(30);
        m.SyncAfterMove(Vector3.Zero, onFloor: true);
        m.Stagger();
        Assert.Equal(TargetReaction.Moved, m.TakeHit(HitOutcome.Hit, new Vector3(1f, 0f, 0f), new HitReaction(0, 2f, 8), Dt));
        Assert.False(m.LastHitPushed);
    }

    [Fact]
    public void No_direction_or_no_distance_gives_a_flinch_without_knockback()
    {
        var m = Grounded();
        m.TakeHit(HitOutcome.Hit, Vector3.UnitY, new HitReaction(0, 1f, 8), Dt);
        Assert.Equal((TargetState.Flinch, 0), (m.State, m.DriveTicksLeft));
        m.TakeHit(HitOutcome.Hit, Vector3.UnitX, new HitReaction(0, 0f, 8), Dt);
        m.TakeHit(HitOutcome.Hit, Vector3.UnitX, new HitReaction(0, 1f, 0), Dt);
        Assert.Equal(0, m.DriveTicksLeft);
    }

    [Fact]
    public void A_new_knockback_replaces_the_running_one()
    {
        var m = Grounded();
        m.TakeHit(HitOutcome.Hit, Vector3.UnitX, new HitReaction(0, 1f, 10), Dt);
        Travel(m, 5);
        m.TakeHit(HitOutcome.Hit, -Vector3.UnitZ, new HitReaction(0, 0.5f, 4), Dt);
        Assert.Equal(4, m.DriveTicksLeft);
        Assert.Equal(0f, m.Velocity.X, 5);
        Assert.Equal(0.5f, Travel(m, 10), 4);
    }

    private static TargetStateMachine Grounded()
    {
        var m = Machine();
        m.SyncAfterMove(Vector3.Zero, onFloor: true);
        return m;
    }
}
