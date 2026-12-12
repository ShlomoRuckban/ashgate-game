using Ashgate.Combat.Timing;

namespace Ashgate.Combat.Tests.Timing;

/// <summary>The cap on freezes from received hits (<see cref="HitStop.StartReceived"/>).</summary>
public class FreezeBudgetTests
{
    private static HitStop Stop(int frozen = 20, int window = 60) => new() { Budget = new FreezeBudget { FrozenTicks = frozen, WindowTicks = window } };

    [Fact]
    public void Hits_past_the_budget_freeze_for_exactly_the_budgets_ticks()
    {
        var stop = Stop();
        Assert.Equal(10, stop.StartReceived(0, 10));   // 1-10
        Assert.Equal(5, stop.StartReceived(5, 10));    // overlaps: only 11-15 are new
        Assert.Equal(5, stop.StartReceived(16, 10));   // 17-21, then the budget is used up
        Assert.True(stop.Holds(21));
        Assert.False(stop.Holds(22));
        Assert.Equal(0, stop.StartReceived(30, 10));
        Assert.False(stop.Holds(31));
        Assert.Equal(20, stop.ReceivedFrozenBetween(0, 59));
    }

    [Fact]
    public void Outside_the_window_the_budget_is_full_again()
    {
        var stop = Stop();
        stop.StartReceived(0, 20);                     // 1-20
        Assert.Equal(0, stop.StartReceived(40, 10));
        // A full window after the last frozen tick (20), everything has aged out.
        Assert.Equal(20, stop.StartReceived(80, 25));
        Assert.True(stop.Holds(100));
        Assert.False(stop.Holds(101));
    }

    [Fact]
    public void The_window_slides_so_ticks_come_back_as_old_ones_age_out()
    {
        var stop = Stop();
        stop.StartReceived(0, 20);                     // 1-20
        // On tick 61 the window 2-61 holds 19 old ticks, on 62 the window 3-62 holds 18, and so on.
        Assert.Equal(10, stop.StartReceived(60, 10));  // 61-70
        Assert.Equal(20, stop.ReceivedFrozenBetween(11, 70));
    }

    [Fact]
    public void Dealt_freezes_are_not_capped_and_do_not_use_the_budget()
    {
        var stop = Stop();
        stop.Start(0, 30);
        Assert.True(stop.Holds(30));
        Assert.Equal(20, stop.StartReceived(40, 20));
        // A dealt hit keeps freezing past the used-up budget.
        stop.Start(70, 10);
        Assert.True(stop.Holds(80));
        Assert.Equal(0, stop.StartReceived(80, 10));
        Assert.False(stop.Holds(81));
    }

    [Fact]
    public void Received_ticks_a_dealt_freeze_already_covers_do_not_count()
    {
        var stop = Stop();
        stop.Start(0, 10);                             // dealt: 1-10
        Assert.Equal(20, stop.StartReceived(0, 30));   // 1-10 are dealt, 11-30 use the budget
        Assert.Equal(0, stop.ReceivedFrozenBetween(1, 10));
        Assert.Equal(20, stop.ReceivedFrozenBetween(11, 30));
        Assert.True(stop.Holds(30));
        Assert.False(stop.Holds(31));

        // A received freeze wholly inside a dealt one uses nothing.
        var inside = Stop();
        inside.Start(100, 30);
        Assert.Equal(0, inside.StartReceived(100, 10));
        Assert.Equal(20, inside.StartReceived(131, 20));
    }

    [Fact]
    public void A_pack_never_freezes_more_than_the_budget_in_any_window()
    {
        // Three attackers taking turns: a 10-tick hit-stop every 4 world ticks, read tick by tick as the game would.
        var stop = Stop();
        var frozen = new bool[600];
        for (long tick = 0; tick < frozen.Length; tick++)
        {
            frozen[tick] = stop.Holds(tick);
            if (tick % 4 == 0) stop.StartReceived(tick, 10);
        }

        var most = 0;
        for (var first = 0; first + 60 <= frozen.Length; first++) most = Math.Max(most, frozen.Skip(first).Take(60).Count(f => f));
        Assert.Equal(20, most);
    }

    [Fact]
    public void Clear_forgets_the_budgets_history()
    {
        var stop = Stop();
        stop.StartReceived(0, 20);
        stop.Clear();
        Assert.False(stop.Holds(5));
        Assert.Equal(10, stop.StartReceived(5, 10));
    }

    [Fact]
    public void Zero_frozen_ticks_means_received_hits_never_freeze()
    {
        var stop = Stop(frozen: 0);
        Assert.Equal(0, stop.StartReceived(0, 10));
        Assert.False(stop.Holds(1));
    }

    [Fact]
    public void Sanitized_replaces_bad_values()
    {
        var bad = new FreezeBudget { FrozenTicks = -1, WindowTicks = 0 }.Sanitized(out var problems);
        Assert.Equal(new FreezeBudget(), bad);
        Assert.Equal(2, problems.Count);

        var tooMany = new FreezeBudget { FrozenTicks = 50, WindowTicks = 30 }.Sanitized(out problems);
        Assert.Equal(30, tooMany.WindowTicks);
        Assert.Equal(24, tooMany.FrozenTicks);
        Assert.Single(problems);

        Assert.Equal(new FreezeBudget(), new FreezeBudget().Sanitized(out problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void The_budget_setter_sanitizes()
    {
        var stop = new HitStop { Budget = new FreezeBudget { FrozenTicks = -5 } };
        Assert.Equal(new FreezeBudget().FrozenTicks, stop.Budget.FrozenTicks);
    }
}
