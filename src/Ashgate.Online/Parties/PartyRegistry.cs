using Ashgate.Online.Chat;

namespace Ashgate.Online.Parties;

/// <summary>One member as the registry holds it; <paramref name="Ready"/> only during a ready check or start.</summary>
public readonly record struct PartyMemberState(long Player, MemberPlace Place, bool Dropped, bool Ready);

/// <summary>
/// The town's parties: invites, membership, the lead, the archway's ready check and the frozen start until the dungeon
/// handoff (for a party, or solo for a player in no party), where every player is (town or a dungeon), and members dropped
/// from a dungeon. Players are server player ids; a player the registry hasn't seen go into a dungeon is in town. Every
/// action takes the server tick and returns why it was refused (<see cref="PartyRefusal.None"/> when done); what it changed
/// is queued for <see cref="TakeEvents"/>, in the order it happened. Members are kept in join order; when the leader leaves,
/// the lead passes to the longest-standing connected member, or to a dropped one when nobody else is left. A leader dropped
/// from a dungeon passes the lead the same way (kept when everyone else is dropped too) and doesn't get it back on reconnect;
/// a member reconnecting while the leader is dropped takes the lead.
/// Player commands are counted against a per-player budget first (<see cref="PartyRefusal.RateLimited"/>, no event).
/// </summary>
public sealed class PartyRegistry : IPartyLookup
{
    private sealed class Member(long player)
    {
        public long Player { get; } = player;
        public bool Dropped { get; set; }
        public bool Ready { get; set; }
    }

    private sealed class Party(long id, bool solo)
    {
        public long Id { get; } = id;
        /// <summary>A solo start: exists only from its ready check to its handoff or cancel.</summary>
        public bool Solo { get; } = solo;
        public List<Member> Members { get; } = [];
        public PartyPhase Phase { get; set; } = PartyPhase.Open;
        public long? LastCheckTick { get; set; }
        public long Leader { get; set; }
        /// <summary>The running start's id, 0 when the phase is open.</summary>
        public long StartId { get; set; }
        /// <summary>The start's launch began (<see cref="BeginLaunch"/>): answers are refused from then on.</summary>
        public bool Launched { get; set; }
        public Member? Find(long player) => Members.Find(m => m.Player == player);
    }

    private sealed class PendingInvite(long inviter, long invitee)
    {
        public long Inviter { get; } = inviter;
        public long Invitee { get; } = invitee;
        /// <summary>Not delivered yet: the inviter's party is starting.</summary>
        public bool Held { get; set; }
        public long ExpiresTick { get; set; }
        public bool Live(long tick) => Held || tick < ExpiresTick;
    }

    private sealed class Budget
    {
        public long WindowStart { get; set; }
        public int Used { get; set; }
    }

    private readonly PartyLimits _limits;
    private readonly Dictionary<long, Budget> _budgets = [];
    private readonly Dictionary<long, Party> _parties = [];
    private readonly Dictionary<long, Party> _partyOf = [];
    private readonly HashSet<long> _inDungeon = [];
    private readonly List<PendingInvite> _invites = [];
    private readonly Dictionary<(long Inviter, long Invitee), long> _reinviteAfter = [];
    private readonly Dictionary<(long Party, long Player), long> _removedFrom = [];
    private readonly Dictionary<long, long> _soloCheckTick = [];
    private readonly List<PartyEvent> _events = [];
    private long _nextPartyId = 1;
    private long _nextStartId = 1;
    private readonly Dictionary<long, Party> _starts = [];

    public PartyRegistry(PartyLimits? limits = null) => _limits = (limits ?? new PartyLimits()).Sanitized();

    public PartyLimits Limits => _limits;

    /// <summary>Parties, solo starts included.</summary>
    public int PartyCount => _parties.Count;

    /// <summary>Invites waiting for an answer or held, across all players.</summary>
    public int PendingInviteCount => _invites.Count;

    /// <summary>Players the registry holds as in a dungeon.</summary>
    public int InDungeonCount => _inDungeon.Count;

    /// <summary>Players removed from a party who that party's members can't invite back yet.</summary>
    public int RemovalCooldownCount => _removedFrom.Count;

