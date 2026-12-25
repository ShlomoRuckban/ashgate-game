using Ashgate.Online.Chat;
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

    /// <summary>Answers the player's running ready check (start id 0 when none runs).</summary>
    private PartyRefusal Answer(long player, bool ready, long tick) => _parties.Answer(player, _parties.StartIdOf(player), ready, tick);

    private long StartOf(long partyId) => _parties.StartIdOf(_parties.LeaderOf(partyId));

    /// <summary>Begins the launch of the party's start, then hands it off.</summary>
    private bool HandOff(long partyId) => LaunchAndHandOff(partyId, StartOf(partyId));

    private bool LaunchAndHandOff(long partyId, long startId)
    {
        _parties.BeginLaunch(partyId, startId);
        return _parties.HandOff(partyId, startId);
    }

    private bool CancelStart(long partyId) => _parties.CancelStart(partyId, StartOf(partyId), _tick);

    /// <summary>The events with their start ids cleared, for tests that don't check them.</summary>
    private static PartyEvent[] NoStartIds(IEnumerable<PartyEvent> events) => [.. events.Select(e => e with { StartId = 0 })];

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
        Ok(Answer(A, true, _tick));
        Ok(Answer(B, true, _tick));
        Ok(Answer(C, false, _tick));

        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Assert.Equal([A, B, C, D], _parties.Roster(id));
        Assert.False(_parties.IsFrozen(A));
        Assert.All(_parties.Members(id), m => Assert.False(m.Ready));
        Assert.Equal(new PartyEvent(PartyEventKind.StartCancelled, id, C, Reason: PartyReason.NotNow), NoStartIds(_parties.TakeEvents())[^1]);
    }

    [Fact]
    public void A_ready_check_with_everyone_ready_completes()
    {
        var id = ReadyCheck();
        foreach (var p in new[] { D, B, A }) Ok(Answer(p, true, _tick));
        Assert.Equal(PartyPhase.ReadyCheck, _parties.PhaseOf(id));
        Ok(Answer(C, true, _tick));

        Assert.Equal(PartyPhase.Starting, _parties.PhaseOf(id));
        Assert.Equal(new PartyEvent(PartyEventKind.StartReady, id, A), NoStartIds(_parties.TakeEvents())[^1]);
        Assert.True(_parties.IsFrozen(D));
        Assert.Equal(PartyRefusal.AlreadyReady, Answer(C, true, _tick));

        Assert.True(HandOff(id));
        Assert.False(_parties.IsFrozen(D));
        Assert.All(_parties.Members(id), m => Assert.Equal(MemberPlace.Dungeon, m.Place));
        Assert.Equal(PartyEventKind.HandedOff, Assert.Single(_parties.TakeEvents()).Kind);
    }

    [Fact]
    public void A_hand_off_needs_a_ready_start_and_a_server_cancel_needs_a_running_one()
    {
        var id = ReadyCheck();
        Assert.False(HandOff(id));
        Assert.False(HandOff(999));
        Assert.True(CancelStart(id));
        Assert.Equal(new PartyEvent(PartyEventKind.StartCancelled, id, 0, Reason: PartyReason.StartFailed), Assert.Single(NoStartIds(_parties.TakeEvents())));
        Assert.False(CancelStart(id));
        Assert.False(_parties.IsFrozen(A));
    }

    [Fact]
    public void Not_now_after_everyone_was_ready_still_cancels_the_start()
    {
        var id = ReadyCheck();
        foreach (var p in new[] { A, B, C, D }) Ok(Answer(p, true, _tick));
        Ok(Answer(B, false, _tick));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Assert.False(HandOff(id));
    }

    [Fact]
    public void A_leave_during_the_frozen_state_cancels_the_start_then_the_member_leaves()
    {
        var id = ReadyCheck();
        Ok(Answer(A, true, _tick));
        Ok(_parties.Leave(D, _tick));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, id, D, Reason: PartyReason.Left), new PartyEvent(PartyEventKind.Left, id, D, Reason: PartyReason.Left)],
            NoStartIds(_parties.TakeEvents()).Skip(1));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Assert.Equal([A, B, C], _parties.Roster(id));
    }

    [Fact]
    public void A_leave_after_everyone_was_ready_cancels_the_start_too()
    {
        var id = ReadyCheck();
        foreach (var p in new[] { A, B, C, D }) Ok(Answer(p, true, _tick));
        _parties.TakeEvents();
        Ok(_parties.Leave(A, _tick));
        Assert.Equal([PartyEventKind.StartCancelled, PartyEventKind.Left, PartyEventKind.LeaderChanged], Kinds(_parties.TakeEvents()));
        Assert.False(HandOff(id));
    }

    [Fact]
    public void A_remove_during_the_frozen_state_cancels_the_start_then_removes_the_member()
    {
        var id = ReadyCheck();
        Ok(_parties.Remove(A, B, _tick));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, id, B, Reason: PartyReason.Removed), new PartyEvent(PartyEventKind.Left, id, B, Reason: PartyReason.Removed)],
            NoStartIds(_parties.TakeEvents()));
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
            NoStartIds(_parties.TakeEvents()));
        Assert.Equal([A, B, D], _parties.Roster(id));
    }

    [Fact]
    public void A_second_check_inside_the_cooldown_is_refused()
    {
        var id = ReadyCheck();
        Ok(Answer(B, false, _tick));
        Assert.Equal(PartyRefusal.ReadyCheckCooldown, _parties.OpenReadyCheck(A, _tick + PartyLimits.DefaultReadyCheckCooldownTicks - 1));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
        Ok(_parties.OpenReadyCheck(A, _tick + PartyLimits.DefaultReadyCheckCooldownTicks));
    }

    [Fact]
    public void A_ready_check_needs_the_leader_every_member_in_town_and_no_check_running()
    {
        var id = FullParty();
        Assert.Equal(PartyRefusal.NotLeader, _parties.OpenReadyCheck(B, _tick));
        Assert.Equal(PartyRefusal.NoReadyCheck, Answer(B, true, _tick));
        Assert.Equal(PartyRefusal.NotInParty, Answer(E, true, _tick));
        Ok(_parties.OpenReadyCheck(A, _tick));
        Assert.Equal(PartyRefusal.PartyStarting, _parties.OpenReadyCheck(A, _tick + 1000));
        foreach (var p in new[] { A, B, C, D }) Ok(Answer(p, true, _tick));
        Assert.True(HandOff(id));

        Assert.True(_parties.LeftDungeon(A, true, _tick));
        Assert.True(_parties.LeftDungeon(B, true, _tick));
        Assert.Equal(PartyRefusal.MembersAway, _parties.OpenReadyCheck(A, _tick + 1000));
        Assert.True(_parties.LeftDungeon(C, true, _tick));
        Assert.True(_parties.LeftDungeon(D, true, _tick));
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
        Ok(Answer(A, false, later));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, id, A, Reason: PartyReason.NotNow),
             new PartyEvent(PartyEventKind.InviteDelivered, id, C, B, ExpiresTick: later + PartyLimits.DefaultInviteExpiryTicks)],
            NoStartIds(_parties.TakeEvents()));
        Ok(_parties.Accept(C, B, later));
        Assert.Equal([A, B, C], _parties.Roster(id));
    }

    [Fact]
    public void Held_invites_are_cancelled_at_the_handoff()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        Ok(_parties.OpenReadyCheck(A, _tick));
        Ok(_parties.Invite(A, C, _tick));
        Ok(Answer(A, true, _tick));
        Ok(Answer(B, true, _tick));
        _parties.TakeEvents();
        Assert.True(HandOff(id));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.HandedOff, id, A), new PartyEvent(PartyEventKind.InviteCancelled, id, C, A, PartyReason.EnteredDungeon)],
            NoStartIds(_parties.TakeEvents()));
        Assert.Equal(0, _parties.PendingInviteCount);
    }

    [Fact]
    public void A_delivered_invite_to_a_party_that_is_starting_waits_for_the_start_to_end()
    {
        Pair(A, B);
        Ok(_parties.Invite(A, C, _tick));
        Ok(_parties.OpenReadyCheck(A, _tick));
        Assert.Equal(PartyRefusal.PartyStarting, _parties.Accept(C, A, _tick));
        Ok(Answer(B, false, _tick));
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
        foreach (var p in new[] { A, B, C, D }) Ok(Answer(p, true, _tick));
        Assert.True(HandOff(id));
        _parties.TakeEvents();

        _parties.Disconnected(C, _tick + 10);
        Assert.Equal([A, B, C, D], _parties.Roster(id));
        Assert.Contains(_parties.Members(id), m => m is { Player: C, Dropped: true });
        Assert.Equal([C], _parties.TakeEvents().Where(e => e.Kind == PartyEventKind.Dropped).Select(e => e.Player));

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
        foreach (var p in new[] { A, B, C, D }) Ok(Answer(p, true, _tick));
        Assert.True(HandOff(id));
        _parties.Disconnected(A, _tick);
        Assert.False(_parties.Reconnected(B));
        Assert.True(_parties.Reconnected(A));
        Assert.False(_parties.ReconnectWindowEnded(A, _tick + 3600));
        Assert.Equal([A, B, C, D], _parties.Roster(id));
        Assert.Equal(B, _parties.LeaderOf(id));

        // A member back in town who then disconnects leaves at once.
        Assert.True(_parties.LeftDungeon(B, true, _tick));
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
            var t = round * 6000L;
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

    private void InDungeon(long partyId)
    {
        Ok(_parties.OpenReadyCheck(_parties.LeaderOf(partyId), _tick));
        foreach (var p in _parties.Roster(partyId)) Ok(Answer(p, true, _tick));
        Assert.True(HandOff(partyId));
        _parties.TakeEvents();
    }

    [Fact]
    public void A_player_left_alone_in_a_dungeon_cannot_be_invited_from_town()
    {
        Pair(A, B);
        InDungeon(_parties.PartyIdOf(A));
        Ok(_parties.Leave(B, _tick));
        Assert.Equal(0, _parties.PartyIdOf(A));
        Assert.Equal(MemberPlace.Dungeon, _parties.PlaceOf(A));

        Assert.Equal(PartyRefusal.TargetAway, _parties.Invite(C, A, _tick));
        Assert.Equal(PartyRefusal.NotInTown, _parties.Invite(A, C, _tick));
        Assert.True(_parties.LeftDungeon(A, true, _tick));
        Ok(_parties.Invite(C, A, _tick));
    }

    [Fact]
    public void A_solo_start_opens_a_ready_check_of_one_and_hands_off()
    {
        Ok(_parties.OpenReadyCheck(E, _tick));
        var start = _parties.StartIdOf(E);
        Assert.NotEqual(0, start);
        Assert.Equal(0, _parties.PartyIdOf(E));
        Assert.Equal([E], _parties.StartRoster(start));
        Assert.True(_parties.IsFrozen(E));
        Assert.Empty(_parties.MembersOf(E));
        Assert.Equal(PartyRefusal.NotInParty, _parties.Leave(E, _tick));
        Assert.Equal(PartyRefusal.PartyStarting, _parties.OpenReadyCheck(E, _tick));
        Assert.Equal(PartyRefusal.PartyStarting, _parties.Invite(A, E, _tick));

        Ok(Answer(E, true, _tick));
        Assert.Equal(PartyPhase.Starting, _parties.StartPhase(start));
        Assert.True(LaunchAndHandOff(0, start));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.ReadyCheckOpened, 0, E, StartId: start), new PartyEvent(PartyEventKind.MemberReady, 0, E, StartId: start),
             new PartyEvent(PartyEventKind.StartReady, 0, E, StartId: start), new PartyEvent(PartyEventKind.HandedOff, 0, E, StartId: start)],
            _parties.TakeEvents());
        Assert.Equal(PartyPhase.Open, _parties.StartPhase(start));
        Assert.Empty(_parties.StartRoster(start));
        Assert.Equal(0, _parties.PartyCount);
        Assert.Equal(0, _parties.PartyIdOf(E));
        Assert.False(_parties.IsFrozen(E));
        Assert.Equal(MemberPlace.Dungeon, _parties.PlaceOf(E));
    }

    [Fact]
    public void A_solo_dungeon_runner_cannot_be_invited_or_invite()
    {
        Ok(_parties.OpenReadyCheck(E, _tick));
        Ok(Answer(E, true, _tick));
        Assert.True(LaunchAndHandOff(0, _parties.StartIdOf(E)));
        Assert.Equal(PartyRefusal.TargetAway, _parties.Invite(A, E, _tick));
        Assert.Equal(PartyRefusal.NotInTown, _parties.Invite(E, A, _tick));
        Assert.Equal(PartyRefusal.NotInTown, _parties.OpenReadyCheck(E, _tick + 10_000));
        Assert.True(_parties.ReconnectWindowEnded(E, _tick));
        Assert.Equal(0, _parties.InDungeonCount);
    }

    [Fact]
    public void A_solo_not_now_or_disconnect_cancels_and_the_cooldown_applies()
    {
        Ok(_parties.OpenReadyCheck(E, _tick));
        Ok(_parties.Invite(E, A, _tick));
        var start = _parties.StartIdOf(E);
        _parties.TakeEvents();
        Ok(Answer(E, false, _tick));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, 0, E, Reason: PartyReason.NotNow, StartId: start),
             new PartyEvent(PartyEventKind.InviteDelivered, 0, A, E, ExpiresTick: _tick + PartyLimits.DefaultInviteExpiryTicks)],
            _parties.TakeEvents());
        Assert.Equal(0, _parties.PartyCount);
        Assert.False(_parties.IsFrozen(E));

        Assert.Equal(PartyRefusal.ReadyCheckCooldown, _parties.OpenReadyCheck(E, _tick + PartyLimits.DefaultReadyCheckCooldownTicks - 1));
        Ok(_parties.OpenReadyCheck(E, _tick + PartyLimits.DefaultReadyCheckCooldownTicks));
        _parties.Disconnected(E, _tick + PartyLimits.DefaultReadyCheckCooldownTicks);
        Assert.Equal(PartyReason.Disconnected, _parties.TakeEvents().Single(e => e.Kind == PartyEventKind.StartCancelled).Reason);
        Assert.Equal(0, _parties.PartyCount);
    }

    [Fact]
    public void A_dropped_member_sent_back_by_a_closing_dungeon_leaves_the_party()
    {
        Pair(A, B);
        Pair(A, C);
        var id = _parties.PartyIdOf(A);
        InDungeon(id);
        _parties.Disconnected(B, _tick);
        Assert.True(_parties.LeftDungeon(B, false, _tick));
        Assert.Equal([A, C], _parties.Roster(id));
        Assert.Equal(PartyReason.Disconnected, _parties.TakeEvents().Single(e => e.Kind == PartyEventKind.Left).Reason);

        Assert.True(_parties.LeftDungeon(A, true, _tick));
        Assert.True(_parties.LeftDungeon(C, true, _tick));
        Assert.Equal(0, _parties.InDungeonCount);
        Assert.False(_parties.LeftDungeon(C, true, _tick));
        Ok(_parties.OpenReadyCheck(A, _tick + 10_000));
    }

    [Fact]
    public void A_dropped_member_sent_back_connected_is_in_town_and_no_longer_dropped()
    {
        Pair(A, B);
        Pair(A, C);
        var id = _parties.PartyIdOf(A);
        InDungeon(id);
        _parties.Disconnected(B, _tick);
        Assert.True(_parties.LeftDungeon(B, true, _tick));
        Assert.Contains(_parties.Members(id), m => m is { Player: B, Dropped: false, Place: MemberPlace.Town });
    }

    [Fact]
    public void A_pair_cannot_invite_again_until_the_cooldown_after_a_decline_or_an_expiry()
    {
        Ok(_parties.Invite(A, B, _tick));
        Ok(_parties.Decline(B, A, _tick));
        Assert.Equal(PartyRefusal.InviteCooldown, _parties.Invite(A, B, _tick + 1));
        Ok(_parties.Invite(C, B, _tick + 1));
        Ok(_parties.Invite(B, A, _tick + 1));
        Ok(_parties.Invite(A, B, _tick + PartyLimits.DefaultReinviteCooldownTicks));

        // An expired invite is replaced by the expiry and its cooldown.
        var expired = _tick + PartyLimits.DefaultReinviteCooldownTicks + PartyLimits.DefaultInviteExpiryTicks;
        Assert.Equal(PartyRefusal.InviteCooldown, _parties.Invite(A, B, expired));
        Assert.Contains(_parties.TakeEvents(), e => e is { Kind: PartyEventKind.InviteExpired, Player: B, Other: A });
        Ok(_parties.Invite(A, B, expired + PartyLimits.DefaultReinviteCooldownTicks));
    }

    [Fact]
    public void Expired_invites_do_not_count_toward_the_caps()
    {
        var parties = new PartyRegistry(new PartyLimits { MaxPendingInvites = 1 });
        Ok(parties.Invite(A, B, 0));
        Assert.Equal(PartyRefusal.TooManyInvites, parties.Invite(A, C, 1));
        Ok(parties.Invite(A, C, PartyLimits.DefaultInviteExpiryTicks));
    }

    [Fact]
    public void An_inviter_who_joins_another_party_loses_their_sent_invites()
    {
        const long P = 21, Q = 22, X = 23;
        Ok(_parties.Invite(P, X, _tick));
        Pair(Q, P);
        Assert.Equal(PartyRefusal.NoInvite, _parties.Accept(X, P, _tick));
        Assert.Equal(0, _parties.PartyIdOf(X));
    }

    [Fact]
    public void A_member_who_leaves_or_is_removed_loses_their_sent_invites()
    {
        FullParty();
        Ok(_parties.Leave(C, _tick));
        Ok(_parties.Invite(B, E, _tick));
        Ok(_parties.Leave(B, _tick));
        Assert.Contains(_parties.TakeEvents(), e => e is { Kind: PartyEventKind.InviteCancelled, Player: E, Other: B, Reason: PartyReason.Left });
        Assert.Equal(PartyRefusal.NoInvite, _parties.Accept(E, B, _tick));

        Ok(_parties.Invite(D, E, _tick));
        Ok(_parties.Remove(A, D, _tick));
        Assert.Equal(0, _parties.PendingInviteCount);
        Assert.Equal(0, _parties.PartyCount);
    }

    [Fact]
    public void The_lead_skips_dropped_members_unless_nobody_else_is_left()
    {
        var id = FullParty();
        InDungeon(id);
        _parties.Disconnected(B, _tick);
        Ok(_parties.Leave(A, _tick));
        Assert.Equal(C, _parties.LeaderOf(id));

        _parties.Disconnected(D, _tick);
        Ok(_parties.Leave(C, _tick));
        Assert.Equal(B, _parties.LeaderOf(id));
    }

    [Fact]
    public void A_hand_off_or_cancel_for_an_earlier_start_is_refused_and_changes_nothing()
    {
        var id = FullParty();
        Ok(_parties.OpenReadyCheck(A, _tick));
        var first = _parties.StartIdOf(A);
        foreach (var p in new[] { A, B, C, D }) Ok(Answer(p, true, _tick));
        Ok(_parties.Leave(D, _tick));
        Assert.Equal(0, _parties.StartIdOf(A));

        var later = _tick + PartyLimits.DefaultReadyCheckCooldownTicks;
        Ok(_parties.OpenReadyCheck(A, later));
        var second = _parties.StartIdOf(A);
        Assert.NotEqual(first, second);
        foreach (var p in new[] { A, B, C }) Ok(Answer(p, true, later));
        var events = _parties.TakeEvents();
        Assert.Contains(new PartyEvent(PartyEventKind.ReadyCheckOpened, id, A, StartId: second), events);
        Assert.Contains(new PartyEvent(PartyEventKind.StartReady, id, A, StartId: second), events);
        Assert.Contains(new PartyEvent(PartyEventKind.StartCancelled, id, D, Reason: PartyReason.Left, StartId: first), events);

        Assert.False(_parties.HandOff(id, first));
        Assert.False(_parties.CancelStart(id, first, later));
        Assert.False(_parties.HandOff(999, second));
        Assert.False(_parties.HandOff(id, 0));
        Assert.Equal(PartyPhase.Starting, _parties.PhaseOf(id));
        Assert.Equal(PartyPhase.Starting, _parties.StartPhase(second));
        Assert.Empty(_parties.TakeEvents());
        Assert.True(LaunchAndHandOff(id, second));
    }

    [Fact]
    public void A_solo_start_is_known_by_its_start_id_only()
    {
        Ok(_parties.OpenReadyCheck(E, _tick));
        var start = _parties.StartIdOf(E);
        Assert.Equal(0, _parties.PartyIdOf(E));
        Assert.False(_parties.HandOff(1, start));
        Assert.True(_parties.CancelStart(0, start, _tick));
        Assert.Equal(new PartyEvent(PartyEventKind.StartCancelled, 0, 0, Reason: PartyReason.StartFailed, StartId: start), _parties.TakeEvents()[^1]);
        Assert.Equal(0, _parties.StartIdOf(E));
    }

    [Fact]
    public void The_reinvite_cooldown_after_an_expiry_counts_from_the_expiry_tick()
    {
        Ok(_parties.Invite(A, B, 0));
        var expires = (long)PartyLimits.DefaultInviteExpiryTicks;
        _parties.Update(6000);
        Assert.Contains(_parties.TakeEvents(), e => e is { Kind: PartyEventKind.InviteExpired, Player: B, Other: A });
        Assert.True(6000 >= expires + PartyLimits.DefaultReinviteCooldownTicks);
        Ok(_parties.Invite(A, B, 6000));

        Ok(_parties.Invite(C, D, 0));
        Assert.Equal(PartyRefusal.InviteCooldown, _parties.Invite(C, D, expires + PartyLimits.DefaultReinviteCooldownTicks - 1));
        Ok(_parties.Invite(C, D, expires + PartyLimits.DefaultReinviteCooldownTicks));
    }

    [Fact]
    public void An_answer_for_an_earlier_ready_check_is_refused()
    {
        var parties = new PartyRegistry(new PartyLimits { ReadyCheckCooldownTicks = 1 });
        Ok(parties.Invite(A, B, _tick));
        Ok(parties.Accept(B, A, _tick));
        Ok(parties.Invite(A, C, _tick));
        Ok(parties.Accept(C, A, _tick));
        var id = parties.PartyIdOf(A);

        Ok(parties.OpenReadyCheck(A, _tick));
        var s1 = parties.StartIdOf(A);
        Ok(parties.Answer(C, s1, false, _tick));
        Ok(parties.OpenReadyCheck(A, _tick + 1));
        var s2 = parties.StartIdOf(A);
        Assert.NotEqual(s1, s2);

        Assert.Equal(PartyRefusal.NoReadyCheck, parties.Answer(B, s1, true, _tick + 1));
        Assert.Equal(PartyRefusal.NoReadyCheck, parties.Answer(B, s1, false, _tick + 1));
        Assert.Contains(parties.Members(id), m => m is { Player: B, Ready: false });
        Assert.Equal(PartyPhase.ReadyCheck, parties.PhaseOf(id));
        Ok(parties.Answer(B, s2, true, _tick + 1));
    }

    [Fact]
    public void Chat_routes_a_party_line_through_the_registry()
    {
        Pair(A, B);
        Pair(A, C);
        var rules = new ChatRules(ChatPlace.Town, _parties);
        var result = rules.Send(new ChatSender(B, "b"), ChatChannel.Party, "ready?", new ChatContext(_tick));
        Assert.True(result.Ok);
        Assert.Equal([A, B, C], Assert.Single(result.Deliveries).Recipients.Order());
        Assert.Equal(ChatRefusal.NotInParty,
            rules.Send(new ChatSender(D, "d"), ChatChannel.Party, "hi", new ChatContext(_tick + 1)).Refusal);
    }

    [Fact]
    public void Invite_cancel_by_inviter_starts_the_pair_cooldown()
    {
        const long F = 31, G = 32, V = 33;
        var delivered = 0;
        for (var round = 0; round < 2; round++)
        {
            var refusal = _parties.Invite(G, V, _tick);
            if (round == 0) Ok(refusal);
            else Assert.Equal(PartyRefusal.InviteCooldown, refusal);
            Ok(_parties.Invite(F, G, _tick));
            Ok(_parties.Accept(G, F, _tick));
            Ok(_parties.Leave(G, _tick));
            delivered += _parties.TakeEvents().Count(e => e is { Kind: PartyEventKind.InviteDelivered, Player: V });
        }
        Assert.Equal(1, delivered);
        Ok(_parties.Invite(G, V, _tick + PartyLimits.DefaultReinviteCooldownTicks));
    }

    [Fact]
    public void An_invite_cancelled_by_the_invitee_joining_or_a_handoff_leaves_no_cooldown()
    {
        Ok(_parties.Invite(A, C, _tick));
        Pair(B, C);
        Ok(_parties.Leave(C, _tick));
        Ok(_parties.Invite(A, C, _tick));

        Ok(_parties.OpenReadyCheck(A, _tick));
        Ok(Answer(A, true, _tick));
        Assert.True(LaunchAndHandOff(0, _parties.StartIdOf(A)));
        Assert.True(_parties.LeftDungeon(A, true, _tick));
        Ok(_parties.Invite(A, C, _tick));
    }

    /// <summary>A full party with everyone ready and the launch begun; returns the start id, events taken.</summary>
    private long Launched(long partyId)
    {
        foreach (var p in _parties.Roster(partyId)) Ok(Answer(p, true, _tick));
        var start = StartOf(partyId);
        Assert.True(_parties.BeginLaunch(partyId, start));
        _parties.TakeEvents();
        return start;
    }

    [Fact]
    public void Not_now_after_the_launch_began_is_refused_and_keeps_the_start()
    {
        var id = ReadyCheck();
        var start = Launched(id);
        Assert.Equal(PartyRefusal.StartLaunching, _parties.Answer(B, start, false, _tick));
        Assert.Equal(PartyRefusal.StartLaunching, _parties.Answer(A, start, false, _tick + 1));
        Assert.Equal(PartyRefusal.StartLaunching, _parties.Answer(C, start, true, _tick + 1));
        Assert.Equal(PartyRefusal.NoReadyCheck, _parties.Answer(B, start + 1, false, _tick + 1));
        Assert.Empty(_parties.TakeEvents());
        Assert.Equal(PartyPhase.Starting, _parties.StartPhase(start));
        Assert.True(_parties.HandOff(id, start));
    }

    [Fact]
    public void A_leave_or_the_servers_cancel_after_the_launch_began_still_cancels_the_start()
    {
        var id = ReadyCheck();
        var start = Launched(id);
        Ok(_parties.Leave(C, _tick));
        Assert.Contains(new PartyEvent(PartyEventKind.StartCancelled, id, C, Reason: PartyReason.Left, StartId: start), _parties.TakeEvents());
        Assert.False(_parties.HandOff(id, start));

        Ok(_parties.OpenReadyCheck(A, _tick + PartyLimits.DefaultReadyCheckCooldownTicks));
        var next = Launched(id);
        Assert.True(_parties.CancelStart(id, next, _tick));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));

        // The next start's answers count again.
        Ok(_parties.OpenReadyCheck(A, _tick + 2 * PartyLimits.DefaultReadyCheckCooldownTicks));
        Ok(Answer(B, false, _tick));
    }

    [Fact]
    public void Begin_launch_needs_that_partys_ready_start_once()
    {
        var id = ReadyCheck();
        var start = StartOf(id);
        Assert.False(_parties.BeginLaunch(id, start));
        foreach (var p in _parties.Roster(id)) Ok(Answer(p, true, _tick));
        Assert.False(_parties.BeginLaunch(id, start + 1));
        Assert.False(_parties.BeginLaunch(id + 1, start));
        Assert.False(_parties.BeginLaunch(0, start));
        Assert.False(_parties.BeginLaunch(id, 0));
        Assert.True(_parties.BeginLaunch(id, start));
        Assert.False(_parties.BeginLaunch(id, start));
        Assert.DoesNotContain(_parties.TakeEvents(), e => e.Kind == PartyEventKind.StartCancelled);
    }

    [Fact]
    public void A_solo_start_after_the_launch_began_refuses_not_now_but_a_disconnect_cancels()
    {
        Ok(_parties.OpenReadyCheck(E, _tick));
        var start = _parties.StartIdOf(E);
        Ok(Answer(E, true, _tick));
        Assert.True(_parties.BeginLaunch(0, start));
        _parties.TakeEvents();
        Assert.Equal(PartyRefusal.StartLaunching, _parties.Answer(E, start, false, _tick));
        Assert.Empty(_parties.TakeEvents());
        Assert.Equal(PartyPhase.Starting, _parties.StartPhase(start));

        _parties.Disconnected(E, _tick);
        Assert.Equal(
            [new PartyEvent(PartyEventKind.StartCancelled, 0, E, Reason: PartyReason.Disconnected, StartId: start)],
            _parties.TakeEvents());
        Assert.Equal(0, _parties.PartyCount);
    }

    [Fact]
    public void A_removed_player_cannot_be_invited_back_by_any_member_until_the_cooldown_ends()
    {
        const long G = 32;
        Pair(A, B);
        Pair(A, C);
        Pair(A, G);
        Ok(_parties.Remove(A, G, _tick));
        Assert.Equal(PartyRefusal.InviteCooldown, _parties.Invite(B, G, _tick + 1));
        Assert.Equal(PartyRefusal.InviteCooldown, _parties.Invite(A, G, _tick + 1));
        Ok(_parties.Invite(D, G, _tick + 1));
        Assert.Equal(1, _parties.RemovalCooldownCount);

        var after = _tick + PartyLimits.DefaultReinviteCooldownTicks;
        Assert.Equal(PartyRefusal.InviteCooldown, _parties.Invite(C, G, after - 1));
        Ok(_parties.Invite(B, G, after));
        _parties.Update(after);
        Assert.Equal(0, _parties.RemovalCooldownCount);
    }

    [Fact]
    public void A_removal_cooldown_goes_with_its_party()
    {
        const long G = 32;
        Pair(A, B);
        Pair(A, G);
        Ok(_parties.Remove(A, G, _tick));
        Assert.Equal(1, _parties.RemovalCooldownCount);
        Ok(_parties.Leave(B, _tick));
        Assert.Equal(0, _parties.PartyCount);
        Assert.Equal(0, _parties.RemovalCooldownCount);
    }

    [Fact]
    public void A_held_invite_can_be_declined_and_starts_the_pair_cooldown()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        Ok(_parties.OpenReadyCheck(A, _tick));
        Ok(_parties.Invite(B, C, _tick));
        _parties.TakeEvents();

        Ok(_parties.Decline(C, B, _tick));
        Assert.Equal(new PartyEvent(PartyEventKind.InviteDeclined, id, C, B), Assert.Single(_parties.TakeEvents()));
        Assert.Equal(0, _parties.PendingInviteCount);
        Ok(Answer(A, false, _tick));
        Assert.DoesNotContain(_parties.TakeEvents(), e => e.Kind == PartyEventKind.InviteDelivered);
        Assert.Equal(PartyRefusal.InviteCooldown, _parties.Invite(B, C, _tick + 1));
        Ok(_parties.Invite(B, C, _tick + PartyLimits.DefaultReinviteCooldownTicks));
    }

    [Fact]
    public void A_hand_off_needs_the_launch_to_have_begun()
    {
        var id = ReadyCheck();
        foreach (var p in _parties.Roster(id)) Ok(Answer(p, true, _tick));
        var start = StartOf(id);
        _parties.TakeEvents();
        Assert.False(_parties.HandOff(id, start));
        Assert.Empty(_parties.TakeEvents());
        Assert.Equal(PartyPhase.Starting, _parties.StartPhase(start));
        Assert.True(_parties.IsFrozen(B));
        Assert.Equal(MemberPlace.Town, _parties.PlaceOf(B));

        Assert.True(_parties.BeginLaunch(id, start));
        Assert.True(_parties.HandOff(id, start));
        Assert.Equal(MemberPlace.Dungeon, _parties.PlaceOf(B));

        Ok(_parties.OpenReadyCheck(E, _tick));
        var solo = _parties.StartIdOf(E);
        Ok(Answer(E, true, _tick));
        Assert.False(_parties.HandOff(0, solo));
        Assert.True(LaunchAndHandOff(0, solo));
    }

    [Fact]
    public void A_dropped_leader_passes_the_lead_and_does_not_get_it_back()
    {
        var id = FullParty();
        InDungeon(id);
        _parties.Disconnected(A, _tick);
        Assert.Equal(B, _parties.LeaderOf(id));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.Dropped, id, A), new PartyEvent(PartyEventKind.LeaderChanged, id, B)],
            _parties.TakeEvents());
        Ok(_parties.Remove(B, C, _tick));
        Assert.True(_parties.Reconnected(A));
        Assert.Equal(B, _parties.LeaderOf(id));
        Assert.Equal([A, B, D], _parties.Roster(id));
    }

    [Fact]
    public void A_dropped_leader_keeps_the_lead_when_everyone_else_is_dropped()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        InDungeon(id);
        _parties.Disconnected(B, _tick);
        _parties.Disconnected(A, _tick);
        Assert.Equal(A, _parties.LeaderOf(id));
        Assert.DoesNotContain(_parties.TakeEvents(), e => e.Kind == PartyEventKind.LeaderChanged);
    }

    [Fact]
    public void A_disconnect_after_the_hand_off_drops_the_leader_and_passes_the_lead()
    {
        Pair(A, B);
        Pair(A, C);
        var id = _parties.PartyIdOf(A);
        Ok(_parties.OpenReadyCheck(A, _tick));
        foreach (var p in _parties.Roster(id)) Ok(Answer(p, true, _tick));
        var start = StartOf(id);
        Assert.True(_parties.BeginLaunch(id, start));
        Assert.True(_parties.HandOff(id, start));
        _parties.TakeEvents();

        _parties.Disconnected(A, _tick);
        Assert.Equal(
            [new PartyEvent(PartyEventKind.Dropped, id, A), new PartyEvent(PartyEventKind.LeaderChanged, id, B)],
            _parties.TakeEvents());
        Assert.Equal(B, _parties.LeaderOf(id));
    }

    [Fact]
    public void A_member_reconnecting_while_the_leader_is_dropped_takes_the_lead()
    {
        Pair(A, B);
        Pair(A, C);
        var id = _parties.PartyIdOf(A);
        InDungeon(id);
        _parties.Disconnected(A, _tick);
        Assert.Equal(B, _parties.LeaderOf(id));
        _parties.Disconnected(B, _tick);
        Assert.Equal(C, _parties.LeaderOf(id));
        _parties.Disconnected(C, _tick);
        Assert.Equal(C, _parties.LeaderOf(id));
        _parties.TakeEvents();

        Assert.True(_parties.Reconnected(A));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.Reconnected, id, A), new PartyEvent(PartyEventKind.LeaderChanged, id, A)],
            _parties.TakeEvents());
        Assert.Equal(A, _parties.LeaderOf(id));
    }

    [Fact]
    public void A_dropped_member_sent_back_connected_takes_a_dropped_leaders_lead()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        InDungeon(id);
        _parties.Disconnected(B, _tick);
        _parties.Disconnected(A, _tick);
        Assert.Equal(A, _parties.LeaderOf(id));
        _parties.TakeEvents();

        Assert.True(_parties.LeftDungeon(B, true, _tick));
        Assert.Equal(
            [new PartyEvent(PartyEventKind.ReturnedToTown, id, B), new PartyEvent(PartyEventKind.LeaderChanged, id, B)],
            _parties.TakeEvents());
        Assert.Equal(B, _parties.LeaderOf(id));
    }

    [Fact]
    public void A_leader_in_a_dungeon_cannot_open_a_ready_check()
    {
        Pair(A, B);
        var id = _parties.PartyIdOf(A);
        InDungeon(id);
        Assert.Equal(PartyRefusal.NotInTown, _parties.OpenReadyCheck(A, _tick + 10_000));
        Assert.True(_parties.LeftDungeon(B, true, _tick));
        Assert.Equal(PartyRefusal.NotInTown, _parties.OpenReadyCheck(A, _tick + 10_000));
        Assert.Equal(PartyPhase.Open, _parties.PhaseOf(id));
    }

    [Fact]
    public void Commands_past_the_budget_are_refused_without_an_event_and_the_budget_is_pruned()
    {
        for (var i = 0; i < PartyLimits.DefaultCommandBudget; i++)
            Assert.Equal(PartyRefusal.NoInvite, _parties.Decline(A, B, _tick));
        Assert.Equal(PartyRefusal.RateLimited, _parties.Invite(A, B, _tick));
        Assert.Equal(PartyRefusal.RateLimited, _parties.Leave(A, _tick + PartyLimits.DefaultCommandBudgetTicks - 1));
        Assert.Equal(PartyRefusal.RateLimited, _parties.OpenReadyCheck(A, _tick));
        Assert.Empty(_parties.TakeEvents());
        Assert.Equal(0, _parties.PendingInviteCount);
        Assert.Equal(0, _parties.PartyCount);

        // Another player's budget is their own; a new window starts afresh.
        Ok(_parties.Invite(B, C, _tick));
        Ok(_parties.Invite(A, B, _tick + PartyLimits.DefaultCommandBudgetTicks));
        Assert.Equal(2, _parties.CommandBudgetCount);

        _parties.Update(_tick + 2 * PartyLimits.DefaultCommandBudgetTicks);
        Assert.Equal(0, _parties.CommandBudgetCount);
    }

    [Fact]
    public void Each_player_command_counts_toward_the_budget()
    {
        var parties = new PartyRegistry(new PartyLimits { CommandBudget = 1 });
        Assert.Equal(PartyRefusal.NoInvite, parties.Accept(A, B, _tick));
        Assert.Equal(PartyRefusal.RateLimited, parties.Accept(A, B, _tick));
        Assert.Equal(PartyRefusal.NotInParty, parties.Leave(C, _tick));
        Assert.Equal(PartyRefusal.RateLimited, parties.Remove(C, A, _tick));
        Assert.Equal(PartyRefusal.NotInParty, parties.Answer(D, 1, true, _tick));
        Assert.Equal(PartyRefusal.RateLimited, parties.Answer(D, 1, false, _tick));
    }

    [Fact]
    public void An_accept_refused_as_full_keeps_the_invite_until_a_slot_opens()
    {
        Pair(A, B);
        Pair(A, C);
        Ok(_parties.Invite(A, D, _tick));
        Ok(_parties.Invite(B, E, _tick));
        Ok(_parties.Accept(D, A, _tick));
        var id = _parties.PartyIdOf(A);

        Assert.Equal(PartyRefusal.PartyFull, _parties.Accept(E, B, _tick + 1));
        Assert.Equal(1, _parties.PendingInviteCount);
        Ok(_parties.Leave(C, _tick + 2));
        Ok(_parties.Accept(E, B, _tick + 3));
        Assert.Equal([A, B, D, E], _parties.Roster(id));
    }
}
