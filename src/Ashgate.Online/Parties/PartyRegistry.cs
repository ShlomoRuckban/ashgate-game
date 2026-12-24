namespace Ashgate.Online.Parties;

/// <summary>One member as the registry holds it; <paramref name="Ready"/> only during a ready check or start.</summary>
public readonly record struct PartyMemberState(long Player, MemberPlace Place, bool Dropped, bool Ready);

/// <summary>
/// The town's parties: invites, membership, the lead, the archway's ready check and the frozen start until the dungeon
/// handoff, and members dropped from a dungeon. Players are server player ids. Every action takes the server tick and
/// returns why it was refused (<see cref="PartyRefusal.None"/> when done); what it changed is queued for
/// <see cref="TakeEvents"/>, in the order it happened. A party's members are kept in join order and the first one leads,
/// so the lead passes to the longest-standing member.
/// </summary>
public sealed class PartyRegistry
{
    private sealed class Member(long player)
    {
        public long Player { get; } = player;
        public MemberPlace Place { get; set; } = MemberPlace.Town;
        public bool Dropped { get; set; }
        public bool Ready { get; set; }
    }

    private sealed class Party(long id)
    {
        public long Id { get; } = id;
        public List<Member> Members { get; } = [];
        public PartyPhase Phase { get; set; } = PartyPhase.Open;
        public long? LastCheckTick { get; set; }
        public long Leader => Members[0].Player;
        public Member? Find(long player) => Members.Find(m => m.Player == player);
    }

    private sealed class PendingInvite(long inviter, long invitee)
    {
        public long Inviter { get; } = inviter;
        public long Invitee { get; } = invitee;
        /// <summary>Not delivered yet: the inviter's party is starting.</summary>
        public bool Held { get; set; }
        public long ExpiresTick { get; set; }
    }

    private readonly PartyLimits _limits;
    private readonly Dictionary<long, Party> _parties = [];
    private readonly Dictionary<long, Party> _partyOf = [];
    private readonly List<PendingInvite> _invites = [];
    private readonly List<PartyEvent> _events = [];
    private long _nextPartyId = 1;

    public PartyRegistry(PartyLimits? limits = null) => _limits = (limits ?? new PartyLimits()).Sanitized();

    public PartyLimits Limits => _limits;

    public int PartyCount => _parties.Count;

    /// <summary>Invites waiting for an answer or held, across all players.</summary>
    public int PendingInviteCount => _invites.Count;

    /// <summary>The events since the last call, oldest first.</summary>
    public IReadOnlyList<PartyEvent> TakeEvents()
    {
        var taken = _events.ToArray();
        _events.Clear();
        return taken;
    }

    /// <summary>The id of <paramref name="player"/>'s party, or 0.</summary>
    public long PartyIdOf(long player) => _partyOf.TryGetValue(player, out var p) ? p.Id : 0;

    /// <summary>Every member of <paramref name="player"/>'s party (the player included) in join order, or none: the party lookup for chat routing.</summary>
    public IReadOnlyList<long> MembersOf(long player) =>
        _partyOf.TryGetValue(player, out var p) ? p.Members.ConvertAll(m => m.Player) : [];

    /// <summary>The members' ids in join order (the leader first), or none for an unknown party: the roster for a dungeon start.</summary>
    public IReadOnlyList<long> Roster(long partyId) =>
        _parties.TryGetValue(partyId, out var p) ? p.Members.ConvertAll(m => m.Player) : [];

    public IReadOnlyList<PartyMemberState> Members(long partyId) =>
        _parties.TryGetValue(partyId, out var p) ? p.Members.ConvertAll(m => new PartyMemberState(m.Player, m.Place, m.Dropped, m.Ready)) : [];

    /// <summary>The leader's id, or 0 for an unknown party.</summary>
    public long LeaderOf(long partyId) => _parties.TryGetValue(partyId, out var p) ? p.Leader : 0;

    public PartyPhase PhaseOf(long partyId) => _parties.TryGetValue(partyId, out var p) ? p.Phase : PartyPhase.Open;

    /// <summary>Whether <paramref name="player"/>'s party is in a ready check or a start (item and skill requests refused, trades cancelled).</summary>
    public bool IsFrozen(long player) => _partyOf.TryGetValue(player, out var p) && p.Phase != PartyPhase.Open;