    /// <summary>Players with a command budget window still running.</summary>
    public int CommandBudgetCount => _budgets.Count;

    /// <summary>The events since the last call, oldest first.</summary>
    public IReadOnlyList<PartyEvent> TakeEvents()
    {
        var taken = _events.ToArray();
        _events.Clear();
        return taken;
    }

    public MemberPlace PlaceOf(long player) => _inDungeon.Contains(player) ? MemberPlace.Dungeon : MemberPlace.Town;

    /// <summary>The id of <paramref name="player"/>'s party, or 0 (also during a solo start).</summary>
    public long PartyIdOf(long player) => _partyOf.TryGetValue(player, out var p) && !p.Solo ? p.Id : 0;

    /// <summary>The id of the ready check or start <paramref name="player"/> is in (their party's or their solo start), or 0.</summary>
    public long StartIdOf(long player) => _partyOf.TryGetValue(player, out var p) ? p.StartId : 0;

    /// <summary>The players of a running ready check or start in join order, or none: the roster for a dungeon start.</summary>
    public IReadOnlyList<long> StartRoster(long startId) =>
        _starts.TryGetValue(startId, out var p) ? p.Members.ConvertAll(m => m.Player) : [];

    /// <summary>A start's phase; <see cref="PartyPhase.Open"/> once it ended or for an unknown id.</summary>
    public PartyPhase StartPhase(long startId) => _starts.TryGetValue(startId, out var p) ? p.Phase : PartyPhase.Open;

    /// <summary>
    /// Every member of <paramref name="player"/>'s party (the player included) in join order, or none (also during a solo start):
    /// the party lookup for chat routing.
    /// </summary>
    public IReadOnlyList<long> MembersOf(long player) =>
        _partyOf.TryGetValue(player, out var p) && !p.Solo ? p.Members.ConvertAll(m => m.Player) : [];

    IReadOnlyCollection<long> IPartyLookup.MembersOf(long playerId) => MembersOf(playerId);

    /// <summary>The members' ids in join order, or none for an unknown party.</summary>
    public IReadOnlyList<long> Roster(long partyId) =>
        _parties.TryGetValue(partyId, out var p) ? p.Members.ConvertAll(m => m.Player) : [];

    public IReadOnlyList<PartyMemberState> Members(long partyId) =>
        _parties.TryGetValue(partyId, out var p) ? p.Members.ConvertAll(m => new PartyMemberState(m.Player, PlaceOf(m.Player), m.Dropped, m.Ready)) : [];

    /// <summary>The leader's id, or 0 for an unknown party.</summary>
    public long LeaderOf(long partyId) => _parties.TryGetValue(partyId, out var p) ? p.Leader : 0;

    public PartyPhase PhaseOf(long partyId) => _parties.TryGetValue(partyId, out var p) ? p.Phase : PartyPhase.Open;

    /// <summary>Whether <paramref name="player"/>'s party or solo start is in a ready check or a start (item and skill requests refused, trades cancelled).</summary>
    public bool IsFrozen(long player) => _partyOf.TryGetValue(player, out var p) && p.Phase != PartyPhase.Open;

