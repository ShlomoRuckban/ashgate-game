using Ashgate.Combat.Players;
using Ashgate.Online.Chat;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Town;

/// <summary>
/// The town's parties: the players' party commands (<see cref="PartyCommandMessage"/> from the invite prompt, and <c>/invite</c>,
/// <c>/leave</c>, <c>/remove</c>, <c>/accept</c>, <c>/decline</c> in chat) go to the <see cref="PartyRegistry"/> with the server's
/// own tick, and what it decided goes out: the invite prompt to the invited player, a notice to everyone an event concerns, and
/// the party's state (members, leader, levels and HP) to each member whose party changed. Only players with an online lease here
/// are sent anything; a member on another process (a dungeon) is skipped. The archway's ready check, the freeze and the countdown
/// run through <see cref="Starts"/>. Every method queues its messages for <see cref="TakeSends"/>. Driven from the server's main thread.
/// Cost: an action scans its party (at most 8) and the pending invites; one state per changed member per action (estimate, unmeasured).
/// </summary>
public sealed class TownParties
{
    private readonly TownJoins _joins;
    private readonly PlayerLifeTuning _life;
    private readonly Action<string>? _log;
    private readonly List<TownChatSend> _sends = [];
    private readonly Dictionary<long, string> _names = [];
    private readonly Dictionary<long, (int Level, int Hp, int MaxHp)> _vitals = [];
    // Delivered invites by invited player, so a bare /accept knows which one and a newer connection gets its prompts again.
    private readonly Dictionary<long, List<PartyInviteMessage>> _invitesTo = [];

