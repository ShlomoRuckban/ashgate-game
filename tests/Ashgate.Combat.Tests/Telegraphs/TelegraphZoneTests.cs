using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Telegraphs;

public class TelegraphZoneTests
{
    private static readonly BodyPose Caster = new(Vector2.Zero, 0f);

    private static TelegraphZone Zone(WarningColour colour, int lead, int active = 4) => new(ZoneShape.Circle(2f), colour, lead, active);

    [Fact]
    public void The_minimum_leads_are_24_ticks_for_red_and_36_for_orange()
    {
        Assert.Equal(24, TelegraphZone.MinRedLeadTicks);
        Assert.Equal(SparringTuning.MinLeadTicksFloor, TelegraphZone.MinRedLeadTicks);
        Assert.Equal(36, TelegraphZone.MinOrangeLeadTicks);
    }

    [Theory]
    [InlineData(WarningColour.Red, -5, 24)]
    [InlineData(WarningColour.Red, 23, 24)]
    [InlineData(WarningColour.Orange, 24, 36)]
    [InlineData(WarningColour.Orange, 35, 36)]
    public void A_lead_below_its_colours_minimum_is_raised_with_a_warning(WarningColour colour, int lead, int expected)
    {
        var z = Zone(colour, lead).Sanitized(out var problems);
        Assert.Equal(expected, z.LeadTicks);
        Assert.Single(problems);
        Assert.Contains(expected.ToString(), problems[0]);
    }

    [Theory]
    [InlineData(WarningColour.Red, 24)]
    [InlineData(WarningColour.Red, 30)]
    [InlineData(WarningColour.Orange, 36)]
    [InlineData(WarningColour.Orange, 50)]
    public void A_lead_at_or_above_the_minimum_is_kept(WarningColour colour, int lead)
    {
        var z = Zone(colour, lead).Sanitized(out var problems);
        Assert.Equal(lead, z.LeadTicks);
        Assert.Empty(problems);
    }

    [Fact]
    public void Leads_and_active_times_are_capped()
    {
        var z = Zone(WarningColour.Red, int.MaxValue, int.MaxValue).Sanitized(out var problems);
        Assert.Equal(TelegraphZone.MaxTicks, z.LeadTicks);
        Assert.Equal(TelegraphZone.MaxTicks, z.ActiveTicks);
        Assert.Equal(2, problems.Count);
        Zone(WarningColour.Orange, TelegraphZone.MaxTicks, TelegraphZone.MaxTicks).Sanitized(out var none);
        Assert.Empty(none);
    }

    [Fact]
    public void Orange_zones_break_guards_and_red_ones_dont()
    {
        Assert.True(Zone(WarningColour.Orange, 36).GuardBreak);
        Assert.False(Zone(WarningColour.Red, 24).GuardBreak);
    }

    [Fact]
    public void The_zone_colour_decides_the_attacks_guard_break_both_ways()
    {
        var orange = Zone(WarningColour.Orange, 36).HitSpec(new AttackSpec("slam", 20, GuardBreak: false), out var orangeProblems);
        Assert.True(orange.GuardBreak);
        Assert.Contains(nameof(AttackSpec.GuardBreak), Assert.Single(orangeProblems));

        var red = Zone(WarningColour.Red, 24).HitSpec(new AttackSpec("swipe", 10, GuardBreak: true), out var redProblems);
        Assert.False(red.GuardBreak);
        Assert.Contains(nameof(AttackSpec.GuardBreak), Assert.Single(redProblems));

        Zone(WarningColour.Red, 24).HitSpec(new AttackSpec("swipe", 10), out var agree);
        Assert.Empty(agree);
    }

    [Fact]
    public void A_zones_attack_always_measures_from_the_caster()
    {
        var spec = Zone(WarningColour.Red, 24).HitSpec(new AttackSpec("swipe", 10, Source: GuardSource.Projectile), out var problems);
        Assert.Equal(GuardSource.Caster, spec.Source);
        Assert.Contains(nameof(AttackSpec.Source), Assert.Single(problems));
    }

    [Fact]
    public void Bad_active_ticks_colour_and_shape_are_fixed_and_an_unknown_colour_is_orange()
    {
        var z = new TelegraphZone(ZoneShape.Circle(-1f), (WarningColour)9, 10, 0).Sanitized(out var problems);
        Assert.Equal(1, z.ActiveTicks);
        Assert.Equal(WarningColour.Orange, z.Colour);
        Assert.True(z.GuardBreak);
        Assert.Equal(TelegraphZone.MinOrangeLeadTicks, z.LeadTicks);
        Assert.Equal(0f, z.Shape.Radius);
        Assert.Equal(5, problems.Count); // radius, no area, colour, lead, active ticks
    }