    /// <summary>
    /// <paramref name="inviter"/> invites <paramref name="invitee"/> to their party (a new one if they have none); both must be in
    /// town. An invite from a party that is starting is held and reaches the invited player once the start is cancelled.
    /// </summary>
    public PartyRefusal Invite(long inviter, long invitee, long tick)
    {
        if (OverBudget(inviter, tick)) return PartyRefusal.RateLimited;
        if (inviter == invitee) return PartyRefusal.Self;
        if (_inDungeon.Contains(inviter)) return PartyRefusal.NotInTown;
        if (_inDungeon.Contains(invitee)) return PartyRefusal.TargetAway;
        if (_partyOf.TryGetValue(invitee, out var theirs)) return theirs.Solo ? PartyRefusal.PartyStarting : PartyRefusal.TargetInParty;
        _partyOf.TryGetValue(inviter, out var party);
        if (party is not null && !party.Solo && party.Members.Count >= _limits.MaxMembers) return PartyRefusal.PartyFull;
        if (FindInvite(inviter, invitee) is { } old)
        {
            if (old.Live(tick)) return PartyRefusal.AlreadyInvited;
            Expire(old);
        }
        if (_reinviteAfter.TryGetValue((inviter, invitee), out var after) && tick < after) return PartyRefusal.InviteCooldown;
        if (party is { Solo: false } && _removedFrom.TryGetValue((party.Id, invitee), out var until) && tick < until) return PartyRefusal.InviteCooldown;
        if (_invites.Count(i => i.Inviter == inviter && i.Live(tick)) >= _limits.MaxPendingInvites
            || _invites.Count(i => i.Invitee == invitee && i.Live(tick)) >= _limits.MaxPendingInvites) return PartyRefusal.TooManyInvites;

        var invite = new PendingInvite(inviter, invitee);
        _invites.Add(invite);
        if (party is { Phase: not PartyPhase.Open })
        {
            invite.Held = true;
            Emit(new PartyEvent(PartyEventKind.InviteHeld, PublicId(party), invitee, inviter));
        }
        else Deliver(invite, tick);
        return PartyRefusal.None;
    }

    /// <summary><paramref name="invitee"/> accepts <paramref name="inviter"/>'s invite and joins the inviter's party as it is now.</summary>
    public PartyRefusal Accept(long invitee, long inviter, long tick)
    {
        if (OverBudget(invitee, tick)) return PartyRefusal.RateLimited;
        var invite = FindInvite(inviter, invitee);
        if (invite is null || invite.Held) return PartyRefusal.NoInvite;
        if (!invite.Live(tick))
        {
            Expire(invite);
            return PartyRefusal.InviteExpired;
        }
        if (_inDungeon.Contains(invitee)) return PartyRefusal.NotInTown;
        if (_inDungeon.Contains(inviter)) return PartyRefusal.TargetAway;
        if (_partyOf.TryGetValue(invitee, out var own)) return own.Solo ? PartyRefusal.PartyStarting : PartyRefusal.AlreadyInParty;
        _partyOf.TryGetValue(inviter, out var party);
        if (party is { Phase: not PartyPhase.Open }) return PartyRefusal.PartyStarting;
        if (party is not null && party.Members.Count >= _limits.MaxMembers) return PartyRefusal.PartyFull;

        _invites.Remove(invite);
        if (party is null)
        {
            party = NewParty(solo: false);
            Join(party, inviter);
            party.Leader = inviter;
            Emit(new PartyEvent(PartyEventKind.Formed, PublicId(party), inviter, invitee));
            CancelWhere(i => i.Invitee == inviter, PartyReason.JoinedParty);
        }
        Join(party, invitee);
        Emit(new PartyEvent(PartyEventKind.Joined, PublicId(party), invitee, inviter));
        CancelWhere(i => i.Invitee == invitee || i.Inviter == invitee, PartyReason.JoinedParty, invitee, tick);
        return PartyRefusal.None;
    }

    /// <summary><paramref name="invitee"/> declines <paramref name="inviter"/>'s invite, delivered or held; the pair's re-invite cooldown starts.</summary>
    public PartyRefusal Decline(long invitee, long inviter, long tick)
    {
        if (OverBudget(invitee, tick)) return PartyRefusal.RateLimited;
        var invite = FindInvite(inviter, invitee);
        if (invite is null) return PartyRefusal.NoInvite;
        if (!invite.Live(tick))
        {
            Expire(invite);
            return PartyRefusal.InviteExpired;
        }
        _invites.Remove(invite);
        _reinviteAfter[(inviter, invitee)] = tick + _limits.ReinviteCooldownTicks;
        Emit(new PartyEvent(PartyEventKind.InviteDeclined, PartyIdOf(inviter), invitee, inviter));
        return PartyRefusal.None;
    }

