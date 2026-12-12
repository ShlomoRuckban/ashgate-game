using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Enemies;

public class ProjectileTests
{
    private static readonly ProjectileSpec Shot = new() { Speed = 15f, Range = 10f, Radius = 0.3f };

    // Fired from the origin toward +X.
    private static ProjectileFlight Flight(ProjectileSpec? spec = null, float floorY = 0f) =>
        new(spec ?? Shot, new BodyPose(Vector2.Zero, MoveMath.YawOf(new Vector2(1f, 0f))), floorY);

    [Fact]
    public void It_moves_one_step_per_world_tick_and_reaches_its_range_on_the_flight_ticks()
    {
        var flight = Flight();
        Assert.Equal(0.25f, Shot.StepDistance, 4);
        Assert.Equal(40, Shot.FlightTicks);
        for (var tick = 1; tick <= Shot.FlightTicks; tick++)
        {
            Assert.False(flight.AtRange, $"at range early, tick {tick}");
            flight.Step();
            Assert.Equal(MathF.Min(tick * 0.25f, 10f), flight.Travelled, 3);
            Assert.Equal(flight.Travelled, flight.Position.X, 3);
            Assert.Equal(0f, flight.Position.Y, 4);
        }
        Assert.True(flight.AtRange);
        flight.Step();
        Assert.Equal(10f, flight.Travelled, 4);
    }

    [Fact]
    public void The_flight_ticks_round_up_a_last_partial_step()
    {
        Assert.Equal(41, (Shot with { Range = 10.1f }).FlightTicks);
    }

    [Fact]
    public void It_touches_a_body_only_on_the_step_that_crosses_it()
    {
        var flight = Flight();
        var feet = new Vector2(5f, 0.2f);
        var touchedOn = new List<int>();
        for (var tick = 1; tick <= Shot.FlightTicks; tick++)
        {
            flight.Step();
            if (flight.Touches(feet, 0f, 0.4f)) touchedOn.Add(tick);
        }
        // Along the line the body spans 4.6 to 5.4 m: the steps from 4.5 to 5.5 m.
        Assert.Equal([19, 20, 21, 22], touchedOn);
    }

    [Fact]
    public void It_misses_a_body_clear_of_its_width()
    {
        var flight = Flight();
        var hit = false;
        for (var tick = 1; tick <= Shot.FlightTicks; tick++)
        {
            flight.Step();
            hit |= flight.Touches(new Vector2(5f, 0.71f), 0f, 0.4f);
        }
        Assert.False(hit);
        var edge = Flight();
        var edgeHit = false;
        for (var tick = 1; tick <= Shot.FlightTicks; tick++)
        {
            edge.Step();
            edgeHit |= edge.Touches(new Vector2(5f, 0.7f), 0f, 0.4f);
        }
        Assert.True(edgeHit);
    }

    [Fact]
    public void A_jump_does_not_escape_it_but_a_body_above_its_height_is_out_of_reach()
    {
        var flight = Flight();
        flight.Step();
        var feet = new Vector2(0.2f, 0f);
        Assert.True(flight.Touches(feet, 1.3f, 0.4f));
        Assert.True(flight.Touches(feet, Shot.Height, 0.4f));
        Assert.False(flight.Touches(feet, Shot.Height + 0.01f, 0.4f));
        Assert.False(flight.Touches(feet, -0.2f, 0.4f));
        var raised = Flight(floorY: 2f);
        raised.Step();
        Assert.True(raised.Touches(feet, 3.3f, 0.4f));
        Assert.False(raised.Touches(feet, 1.3f, 0.4f));
    }

    [Fact]
    public void Nothing_beyond_its_range_is_touched()
    {
        var flight = Flight();
        var hit = false;
        for (var tick = 1; tick <= Shot.FlightTicks + 5; tick++)
        {
            flight.Step();
            hit |= flight.Touches(new Vector2(10.5f, 0f), 0f, 0.4f);
        }
        Assert.False(hit);
    }

    [Fact]
    public void A_wall_stops_the_step_where_it_stands()
    {
        var flight = Flight();
        for (var i = 0; i < 8; i++) flight.Step();
        Assert.Equal(2f, flight.Travelled, 4);
        flight.Step();
        flight.StopAt(2.1f);
        Assert.Equal(2.1f, flight.Travelled, 4);
        // A body past the wall isn't touched on this step.
        Assert.False(flight.Touches(new Vector2(2.6f, 0f), 0f, 0.4f));
        Assert.True(flight.Touches(new Vector2(2.4f, 0f), 0f, 0.4f));
        flight.End(ProjectileEnd.Wall);
        Assert.True(flight.Done);
        Assert.False(flight.Touches(new Vector2(2.4f, 0f), 0f, 0.4f));
        flight.Step();
        Assert.Equal(2.1f, flight.Travelled, 4);
    }

    [Fact]
    public void A_wall_farther_than_the_step_changes_nothing()
    {
        var flight = Flight();
        flight.Step();
        flight.StopAt(3f);
        Assert.Equal(0.25f, flight.Travelled, 4);
    }

    [Fact]
    public void The_first_end_reason_sticks()
    {
        var flight = Flight();
        flight.End(ProjectileEnd.Target);
        flight.End(ProjectileEnd.Range);
        Assert.Equal(ProjectileEnd.Target, flight.Ended);
    }

