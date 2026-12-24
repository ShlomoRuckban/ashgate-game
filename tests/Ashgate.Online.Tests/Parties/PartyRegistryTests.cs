using Ashgate.Online.Parties;

namespace Ashgate.Online.Tests.Parties;

public class PartyRegistryTests
{
    private const long A = 11, B = 12, C = 13, D = 14, E = 15;

    private readonly PartyRegistry _parties = new();
    private long _tick = 100;

    private void Ok(PartyRefusal refusal) => Assert.Equal(PartyRefusal.None, refusal);

    private void Pair(long inviter, long invitee)
    {
        Ok(_parties.Invite(inviter, invitee, _tick));
        Ok(_parties.Accept(invitee, inviter, _tick));
    }

    /// <summary>A leading a party of A, B, C, D joined in that order; events taken.</summary>
    private long FullParty()
    {
        Pair(A, B);
        Pair(A, C);
        Pair(B, D);
        _parties.TakeEvents();
        var id = _parties.PartyIdOf(A);
        Assert.Equal([A, B, C, D], _parties.Roster(id));
        return id;
    }

    private long ReadyCheck()
    {
        var id = FullParty();
        Ok(_parties.OpenReadyCheck(A, _tick));
        Assert.Equal(PartyPhase.ReadyCheck, _parties.PhaseOf(id));
        _parties.TakeEvents();
        return id;
    }

    private static PartyEventKind[] Kinds(IEnumerable<PartyEvent> events) => [.. events.Select(e => e.Kind)];

    [Fact]
    public void An_accepted_invite_forms_a_party_led_by_the_inviter()
    {
        Ok(_parties.Invite(A, B, _tick));
        var delivered = Assert.Single(_parties.TakeEvents());
        Assert.Equal(new PartyEvent(PartyEventKind.InviteDelivered, 0, B, A, ExpiresTick: _tick + PartyLimits.DefaultInviteExpiryTicks), delivered);

        Ok(_parties.Accept(B, A, _tick));
        var id = _parties.PartyIdOf(A);
        Assert.NotEqual(0, id);
        Assert.Equal(id, _parties.PartyIdOf(B));
        Assert.Equal(A, _parties.LeaderOf(id));
        Assert.Equal([A, B], _parties.MembersOf(B));
        Assert.Equal([PartyEventKind.Formed, PartyEventKind.Joined], Kinds(_parties.TakeEvents()));
        Assert.Equal(0, _parties.PendingInviteCount);
    }

    [Fact]
    public void A_party_of_four_refuses_a_fifth_at_invite_and_at_accept()
    {
        Pair(A, B);
        Pair(A, C);
        Ok(_parties.Invite(A, D, _tick));
        Ok(_parties.Invite(B, E, _tick));
        Ok(_parties.Accept(D, A, _tick));
        Assert.Equal(4, _parties.Roster(_parties.PartyIdOf(A)).Count);

        Assert.Equal(PartyRefusal.PartyFull, _parties.Accept(E, B, _tick));
        Assert.Equal(PartyRefusal.PartyFull, _parties.Invite(C, 16, _tick));
        Assert.Equal(0, _parties.PartyIdOf(E));
    }

    [Fact]
    public void Invites_to_someone_in_a_party_or_to_oneself_are_refused()
    {
        Pair(A, B);
        Assert.Equal(PartyRefusal.TargetInParty, _parties.Invite(C, B, _tick));
        Assert.Equal(PartyRefusal.TargetInParty, _parties.Invite(C, A, _tick));
        Assert.Equal(PartyRefusal.Self, _parties.Invite(C, C, _tick));
        Assert.Equal(PartyRefusal.Self, _parties.Invite(A, A, _tick));
        Assert.Equal(0, _parties.PendingInviteCount);
    }