    /// <param name="life">The life tuning the members' max HP is figured from (its base HP; the level and passives add to it).</param>
    /// <param name="mutes">The mutes the town's chat uses: a muted player's invite from the prompt is refused as on the chat.</param>
    public TownParties(TownJoins joins, PartyRegistry registry, PlayerLifeTuning? life = null, Action<string>? log = null, IMuteLookup? mutes = null)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _life = (life ?? new PlayerLifeTuning()).Sanitized(out _);
        _log = log;
        _mutes = mutes;
        Starts = new TownStarts(joins, registry, SendTo);
    }

    private readonly IMuteLookup? _mutes;

    public PartyRegistry Registry { get; }

    /// <summary>The dungeon starts: the archway, the freeze, the countdown and the launch's saves.</summary>
    public TownStarts Starts { get; }

    /// <summary>A player left its party, with the reason (the dungeons send a member who left or was removed during a run back to town).</summary>
    public Action<long, PartyReason>? MemberLeft { get; set; }

    /// <summary>
    /// <paramref name="playerId"/>'s server pose is in the archway's trigger or not: walking in opens the ready check, and a player
    /// who may not open one is told why with a system line.
    /// </summary>
    public void Archway(long playerId, bool inside, long tick)
    {
        var refusal = Starts.Archway(playerId, inside, tick);
        Drain(tick);
        if (refusal != PartyRefusal.None) SendTo(playerId, new ChatLineMessage(ChatChannel.System, "", PartyText.Refusal(refusal)));
    }

    /// <summary>Every server tick: runs the starts' countdowns and launches (nothing to do without a start).</summary>
    public void Tick(long tick)
    {
        if (Starts.Running == 0) return;
        Starts.Update(tick);
        Drain(tick);
    }

    /// <summary>Players with a name or vitals kept (those in town now): bounded by the town's leases.</summary>
    public int KeptPlayers => _names.Count;

    /// <summary>Registers the party commands on the town's chat. <c>/invite</c> is refused for a muted player; the rest never are, so a mute can't trap anyone in a party or an invite.</summary>
    public void RegisterCommands(TownChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        chat.Register("invite", InviteCommand);
        chat.Register("leave", c => Run(c, PartyCommand.Leave, 0), allowWhenMuted: true);
        chat.Register("remove", RemoveCommand, allowWhenMuted: true);
        chat.Register("accept", c => AnswerCommand(c, accept: true), allowWhenMuted: true);
        chat.Register("decline", c => AnswerCommand(c, accept: false), allowWhenMuted: true);
    }

    /// <summary>The messages queued since the last call, in order.</summary>
    public IReadOnlyList<TownChatSend> TakeSends()
    {
        var taken = _sends.ToArray();
        _sends.Clear();
        return taken;
    }

    /// <summary>
    /// A player joined (or a newer connection took over the lease, <paramref name="resumed"/>): its name and vitals are kept. A new
    /// join is always sent its party's state, an empty one when it is in none, so a client that kept a party frame across a dungeon
    /// trip never shows a party it left; a player back from a dungeon (still held there under the same id) is in town from now
    /// on (<see cref="PartyRegistry.LeftDungeon"/>), and its party hears it. A resumed player is sent its party's state and its
    /// waiting invites again. The replaced connection ended, so a start it was in is cancelled as its disconnect would
    /// (<see cref="PartyRegistry.Replaced"/>): everyone thaws and the new connection gets the notice.
    /// </summary>
    public void Joined(TownLease lease, bool resumed, long tick)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var id = lease.PlayerId;
        _names[id] = lease.Record.Name;
        _vitals[id] = VitalsOf(lease.Player);
        if (lease.PeerId is not { } peer) return;
        var returned = !resumed && Registry.PlaceOf(id) == MemberPlace.Dungeon && Registry.LeftDungeon(id, connected: true, tick);
        // The cancel's or the return's drain sends the party's states, this player's among them.
        if (resumed && Registry.Replaced(id, tick)) Drain(tick);
        else if (returned && Registry.PartyIdOf(id) != 0) Drain(tick);
        else if (!resumed || Registry.PartyIdOf(id) != 0) _sends.Add(new TownChatSend(peer, StateOf(id)));
        foreach (var invite in _invitesTo.GetValueOrDefault(id) ?? []) _sends.Add(new TownChatSend(peer, invite));
    }

    /// <summary>
    /// A player the dungeon let go didn't join the town within its window: as a disconnect, it leaves its party (the members still
    /// here hear it), and what was kept for it goes. Nothing for a player already back in town.
    /// </summary>
    public void ReturnLapsed(long playerId, long tick)
    {
        if (!Registry.LeftDungeon(playerId, connected: false, tick)) return;
        Departed(playerId, tick);
    }

    /// <summary>
    /// A dropped player's reconnect window in its dungeon ended (<see cref="PartyRegistry.ReconnectWindowEnded"/>): it leaves its party
    /// (the members hear it) and what was kept for it goes; a later town join finds it in no party. Nothing for a player not in a dungeon.
    /// </summary>
    public void WindowEnded(long playerId, long tick)
    {
        if (!Registry.ReconnectWindowEnded(playerId, tick)) return;
        Departed(playerId, tick);
    }

    /// <summary>The player left the town: they leave their party and their invites go; then what was kept for them goes.</summary>
    public void Departed(long playerId, long tick)
    {
        Registry.Disconnected(playerId, tick);
        Starts.Departed(playerId);
        Drain(tick);
        _names.Remove(playerId);
        _vitals.Remove(playerId);
        _invitesTo.Remove(playerId);
    }

    /// <summary>Sends what registry calls made elsewhere (the dungeon handoff, a cancel) decided.</summary>
    public void Flush(long tick) => Drain(tick);

    /// <summary>Sweeps invites that ran out (each sends its notices).</summary>
    public void Update(long tick)
    {
        Registry.Update(tick);
        Drain(tick);
    }

    /// <summary>
    /// The player's level or max HP may have changed (a request learned or reset a passive): when it did and they are in a
    /// party, every member is sent the new state.
    /// </summary>
    public void Refresh(long playerId)
    {
        if (OnlineLease(playerId) is not { } lease) return;
        var now = VitalsOf(lease.Player);
        if (_vitals.TryGetValue(playerId, out var before) && before == now) return;
        _vitals[playerId] = now;
        var party = Registry.PartyIdOf(playerId);
        if (party != 0) SendStates(Registry.Roster(party));
    }

    /// <summary>
    /// A party command from <paramref name="peerId"/>: the result goes back with the same sequence, then what it changed. A muted
    /// player's invite is refused, as on the chat; a command that throws is logged and answered as failed, so the tick goes on.
    /// </summary>
    public void Handle(int peerId, PartyCommandMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_joins.LeaseOf(peerId) is not { State: LeaseState.Online } lease || lease.PeerId != peerId) return;
        var at = _sends.Count;
        PartyRefusal refusal;
        try
        {
            refusal = message.Command == PartyCommand.Invite && _mutes?.IsMuted(lease.PlayerId, tick) == true
                ? PartyRefusal.Muted
                : Apply(lease.PlayerId, message.Command, message.Target, tick);
            Drain(tick);
        }
        catch (Exception e)
        {
            _log?.Invoke($"party command {message.Command} from player {lease.PlayerId} failed: {e.GetType().Name}: {e.Message}");
            refusal = PartyRefusal.Failed;
        }
        // The answer goes ahead of what the command changed.
        _sends.Insert(at, new TownChatSend(peerId, new PartyCommandResultMessage(message.Sequence, message.Command, refusal)));
    }

    /// <summary>
    /// A party command a roster player typed in its dungeon (<see cref="Instances.DungeonPartyCommand"/>, plan assumption 6): <c>/leave</c>,
    /// or the leader's <c>/remove</c> with the name looked up among the party, run as in town. Returns the player's answer: the
    /// refusal's text, or what the command did; a command that throws is logged and answered as failed.
    /// </summary>
    public string CommandFromDungeon(long playerId, PartyCommand command, string targetName, long tick)
    {
        var party = Registry.PartyIdOf(playerId);
        var target = command == PartyCommand.Remove && party != 0 ? Registry.Roster(party).FirstOrDefault(id => NameMatches(id, targetName)) : 0;
        PartyRefusal refusal;
        try
        {
            refusal = command switch
            {
                PartyCommand.Leave => Registry.Leave(playerId, tick),
                PartyCommand.Remove => Registry.Remove(playerId, target, tick),
                _ => PartyRefusal.Failed,
            };
            Drain(tick);
        }
        catch (Exception e)
        {
            _log?.Invoke($"party command {command} from player {playerId} in a dungeon failed: {e.GetType().Name}: {e.Message}");
            refusal = PartyRefusal.Failed;
        }
        if (refusal != PartyRefusal.None) return PartyText.Refusal(refusal);
        var left = command == PartyCommand.Leave
            ? new PartyNoticeMessage(PartyEventKind.Left, PartyReason.Left, playerId, "", 0, "", 0)
            : new PartyNoticeMessage(PartyEventKind.Left, PartyReason.Removed, target, NameOf(target), 0, "", 0);
        return PartyText.Notice(left, playerId) ?? PartyText.CommandFailed;
    }

    private PartyRefusal Apply(long player, PartyCommand command, long target, long tick) => command switch
    {
        // An invite to a player who isn't in town here (or doesn't exist) is refused like one in a dungeon.
        PartyCommand.Invite => OnlineLease(target) is null ? PartyRefusal.TargetAway : Registry.Invite(player, target, tick),
        PartyCommand.Accept => Registry.Accept(player, target, tick),
        PartyCommand.Decline => Registry.Decline(player, target, tick),
        PartyCommand.Leave => Registry.Leave(player, tick),
        PartyCommand.Remove => Registry.Remove(player, target, tick),
        PartyCommand.Ready => Registry.Answer(player, target, true, tick),
        PartyCommand.NotNow => Registry.Answer(player, target, false, tick),
        _ => PartyRefusal.NoInvite,
    };

    private IReadOnlyList<ChatDelivery> InviteCommand(ChatCommand c)
    {
        if (c.Arguments.Count == 0) return Line(c, PartyText.InviteUsage);
        return OnlineLeaseNamed(c.Arguments[0]) is { } target
            ? Run(c, PartyCommand.Invite, target.PlayerId)
            : Line(c, PartyText.NotInTown(Shown(c.Arguments[0])));
    }

    private IReadOnlyList<ChatDelivery> RemoveCommand(ChatCommand c)
    {
        if (c.Arguments.Count == 0) return Line(c, PartyText.RemoveUsage);
        // A member may be on another process, so the name is looked up among the party first.
        var name = c.Arguments[0];
        var party = Registry.PartyIdOf(c.SenderId);
        var member = party == 0 ? 0 : Registry.Roster(party).FirstOrDefault(id => NameMatches(id, name));
        if (member != 0) return Run(c, PartyCommand.Remove, member);
        return OnlineLeaseNamed(name) is { } other ? Run(c, PartyCommand.Remove, other.PlayerId) : Line(c, PartyText.NotInTown(Shown(name)));
    }

    private IReadOnlyList<ChatDelivery> AnswerCommand(ChatCommand c, bool accept)
    {
        var command = accept ? PartyCommand.Accept : PartyCommand.Decline;
        var waiting = _invitesTo.GetValueOrDefault(c.SenderId) ?? [];
        if (c.Arguments.Count > 0)
        {
            var named = waiting.FirstOrDefault(i => string.Equals(i.InviterName, c.Arguments[0], StringComparison.OrdinalIgnoreCase));
            return named is null ? Line(c, PartyText.Refusal(PartyRefusal.NoInvite)) : Run(c, command, named.Inviter);
        }
        return waiting.Count switch
        {
            0 => Line(c, PartyText.NoInviteToAnswer),
            1 => Run(c, command, waiting[0].Inviter),
            _ => Line(c, PartyText.NameWhich(c.Name)),
        };
    }

    /// <summary>Runs a command typed in chat: a refusal is answered as a system line, what it changed goes out as for the prompt.</summary>
    private IReadOnlyList<ChatDelivery> Run(ChatCommand c, PartyCommand command, long target)
    {
        var refusal = Apply(c.SenderId, command, target, c.Tick);
        Drain(c.Tick);
        return refusal == PartyRefusal.None ? [] : Line(c, PartyText.Refusal(refusal));
    }

    private static IReadOnlyList<ChatDelivery> Line(ChatCommand c, string text) => [ChatRules.SystemLine(c.SenderId, text)];

    // Names come from the typed line: shown cut to a name's length, never longer.
    private static string Shown(string name) => name.Length <= PartyWire.MaxNameBytes ? name : name[..PartyWire.MaxNameBytes];

    private bool NameMatches(long player, string name) =>
        _names.TryGetValue(player, out var known) && string.Equals(known, name, StringComparison.OrdinalIgnoreCase);

    private TownLease? OnlineLeaseNamed(string name) =>
        _joins.Leases.FirstOrDefault(l => l is { State: LeaseState.Online, PeerId: not null } && string.Equals(l.Record.Name, name, StringComparison.OrdinalIgnoreCase));

    private TownLease? OnlineLease(long playerId) =>
        _joins.Leases.FirstOrDefault(l => l is { State: LeaseState.Online, PeerId: not null } && l.PlayerId == playerId);

    /// <summary>Turns the registry's events into the messages they cause, and hands the start events to <see cref="Starts"/>.</summary>
    private void Drain(long tick)
    {
        var changed = new List<long>();
        foreach (var e in Registry.TakeEvents())
        {
            // A start's end goes to everyone it froze: the party may be gone already (its last member left), and a server's cancel
            // of a solo start names no player.
            var started = e.Kind is PartyEventKind.StartCancelled or PartyEventKind.HandedOff ? Starts.FrozenOf(e.StartId) : [];
            // The freeze comes before the notice goes out, so nothing the player sends after reading it gets through.
            Starts.Observe(e, tick);
            switch (e.Kind)
            {
                case PartyEventKind.InviteDelivered:
                    var invite = new PartyInviteMessage(e.Other, NameOf(e.Other), e.ExpiresTick);
                    if (!_invitesTo.TryGetValue(e.Player, out var list)) _invitesTo[e.Player] = list = [];
                    list.RemoveAll(i => i.Inviter == e.Other);
                    list.Add(invite);
                    SendTo(e.Player, invite);
                    Notify(e, e.Other);
                    break;
                case PartyEventKind.InviteHeld:
                    Notify(e, e.Other);
                    break;
                case PartyEventKind.InviteDeclined or PartyEventKind.InviteExpired or PartyEventKind.InviteCancelled:
                    ForgetInvite(e.Player, e.Other);
                    Notify(e, e.Player, e.Other);
                    break;
                case PartyEventKind.Formed:
                    changed.Add(e.Player);
                    changed.AddRange(Registry.Roster(e.PartyId));
                    break;
                case PartyEventKind.Joined:
                    ForgetInvite(e.Player, e.Other);
                    changed.AddRange(Registry.Roster(e.PartyId));
                    Notify(e, [.. Registry.Roster(e.PartyId)]);
                    break;
                case PartyEventKind.Left:
                    MemberLeft?.Invoke(e.Player, e.Reason);
                    changed.Add(e.Player);
                    changed.AddRange(Registry.Roster(e.PartyId));
                    Notify(e, [e.Player, .. Registry.Roster(e.PartyId)]);
                    break;
                case PartyEventKind.Dissolved:
                    changed.Add(e.Player);
                    Notify(e, e.Player);
                    break;
                default:
                    // The lead, the ready check and the start, drops and returns: the members are told, a solo start's player alone.
                    var roster = (e.PartyId != 0 ? Registry.Roster(e.PartyId) : [e.Player]).Union(started).Where(p => p != 0).ToArray();
                    changed.AddRange(roster);
                    Notify(e, roster);
                    break;
            }
        }
        // Invite events change no party: only membership, the lead and the start send states.
        SendStates(changed);
    }

    private void ForgetInvite(long invitee, long inviter)
    {
        if (!_invitesTo.TryGetValue(invitee, out var list)) return;
        list.RemoveAll(i => i.Inviter == inviter);
        if (list.Count == 0) _invitesTo.Remove(invitee);
    }

    private void Notify(PartyEvent e, params long[] recipients)
    {
        var notice = new PartyNoticeMessage(e.Kind, e.Reason, e.Player, e.Player == 0 ? "" : NameOf(e.Player),
            e.Other, e.Other == 0 ? "" : NameOf(e.Other), e.StartId);
        foreach (var id in recipients.Distinct()) SendTo(id, notice);
    }

    private void SendStates(IEnumerable<long> players)
    {
        foreach (var id in players.Distinct()) SendTo(id, StateOf(id));
    }

    private PartyStateMessage StateOf(long player)
    {
        var party = Registry.PartyIdOf(player);
        if (party == 0) return new PartyStateMessage(0, 0, PartyPhase.Open, 0, []);
        var phase = Registry.PhaseOf(party);
        var members = Registry.Members(party).Select(m =>
        {
            var (level, hp, maxHp) = _vitals.GetValueOrDefault(m.Player, (1, 1, 1));
            return new PartyMemberEntry(m.Player, NameOf(m.Player), m.Place, m.Dropped, m.Ready, level, hp, maxHp);
        }).ToList();
        return new PartyStateMessage(party, Registry.LeaderOf(party), phase, phase == PartyPhase.Open ? 0 : Registry.StartIdOf(player), members);
    }

    // A member whose lease is moving to a dungeon still hears how its start ends.
    private void SendTo(long player, IMessage message)
    {
        if (_joins.Leases.FirstOrDefault(l => l is { State: LeaseState.Online or LeaseState.Moving or LeaseState.Moved, PeerId: not null } && l.PlayerId == player)
            is { PeerId: { } peer }) _sends.Add(new TownChatSend(peer, message));
    }

    // Every player in a party or an invite joined here, so a missing name is a bug: logged, and shown as the id.
    private string NameOf(long player)
    {
        if (_names.TryGetValue(player, out var name)) return name;
        _log?.Invoke($"party: no name kept for player {player}");
        return $"#{player}";
    }

    /// <summary>In town nobody takes damage, so HP is the max: the life tuning's base plus the level's and the learned passives' bonus.</summary>
    private (int Level, int Hp, int MaxHp) VitalsOf(ServerPlayer player)
    {
        var life = new PlayerLife(0, _life);
        life.SetMaxHpBonus(player.Level.MaxHpBonus);
        life.SetPassiveMaxHp(player.Tree.Passives.MaxHp);
        return (player.Level.Level, life.MaxHp, life.MaxHp);
    }
}
