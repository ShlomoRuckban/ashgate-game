using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

/// <summary>The hop between the town and a dungeon: connect, join once, enter; what is tried again, and what goes back to town or fails.</summary>
public class TravelTests
{
    private const double Frame = 1 / 60.0;
    private static readonly Guid Hero = Guid.NewGuid();
    private static readonly JoinResultMessage Joined = new(JoinRefusal.None, 7, Hero, "Ana");

    private static TravelView Connecting => new(TravelLink.Connecting);
    private static TravelView Welcomed => new(TravelLink.Connected);
    private static TravelView Answered => new(TravelLink.Connected, Joined, StateIn: true);
    private static TravelView Refused(JoinRefusal refusal) => new(TravelLink.Connected, JoinResultMessage.Refused(refusal));
    private static TravelView Ended(JoinEnd end, DisconnectReason goodbye = DisconnectReason.Unknown) => new(TravelLink.Ended, End: end, Goodbye: goodbye, Text: "why");

    private static TravelActionKind Kind(Travel t, TravelView view, double delta = Frame) => t.Step(delta, view).Kind;

    /// <summary>Connected, the join sent: the next step reads the answer.</summary>
    private static Travel JoinOut(TravelLeg leg, int budgetMs = 60_000)
    {
        var t = new Travel(leg, budgetMs);
        Assert.Equal(TravelActionKind.Connect, Kind(t, Connecting));
        Assert.Equal(TravelActionKind.Wait, Kind(t, Connecting));
        Assert.Equal(TravelActionKind.SendJoin, Kind(t, Welcomed));
        Assert.True(t.JoinSent);
        return t;
    }

    [Theory]
    [InlineData(TravelLeg.ToDungeon)]
    [InlineData(TravelLeg.ToTown)]
    public void It_connects_joins_once_and_enters_when_the_join_and_the_state_are_in(TravelLeg leg)
    {
        var t = JoinOut(leg);
        Assert.Equal(TravelActionKind.Wait, Kind(t, Welcomed));
        Assert.Equal(TravelActionKind.Wait, Kind(t, Welcomed with { Join = Joined }));
        Assert.Equal(TravelActionKind.Enter, Kind(t, Answered));
        Assert.True(t.Over);
        Assert.Equal(TravelActionKind.Wait, Kind(t, Answered));
    }

    [Fact]
    public void To_the_town_a_character_still_held_by_the_dungeon_is_tried_again_after_the_delay()
    {
        var t = JoinOut(TravelLeg.ToTown);
        var retry = t.Step(Frame, Refused(JoinRefusal.InDungeon));
        Assert.Equal(TravelActionKind.Retry, retry.Kind);
        Assert.Equal(ConnectionText.JoinRefused(JoinRefusal.InDungeon), retry.Text);
        Assert.Equal(2, t.Attempt);
        Assert.Equal(TravelActionKind.Wait, Kind(t, Ended(JoinEnd.Lost), JoinRetry.DelayAfter(1) / 2));
        Assert.Equal(TravelActionKind.Connect, Kind(t, Ended(JoinEnd.Lost), JoinRetry.DelayAfter(1)));
        Assert.False(t.JoinSent);
        Assert.Equal(TravelActionKind.SendJoin, Kind(t, Welcomed));
        Assert.Equal(TravelActionKind.Enter, Kind(t, Answered));
    }

    [Fact]
    public void To_the_town_a_refusal_that_says_something_about_the_character_fails()
    {
        var t = JoinOut(TravelLeg.ToTown);
        var fail = t.Step(Frame, Refused(JoinRefusal.CharacterGone));
        Assert.Equal((TravelActionKind.Fail, ConnectionText.JoinRefused(JoinRefusal.CharacterGone)), (fail.Kind, fail.Text));
    }

    [Fact]
    public void To_the_town_the_attempts_stop_at_the_retry_rules_maximum()
    {
        var t = JoinOut(TravelLeg.ToTown);
        for (var attempt = 1; attempt < JoinRetry.MaxAttempts; attempt++)
        {
            Assert.Equal(TravelActionKind.Retry, Kind(t, Ended(JoinEnd.CouldNotConnect)));
            Assert.Equal(TravelActionKind.Connect, Kind(t, Ended(JoinEnd.CouldNotConnect), 10));
        }
        Assert.Equal(TravelActionKind.Fail, Kind(t, Ended(JoinEnd.CouldNotConnect)));
    }