    [Theory]
    [InlineData(HitOutcome.Hit, true)]
    [InlineData(HitOutcome.Blocked, true)]
    [InlineData(HitOutcome.PerfectGuard, true)]
    [InlineData(HitOutcome.GuardBroken, true)]
    [InlineData(HitOutcome.GodMode, true)]
    [InlineData(HitOutcome.Invulnerable, false)]
    public void It_ends_on_every_outcome_but_a_dodge(HitOutcome outcome, bool ends)
    {
        Assert.Equal(ends, ProjectileFlight.EndsOn(outcome));
    }

    [Fact]
    public void The_spec_is_sanitized()
    {
        var bad = new ProjectileSpec { Speed = 0f, Range = 80f, Radius = -1f, Height = 1f, MuzzleHeight = float.NaN }.Sanitized(out var problems);
        var defaults = new ProjectileSpec();
        Assert.Equal(defaults.Speed, bad.Speed);
        Assert.Equal(defaults.Range, bad.Range);
        Assert.Equal(defaults.Radius, bad.Radius);
        Assert.Equal(ZoneShape.MinHeight, bad.Height);
        Assert.Equal(defaults.MuzzleHeight, bad.MuzzleHeight);
        Assert.Equal(5, problems.Count);
        Shot.Sanitized(out var none);
        Assert.Empty(none);
        var flight = new ProjectileFlight(new ProjectileSpec { Speed = -3f }, default);
        Assert.Single(flight.Problems);
        Assert.Equal(defaults.Speed, flight.Spec.Speed);
    }

    private static EnemyAttack Bolt(ProjectileSpec? shot = null) => new()
    {
        Id = "bolt",
        WindupTicks = 42,
        ActiveTicks = 1,
        RecoveryTicks = 30,
        Range = 12f,
        Projectile = shot ?? Shot with { Range = 16f },
    };

    [Fact]
    public void A_projectile_attack_warns_with_a_red_line_as_long_as_its_range()
    {
        var clean = Bolt().Sanitized(out var problems)!;
        Assert.Empty(problems);
        var zone = Assert.Single(clean.Zones);
        Assert.Equal(ZoneAnchor.Caster, zone.Anchor);
        Assert.Equal(ZoneShape.Rectangle(0.6f, 16f) with { Height = ZoneShape.DefaultHeight }, zone.Shape);
        Assert.Equal(Vector2.Zero, zone.Shape.Offset);
        var data = clean.ZoneData(zone);
        Assert.True(data.WarningOnly);
        Assert.Equal(WarningColour.Red, data.Colour);
        Assert.Equal(42, data.LeadTicks);
        Assert.Equal((Shot with { Range = 16f }).FlightTicks + 1, data.ActiveTicks);
        // Sanitizing again finds nothing to report.
        clean.Sanitized(out var again);
        Assert.Empty(again);
    }

    [Fact]
    public void The_line_is_shown_on_every_tick_the_shot_flies_including_its_last_step()
    {
        var clean = Bolt().Sanitized(out _)!;
        var caster = new BodyPose(Vector2.Zero, 0f);
        var run = new TelegraphRun(clean.ZoneData(clean.Zones[0]), caster);
        var tick = 0L;
        while (!run.IsActive && tick < 100) run.Step(++tick);
        Assert.True(run.IsActive);
        // The shot is fired on the line's first active tick and steps from the next one.
        var flight = new ProjectileFlight(clean.Projectile!, caster);
        while (!flight.AtRange)
        {
            run.Step(++tick);
            flight.Step();
            Assert.True(run.IsActive, $"tick {tick}: the line is gone at {flight.Travelled:0.00} m of {flight.Spec.Range}");
        }
        run.Step(++tick);
        Assert.Equal(TelegraphPhase.Done, run.Phase);
    }

    [Fact]
    public void A_projectile_attack_shows_its_line_for_at_least_the_red_minimum()
    {
        var clean = (Bolt() with { WindupTicks = 5 }).Sanitized(out var problems)!;
        Assert.Equal(TelegraphZone.MinRedLeadTicks, clean.WindupTicks);
        Assert.Single(problems);
        Assert.Equal(TelegraphZone.MinRedLeadTicks, clean.ZoneData(clean.Zones[0]).LeadTicks);
    }

    [Fact]
    public void A_projectile_attack_ignores_data_zones_and_reaches_no_farther_than_its_projectile()
    {
        var attack = Bolt(Shot) with { Range = 14f, Zones = [new EnemyAttackZone(ZoneShape.Circle(3f))] };
        var clean = attack.Sanitized(out var problems)!;
        Assert.Equal(Shot.Range, clean.Range);
        Assert.Equal(ZoneShapeKind.Rectangle, Assert.Single(clean.Zones).Shape.Kind);
        Assert.Equal(2, problems.Count);
        var badShot = (Bolt() with { Projectile = new ProjectileSpec { Radius = 0f } }).Sanitized(out var shotProblems)!;
        Assert.Equal(new ProjectileSpec().Radius, badShot.Projectile!.Radius);
        Assert.Single(shotProblems);
    }

    [Fact]
    public void A_projectile_registers_with_the_projectile_as_its_guard_source()
    {
        var spec = Bolt().ProjectileHitSpec();
        Assert.Equal(GuardSource.Projectile, spec.Source);
        Assert.False(spec.FreezesAttacker);
        Assert.Equal(Bolt().HitSpec() with { Source = GuardSource.Projectile }, spec);
        Assert.Equal(GuardSource.Caster, Bolt().HitSpec().Source);
    }
}