    /// <summary>Removes delivered invites that ran out, cooldowns that are over and ended command budget windows.</summary>
    public void Update(long tick)
    {
        foreach (var (player, budget) in _budgets.ToArray())
            if (tick - budget.WindowStart >= _limits.CommandBudgetTicks) _budgets.Remove(player);
        for (var i = _invites.Count - 1; i >= 0; i--)
            if (!_invites[i].Live(tick)) Expire(_invites[i]);
        foreach (var (pair, after) in _reinviteAfter.ToArray())
            if (tick >= after) _reinviteAfter.Remove(pair);
        foreach (var (removal, until) in _removedFrom.ToArray())
            if (tick >= until) _removedFrom.Remove(removal);
        foreach (var (player, last) in _soloCheckTick.ToArray())
            if (tick - last >= _limits.ReadyCheckCooldownTicks) _soloCheckTick.Remove(player);
    }

    /// <summary><paramref name="player"/> leaves their party (<c>/leave</c>); during a start the start is cancelled first.</summary>
    public PartyRefusal Leave(long player, long tick)
    {
        if (OverBudget(player, tick)) return PartyRefusal.RateLimited;
        if (!_partyOf.TryGetValue(player, out var party) || party.Solo) return PartyRefusal.NotInParty;
        RemoveMember(party, player, PartyReason.Left, tick);
        return PartyRefusal.None;
    }

    /// <summary>
    /// The leader removes <paramref name="target"/> (<c>/remove</c>); during a start the start is cancelled first. No member of the
    /// party can invite them back for the re-invite cooldown; that entry goes when the party dissolves (in a party of two the
    /// removal dissolves it, so there is none).
    /// </summary>
    public PartyRefusal Remove(long leader, long target, long tick)
    {
        if (OverBudget(leader, tick)) return PartyRefusal.RateLimited;
        if (!_partyOf.TryGetValue(leader, out var party) || party.Solo) return PartyRefusal.NotInParty;
        if (party.Leader != leader) return PartyRefusal.NotLeader;
        if (target == leader) return PartyRefusal.Self;
        if (party.Find(target) is null) return PartyRefusal.TargetNotInParty;
        RemoveMember(party, target, PartyReason.Removed, tick);
        if (_parties.ContainsKey(party.Id)) _removedFrom[(party.Id, target)] = tick + _limits.ReinviteCooldownTicks;
        return PartyRefusal.None;
    }

    /// <summary>
    /// The leader (or a player in no party, for a solo start) walked into the archway: opens a ready check if every member is in
    /// town and connected and the cooldown has passed.
    /// </summary>
    public PartyRefusal OpenReadyCheck(long leader, long tick)
    {
        if (OverBudget(leader, tick)) return PartyRefusal.RateLimited;
        if (!_partyOf.TryGetValue(leader, out var party))
        {
            if (_inDungeon.Contains(leader)) return PartyRefusal.NotInTown;
            if (_soloCheckTick.TryGetValue(leader, out var soloLast) && tick - soloLast < _limits.ReadyCheckCooldownTicks) return PartyRefusal.ReadyCheckCooldown;
            party = NewParty(solo: true);
            Join(party, leader);
            party.Leader = leader;
            _soloCheckTick[leader] = tick;
        }
        else
        {
            if (party.Solo) return PartyRefusal.PartyStarting;
            if (party.Leader != leader) return PartyRefusal.NotLeader;
            if (_inDungeon.Contains(leader)) return PartyRefusal.NotInTown;
            if (party.Phase != PartyPhase.Open) return PartyRefusal.PartyStarting;
            if (party.Members.Exists(m => _inDungeon.Contains(m.Player) || m.Dropped)) return PartyRefusal.MembersAway;
            if (party.LastCheckTick is { } last && tick - last < _limits.ReadyCheckCooldownTicks) return PartyRefusal.ReadyCheckCooldown;
        }

        party.Phase = PartyPhase.ReadyCheck;
        party.LastCheckTick = tick;
        party.StartId = _nextStartId++;
        _starts.Add(party.StartId, party);
        foreach (var m in party.Members) m.Ready = false;
        Emit(new PartyEvent(PartyEventKind.ReadyCheckOpened, PublicId(party), leader, StartId: party.StartId));
        return PartyRefusal.None;
    }