    [Fact]
    public void To_a_dungeon_a_character_given_back_turns_into_a_travel_to_the_town()
    {
        var refused = JoinOut(TravelLeg.ToDungeon);
        var back = refused.Step(Frame, Refused(JoinRefusal.BackToTown));
        Assert.Equal((TravelActionKind.BackToTown, ConnectionText.JoinRefused(JoinRefusal.BackToTown)), (back.Kind, back.Text));

        var sent = JoinOut(TravelLeg.ToDungeon);
        Assert.Equal(TravelActionKind.BackToTown, Kind(sent, Ended(JoinEnd.Goodbye, DisconnectReason.ReturnedToTown)));
    }

    [Theory]
    [InlineData(JoinRefusal.BadToken)]
    [InlineData(JoinRefusal.CharacterUnavailable)]
    [InlineData(JoinRefusal.ServerStopping)]
    public void To_a_dungeon_a_join_refused_after_the_token_was_used_is_never_tried_again(JoinRefusal refusal)
    {
        var t = JoinOut(TravelLeg.ToDungeon);
        Assert.Equal(TravelActionKind.Fail, Kind(t, Refused(refusal)));
    }

    [Fact]
    public void To_a_dungeon_an_end_before_the_join_went_out_is_tried_again_and_one_after_it_is_not()
    {
        var before = new Travel(TravelLeg.ToDungeon, 60_000);
        Assert.Equal(TravelActionKind.Connect, Kind(before, Connecting));
        Assert.Equal(TravelActionKind.Retry, Kind(before, Ended(JoinEnd.CouldNotConnect)));

        var after = JoinOut(TravelLeg.ToDungeon);
        Assert.Equal(TravelActionKind.Fail, Kind(after, Ended(JoinEnd.Goodbye, DisconnectReason.ServerShutdown)));
    }

    [Theory]
    [InlineData(JoinEnd.Lost)]
    [InlineData(JoinEnd.JoinTimedOut)]
    public void To_a_dungeon_lost_or_silent_after_the_join_went_out_turns_into_a_travel_to_the_town(JoinEnd end)
    {
        var t = JoinOut(TravelLeg.ToDungeon);
        var back = t.Step(Frame, Ended(end));
        Assert.Equal((TravelActionKind.BackToTown, "why"), (back.Kind, back.Text));
        Assert.True(t.Over);

        var answered = JoinOut(TravelLeg.ToDungeon);
        Assert.Equal(TravelActionKind.Wait, Kind(answered, Welcomed with { Join = Joined }));
        Assert.Equal(TravelActionKind.BackToTown, Kind(answered, Ended(end)));
    }

    [Fact]
    public void To_a_dungeon_a_join_with_no_answer_at_the_end_of_the_budget_goes_back_to_town_and_one_before_the_join_fails()
    {
        var silent = JoinOut(TravelLeg.ToDungeon, budgetMs: 1000);
        var back = silent.Step(2, Welcomed);
        Assert.Equal((TravelActionKind.BackToTown, ConnectionText.GaveUp(ConnectionText.JoinNoAnswer, 1)), (back.Kind, back.Text));

        var refused = JoinOut(TravelLeg.ToDungeon, budgetMs: 1000);
        Assert.Equal(TravelActionKind.Fail, Kind(refused, Refused(JoinRefusal.BadToken), 2));

        var before = new Travel(TravelLeg.ToDungeon, 1000);
        Assert.Equal(TravelActionKind.Connect, Kind(before, Connecting));
        Assert.Equal(TravelActionKind.Fail, Kind(before, Connecting, 2));

        var toTown = JoinOut(TravelLeg.ToTown, budgetMs: 1000);
        Assert.Equal(TravelActionKind.Fail, Kind(toTown, Welcomed, 2));
    }

