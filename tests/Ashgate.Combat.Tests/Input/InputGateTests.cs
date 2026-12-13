using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Input;

namespace Ashgate.Combat.Tests.Input;

public class InputGateTests
{
    [Fact]
    public void Starts_released_with_the_cursor_free_for_gameplay()
    {
        var gate = new InputGate();

        Assert.False(gate.IsHeld);
        Assert.False(gate.UiWantsCursor);
        Assert.Equal(0, gate.OwnerCount);
    }

    public static TheoryData<int[], int[]> Orders()
    {
        var data = new TheoryData<int[], int[]>();
        var all = Permutations([0, 1, 2]).ToList();
        foreach (var open in all)
            foreach (var close in all)
                data.Add(open, close);
        return data;
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public void Owners_open_and_close_in_any_order_and_only_the_last_close_releases(int[] openOrder, int[] closeOrder)
    {
        var gate = new InputGate();
        var owners = new[] { new object(), new object(), new object() };

        for (var i = 0; i < openOrder.Length; i++)
        {
            var took = gate.Open(owners[openOrder[i]]);
            Assert.Equal(i == 0, took);
            Assert.True(gate.IsHeld);
            Assert.True(gate.UiWantsCursor);
        }

        for (var i = 0; i < closeOrder.Length; i++)
        {
            var last = i == closeOrder.Length - 1;
            var released = gate.Close(owners[closeOrder[i]]);
            Assert.Equal(last, released);
            Assert.Equal(!last, gate.IsHeld);
            Assert.Equal(!last, gate.UiWantsCursor);
            Assert.False(gate.IsOpenBy(owners[closeOrder[i]]));
        }
    }

    [Fact]
    public void Closing_and_reopening_while_another_owner_is_open_keeps_the_gate_held()
    {
        var gate = new InputGate();
        object console = new(), menu = new();
        gate.Open(console);
        gate.Open(menu);

        Assert.False(gate.Close(menu));
        Assert.True(gate.UiWantsCursor);
        Assert.False(gate.Open(menu));
        Assert.False(gate.Close(console));
        Assert.True(gate.IsHeld);
        Assert.True(gate.Close(menu));
        Assert.False(gate.UiWantsCursor);
    }

    [Fact]
    public void Opening_the_same_owner_twice_counts_once()
    {
        var gate = new InputGate();
        var menu = new object();

        Assert.True(gate.Open(menu));
        Assert.False(gate.Open(menu));
        Assert.Equal(1, gate.OwnerCount);
        Assert.True(gate.Close(menu));
        Assert.False(gate.IsHeld);
    }

    [Fact]
    public void Closing_an_owner_that_is_not_open_changes_nothing()
    {
        var gate = new InputGate();
        object open = new(), stranger = new();

        Assert.False(gate.Close(stranger));
        Assert.False(gate.IsHeld);

        gate.Open(open);
        Assert.False(gate.Close(stranger));
        Assert.True(gate.IsHeld);
        Assert.True(gate.IsOpenBy(open));
    }

    [Fact]
    public void Owners_are_compared_by_identity()
    {
        var gate = new InputGate();
        var a = new EqualOwner();
        var b = new EqualOwner();

        gate.Open(a);
        gate.Open(b);
        Assert.Equal(2, gate.OwnerCount);
        Assert.False(gate.Close(a));
        Assert.True(gate.IsHeld);
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public void The_top_is_the_most_recently_opened_owner_still_open(int[] openOrder, int[] closeOrder)
    {
        var gate = new InputGate();
        var owners = new[] { new object(), new object(), new object() };
        var model = new List<object>();

        Assert.Null(gate.Top);
        foreach (var i in openOrder)
        {
            gate.Open(owners[i]);
            model.Add(owners[i]);
            Assert.Same(owners[i], gate.Top);
            Assert.True(gate.IsTop(owners[i]));
            Assert.Equal(model, gate.Owners);
        }
        foreach (var i in closeOrder)
        {
            gate.Close(owners[i]);
            model.Remove(owners[i]);
            Assert.Equal(model, gate.Owners);
            Assert.Same(model.LastOrDefault(), gate.Top);
            Assert.False(gate.IsTop(owners[i]));
        }
    }

    [Fact]
    public void Reopening_an_open_owner_keeps_its_place_under_newer_ones()
    {
        var gate = new InputGate();
        object console = new(), menu = new();
        gate.Open(console);
        gate.Open(menu);

        Assert.False(gate.Open(console));
        Assert.Same(menu, gate.Top);
        Assert.Equal([console, menu], gate.Owners);
    }

    [Fact]
    public void Closing_the_top_hands_it_to_the_one_opened_before()
    {
        var gate = new InputGate();
        object a = new(), b = new(), c = new();
        gate.Open(a);
        gate.Open(b);
        gate.Open(c);

        gate.Close(b);
        Assert.Same(c, gate.Top);
        gate.Close(c);
        Assert.Same(a, gate.Top);
        gate.Open(b);
        Assert.Same(b, gate.Top);
    }

    [Fact]
    public void An_owner_opened_below_holds_the_gate_without_taking_the_top()
    {
        var gate = new InputGate();
        object menu = new(), revive = new();
        gate.Open(menu);

        Assert.False(gate.OpenBelow(revive));
        Assert.Same(menu, gate.Top);
        Assert.Equal([revive, menu], gate.Owners);
        gate.Close(menu);
        Assert.True(gate.IsHeld);
        Assert.Same(revive, gate.Top);
    }

    [Fact]
    public void Opening_below_an_empty_gate_takes_it_and_reopening_keeps_its_place()
    {
        var gate = new InputGate();
        object revive = new(), menu = new();

        Assert.True(gate.OpenBelow(revive));
        Assert.Same(revive, gate.Top);
        gate.Open(menu);
        Assert.False(gate.OpenBelow(menu));
        Assert.Equal([revive, menu], gate.Owners);
        Assert.Throws<ArgumentNullException>(() => gate.OpenBelow(null!));
    }

    [Fact]
    public void A_null_owner_is_refused()
    {
        var gate = new InputGate();

        Assert.Throws<ArgumentNullException>(() => gate.Open(null!));
        Assert.Throws<ArgumentNullException>(() => gate.Close(null!));
        Assert.Throws<ArgumentNullException>(() => gate.IsTop(null!));
        Assert.Equal(0, gate.OwnerCount);
    }

    private sealed class EqualOwner
    {
        public override bool Equals(object? obj) => obj is EqualOwner;
        public override int GetHashCode() => 1;
    }

    private static IEnumerable<int[]> Permutations(int[] items)
    {
        if (items.Length <= 1)
        {
            yield return items;
            yield break;
        }
        for (var i = 0; i < items.Length; i++)
        {
            var rest = items.Where((_, j) => j != i).ToArray();
            foreach (var tail in Permutations(rest))
                yield return [items[i], .. tail];
        }
    }
}
