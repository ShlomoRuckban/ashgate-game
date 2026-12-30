using Ashgate.Online.Loot;
using Ashgate.Online.Protocol;
using static Ashgate.Online.Tests.Loot.LootWorld;

namespace Ashgate.Online.Tests.Loot;

/// <summary>Pick-up presses waiting to settle: one claim per player per view tick, the settle rule, voiding (plan assumption 16).</summary>
public class PickupClaimsTests
{
    private const long Hold = 6;

    [Fact]
    public void One_claim_per_player_per_view_tick_keeps_the_earliest_own_tick_and_of_equal_ticks_the_first_to_arrive()
    {
        var claims = new PickupClaims();
        var first = Press(A, 0, view: 5, own: 10);
        var later = Press(A, 0, view: 5, own: 12);
        var earlier = Press(A, 0, view: 5, own: 8);
        var equal = Press(A, 1, view: 5, own: 8);

        Assert.Equal(new PressAnswer(PressTaken.Added), claims.Add(first));
        Assert.Equal(new PressAnswer(PressTaken.Duplicate), claims.Add(later));
        Assert.Equal(new PressAnswer(PressTaken.Replaced, first), claims.Add(earlier));
        Assert.Equal(new PressAnswer(PressTaken.Duplicate), claims.Add(equal));

        var due = Assert.Single(claims.Due(serverTick: 100, Hold));
        Assert.Equal(5, due.Tick);
        Assert.Same(earlier, Assert.Single(due.Presses));
        Assert.Equal(0, claims.Waiting);
    }

    [Fact]
    public void Presses_of_two_players_on_one_view_tick_settle_together_in_arrival_order_and_other_ticks_apart()
    {
        var claims = new PickupClaims();
        var b = Press(B, 0, view: 5);
        var a = Press(A, 0, view: 5);
        var a6 = Press(A, 0, view: 6, own: 11);
        claims.Add(b);
        claims.Add(a);
        claims.Add(a6);

        var due = claims.Due(serverTick: 100, Hold);

        Assert.Equal([5L, 6L], due.Select(d => d.Tick));
        Assert.Equal([b, a], due[0].Presses);
        Assert.Equal([a6], due[1].Presses);
    }

    [Fact]
    public void A_tick_settles_once_every_member_reported_a_view_tick_past_it()
    {
        var claims = new PickupClaims();
        claims.Enter(A);
        claims.Enter(B);
        claims.Add(Press(A, 0, view: 5));

        Assert.Empty(claims.Due(serverTick: 6, Hold));
        claims.Report(A, 6);
        Assert.Empty(claims.Due(serverTick: 7, Hold));
        claims.Report(B, 5);
        Assert.Empty(claims.Due(serverTick: 7, Hold));
        claims.Report(B, 6);
        Assert.Equal(5, Assert.Single(claims.Due(serverTick: 7, Hold)).Tick);
    }

    [Fact]
    public void A_tick_settles_when_the_hold_runs_out_even_if_a_member_never_reported_past_it()
    {
        var claims = new PickupClaims();
        claims.Enter(A);
        claims.Enter(B);
        claims.Report(A, 50);
        claims.Add(Press(A, 0, view: 5));

        Assert.False(claims.Settles(5, serverTick: 5 + Hold - 1, Hold));
        Assert.Empty(claims.Due(serverTick: 5 + Hold - 1, Hold));
        Assert.True(claims.Settles(5, serverTick: 5 + Hold, Hold));
        Assert.Single(claims.Due(serverTick: 5 + Hold, Hold));
    }

    [Fact]
    public void A_lower_report_than_one_before_holds_nothing_back_and_a_non_member_report_is_ignored()
    {
        var claims = new PickupClaims();
        claims.Enter(A);
        claims.Report(A, 9);
        claims.Report(A, 3);
        claims.Report(C, 1);
        claims.Add(Press(A, 0, view: 5));

        Assert.Single(claims.Due(serverTick: 6, Hold));
        Assert.Equal([A], claims.Members);
    }

    [Fact]
    public void Ticks_settle_oldest_first_and_a_later_tick_never_before_an_earlier_one()
    {
        var claims = new PickupClaims();
        claims.Enter(A);
        claims.Report(A, 7);
        claims.Add(Press(A, 0, view: 6));
        claims.Add(Press(A, 0, view: 8, own: 11));

        Assert.Equal(6, Assert.Single(claims.Due(serverTick: 9, Hold)).Tick);
        Assert.Equal(1, claims.Waiting);
    }