    [Fact]
    public void The_warning_shows_for_exactly_its_lead_counting_the_creating_tick()
    {
        // Created on world tick 100 (shown from it); stepped from 101 on.
        var run = new TelegraphRun(Zone(WarningColour.Red, 24, 3), Caster);
        Assert.Equal(TelegraphPhase.Lead, run.Phase);
        var shownBeforeActive = 1;
        var firstActive = -1L;
        var activeTicks = 0;
        var lastFill = run.Fill;
        Assert.True(lastFill > 0f);
        for (long tick = 101; tick < 140; tick++)
        {
            if (run.Step(tick)) firstActive = tick;
            if (run.Phase == TelegraphPhase.Lead)
            {
                shownBeforeActive++;
                Assert.True(run.Fill > lastFill && run.Fill < 1f);
                lastFill = run.Fill;
            }
            if (run.IsActive)
            {
                activeTicks++;
                Assert.Equal(1f, run.Fill);
            }
        }
        Assert.Equal(124, firstActive);
        Assert.Equal(24, shownBeforeActive);
        Assert.Equal(3, activeTicks);
        Assert.Equal(TelegraphPhase.Done, run.Phase);
    }

    [Fact]
    public void The_run_sanitizes_its_data_so_a_zero_lead_cant_skip_the_warning()
    {
        var run = new TelegraphRun(Zone(WarningColour.Orange, 0, 0), Caster);
        Assert.Equal(TelegraphZone.MinOrangeLeadTicks, run.Data.LeadTicks);
        Assert.Equal(1, run.Data.ActiveTicks);
        Assert.Equal(2, run.Problems.Count);
        var firstActive = -1;
        for (var tick = 1; tick <= 60; tick++)
            if (run.Step(tick)) firstActive = tick;
        Assert.Equal(36, firstActive);
    }

    [Fact]
    public void Hit_stop_on_the_caster_stretches_the_lead_but_not_the_active_ticks()
    {
        var run = new TelegraphRun(Zone(WarningColour.Red, 24, 6), Caster);
        long tick = 0;
        // 10 frozen ticks during the lead push the first active tick back by 10.
        while (!run.Step(++tick, casterTicked: tick is < 5 or > 14)) { }
        Assert.Equal(34, tick);
        // Frozen through the whole active window: it still ends after 6 world ticks.
        var active = 1;
        while (true)
        {
            run.Step(++tick, casterTicked: false);
            if (!run.IsActive) break;
            active++;
        }
        Assert.Equal(6, active);
        Assert.Equal(TelegraphPhase.Done, run.Phase);
    }

    [Fact]
    public void A_warning_only_zone_shows_and_goes_active_but_never_hits()
    {
        var run = new TelegraphRun(Zone(WarningColour.Red, 24) with { WarningOnly = true }, Caster);
        var wasActive = false;
        for (var tick = 1; tick <= 40; tick++)
        {
            run.Step(tick);
            wasActive |= run.IsActive;
            Assert.False(run.Hits);
        }
        Assert.True(wasActive);
        Assert.False(new TelegraphRun(Zone(WarningColour.Red, 24), Caster).Hits); // nor does any zone during its lead
    }

    [Fact]
    public void An_open_ended_zone_stays_active_until_it_is_ended()
    {
        var run = new TelegraphRun(Zone(WarningColour.Red, 24, 1) with { OpenEnded = true }, Caster);
        for (var tick = 1; tick <= 500; tick++) run.Step(tick);
        Assert.True(run.Hits);
        run.End();
        Assert.Equal(TelegraphPhase.Done, run.Phase);
        Assert.False(run.Step(501));
        Assert.Equal(TelegraphPhase.Done, run.Phase);
    }

    [Fact]
    public void Ending_during_the_lead_means_no_hit_ever()
    {
        var run = new TelegraphRun(Zone(WarningColour.Red, 24), Caster);
        run.Step(1);
        run.End();
        for (var tick = 2; tick <= 40; tick++) Assert.False(run.Step(tick));
        Assert.False(run.Hits);
    }

