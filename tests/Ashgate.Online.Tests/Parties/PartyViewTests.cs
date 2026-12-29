using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Parties;

/// <summary>The client's party picture: state, waiting invites and the chat lines party messages make.</summary>
public class PartyViewTests
{
    private const long Me = 5, Rook = 3, Vale = 7;

    private static PartyNoticeMessage Notice(PartyEventKind kind, long player, string name, long other = 0, string otherName = "", PartyReason reason = PartyReason.None) =>
        new(kind, reason, player, name, other, otherName);

    [Fact]
    public void The_state_says_the_party_the_leader_and_the_other_members()
    {
        var view = new PartyView { Self = Me };
        Assert.False(view.InParty);

        view.Apply(new PartyStateMessage(2, Me, PartyPhase.Open, 0,
            [new PartyMemberEntry(Me, "Me", MemberPlace.Town, false, false), new PartyMemberEntry(Rook, "Rook", MemberPlace.Town, false, false, 4, 230, 230)]));

        Assert.True(view.InParty);
        Assert.True(view.IsLeader);
        Assert.Equal(["Rook"], view.Others.Select(m => m.Name));

        view.Apply(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []));
        Assert.False(view.InParty);
        Assert.False(view.IsLeader);
    }

    [Fact]
    public void An_invite_waits_until_it_is_declined_ran_out_cancelled_or_answered_by_a_join()
    {
        var view = new PartyView { Self = Me };
        Assert.Equal(PartyText.Invited("Rook"), view.Apply(new PartyInviteMessage(Rook, "Rook", 100)));
        view.Apply(new PartyInviteMessage(Vale, "Vale", 120));
        view.Apply(new PartyInviteMessage(Rook, "Rook", 140));
        Assert.Equal([Vale, Rook], view.Invites.Select(i => i.Inviter));

        Assert.Equal("Rook's invite ran out.", view.Apply(Notice(PartyEventKind.InviteExpired, Me, "Me", Rook, "Rook")));
        Assert.Equal([Vale], view.Invites.Select(i => i.Inviter));

        view.Apply(Notice(PartyEventKind.Joined, Me, "Me", Vale, "Vale"));
        Assert.Empty(view.Invites);

        foreach (var kind in new[] { PartyEventKind.InviteDeclined, PartyEventKind.InviteCancelled })
        {
            view.Apply(new PartyInviteMessage(Rook, "Rook", 200));
            view.Apply(Notice(kind, Me, "Me", Rook, "Rook"));
            Assert.Empty(view.Invites);
        }
    }

    [Fact]
    public void Another_players_invite_notice_leaves_this_players_invites()
    {
        var view = new PartyView { Self = Me };
        view.Apply(new PartyInviteMessage(Rook, "Rook", 100));
        view.Apply(Notice(PartyEventKind.InviteDeclined, Vale, "Vale", Rook, "Rook"));
        Assert.Single(view.Invites);
    }

    [Fact]
    public void An_answer_to_an_invite_the_server_no_longer_holds_closes_it()
    {
        var view = new PartyView { Self = Me };
        view.Apply(new PartyInviteMessage(Rook, "Rook", 100));
        view.Apply(new PartyInviteMessage(Vale, "Vale", 100));
        view.Answering(4, Rook);
        view.Answering(5, Vale);

        Assert.Equal(PartyText.Refusal(PartyRefusal.NoInvite), view.Apply(new PartyCommandResultMessage(4, PartyCommand.Accept, PartyRefusal.NoInvite)));
        Assert.Equal(PartyText.Refusal(PartyRefusal.PartyFull), view.Apply(new PartyCommandResultMessage(5, PartyCommand.Accept, PartyRefusal.PartyFull)));

        // A full party keeps the invite on the server, so it can still be accepted if a slot opens.
        Assert.Equal([Vale], view.Invites.Select(i => i.Inviter));
    }

    [Fact]
    public void Notices_read_from_this_players_side()
    {
        var view = new PartyView { Self = Me };
        Assert.Equal("You invited Rook to your party.", view.Apply(Notice(PartyEventKind.InviteDelivered, Rook, "Rook", Me, "Me")));
        Assert.Equal("Rook declined your invite.", view.Apply(Notice(PartyEventKind.InviteDeclined, Rook, "Rook", Me, "Me")));
        Assert.Equal("You joined Rook's party.", view.Apply(Notice(PartyEventKind.Joined, Me, "Me", Rook, "Rook")));
        Assert.Equal("Vale joined the party.", view.Apply(Notice(PartyEventKind.Joined, Vale, "Vale", Rook, "Rook")));
        Assert.Equal("Rook left the party.", view.Apply(Notice(PartyEventKind.Left, Rook, "Rook", reason: PartyReason.Left)));
        Assert.Equal("Vale was removed from the party.", view.Apply(Notice(PartyEventKind.Left, Vale, "Vale", reason: PartyReason.Removed)));
        Assert.Equal("You were removed from the party.", view.Apply(Notice(PartyEventKind.Left, Me, "Me", reason: PartyReason.Removed)));
        Assert.Equal("You lead the party now.", view.Apply(Notice(PartyEventKind.LeaderChanged, Me, "Me")));
        Assert.Equal("Vale leads the party now.", view.Apply(Notice(PartyEventKind.LeaderChanged, Vale, "Vale")));
        Assert.Null(view.Apply(Notice(PartyEventKind.InviteCancelled, Me, "Me", Rook, "Rook", PartyReason.JoinedParty)));
        Assert.Null(view.Apply(new PartyCommandResultMessage(1, PartyCommand.Leave, PartyRefusal.None)));
    }

    [Fact]
    public void Clear_forgets_the_party_and_the_invites()
    {
        var view = new PartyView { Self = Me };
        view.Apply(new PartyInviteMessage(Rook, "Rook", 100));
        view.Apply(new PartyStateMessage(2, Rook, PartyPhase.Open, 0,
            [new PartyMemberEntry(Rook, "Rook", MemberPlace.Town, false, false), new PartyMemberEntry(Me, "Me", MemberPlace.Town, false, false)]));

        view.Clear();

        Assert.False(view.InParty);
        Assert.Empty(view.Invites);
        Assert.Equal(0, view.Applied);
    }

    private static PartyView InPartyWithInviteAndCheck()
    {
        var view = new PartyView { Self = Me };
        view.Apply(new PartyStateMessage(2, Rook, PartyPhase.ReadyCheck, 9,
            [new PartyMemberEntry(Rook, "Rook", MemberPlace.Town, false, false), new PartyMemberEntry(Me, "Me", MemberPlace.Town, false, false)]));
        view.Apply(new PartyInviteMessage(Vale, "Vale", 100));
        Assert.Equal(StartView.ReadyCheck, view.Start);
        return view;
    }

    [Fact]
    public void A_hop_into_the_dungeon_keeps_the_party_and_forgets_the_invites_and_the_start()
    {
        var view = InPartyWithInviteAndCheck();

        view.Hopped();

        Assert.True(view.InParty);
        Assert.Equal(["Rook"], view.Others.Select(m => m.Name));
        Assert.Empty(view.Invites);
        Assert.Equal((0L, StartView.None), (view.StartId, view.Start));
        Assert.Equal(2, view.Applied);
    }

    [Fact]
    public void A_hop_back_into_town_keeps_the_party_until_the_towns_join_state_replaces_it()
    {
        var view = InPartyWithInviteAndCheck();
        view.Hopped();
        view.Hopped();

        // The chat's party channel follows InParty: it must not drop between the hop and the town's state.
        Assert.True(view.InParty);
        Assert.Empty(view.Invites);
        Assert.Equal((0L, StartView.None), (view.StartId, view.Start));

        // The player left the party while away: the town's join state is the empty one.
        view.Apply(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []));
        Assert.False(view.InParty);
        Assert.Empty(view.Others);
    }

    private static PartyNoticeMessage StartNotice(PartyEventKind kind, long player, string name, long start, PartyReason reason = PartyReason.None) =>
        new(kind, reason, player, name, 0, "", start);

    [Fact]
    public void A_solo_start_is_followed_from_its_notices_and_the_empty_states_that_come_with_them_change_nothing()
    {
        var view = new PartyView { Self = Me };

        Assert.Equal("You opened the dungeon's ready check.", view.Apply(StartNotice(PartyEventKind.ReadyCheckOpened, Me, "Me", 4)));
        view.Apply(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []));
        Assert.Equal((4L, StartView.ReadyCheck, 1), (view.StartId, view.Start, view.ReadyChecksOpened));

        Assert.Null(view.Apply(StartNotice(PartyEventKind.MemberReady, Me, "Me", 4)));
        Assert.True(view.IsReady(Me));
        view.Apply(StartNotice(PartyEventKind.StartReady, Me, "Me", 4));
        view.Apply(new PartyCountdownMessage(4, 3));
        Assert.Equal((StartView.Countdown, 3), (view.Start, view.CountdownTicks));

        view.Step();
        view.Step();
        Assert.Equal((StartView.Countdown, 1), (view.Start, view.CountdownTicks));
        view.Step();
        Assert.Equal(StartView.Launching, view.Start);

        Assert.Equal(PartyText.StartCancelled(PartyReason.DungeonUnavailable, false, ""),
            view.Apply(new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.DungeonUnavailable, 0, "", 0, "", 4)));
        Assert.Equal((0L, StartView.None, false), (view.StartId, view.Start, view.IsReady(Me)));
    }

    [Fact]
    public void A_party_start_follows_its_state_and_a_cancel_for_another_start_changes_nothing()
    {
        var view = new PartyView { Self = Me };
        PartyStateMessage State(PartyPhase phase, long start, bool rookReady = false) => new(2, Rook, phase, start,
            [new PartyMemberEntry(Rook, "Rook", MemberPlace.Town, false, rookReady), new PartyMemberEntry(Me, "Me", MemberPlace.Town, false, false)]);

        // A client that joined mid-check learns of it from the state alone.
        view.Apply(State(PartyPhase.ReadyCheck, 9, rookReady: true));
        Assert.Equal((9L, StartView.ReadyCheck), (view.StartId, view.Start));
        Assert.True(view.IsReady(Rook));
        Assert.False(view.IsReady(Me));

        Assert.Equal("Rook said not now. The dungeon start is cancelled.",
            view.Apply(StartNotice(PartyEventKind.StartCancelled, Rook, "Rook", 8, PartyReason.NotNow)));
        Assert.Equal(9L, view.StartId);

        view.Apply(new PartyCountdownMessage(9, 300));
        view.Apply(State(PartyPhase.Starting, 9));
        Assert.Equal((StartView.Countdown, 300), (view.Start, view.CountdownTicks));

        view.Apply(State(PartyPhase.Open, 0));
        Assert.Equal(StartView.None, view.Start);
    }

    [Theory]
    [InlineData(PartyReason.Left, true, "The dungeon start is cancelled: you left the party.")]
    [InlineData(PartyReason.Left, false, "The dungeon start is cancelled: Rook left the party.")]
    [InlineData(PartyReason.Removed, false, "The dungeon start is cancelled: Rook was removed from the party.")]
    [InlineData(PartyReason.Disconnected, false, "The dungeon start is cancelled: Rook disconnected.")]
    [InlineData(PartyReason.SavesNotSettled, false, "The dungeon start is cancelled: the characters couldn't be saved in time. Try again.")]
    public void A_cancelled_start_says_why(PartyReason reason, bool mine, string line) =>
        Assert.Equal(line, PartyText.StartCancelled(reason, mine, "Rook"));
}
