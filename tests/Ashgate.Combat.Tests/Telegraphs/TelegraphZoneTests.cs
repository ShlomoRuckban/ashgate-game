using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Telegraphs;

public class TelegraphZoneTests
{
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
    public void Orange_zones_break_guards_and_red_ones_dont()
    {
        Assert.True(Zone(WarningColour.Orange, 36).GuardBreak);
        Assert.False(Zone(WarningColour.Red, 24).GuardBreak);
    }

    [Fact]
    public void Bad_active_ticks_colour_and_shape_are_fixed()
    {
        var z = new TelegraphZone(ZoneShape.Circle(-1f), (WarningColour)9, 10, 0).Sanitized(out var problems);
        Assert.Equal(1, z.ActiveTicks);
        Assert.Equal(WarningColour.Red, z.Colour);
        Assert.Equal(TelegraphZone.MinRedLeadTicks, z.LeadTicks);
        Assert.Equal(0f, z.Shape.Radius);
        Assert.Equal(4, problems.Count);
    }

    [Fact]
    public void A_run_fills_to_the_edge_on_its_first_active_tick_then_ends()
    {
        var run = new TelegraphRun(Zone(WarningColour.Red, 24, 3).Sanitized(out _), new BodyPose(Vector2.Zero, 0f));
        Assert.Equal(TelegraphPhase.Lead, run.Phase);
        Assert.Equal(0f, run.Fill);
        var firstActive = -1;
        var activeTicks = 0;
        for (var tick = 1; tick <= 40; tick++)
        {
            if (run.Step()) firstActive = tick;
            if (run.IsActive) activeTicks++;
            if (tick == 12) Assert.Equal(0.5f, run.Fill, 4);
            if (tick < 24) Assert.True(run.Fill < 1f);
        }
        Assert.Equal(24, firstActive);
        Assert.Equal(3, activeTicks);
        Assert.Equal(1f, run.Fill);
        Assert.Equal(TelegraphPhase.Done, run.Phase);
    }

    [Fact]
    public void The_zone_locks_where_the_anchor_was_when_the_lead_started()
    {
        var shape = ZoneShape.Rectangle(2f, 5f) with { Offset = new Vector2(0f, 1f) };
        var anchor = new BodyPose(new Vector2(3f, 4f), 1.2f);
        var run = new TelegraphRun(new TelegraphZone(shape, WarningColour.Orange, 36, 4), anchor);
        var locked = run.Zone;
        // Whatever the caster does after the lead starts, the run keeps its placement.
        anchor = new BodyPose(new Vector2(-8f, 0f), -2f);
        for (var i = 0; i < 30; i++) run.Step();
        Assert.Equal(locked, run.Zone);
        Assert.NotEqual(PlacedZone.At(shape, anchor), run.Zone);
        Assert.Equal(PlacedZone.At(shape, new BodyPose(new Vector2(3f, 4f), 1.2f)), run.Zone);
    }
}