    [Fact]
    public void An_expired_invite_cannot_be_accepted()
    {
        Ok(_parties.Invite(A, B, _tick));
        _parties.TakeEvents();
        var expires = _tick + PartyLimits.DefaultInviteExpiryTicks;

        Assert.Equal(PartyRefusal.InviteExpired, _parties.Accept(B, A, expires));
        Assert.Equal(new PartyEvent(PartyEventKind.InviteExpired, 0, B, A), Assert.Single(_parties.TakeEvents()));
        Assert.Equal(0, _parties.PartyIdOf(B));
        Assert.Equal(PartyRefusal.NoInvite, _parties.Accept(B, A, expires));
    }

    [Fact]
    public void An_invite_can_be_accepted_up_to_the_tick_before_it_expires()
    {
        Ok(_parties.Invite(A, B, _tick));
        Ok(_parties.Accept(B, A, _tick + PartyLimits.DefaultInviteExpiryTicks - 1));
    }

    [Fact]
    public void Update_sweeps_expired_invites_and_keeps_live_ones()
    {
        Ok(_parties.Invite(A, B, _tick));
        Ok(_parties.Invite(C, D, _tick + 10));
        _parties.TakeEvents();
        _parties.Update(_tick + PartyLimits.DefaultInviteExpiryTicks);
        Assert.Equal(new PartyEvent(PartyEventKind.InviteExpired, 0, B, A), Assert.Single(_parties.TakeEvents()));
        Assert.Equal(1, _parties.PendingInviteCount);
        Assert.Equal(PartyRefusal.NoInvite, _parties.Accept(B, A, _tick));
        Ok(_parties.Accept(D, C, _tick + 11));
    }

    [Fact]
    public void A_decline_tells_the_inviter_and_drops_the_invite()
    {
        Ok(_parties.Invite(A, B, _tick));
        _parties.TakeEvents();
        Ok(_parties.Decline(B, A, _tick));
        Assert.Equal(new PartyEvent(PartyEventKind.InviteDeclined, 0, B, A), Assert.Single(_parties.TakeEvents()));
        Assert.Equal(PartyRefusal.NoInvite, _parties.Accept(B, A, _tick));
        Assert.Equal(PartyRefusal.NoInvite, _parties.Decline(B, A, _tick));
    }

    [Fact]
    public void A_duplicate_invite_and_invites_past_the_pending_cap_are_refused()
    {
        var parties = new PartyRegistry(new PartyLimits { MaxPendingInvites = 2 });
        Ok(parties.Invite(A, B, 0));
        Assert.Equal(PartyRefusal.AlreadyInvited, parties.Invite(A, B, 0));
        Ok(parties.Invite(A, C, 0));
        Assert.Equal(PartyRefusal.TooManyInvites, parties.Invite(A, D, 0));
        Ok(parties.Invite(D, E, 0));
        Ok(parties.Invite(C, E, 0));
        Assert.Equal(PartyRefusal.TooManyInvites, parties.Invite(B, E, 0));
    }

    [Fact]
    public void Joining_a_party_cancels_the_other_invites_to_that_player()
    {
        Ok(_parties.Invite(A, B, _tick));
        Ok(_parties.Invite(C, B, _tick));
        Ok(_parties.Invite(B, A, _tick));
        _parties.TakeEvents();

        Ok(_parties.Accept(B, A, _tick));
        var events = _parties.TakeEvents();
        Assert.Contains(events, e => e is { Kind: PartyEventKind.InviteCancelled, Player: B, Other: C, Reason: PartyReason.JoinedParty });
        Assert.Contains(events, e => e is { Kind: PartyEventKind.InviteCancelled, Player: A, Other: B, Reason: PartyReason.JoinedParty });
        Assert.Equal(0, _parties.PendingInviteCount);
    }

    [Fact]
    public void An_invite_from_a_member_who_is_not_leading_brings_the_player_into_that_party()
    {
        Pair(A, B);
        Pair(B, C);
        Assert.Equal([A, B, C], _parties.MembersOf(C));
    }

