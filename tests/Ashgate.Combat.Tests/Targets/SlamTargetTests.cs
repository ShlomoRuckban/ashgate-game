using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Targets;

/// <summary>How a target reacts to the air slam.</summary>
public class SlamTargetTests
{
    private const float Dt = TargetStateMachine.DefaultTickSeconds;

    /// <summary>A target on a flat floor at y = 0: the machine moves a 1-D body each tick.</summary>
    private sealed class Body
    {
        public Body(TargetTuning? tuning = null)
        {
            M = new TargetStateMachine(tuning ?? new TargetTuning());
            for (var i = 0; i < 3; i++) Tick();
        }

        public TargetStateMachine M { get; }
        public float Y;

        public void Tick()
        {
            M.Step(Dt);
            var v = M.Velocity;
            Y += v.Y * Dt;
            var onFloor = Y <= 0f && v.Y <= 0f;
            if (onFloor) Y = 0f;
            M.SyncAfterMove(onFloor ? v with { Y = 0f } : v, onFloor, Y);
        }

        public int TicksUntilNotAirborne(int limit = 600)
        {
            var n = 0;
            while (M.State == TargetState.Airborne && n < limit)
            {
                Tick();
                n++;
            }
            return n;
        }
    }

    private static Body Launched(int ticksUp = 10, TargetTuning? tuning = null)
    {
        var b = new Body(tuning);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        for (var i = 0; i < ticksUp; i++) b.Tick();
        Assert.Equal(TargetState.Airborne, b.M.State);
        return b;
    }

    [Fact]
    public void A_slam_drives_an_airborne_target_down_and_it_lands_downed()
    {
        var b = Launched();
        var height = b.Y;
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Slam);
        Assert.Equal(-b.M.Tuning.SlamDriveSpeed, b.M.Velocity.Y, 4);
        var ticks = b.TicksUntilNotAirborne();
        Assert.Equal(TargetState.Downed, b.M.State);
        // Driven at the slam speed (gravity only adds to it), so it lands within the time that speed takes.
        Assert.InRange(ticks, 1, (int)MathF.Ceiling(height / (b.M.Tuning.SlamDriveSpeed * Dt)) + 1);
    }

    [Fact]
    public void A_slammed_target_lands_much_sooner_than_one_left_to_fall()
    {
        var slammed = Launched();
        slammed.M.TakeHit(HitOutcome.Hit, AttackKind.Slam);
        var falling = Launched();
        Assert.True(slammed.TicksUntilNotAirborne() * 2 < falling.TicksUntilNotAirborne());
    }

    [Fact]
    public void After_a_slam_basic_hits_no_longer_pop_the_target()
    {
        var b = Launched();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Slam);
        var speed = b.M.Velocity.Y;
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Basic);
        Assert.Equal(speed, b.M.Velocity.Y, 4);
        Assert.Equal(b.M.Tuning.PopCount, b.M.PopsUsed);
    }

    [Fact]
    public void A_slam_never_slows_a_target_already_falling_faster()
    {
        var tuning = new TargetTuning { SlamDriveSpeed = 2f };
        var b = Launched(ticksUp: 30, tuning);
        Assert.True(b.M.Velocity.Y < -2f, "it should be falling fast already");
        var before = b.M.Velocity.Y;
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Slam);
        Assert.Equal(before, b.M.Velocity.Y, 4);
    }

    [Fact]
    public void A_slam_drives_no_faster_than_the_fall_cap()
    {
        var tuning = new TargetTuning { SlamDriveSpeed = 50f, MaxFallSpeed = 30f };
        var b = Launched(tuning: tuning);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Slam);
        Assert.Equal(-30f, b.M.Velocity.Y, 4);
    }

    [Fact]
    public void A_slam_on_a_standing_target_is_a_normal_hit_with_knockback()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, new Vector3(1f, 0f, 0f), new HitReaction(0, 0.5f, 8), Dt, AttackKind.Slam);
        Assert.Equal(TargetState.Flinch, b.M.State);
        Assert.True(b.M.Velocity.X > 0f, "knocked back");
        Assert.Equal(0f, b.M.Velocity.Y);
    }

    [Fact]
    public void A_slam_on_an_airborne_target_gives_no_knockback()
    {
        var b = Launched();
        b.M.TakeHit(HitOutcome.Hit, new Vector3(1f, 0f, 0f), new HitReaction(0, 0.5f, 8), Dt, AttackKind.Slam);
        Assert.Equal(0f, b.M.Velocity.X);
        Assert.Equal(0, b.M.DriveTicksLeft);
    }

    [Fact]
    public void A_slam_does_nothing_to_a_target_down_or_getting_up()
    {
        var b = Launched();
        b.TicksUntilNotAirborne();
        Assert.Equal(TargetState.Downed, b.M.State);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Slam);
        Assert.Equal(TargetState.Downed, b.M.State);
        Assert.Equal(0f, b.M.Velocity.Y);
    }

    [Fact]
    public void An_avoided_slam_does_nothing()
    {
        var b = Launched();
        var speed = b.M.Velocity.Y;
        b.M.TakeHit(HitOutcome.Invulnerable, AttackKind.Slam);
        Assert.Equal(speed, b.M.Velocity.Y, 4);
    }

    [Fact]
    public void Sanitizing_fixes_a_bad_slam_drive_speed()
    {
        var t = new TargetTuning { SlamDriveSpeed = -1f }.Sanitized(out var problems);
        Assert.Equal(new TargetTuning().SlamDriveSpeed, t.SlamDriveSpeed);
        Assert.Single(problems);
    }
}