    /// <summary>
    /// A member answers ready check <paramref name="startId"/>: Ready, or "not now", which cancels the start (also after everyone
    /// was ready) and keeps every member. An answer for another start (an earlier one) is refused as
    /// <see cref="PartyRefusal.NoReadyCheck"/>, and one after <see cref="BeginLaunch"/> as <see cref="PartyRefusal.StartLaunching"/>.
    /// </summary>
    public PartyRefusal Answer(long player, long startId, bool ready, long tick)
    {
        if (OverBudget(player, tick)) return PartyRefusal.RateLimited;
        if (!_partyOf.TryGetValue(player, out var party)) return PartyRefusal.NotInParty;
        if (party.Phase == PartyPhase.Open || party.StartId != startId) return PartyRefusal.NoReadyCheck;
        if (party.Launched) return PartyRefusal.StartLaunching;
        if (!ready)
        {
            CancelStart(party, player, PartyReason.NotNow, tick);
            return PartyRefusal.None;
        }
        var member = party.Find(player)!;
        if (member.Ready) return PartyRefusal.AlreadyReady;
        member.Ready = true;
        Emit(new PartyEvent(PartyEventKind.MemberReady, PublicId(party), player, StartId: party.StartId));
        if (party.Members.TrueForAll(m => m.Ready))
        {
            party.Phase = PartyPhase.Starting;
            Emit(new PartyEvent(PartyEventKind.StartReady, PublicId(party), party.Leader, StartId: party.StartId));
        }
        return PartyRefusal.None;
    }

    /// <summary>
    /// The countdown of start <paramref name="startId"/> ended and its launch began: answers are refused from now on, so only a
    /// leave, a disconnect, a removal or the server's cancel still ends it. False, changing nothing, unless that start is ready,
    /// not launched yet and is <paramref name="partyId"/>'s (0 for solo).
    /// </summary>
    public bool BeginLaunch(long partyId, long startId)
    {
        if (FindStart(partyId, startId) is not { Phase: PartyPhase.Starting, Launched: false } party) return false;
        party.Launched = true;
        return true;
    }

    /// <summary>
    /// The dungeon took start <paramref name="startId"/>: its players are in the dungeon and thaw, and every invite they sent or
    /// got is cancelled. False, changing nothing, unless that start runs, its launch began (<see cref="BeginLaunch"/>) and it is
    /// <paramref name="partyId"/>'s (0 for solo).
    /// </summary>
    public bool HandOff(long partyId, long startId)
    {
        if (FindStart(partyId, startId) is not { Phase: PartyPhase.Starting, Launched: true } party) return false;
        EndStart(party);
        foreach (var m in party.Members)
        {
            _inDungeon.Add(m.Player);
            m.Ready = false;
        }
        Emit(new PartyEvent(PartyEventKind.HandedOff, PublicId(party), party.Leader, StartId: startId));
        CancelWhere(i => party.Find(i.Inviter) is not null || party.Find(i.Invitee) is not null, PartyReason.EnteredDungeon);
        if (party.Solo) Drop(party);
        return true;
    }

    /// <summary>
    /// The server cancels start <paramref name="startId"/> of <paramref name="partyId"/> (0 for solo) for <paramref name="reason"/>,
    /// one of the server's own (<see cref="IsServerReason"/>; any other counts as <see cref="PartyReason.StartFailed"/>). False,
    /// changing nothing, unless that start runs.
    /// </summary>
    public bool CancelStart(long partyId, long startId, long tick, PartyReason reason = PartyReason.StartFailed)
    {
        if (FindStart(partyId, startId) is not { } party) return false;
        CancelStart(party, 0, IsServerReason(reason) ? reason : PartyReason.StartFailed, tick);
        return true;
    }

    /// <summary>A reason only the server cancels a start for, caused by no player.</summary>
    public static bool IsServerReason(PartyReason reason) =>
        reason is PartyReason.StartFailed or PartyReason.SavesNotSettled or PartyReason.DungeonUnavailable or PartyReason.DungeonsFull;