    /// <summary>
    /// <paramref name="inviter"/> invites <paramref name="invitee"/> to their party (a new one if they have none). An invite from a
    /// party that is starting is held and reaches the invited player once the start ends.
    /// </summary>
    public PartyRefusal Invite(long inviter, long invitee, long tick)
    {
        if (inviter == invitee) return PartyRefusal.Self;
        if (_partyOf.ContainsKey(invitee)) return PartyRefusal.TargetInParty;
        _partyOf.TryGetValue(inviter, out var party);
        if (party is not null && party.Members.Count >= _limits.MaxMembers) return PartyRefusal.PartyFull;
        if (FindInvite(inviter, invitee) is not null) return PartyRefusal.AlreadyInvited;
        if (_invites.Count(i => i.Inviter == inviter) >= _limits.MaxPendingInvites
            || _invites.Count(i => i.Invitee == invitee) >= _limits.MaxPendingInvites) return PartyRefusal.TooManyInvites;

        var invite = new PendingInvite(inviter, invitee);
        _invites.Add(invite);
        if (party is { Phase: not PartyPhase.Open })
        {
            invite.Held = true;
            Emit(new PartyEvent(PartyEventKind.InviteHeld, party.Id, invitee, inviter));
        }
        else Deliver(invite, tick);
        return PartyRefusal.None;
    }

    /// <summary><paramref name="invitee"/> accepts <paramref name="inviter"/>'s invite and joins the inviter's party as it is now.</summary>
    public PartyRefusal Accept(long invitee, long inviter, long tick)
    {
        var invite = FindInvite(inviter, invitee);
        if (invite is null || invite.Held) return PartyRefusal.NoInvite;
        if (tick >= invite.ExpiresTick)
        {
            Expire(invite);
            return PartyRefusal.InviteExpired;
        }
        if (_partyOf.ContainsKey(invitee)) return PartyRefusal.AlreadyInParty;
        _partyOf.TryGetValue(inviter, out var party);
        if (party is { Phase: not PartyPhase.Open }) return PartyRefusal.PartyStarting;
        if (party is not null && party.Members.Count >= _limits.MaxMembers) return PartyRefusal.PartyFull;

        _invites.Remove(invite);
        if (party is null)
        {
            party = new Party(_nextPartyId++);
            _parties.Add(party.Id, party);
            Join(party, inviter);
            Emit(new PartyEvent(PartyEventKind.Formed, party.Id, inviter, invitee));
            CancelInvitesTo(inviter, PartyReason.JoinedParty);
        }
        Join(party, invitee);
        Emit(new PartyEvent(PartyEventKind.Joined, party.Id, invitee, inviter));
        CancelInvitesTo(invitee, PartyReason.JoinedParty);
        return PartyRefusal.None;
    }

    public PartyRefusal Decline(long invitee, long inviter, long tick)
    {
        var invite = FindInvite(inviter, invitee);
        if (invite is null || invite.Held) return PartyRefusal.NoInvite;
        if (tick >= invite.ExpiresTick)
        {
            Expire(invite);
            return PartyRefusal.InviteExpired;
        }
        _invites.Remove(invite);
        Emit(new PartyEvent(PartyEventKind.InviteDeclined, PartyIdOf(inviter), invitee, inviter));
        return PartyRefusal.None;
    }

    /// <summary>Removes delivered invites that ran out.</summary>
    public void Update(long tick)
    {
        for (var i = _invites.Count - 1; i >= 0; i--)
            if (!_invites[i].Held && tick >= _invites[i].ExpiresTick) Expire(_invites[i]);
    }

    /// <summary><paramref name="player"/> leaves their party (<c>/leave</c>); during a start the start is cancelled first.</summary>
    public PartyRefusal Leave(long player, long tick)
    {
        if (!_partyOf.TryGetValue(player, out var party)) return PartyRefusal.NotInParty;
        RemoveMember(party, player, PartyReason.Left, tick);
        return PartyRefusal.None;
    }