    [Fact]
    public void A_dungeon_that_cant_be_reached_is_named_with_its_address_and_port_in_the_retries_and_the_failure()
    {
        const string text = "Could not reach the dungeon at 203.0.113.5:7810. The server's host may need to open the dungeon ports.";
        Assert.Equal(text, ConnectionText.CouldNotReachDungeon("203.0.113.5", 7810));

        var t = new Travel(TravelLeg.ToDungeon, 60_000, "203.0.113.5", 7810);
        Assert.Equal(TravelActionKind.Connect, Kind(t, Connecting));
        for (var attempt = 1; attempt < JoinRetry.MaxAttempts; attempt++)
        {
            var retry = t.Step(Frame, Ended(JoinEnd.CouldNotConnect));
            Assert.Equal((TravelActionKind.Retry, text), (retry.Kind, retry.Text));
            Assert.Equal(TravelActionKind.Connect, Kind(t, Ended(JoinEnd.CouldNotConnect), 10));
        }
        var fail = t.Step(Frame, Ended(JoinEnd.CouldNotConnect));
        Assert.Equal((TravelActionKind.Fail, text), (fail.Kind, fail.Text));

        var slow = new Travel(TravelLeg.ToDungeon, 1000, "203.0.113.5", 7810);
        Assert.Equal(TravelActionKind.Connect, Kind(slow, Connecting));
        Assert.Equal(TravelActionKind.Retry, Kind(slow, Ended(JoinEnd.CouldNotConnect)));
        var gaveUp = slow.Step(2, Connecting);
        Assert.Equal((TravelActionKind.Fail, ConnectionText.GaveUp(text, 1)), (gaveUp.Kind, gaveUp.Text));
    }

    [Fact]
    public void To_the_town_an_unreachable_server_keeps_the_connections_own_text()
    {
        var t = new Travel(TravelLeg.ToTown, 60_000, "203.0.113.5", 7800);
        Assert.Equal(TravelActionKind.Connect, Kind(t, Connecting));
        Assert.Equal("why", t.Step(Frame, Ended(JoinEnd.CouldNotConnect)).Text);
    }

    [Fact]
    public void To_a_dungeon_one_not_taking_joins_yet_is_tried_again_since_it_read_no_token()
    {
        var t = JoinOut(TravelLeg.ToDungeon);
        Assert.Equal(TravelActionKind.Retry, Kind(t, Refused(JoinRefusal.ServerStarting)));
    }

    [Fact]
    public void A_dungeon_closing_because_the_town_stops_fails_the_travel_instead_of_going_back_to_town()
    {
        var t = JoinOut(TravelLeg.ToDungeon);
        var fail = t.Step(Frame, Ended(JoinEnd.Goodbye, DisconnectReason.ServerShutdown));
        Assert.Equal((TravelActionKind.Fail, "why"), (fail.Kind, fail.Text));
    }

    [Fact]
    public void Past_its_budget_it_fails_with_the_last_reason_unless_everything_is_in_on_that_frame()
    {
        var late = JoinOut(TravelLeg.ToTown, budgetMs: 1000);
        var fail = late.Step(2, Welcomed);
        Assert.Equal(TravelActionKind.Fail, fail.Kind);
        Assert.Equal(ConnectionText.GaveUp(ConnectionText.JoinNoAnswer, 1), fail.Text);

        var justInTime = JoinOut(TravelLeg.ToTown, budgetMs: 1000);
        Assert.Equal(TravelActionKind.Enter, Kind(justInTime, Answered, 2));
    }

    [Fact]
    public void To_the_town_a_join_routed_to_the_dungeon_still_holding_the_character_turns_into_a_travel_there()
    {
        var handoff = new DungeonHandoffMessage("", 24651, new string('q', 43));
        var t = JoinOut(TravelLeg.ToTown);

        var there = t.Step(Frame, Welcomed with { Handoff = handoff });

        Assert.Equal((TravelActionKind.ToDungeon, handoff), (there.Kind, there.Handoff));
        Assert.True(t.Over);
        Assert.Equal(TravelActionKind.Wait, Kind(t, Welcomed with { Handoff = handoff }));
    }

    [Fact]
    public void To_a_dungeon_a_handoff_on_the_connection_changes_nothing()
    {
        var t = JoinOut(TravelLeg.ToDungeon);
        Assert.Equal(TravelActionKind.Wait, Kind(t, Welcomed with { Handoff = new DungeonHandoffMessage("", 24651, new string('q', 43)) }));
        Assert.False(t.Over);
    }
}