    [Fact]
    public void The_leader_leaving_passes_the_lead_to_the_longest_standing_member()
    {
        var id = FullParty();
        Ok(_parties.Leave(A, _tick));
        Assert.Equal(B, _parties.LeaderOf(id));
        Assert.Equal([B, C, D], _parties.Roster(id));
        Assert.Equal(0, _parties.PartyIdOf(A));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.Left, id, A, Reason: PartyReason.Left), new PartyEvent(PartyEventKind.LeaderChanged, id, B)],
            _parties.TakeEvents());

        // C joined before D, so C is next even though D was invited by B.
        Ok(_parties.Leave(B, _tick));
        Assert.Equal(C, _parties.LeaderOf(id));
    }

    [Fact]
    public void A_member_who_is_not_leading_leaving_keeps_the_lead()
    {
        var id = FullParty();
        Ok(_parties.Leave(C, _tick));
        Assert.Equal(A, _parties.LeaderOf(id));
        Assert.Equal([new PartyEvent(PartyEventKind.Left, id, C, Reason: PartyReason.Left)], _parties.TakeEvents());
    }

    [Fact]
    public void The_last_member_leaving_dissolves_the_party()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        _parties.TakeEvents();
        Ok(_parties.Leave(A, _tick));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.Left, id, A, Reason: PartyReason.Left), new PartyEvent(PartyEventKind.Dissolved, id, B)],
            _parties.TakeEvents());
        Assert.Equal(0, _parties.PartyIdOf(B));
        Assert.Equal(0, _parties.PartyCount);
        Assert.Empty(_parties.MembersOf(B));
        Assert.Equal(PartyRefusal.NotInParty, _parties.Leave(B, _tick));
    }

    [Fact]
    public void Only_the_leader_removes_and_only_a_member_of_their_party()
    {
        var id = FullParty();
        Assert.Equal(PartyRefusal.NotLeader, _parties.Remove(B, C, _tick));
        Assert.Equal(PartyRefusal.Self, _parties.Remove(A, A, _tick));
        Assert.Equal(PartyRefusal.TargetNotInParty, _parties.Remove(A, E, _tick));
        Assert.Equal(PartyRefusal.NotInParty, _parties.Remove(E, A, _tick));
        Ok(_parties.Remove(A, C, _tick));
        Assert.Equal([A, B, D], _parties.Roster(id));
        Assert.Equal([new PartyEvent(PartyEventKind.Left, id, C, Reason: PartyReason.Removed)], _parties.TakeEvents());
    }

    [Fact]
    public void A_ready_check_with_one_not_now_cancels_and_keeps_all_four_members()
    {
        var id = ReadyCheck();
        Assert.True(_parties.IsFrozen(C));
        Ok(_parties.Answer(A, true, _tick));
        Ok(_parties.Answer(B, true, _tick));
        Ok(_parties.Answer(C, false, _tick));

        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Assert.Equal([A, B, C, D], _parties.Roster(id));
        Assert.False(_parties.IsFrozen(A));
        Assert.All(_parties.Members(id), m => Assert.False(m.Ready));
        Assert.Equal(new PartyEvent(PartyEventKind.StartCancelled, id, C, Reason: PartyReason.NotNow), _parties.TakeEvents()[^1]);
    }

    [Fact]
    public void A_ready_check_with_everyone_ready_completes()
    {
        var id = ReadyCheck();
        foreach (var p in new[] { D, B, A }) Ok(_parties.Answer(p, true, _tick));
        Assert.Equal(PartyPhase.ReadyCheck, _parties.PhaseOf(id));
        Ok(_parties.Answer(C, true, _tick));

        Assert.Equal(PartyPhase.Starting, _parties.PhaseOf(id));
        Assert.Equal(new PartyEvent(PartyEventKind.StartReady, id, A), _parties.TakeEvents()[^1]);
        Assert.True(_parties.IsFrozen(D));
        Assert.Equal(PartyRefusal.AlreadyReady, _parties.Answer(C, true, _tick));

        Assert.True(_parties.HandOff(id, _tick));
        Assert.False(_parties.IsFrozen(D));
        Assert.All(_parties.Members(id), m => Assert.Equal(MemberPlace.Dungeon, m.Place));
        Assert.Equal(PartyEventKind.HandedOff, Assert.Single(_parties.TakeEvents()).Kind);
    }

    [Fact]
    public void A_hand_off_needs_a_ready_start_and_a_server_cancel_needs_a_running_one()
    {
        var id = ReadyCheck();
        Assert.False(_parties.HandOff(id, _tick));
        Assert.False(_parties.HandOff(999, _tick));
        Assert.True(_parties.CancelStart(id, _tick));
        Assert.Equal(new PartyEvent(PartyEventKind.StartCancelled, id, 0, Reason: PartyReason.StartFailed), Assert.Single(_parties.TakeEvents()));
        Assert.False(_parties.CancelStart(id, _tick));
        Assert.False(_parties.IsFrozen(A));
    }

    [Fact]
    public void Not_now_after_everyone_was_ready_still_cancels_the_start()
    {
        var id = ReadyCheck();
        foreach (var p in new[] { A, B, C, D }) Ok(_parties.Answer(p, true, _tick));
        Ok(_parties.Answer(B, false, _tick));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Assert.False(_parties.HandOff(id, _tick));
    }

    [Fact]
    public void A_leave_during_the_frozen_state_cancels_the_start_then_the_member_leaves()
    {
        var id = ReadyCheck();
        Ok(_parties.Answer(A, true, _tick));
        Ok(_parties.Leave(D, _tick));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, id, D, Reason: PartyReason.Left), new PartyEvent(PartyEventKind.Left, id, D, Reason: PartyReason.Left)],
            _parties.TakeEvents().Skip(1));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Assert.Equal([A, B, C], _parties.Roster(id));
    }

    [Fact]
    public void A_leave_after_everyone_was_ready_cancels_the_start_too()
    {
        var id = ReadyCheck();
        foreach (var p in new[] { A, B, C, D }) Ok(_parties.Answer(p, true, _tick));
        _parties.TakeEvents();
        Ok(_parties.Leave(A, _tick));
        Assert.Equal([PartyEventKind.StartCancelled, PartyEventKind.Left, PartyEventKind.LeaderChanged], Kinds(_parties.TakeEvents()));
        Assert.False(_parties.HandOff(id, _tick));
    }

    [Fact]
    public void A_remove_during_the_frozen_state_cancels_the_start_then_removes_the_member()
    {
        var id = ReadyCheck();
        Ok(_parties.Remove(A, B, _tick));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, id, B, Reason: PartyReason.Removed), new PartyEvent(PartyEventKind.Left, id, B, Reason: PartyReason.Removed)],
            _parties.TakeEvents());
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Assert.Equal([A, C, D], _parties.Roster(id));
    }

    [Fact]
    public void A_disconnect_during_the_frozen_state_cancels_the_start_then_the_member_leaves()
    {
        var id = ReadyCheck();
        _parties.Disconnected(C, _tick);
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, id, C, Reason: PartyReason.Disconnected), new PartyEvent(PartyEventKind.Left, id, C, Reason: PartyReason.Disconnected)],
            _parties.TakeEvents());
        Assert.Equal([A, B, D], _parties.Roster(id));
    }

    [Fact]
    public void A_second_check_inside_the_cooldown_is_refused()
    {
        var id = ReadyCheck();
        Ok(_parties.Answer(B, false, _tick));
        Assert.Equal(PartyRefusal.ReadyCheckCooldown, _parties.OpenReadyCheck(A, _tick + PartyLimits.DefaultReadyCheckCooldownTicks - 1));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Ok(_parties.OpenReadyCheck(A, _tick + PartyLimits.DefaultReadyCheckCooldownTicks));
    }

    [Fact]
    public void A_ready_check_needs_the_leader_every_member_in_town_and_no_check_running()
    {
        var id = FullParty();
        Assert.Equal(PartyRefusal.NotLeader, _parties.OpenReadyCheck(B, _tick));
        Assert.Equal(PartyRefusal.NotInParty, _parties.OpenReadyCheck(E, _tick));
        Assert.Equal(PartyRefusal.NoReadyCheck, _parties.Answer(B, true, _tick));
        Assert.Equal(PartyRefusal.NotInParty, _parties.Answer(E, true, _tick));
        Ok(_parties.OpenReadyCheck(A, _tick));
        Assert.Equal(PartyRefusal.PartyStarting, _parties.OpenReadyCheck(A, _tick + 1000));
        foreach (var p in new[] { A, B, C, D }) Ok(_parties.Answer(p, true, _tick));
        Assert.True(_parties.HandOff(id, _tick));

        Assert.True(_parties.ReturnedToTown(A));
        Assert.True(_parties.ReturnedToTown(B));
        Assert.Equal(PartyRefusal.MembersAway, _parties.OpenReadyCheck(A, _tick + 1000));
        Assert.True(_parties.ReturnedToTown(C));
        Assert.True(_parties.ReturnedToTown(D));
        Ok(_parties.OpenReadyCheck(A, _tick + 1000));
    }

    [Fact]
    public void Invites_from_a_frozen_party_wait_until_the_start_ends()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        Ok(_parties.OpenReadyCheck(A, _tick));
        _parties.TakeEvents();

        Ok(_parties.Invite(B, C, _tick));
        Assert.Equal(new PartyEvent(PartyEventKind.InviteHeld, id, C, B), Assert.Single(_parties.TakeEvents()));
        Assert.Equal(PartyRefusal.NoInvite, _parties.Accept(C, B, _tick));

        // Held for longer than the expiry: the expiry counts from delivery.
        var later = _tick + PartyLimits.DefaultInviteExpiryTicks * 2;
        _parties.Update(later);
        Assert.Empty(_parties.TakeEvents());
        Ok(_parties.Answer(A, false, later));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, id, A, Reason: PartyReason.NotNow),
             new PartyEvent(PartyEventKind.InviteDelivered, id, C, B, ExpiresTick: later + PartyLimits.DefaultInviteExpiryTicks)],
            _parties.TakeEvents());
        Ok(_parties.Accept(C, B, later));
        Assert.Equal([A, B, C], _parties.Roster(id));
    }

    [Fact]
    public void Held_invites_reach_their_players_at_the_handoff()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        Ok(_parties.OpenReadyCheck(A, _tick));
        Ok(_parties.Invite(A, C, _tick));
        Ok(_parties.Answer(A, true, _tick));
        Ok(_parties.Answer(B, true, _tick));
        _parties.TakeEvents();
        Assert.True(_parties.HandOff(id, _tick + 5));
        Assert.Equal([PartyEventKind.HandedOff, PartyEventKind.InviteDelivered], Kinds(_parties.TakeEvents()));
    }

    [Fact]
    public void A_delivered_invite_to_a_party_that_is_starting_waits_for_the_start_to_end()
    {
        Pair(A, B);
        Ok(_parties.Invite(A, C, _tick));
        Ok(_parties.OpenReadyCheck(A, _tick));
        Assert.Equal(PartyRefusal.PartyStarting, _parties.Accept(C, A, _tick));
        Ok(_parties.Answer(B, false, _tick));
        Ok(_parties.Accept(C, A, _tick));
    }

    [Fact]
    public void A_town_disconnect_removes_the_member_and_their_invites()
    {
        var id = FullParty();
        Ok(_parties.Leave(C, _tick));
        Ok(_parties.Invite(B, E, _tick));
        Ok(_parties.Invite(D, E, _tick));
        _parties.TakeEvents();

        _parties.Disconnected(B, _tick);
        Assert.Equal(
            [new PartyEvent(PartyEventKind.InviteCancelled, id, E, B, PartyReason.Disconnected), new PartyEvent(PartyEventKind.Left, id, B, Reason: PartyReason.Disconnected)],
            _parties.TakeEvents());
        Assert.Equal([A, D], _parties.Roster(id));
        Assert.Equal(1, _parties.PendingInviteCount);
    }

    [Fact]
    public void A_disconnect_of_a_player_in_no_party_drops_their_invites_both_ways()
    {
        Ok(_parties.Invite(A, B, _tick));
        Ok(_parties.Invite(C, A, _tick));
        _parties.Disconnected(A, _tick);
        Assert.Equal(0, _parties.PendingInviteCount);
    }

    [Fact]
    public void A_dungeon_drop_keeps_the_member_until_the_window_ends()
    {
        var id = FullParty();
        Ok(_parties.OpenReadyCheck(A, _tick));
        foreach (var p in new[] { A, B, C, D }) Ok(_parties.Answer(p, true, _tick));
        Assert.True(_parties.HandOff(id, _tick));
        _parties.TakeEvents();

        _parties.Disconnected(C, _tick + 10);
        Assert.Equal([A, B, C, D], _parties.Roster(id));
        Assert.Contains(_parties.Members(id), m => m is { Player: C, Dropped: true });
        Assert.Equal([C], _parties.TakeEvents().Where(e => e.Kind == PartyEventKind.Dropped).Select(e => e.Player));
        Assert.False(_parties.ReturnedToTown(C));

        Assert.True(_parties.ReconnectWindowEnded(C, _tick + 3600));
        Assert.Equal([A, B, D], _parties.Roster(id));
        Assert.Equal([new PartyEvent(PartyEventKind.Left, id, C, Reason: PartyReason.ReconnectWindowEnded)], _parties.TakeEvents());
        Assert.False(_parties.ReconnectWindowEnded(C, _tick + 3600));
    }

    [Fact]
    public void A_dropped_member_who_reconnects_stays_and_a_window_end_then_does_nothing()
    {
        var id = FullParty();
        Ok(_parties.OpenReadyCheck(A, _tick));
        foreach (var p in new[] { A, B, C, D }) Ok(_parties.Answer(p, true, _tick));
        Assert.True(_parties.HandOff(id, _tick));
        _parties.Disconnected(A, _tick);
        Assert.False(_parties.Reconnected(B));
        Assert.True(_parties.Reconnected(A));
        Assert.False(_parties.ReconnectWindowEnded(A, _tick + 3600));
        Assert.Equal([A, B, C, D], _parties.Roster(id));
        Assert.Equal(A, _parties.LeaderOf(id));

        // A member back in town who then disconnects leaves at once.
        Assert.True(_parties.ReturnedToTown(B));
        _parties.Disconnected(B, _tick);
        Assert.Equal([A, C, D], _parties.Roster(id));
    }

    [Fact]
    public void Members_of_is_empty_for_a_player_in_no_party_and_roster_for_an_unknown_party()
    {
        Assert.Empty(_parties.MembersOf(A));
        Assert.Empty(_parties.Roster(5));
        Assert.Empty(_parties.Members(5));
        Assert.Equal(0, _parties.LeaderOf(5));
        Assert.False(_parties.IsFrozen(A));
    }

    [Fact]
    public void A_long_session_of_parties_forming_and_dissolving_leaves_nothing_behind()
    {
        for (var round = 0; round < 1000; round++)
        {
            var t = round * 4000L;
            Ok(_parties.Invite(A, B, t));
            Ok(_parties.Invite(A, C, t));
            Ok(_parties.Accept(B, A, t));
            Ok(_parties.Invite(D, E, t));
            _parties.Disconnected(B, t);
            _parties.Update(t + PartyLimits.DefaultInviteExpiryTicks);
            _parties.TakeEvents();
        }
        Assert.Equal(0, _parties.PartyCount);
        Assert.Equal(0, _parties.PendingInviteCount);
    }
}