    /// <summary>The leader removes <paramref name="target"/> (<c>/remove</c>); during a start the start is cancelled first.</summary>
    public PartyRefusal Remove(long leader, long target, long tick)
    {
        if (!_partyOf.TryGetValue(leader, out var party)) return PartyRefusal.NotInParty;
        if (party.Leader != leader) return PartyRefusal.NotLeader;
        if (target == leader) return PartyRefusal.Self;
        if (party.Find(target) is null) return PartyRefusal.TargetNotInParty;
        RemoveMember(party, target, PartyReason.Removed, tick);
        return PartyRefusal.None;
    }

    /// <summary>The leader walked into the archway: opens a ready check if every member is in town and the cooldown has passed.</summary>
    public PartyRefusal OpenReadyCheck(long leader, long tick)
    {
        if (!_partyOf.TryGetValue(leader, out var party)) return PartyRefusal.NotInParty;
        if (party.Leader != leader) return PartyRefusal.NotLeader;
        if (party.Phase != PartyPhase.Open) return PartyRefusal.PartyStarting;
        if (party.Members.Exists(m => m.Place != MemberPlace.Town || m.Dropped)) return PartyRefusal.MembersAway;
        if (party.LastCheckTick is { } last && tick - last < _limits.ReadyCheckCooldownTicks) return PartyRefusal.ReadyCheckCooldown;

        party.Phase = PartyPhase.ReadyCheck;
        party.LastCheckTick = tick;
        foreach (var m in party.Members) m.Ready = false;
        Emit(new PartyEvent(PartyEventKind.ReadyCheckOpened, party.Id, leader));
        return PartyRefusal.None;
    }

    /// <summary>A member answers the ready check: Ready, or "not now", which cancels the start (also after everyone was ready) and keeps every member.</summary>
    public PartyRefusal Answer(long player, bool ready, long tick)
    {
        if (!_partyOf.TryGetValue(player, out var party)) return PartyRefusal.NotInParty;
        if (party.Phase == PartyPhase.Open) return PartyRefusal.NoReadyCheck;
        if (!ready)
        {
            CancelStart(party, player, PartyReason.NotNow, tick);
            return PartyRefusal.None;
        }
        var member = party.Find(player)!;
        if (member.Ready) return PartyRefusal.AlreadyReady;
        member.Ready = true;
        Emit(new PartyEvent(PartyEventKind.MemberReady, party.Id, player));
        if (party.Members.TrueForAll(m => m.Ready))
        {
            party.Phase = PartyPhase.Starting;
            Emit(new PartyEvent(PartyEventKind.StartReady, party.Id, party.Leader));
        }
        return PartyRefusal.None;
    }

    /// <summary>The dungeon took the party: the members are in the dungeon and thaw. False unless the party's start is ready.</summary>
    public bool HandOff(long partyId, long tick)
    {
        if (!_parties.TryGetValue(partyId, out var party) || party.Phase != PartyPhase.Starting) return false;
        party.Phase = PartyPhase.Open;
        foreach (var m in party.Members)
        {
            m.Place = MemberPlace.Dungeon;
            m.Ready = false;
        }
        Emit(new PartyEvent(PartyEventKind.HandedOff, party.Id, party.Leader));
        DeliverHeld(party, tick);
        return true;
    }

    /// <summary>The server cancels a ready check or start (for example, saves that didn't settle). False when none runs.</summary>
    public bool CancelStart(long partyId, long tick)
    {
        if (!_parties.TryGetValue(partyId, out var party) || party.Phase == PartyPhase.Open) return false;
        CancelStart(party, 0, PartyReason.StartFailed, tick);
        return true;
    }

    /// <summary>
    /// <paramref name="player"/>'s connection ended. Their invites go. A member in town leaves the party (cancelling a start first);
    /// one in a dungeon stays a member, dropped, until <see cref="Reconnected"/> or <see cref="ReconnectWindowEnded"/>.
    /// </summary>
    public void Disconnected(long player, long tick)
    {
        CancelInvitesOf(player, PartyReason.Disconnected);
        if (!_partyOf.TryGetValue(player, out var party)) return;
        var member = party.Find(player)!;
        if (member.Place == MemberPlace.Dungeon)
        {
            if (member.Dropped) return;
            member.Dropped = true;
            Emit(new PartyEvent(PartyEventKind.Dropped, party.Id, player));
        }
        else RemoveMember(party, player, PartyReason.Disconnected, tick);
    }