    [Fact]
    public void A_press_on_a_tick_already_settled_for_that_player_is_a_duplicate_and_on_an_older_tick_late()
    {
        var claims = new PickupClaims();
        claims.Add(Press(A, 0, view: 5));
        Assert.Single(claims.Due(serverTick: 100, Hold));

        Assert.Equal(PressTaken.Duplicate, claims.Add(Press(A, 0, view: 5, own: 4)).Taken);
        Assert.Equal(PressTaken.Late, claims.Add(Press(A, 0, view: 4)).Taken);
        Assert.Equal(PickupVerdict.Duplicate, PickupSettle.Refused(PressTaken.Duplicate));
        Assert.Equal(PickupVerdict.Late, PickupSettle.Refused(PressTaken.Late));
        Assert.Null(PickupSettle.Refused(PressTaken.Added));
    }

    [Fact]
    public void A_press_pushed_out_by_an_earlier_own_tick_is_answered_at_once_as_a_duplicate_and_the_new_one_waits()
    {
        var claims = new PickupClaims();
        var first = Press(A, 0, view: 5, own: 10, sent: 40);
        var earlier = Press(A, 0, view: 5, own: 8, sent: 38);
        Assert.Empty(PickupSettle.AnswerNow(first, claims.Add(first)));

        var answer = Assert.Single(PickupSettle.AnswerNow(earlier, claims.Add(earlier)));

        Assert.Equal(new PickUpResultMessage(40, PickupVerdict.Duplicate, 0, 0), answer.ToMessage());
        var refused = Press(A, 0, view: 5, own: 9, sent: 39);
        Assert.Equal(new PickUpResultMessage(39, PickupVerdict.Duplicate, 0, 0),
            Assert.Single(PickupSettle.AnswerNow(refused, claims.Add(refused))).ToMessage());
        Assert.Same(earlier, Assert.Single(Assert.Single(claims.Due(serverTick: 100, Hold)).Presses));
    }

    [Fact]
    public void Another_players_press_for_a_tick_that_settled_early_settles_at_the_next_due_on_its_own()
    {
        var claims = new PickupClaims();
        claims.Enter(A);
        claims.Enter(B);
        claims.Report(A, 6);
        claims.Report(B, 6);
        claims.Add(Press(A, 0, view: 5));
        Assert.Single(claims.Due(serverTick: 7, Hold));

        var late = Press(B, 0, view: 5);
        Assert.Equal(PressTaken.Added, claims.Add(late).Taken);
        Assert.Equal([late], Assert.Single(claims.Due(serverTick: 7, Hold)).Presses);
    }

    [Fact]
    public void Removing_a_player_voids_its_unsettled_presses_only_and_it_no_longer_holds_ticks_back()
    {
        var claims = new PickupClaims();
        claims.Enter(A);
        claims.Enter(B);
        claims.Report(A, 9);
        var mine = Press(B, 0, view: 5);
        var other = Press(A, 0, view: 5);
        claims.Add(mine);
        claims.Add(other);

        Assert.Equal([mine], claims.Remove(B));
        Assert.Equal([other], Assert.Single(claims.Due(serverTick: 6, Hold)).Presses);
        Assert.Equal([A], claims.Members);
        Assert.Equal([PickupVerdict.Voided], PickupSettle.Voided([mine]).Select(o => o.Verdict));
    }

    [Fact]
    public void Voiding_keeps_the_player_a_member()
    {
        var claims = new PickupClaims();
        claims.Enter(A);
        claims.Add(Press(A, 0, view: 5));

        Assert.Single(claims.Void(A));
        Assert.Equal(0, claims.Waiting);
        Assert.Equal([A], claims.Members);
        claims.Add(Press(A, 0, view: 6));
        Assert.Empty(claims.Due(serverTick: 7, Hold));
    }

    [Fact]
    public void A_player_with_too_many_presses_waiting_is_refused_and_the_rest_keep_waiting()
    {
        var claims = new PickupClaims();
        for (var i = 0; i < PickupClaims.MaxPendingPerPlayer; i++)
            Assert.Equal(PressTaken.Added, claims.Add(Press(A, 0, view: i, own: i)).Taken);

        Assert.Equal(PressTaken.TooMany, claims.Add(Press(A, 0, view: 999, own: 999)).Taken);
        Assert.Equal(PressTaken.Added, claims.Add(Press(B, 0, view: 999)).Taken);
        Assert.Equal(PickupClaims.MaxPendingPerPlayer + 1, claims.Waiting);
    }
}