    /// <summary>
    /// <paramref name="player"/>'s connection ended. Their invites go. A player in town leaves their party (cancelling a start
    /// first); a member in a dungeon stays a member, dropped, until <see cref="Reconnected"/>, <see cref="LeftDungeon"/> or
    /// <see cref="ReconnectWindowEnded"/>.
    /// </summary>
    public void Disconnected(long player, long tick)
    {
        CancelWhere(i => i.Inviter == player || i.Invitee == player, PartyReason.Disconnected, player, tick);
        if (!_partyOf.TryGetValue(player, out var party)) return;
        var member = party.Find(player)!;
        if (_inDungeon.Contains(player))
        {
            if (member.Dropped) return;
            member.Dropped = true;
            Emit(new PartyEvent(PartyEventKind.Dropped, PublicId(party), player));
            if (party.Leader == player && party.Members.Find(m => !m.Dropped) is { } next)
            {
                party.Leader = next.Player;
                Emit(new PartyEvent(PartyEventKind.LeaderChanged, PublicId(party), next.Player));
            }
        }
        else RemoveMember(party, player, PartyReason.Disconnected, tick);
    }

    /// <summary>
    /// A newer connection took over <paramref name="player"/>'s town lease: the old connection ended, so a start they are in town for
    /// is cancelled as their disconnect would cancel it, for everyone. Unlike <see cref="Disconnected"/> they stay in their party and
    /// keep their invites. True when a start was cancelled.
    /// </summary>
    public bool Replaced(long player, long tick)
    {
        if (_inDungeon.Contains(player) || !_partyOf.TryGetValue(player, out var party) || party.Phase == PartyPhase.Open) return false;
        CancelStart(party, player, PartyReason.Disconnected, tick);
        return true;
    }

    /// <summary>
    /// A dropped member is back in the dungeon within its window; if the party's leader is dropped, the lead passes to them.
    /// False unless the player is a dropped member.
    /// </summary>
    public bool Reconnected(long player)
    {
        if (!_partyOf.TryGetValue(player, out var party) || party.Find(player) is not { Dropped: true } member) return false;
        member.Dropped = false;
        Emit(new PartyEvent(PartyEventKind.Reconnected, PublicId(party), player));
        TakeLeadFromDroppedLeader(party, player);
        return true;
    }

    /// <summary>
    /// A dropped player's reconnect window ended: they are out of the dungeon and leave their party. False unless the player is in
    /// a dungeon and, if a member, dropped.
    /// </summary>
    public bool ReconnectWindowEnded(long player, long tick)
    {
        if (!_inDungeon.Contains(player)) return false;
        _partyOf.TryGetValue(player, out var party);
        if (party?.Find(player) is { Dropped: false }) return false;
        _inDungeon.Remove(player);
        if (party is not null) RemoveMember(party, player, PartyReason.ReconnectWindowEnded, tick);
        return true;
    }

    /// <summary>
    /// The dungeon let <paramref name="player"/> go (Return, Leave run, a removal, the dungeon closing). Connected: they are in
    /// town, a member's drop is cleared, and if the party's leader is dropped the lead passes to them. Not connected: as a town
    /// disconnect, a member leaves the party. The town calls it once the player's town join arrives (connected), or once its
    /// window to join passed without one (not connected); until then the player counts as in the dungeon. False unless the player is in a dungeon.
    /// </summary>
    public bool LeftDungeon(long player, bool connected, long tick)
    {
        if (!_inDungeon.Remove(player)) return false;
        _partyOf.TryGetValue(player, out var party);
        if (!connected)
        {
            Disconnected(player, tick);
            return true;
        }
        if (party?.Find(player) is { } member)
        {
            member.Dropped = false;
            Emit(new PartyEvent(PartyEventKind.ReturnedToTown, PublicId(party), player));
            TakeLeadFromDroppedLeader(party, player);
        }
        return true;
    }

    /// <summary>The party's leader is dropped, so <paramref name="player"/>, connected again, takes the lead.</summary>
    private void TakeLeadFromDroppedLeader(Party party, long player)
    {
        if (party.Leader == player || party.Find(party.Leader) is not { Dropped: true }) return;
        party.Leader = player;
        Emit(new PartyEvent(PartyEventKind.LeaderChanged, PublicId(party), player));
    }

    private void Emit(PartyEvent e) => _events.Add(e);

