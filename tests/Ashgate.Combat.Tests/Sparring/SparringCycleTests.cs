using Ashgate.Combat.Sparring;

namespace Ashgate.Combat.Tests.Sparring;

public class SparringCycleTests
{
    private static SparringTuning Tuning(int minLead = SparringTuning.MinLeadTicksFloor, int rest = 10, params SparringSwing[] swings) =>
        new SparringTuning
        {
            MinLeadTicks = minLead,
            RestTicks = rest,
            Swings = swings.Length > 0 ? swings : [new(WarningColour.Red, 30, 4, 8), new(WarningColour.Orange, 40, 5, 8)],
        }.Sanitized(out _);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(23)]
    public void A_minimum_below_the_floor_is_raised_to_it_with_a_warning(int minLead)
    {
        var t = new SparringTuning { MinLeadTicks = minLead }.Sanitized(out var problems);
        Assert.Equal(SparringTuning.MinLeadTicksFloor, t.MinLeadTicks);
        Assert.Contains(problems, p => p.Contains(nameof(SparringTuning.MinLeadTicks)));
    }

    [Fact]
    public void The_floor_is_point_four_seconds_at_sixty_ticks_per_second()
    {
        Assert.Equal(24, SparringTuning.MinLeadTicksFloor);
    }

    [Theory]
    [InlineData(24, 24)]
    [InlineData(30, 30)]
    [InlineData(40, 30)]
    public void A_minimum_at_or_above_the_floor_is_kept(int minLead, int lead)
    {
        var t = new SparringTuning { MinLeadTicks = minLead, Swings = [new(WarningColour.Red, Math.Max(lead, minLead), 4, 8)] }
            .Sanitized(out var problems);
        Assert.Equal(minLead, t.MinLeadTicks);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(30, 0, 30)]
    [InlineData(30, 29, 30)]
    [InlineData(30, 30, 30)]
    [InlineData(30, 31, 31)]
    [InlineData(10, 5, 24)]
    [InlineData(10, 20, 24)]
    public void A_swing_lead_below_the_minimum_is_raised_to_it(int minLead, int lead, int expected)
    {
        var t = new SparringTuning { MinLeadTicks = minLead, Swings = [new(WarningColour.Orange, lead, 4, 8)] }
            .Sanitized(out var problems);
        Assert.Equal(expected, t.Swings[0].LeadTicks);
        Assert.Equal(lead < expected, problems.Any(p => p.Contains("lead")));
    }

    [Fact]
    public void Bad_counts_and_an_empty_pattern_fall_back()
    {
        var t = new SparringTuning { RestTicks = -1, Swings = [new(WarningColour.Red, 30, 0, -3)] }.Sanitized(out var problems);
        Assert.Equal(0, t.RestTicks);
        Assert.Equal(1, t.Swings[0].ActiveTicks);
        Assert.Equal(0, t.Swings[0].RecoveryTicks);
        Assert.Equal(3, problems.Count);

        var empty = new SparringTuning { Swings = [] }.Sanitized(out problems);
        Assert.Equal(new SparringTuning().Swings, empty.Swings);
        Assert.Single(problems);
    }

    [Fact]
    public void Only_orange_swings_break_guards()
    {
        Assert.True(new SparringSwing(WarningColour.Orange, 30, 4, 8).GuardBreak);
        Assert.False(new SparringSwing(WarningColour.Red, 30, 4, 8).GuardBreak);
    }

    [Fact]
    public void Each_marker_shows_exactly_its_lead_before_the_active_frames_and_stays_up_through_them()
    {
        var c = new SparringCycle(Tuning());
        var shownAt = -1;
        var activations = new List<(int Tick, int Shown, WarningColour Colour)>();
        for (var tick = 1; tick <= 400; tick++)
        {
            var wasShown = c.MarkerShown;
            var activated = c.Step();
            if (c.MarkerShown && !wasShown) shownAt = tick;
            if (activated) activations.Add((tick, shownAt, c.Swing.Colour));
            if (c.Phase == SparringPhase.Active) Assert.True(c.MarkerShown);
        }
        Assert.True(activations.Count >= 4);
        foreach (var (tick, shown, colour) in activations)
            Assert.Equal(colour == WarningColour.Red ? 30 : 40, tick - shown);
        Assert.Equal([WarningColour.Red, WarningColour.Orange, WarningColour.Red, WarningColour.Orange],
            activations.Take(4).Select(a => a.Colour));
    }

    [Fact]
    public void The_active_phase_lasts_the_swing_active_ticks_then_the_marker_goes()
    {
        var c = new SparringCycle(Tuning());
        while (!c.Step()) { }
        for (var i = 1; i < 4; i++)
        {
            c.Step();
            Assert.Equal(SparringPhase.Active, c.Phase);
        }
        c.Step();
        Assert.Equal(SparringPhase.Recovery, c.Phase);
        Assert.False(c.MarkerShown);
    }

    [Theory]
    [InlineData(SparringPhase.Rest, 0)]
    [InlineData(SparringPhase.Warning, 0)]
    [InlineData(SparringPhase.Active, 0)]
    [InlineData(SparringPhase.Recovery, 1)]
    public void Restarting_rests_fully_before_the_unfinished_swing_and_gives_it_its_full_lead(SparringPhase phase, int expectedIndex)
    {
        var c = new SparringCycle(Tuning());
        if (phase == SparringPhase.Rest) for (var i = 0; i < 4; i++) c.Step();
        else while (c.Phase != phase) c.Step();
        if (phase == SparringPhase.Warning) for (var i = 0; i < 20; i++) c.Step();

        c.Restart();

        Assert.Equal((SparringPhase.Rest, 10, expectedIndex), (c.Phase, c.PhaseTicksLeft, c.SwingIndex));
        var steps = 0;
        while (!c.MarkerShown) { c.Step(); steps++; }
        Assert.Equal(10, steps);
        var lead = 0;
        while (!c.Step()) lead++;
        Assert.Equal(c.Swing.LeadTicks, lead + 1);
    }

    [Theory]
    [InlineData(SparringPhase.Rest)]
    [InlineData(SparringPhase.Warning)]
    [InlineData(SparringPhase.Active)]
    [InlineData(SparringPhase.Recovery)]
    public void Skipping_drops_the_swing_that_has_not_finished_and_rests_first(SparringPhase phase)
    {
        var c = new SparringCycle(Tuning(swings: [new(WarningColour.Red, 30, 4, 8), new(WarningColour.Orange, 30, 4, 8), new(WarningColour.Red, 30, 4, 8)]));
        // Move into the first swing's phase (the second swing for Rest, so the skipped one is index 1).
        if (phase == SparringPhase.Rest) while (!(c.Phase == SparringPhase.Rest && c.SwingIndex == 1)) c.Step();
        else while (c.Phase != phase) c.Step();
        var skipped = phase == SparringPhase.Rest ? 1 : phase == SparringPhase.Recovery ? 1 : 0;

        c.SkipSwing();

        Assert.Equal(SparringPhase.Rest, c.Phase);
        Assert.Equal(10, c.PhaseTicksLeft);
        Assert.False(c.MarkerShown);
        Assert.Equal((skipped + 1) % 3, c.SwingIndex);
    }
}