    [Fact]
    public void The_zone_and_caster_pose_lock_when_the_lead_starts()
    {
        var shape = ZoneShape.Rectangle(2f, 5f) with { Offset = new Vector2(0f, 1f) };
        var caster = new BodyPose(new Vector2(3f, 4f), 1.2f);
        var point = new BodyPose(new Vector2(-1f, 6f), 0.4f);
        var run = new TelegraphRun(new TelegraphZone(shape, WarningColour.Orange, 36, 4), caster, point, floorY: 0.5f);
        Assert.Equal(PlacedZone.At(shape, point, 0.5f), run.Zone);
        Assert.Equal(caster, run.CasterPose);
        var locked = run.Zone;
        for (var i = 1; i <= 30; i++) run.Step(i);
        Assert.Equal(locked, run.Zone);
        Assert.Equal(caster, run.CasterPose);
        // Without a separate anchor the zone is placed from the caster.
        Assert.Equal(PlacedZone.At(shape, caster), new TelegraphRun(new TelegraphZone(shape, WarningColour.Orange, 36, 4), caster).Zone);
    }

    /// <summary>World ticks (from 1) on which the run asks for a new activation.</summary>
    private static List<long> ActivationTicks(TelegraphRun run, int ticks)
    {
        var due = new List<long>();
        for (long tick = 1; tick <= ticks; tick++)
        {
            run.Step(tick);
            if (run.ActivationDue) due.Add(tick);
        }
        return due;
    }

    [Fact]
    public void Without_rehit_ticks_a_zone_opens_one_activation_on_its_first_active_tick()
    {
        var run = new TelegraphRun(Zone(WarningColour.Red, 24, 120), Caster);
        Assert.False(run.ActivationDue); // not during the lead's creating tick
        Assert.Equal([24L], ActivationTicks(run, 200));
    }

    [Fact]
    public void A_zone_that_stays_up_opens_a_new_activation_every_rehit_ticks_while_active()
    {
        var run = new TelegraphRun(Zone(WarningColour.Red, 24, 120) with { RehitTicks = 30 }, Caster);
        // Active on world ticks 24 to 143: activations at 24, 54, 84, 114, none after it ends.
        Assert.Equal([24L, 54L, 84L, 114L], ActivationTicks(run, 300));
        Assert.Equal(TelegraphPhase.Done, run.Phase);
    }

    [Fact]
    public void An_open_ended_pool_rehits_until_it_ends_and_a_warning_only_zone_never_opens_one()
    {
        var pool = new TelegraphRun(Zone(WarningColour.Orange, 36, 1) with { OpenEnded = true, RehitTicks = 50 }, Caster);
        Assert.Equal([36L, 86L, 136L, 186L], ActivationTicks(pool, 200));
        pool.End();
        Assert.False(pool.ActivationDue);
        Assert.Empty(ActivationTicks(new TelegraphRun(Zone(WarningColour.Red, 24, 60) with { WarningOnly = true, RehitTicks = 10 }, Caster), 100));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(TelegraphZone.MaxTicks + 1, TelegraphZone.MaxTicks)]
    public void Rehit_ticks_outside_0_to_the_maximum_are_fixed(int rehit, int expected)
    {
        var z = (Zone(WarningColour.Red, 24) with { RehitTicks = rehit }).Sanitized(out var problems);
        Assert.Equal(expected, z.RehitTicks);
        Assert.Contains(nameof(TelegraphZone.RehitTicks), Assert.Single(problems));
    }

    [Fact]
    public void A_caster_interrupted_during_the_lead_ends_the_zone_but_active_ticks_run_out()
    {
        var lead = new TelegraphRun(Zone(WarningColour.Red, 24, 6), Caster);
        for (var tick = 1; tick <= 10; tick++) lead.Step(tick);
        Assert.True(lead.CancelLead());
        Assert.Equal(TelegraphPhase.Done, lead.Phase);
        Assert.Empty(ActivationTicks(lead, 60));

        var active = new TelegraphRun(Zone(WarningColour.Red, 24, 6), Caster);
        long t = 0;
        while (!active.Step(++t)) { }
        Assert.False(active.CancelLead());
        var activeTicks = 1;
        while (true)
        {
            active.Step(++t);
            if (!active.IsActive) break;
            activeTicks++;
        }
        Assert.Equal(6, activeTicks);
    }

    [Fact]
    public void A_zones_attack_never_freezes_its_caster()
    {
        var spec = Zone(WarningColour.Orange, 36).HitSpec(new AttackSpec("slam", 20, GuardBreak: true), out var problems);
        Assert.False(spec.FreezesAttacker);
        Assert.Empty(problems);
        Assert.True(new AttackSpec("swing", 10).FreezesAttacker);
    }
}