    /// <summary>Counts one command of <paramref name="player"/>; true once their budget for the current window is spent.</summary>
    private bool OverBudget(long player, long tick)
    {
        if (!_budgets.TryGetValue(player, out var budget)) _budgets[player] = budget = new Budget { WindowStart = tick };
        else if (tick - budget.WindowStart >= _limits.CommandBudgetTicks || tick < budget.WindowStart)
        {
            budget.WindowStart = tick;
            budget.Used = 0;
        }
        if (budget.Used >= _limits.CommandBudget) return true;
        budget.Used++;
        return false;
    }

    private long PublicId(Party party) => party.Solo ? 0 : party.Id;

    private Party? FindStart(long partyId, long startId) =>
        startId != 0 && _starts.TryGetValue(startId, out var p) && PublicId(p) == partyId ? p : null;

    private void EndStart(Party party)
    {
        _starts.Remove(party.StartId);
        party.StartId = 0;
        party.Phase = PartyPhase.Open;
        party.Launched = false;
    }

    private Party NewParty(bool solo)
    {
        var party = new Party(_nextPartyId++, solo);
        _parties.Add(party.Id, party);
        return party;
    }

    private void Drop(Party party)
    {
        foreach (var m in party.Members) _partyOf.Remove(m.Player);
        party.Members.Clear();
        _parties.Remove(party.Id);
        if (!party.Solo)
            foreach (var removal in _removedFrom.Keys.Where(k => k.Party == party.Id).ToArray()) _removedFrom.Remove(removal);
    }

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
        _reinviteAfter[(invite.Inviter, invite.Invitee)] = invite.ExpiresTick + _limits.ReinviteCooldownTicks;
        Emit(new PartyEvent(PartyEventKind.InviteExpired, PartyIdOf(invite.Inviter), invite.Invitee, invite.Inviter));
    }

    /// <summary>Cancels the matching invites; one whose inviter is <paramref name="cause"/> starts the pair's re-invite cooldown, like a decline.</summary>
    private void CancelWhere(Predicate<PendingInvite> match, PartyReason reason, long cause = 0, long tick = 0)
    {
        foreach (var invite in _invites.FindAll(match))
        {
            _invites.Remove(invite);
            if (cause != 0 && invite.Inviter == cause) _reinviteAfter[(invite.Inviter, invite.Invitee)] = tick + _limits.ReinviteCooldownTicks;
            Emit(new PartyEvent(PartyEventKind.InviteCancelled, PartyIdOf(invite.Inviter), invite.Invitee, invite.Inviter, reason));
        }
    }

    private void CancelStart(Party party, long cause, PartyReason reason, long tick)
    {
        var startId = party.StartId;
        EndStart(party);
        foreach (var m in party.Members) m.Ready = false;
        var held = _invites.FindAll(i => i.Held && party.Find(i.Inviter) is not null);
        Emit(new PartyEvent(PartyEventKind.StartCancelled, PublicId(party), cause, Reason: reason, StartId: startId));
        if (party.Solo) Drop(party);
        foreach (var invite in held) Deliver(invite, tick);
    }

    private void RemoveMember(Party party, long player, PartyReason reason, long tick)
    {
        if (party.Solo)
        {
            if (party.Phase != PartyPhase.Open) CancelStart(party, player, reason, tick);
            return;
        }
        CancelWhere(i => i.Inviter == player, reason, player, tick);
        if (party.Phase != PartyPhase.Open) CancelStart(party, player, reason, tick);
        party.Members.RemoveAll(m => m.Player == player);
        _partyOf.Remove(player);
        Emit(new PartyEvent(PartyEventKind.Left, PublicId(party), player, Reason: reason));
        if (party.Members.Count == 1)
        {
            var last = party.Members[0].Player;
            Drop(party);
            Emit(new PartyEvent(PartyEventKind.Dissolved, PublicId(party), last));
        }
        else if (party.Leader == player)
        {
            party.Leader = (party.Members.Find(m => !m.Dropped) ?? party.Members[0]).Player;
            Emit(new PartyEvent(PartyEventKind.LeaderChanged, PublicId(party), party.Leader));
        }
    }
}