    /// <summary>A dropped member is back in the dungeon within its window. False unless the player is a dropped member.</summary>
    public bool Reconnected(long player)
    {
        if (!_partyOf.TryGetValue(player, out var party) || party.Find(player) is not { Dropped: true } member) return false;
        member.Dropped = false;
        Emit(new PartyEvent(PartyEventKind.Reconnected, party.Id, player));
        return true;
    }

    /// <summary>A dropped member's reconnect window ended: they leave the party. False unless the player is a dropped member.</summary>
    public bool ReconnectWindowEnded(long player, long tick)
    {
        if (!_partyOf.TryGetValue(player, out var party) || party.Find(player) is not { Dropped: true }) return false;
        RemoveMember(party, player, PartyReason.ReconnectWindowEnded, tick);
        return true;
    }

    /// <summary>A connected member in a dungeon is back in town. False unless the player is such a member.</summary>
    public bool ReturnedToTown(long player)
    {
        if (!_partyOf.TryGetValue(player, out var party)
            || party.Find(player) is not { Place: MemberPlace.Dungeon, Dropped: false } member) return false;
        member.Place = MemberPlace.Town;
        Emit(new PartyEvent(PartyEventKind.ReturnedToTown, party.Id, player));
        return true;
    }

    private void Emit(PartyEvent e) => _events.Add(e);

    private PendingInvite? FindInvite(long inviter, long invitee) => _invites.Find(i => i.Inviter == inviter && i.Invitee == invitee);

    private void Join(Party party, long player)
    {
        party.Members.Add(new Member(player));
        _partyOf[player] = party;
    }

    private void Deliver(PendingInvite invite, long tick)
    {
        invite.Held = false;
        invite.ExpiresTick = tick + _limits.InviteExpiryTicks;
        Emit(new PartyEvent(PartyEventKind.InviteDelivered, PartyIdOf(invite.Inviter), invite.Invitee, invite.Inviter, ExpiresTick: invite.ExpiresTick));
    }

    private void Expire(PendingInvite invite)
    {
        _invites.Remove(invite);
        Emit(new PartyEvent(PartyEventKind.InviteExpired, PartyIdOf(invite.Inviter), invite.Invitee, invite.Inviter));
    }

    private void CancelInvitesTo(long invitee, PartyReason reason) => CancelWhere(i => i.Invitee == invitee, reason);

    private void CancelInvitesOf(long player, PartyReason reason) => CancelWhere(i => i.Inviter == player || i.Invitee == player, reason);

    private void CancelWhere(Predicate<PendingInvite> match, PartyReason reason)
    {
        foreach (var invite in _invites.FindAll(match))
        {
            _invites.Remove(invite);
            Emit(new PartyEvent(PartyEventKind.InviteCancelled, PartyIdOf(invite.Inviter), invite.Invitee, invite.Inviter, reason));
        }
    }

    private void DeliverHeld(Party party, long tick)
    {
        foreach (var invite in _invites.FindAll(i => i.Held && party.Find(i.Inviter) is not null)) Deliver(invite, tick);
    }

    private void CancelStart(Party party, long cause, PartyReason reason, long tick)
    {
        party.Phase = PartyPhase.Open;
        foreach (var m in party.Members) m.Ready = false;
        Emit(new PartyEvent(PartyEventKind.StartCancelled, party.Id, cause, Reason: reason));
        DeliverHeld(party, tick);
    }

    private void RemoveMember(Party party, long player, PartyReason reason, long tick)
    {
        if (party.Phase != PartyPhase.Open) CancelStart(party, player, reason, tick);
        var wasLeader = party.Leader == player;
        party.Members.RemoveAll(m => m.Player == player);
        _partyOf.Remove(player);
        Emit(new PartyEvent(PartyEventKind.Left, party.Id, player, Reason: reason));
        if (party.Members.Count == 1)
        {
            var last = party.Members[0].Player;
            party.Members.Clear();
            _partyOf.Remove(last);
            _parties.Remove(party.Id);
            Emit(new PartyEvent(PartyEventKind.Dissolved, party.Id, last));
        }
        else if (wasLeader) Emit(new PartyEvent(PartyEventKind.LeaderChanged, party.Id, party.Leader));
    }
}
