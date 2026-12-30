using Ashgate.Online.Chat;
using Ashgate.Online.Instances;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Town;

namespace Ashgate.Online.Dungeon;

/// <summary>
/// A dungeon process's chat: each joined player's line goes through <see cref="ChatRules"/> (place dungeon, so every line is a party
/// line) with the dungeon's own tick, and reaches every player of the run's roster joined here and not leaving. The party lookup
/// is the run's roster, not the town's party, so a player invited in town after the start never gets these lines; a roster member
/// the town reports out of the party (<see cref="LeftParty"/>) neither gets nor sends them any more. Each party line also goes to
/// the town (<see cref="TakeLinkSends"/>), which hands it to the roster members back in town and still in the party; a line from
/// one of those (<see cref="FromTown"/>) reaches the roster players here. A roster member muted at the start (the roster's flag) or
/// later (<see cref="MuteChanged"/>) is refused as in town. The party's <c>/leave</c> and <c>/remove</c> go to the town
/// (<see cref="DungeonPartyCommand"/>, plan assumption 6), which answers with a system line; the other party commands and trading
/// answer that they work only in town. Each player's rate windows live in a <see cref="ChatSender"/> kept by player id until <see cref="Leave"/>. Driven from the
/// dungeon's main thread. Cost per line: one pass over the dungeon's players (at most <see cref="InstanceLimits.MaxRoster"/>)
/// (estimate, unmeasured), at most the rate limit's lines per player, and one link message per party line.
/// </summary>
public sealed class DungeonChat : IPartyLookup, IMuteLookup
{
    /// <summary>Commands that only the town runs.</summary>
    public static readonly IReadOnlyList<string> TownOnlyCommands = ["invite", "accept", "decline", "trade"];

    /// <summary>The answer to a town-only command typed in a dungeon (placeholder text).</summary>
    public const string TownOnlyText = "That command works only in town.";

    private readonly DungeonPlayers _players;
    private readonly Dictionary<long, ChatSender> _senders = [];
    private readonly Dictionary<Guid, bool> _mutes = [];
    private readonly HashSet<Guid> _leftParty = [];
    private readonly List<IMessage> _linkSends = [];

    public DungeonChat(DungeonPlayers players, ChatLimits? limits = null)
    {
        _players = players ?? throw new ArgumentNullException(nameof(players));
        Rules = new ChatRules(ChatPlace.Dungeon, this, limits, this);
        foreach (var name in TownOnlyCommands)
            Rules.Commands.Register(name, c => [ChatRules.SystemLine(c.SenderId, TownOnlyText)], allowWhenMuted: true);
        Rules.Commands.Register("leave", c => ToTown(c, PartyCommand.Leave, ""), allowWhenMuted: true);
        Rules.Commands.Register("remove", c => c.Arguments.Count == 0 ? [ChatRules.SystemLine(c.SenderId, PartyText.RemoveUsage)] : ToTown(c, PartyCommand.Remove, c.Arguments[0]),
            allowWhenMuted: true);
    }

    public ChatRules Rules { get; }

    /// <summary>What a joined client needs of the limits: its input line caps at the dungeon's message length.</summary>
    public ChatSetupMessage Setup => new(Rules.Limits.MaxMessageChars);

    /// <summary>Players with chat state kept (those who sent a line since they joined and haven't left).</summary>
    public int Senders => _senders.Count;

    /// <summary>
    /// <paramref name="peerId"/>'s line at the dungeon's tick <paramref name="tick"/>: the messages to send, the sender's own line
    /// included; empty when the connection plays no player here that is staying (one still joining, or leaving). A party line is
    /// also queued for the town; a roster member out of the party is refused as not in one.
    /// </summary>
    public IReadOnlyList<TownChatSend> Handle(int peerId, ChatSendMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_players.PlayerOf(peerId) is not { Leaving: false } player || player.PeerId != peerId) return [];
        if (!_senders.TryGetValue(player.PlayerId, out var sender))
            _senders[player.PlayerId] = sender = new ChatSender(player.PlayerId, player.Record.Name);
        var result = Rules.Send(sender, message.Channel, message.Text, new ChatContext(tick));
        if (!result.Ok) return [new TownChatSend(peerId, new ChatRefusedMessage(result.Refusal))];
        var partyLine = result.Deliveries.Select(d => d.Line).FirstOrDefault(l => l.Channel == ChatChannel.Party);
        if (partyLine is not null && _leftParty.Contains(player.CharacterId)) return [new TownChatSend(peerId, new ChatRefusedMessage(ChatRefusal.NotInParty))];
        var sends = new List<TownChatSend>();
        foreach (var delivery in result.Deliveries)
            foreach (var id in delivery.Recipients)
                if (_players.Find(id) is { Leaving: false, PeerId: { } peer }) sends.Add(new TownChatSend(peer, delivery.Line));
        if (partyLine is not null) _linkSends.Add(new PartyChatLine(player.CharacterId, partyLine.SenderName, partyLine.Text));
        return sends;
    }

    /// <summary>
    /// A party line the town relayed from a roster member in town: it reaches every roster player joined here, staying and still in
    /// the party. Nothing for a sender that isn't a roster member still in the party, or that plays here.
    /// </summary>
    public IReadOnlyList<TownChatSend> FromTown(PartyChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (_players.Roster is not { } roster || !roster.Members.Any(m => m.CharacterId == line.SenderCharacterId) || _leftParty.Contains(line.SenderCharacterId))
            return [];
        if (_players.Players.Any(p => p.CharacterId == line.SenderCharacterId && p is { Leaving: false, PeerId: not null })) return [];
        var message = new ChatLineMessage(ChatChannel.Party, line.SenderName, line.Text);
        return [.. PartyPlayers(roster).Select(p => new TownChatSend(p.PeerId!.Value, message))];
    }

    /// <summary>The town's system line for a roster player: to its connection here, also while it is leaving (a <c>/leave</c>'s answer); nothing for a player not here.</summary>
    public IReadOnlyList<TownChatSend> FromTown(DungeonSystemLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return _players.Players.FirstOrDefault(p => p.CharacterId == line.CharacterId) is { PeerId: { } peer }
            ? [new TownChatSend(peer, new ChatLineMessage(ChatChannel.System, "", line.Text))]
            : [];
    }

    /// <summary>Party lines and party commands for the town, oldest first.</summary>
    public IReadOnlyList<IMessage> TakeLinkSends()
    {
        if (_linkSends.Count == 0) return [];
        var taken = _linkSends.ToArray();
        _linkSends.Clear();
        return taken;
    }

    /// <summary>The player left the dungeon: its chat state goes with it.</summary>
    public void Leave(long playerId) => _senders.Remove(playerId);

    /// <summary>The town's word that a roster member's mute changed; it holds over the roster's flag from now on.</summary>
    public void MuteChanged(Guid characterId, bool muted)
    {
        if (_players.Roster?.Members.Any(m => m.CharacterId == characterId) == true) _mutes[characterId] = muted;
    }

    /// <summary>The town's word that a roster member is out of the run's party: for the rest of the run it gets and sends no party lines.</summary>
    public void LeftParty(Guid characterId)
    {
        if (_players.Roster?.Members.Any(m => m.CharacterId == characterId) == true) _leftParty.Add(characterId);
    }

    /// <summary>Every roster player joined here, staying and still in the party, the given one included; none for a player not playing here or out of the party.</summary>
    public IReadOnlyCollection<long> MembersOf(long playerId)
    {
        if (_players.Find(playerId) is not { Leaving: false } player || _players.Roster is not { } roster || _leftParty.Contains(player.CharacterId)) return [];
        return [.. PartyPlayers(roster).Select(p => p.PlayerId)];
    }

    public bool IsMuted(long playerId, long tick)
    {
        if (_players.Find(playerId) is not { } player) return false;
        if (_mutes.TryGetValue(player.CharacterId, out var changed)) return changed;
        return _players.Roster?.Members.FirstOrDefault(m => m.CharacterId == player.CharacterId)?.Muted == true;
    }

    // The party lives in the town: the command goes there, and its answer comes back as a system line.
    private IReadOnlyList<ChatDelivery> ToTown(ChatCommand c, PartyCommand command, string target)
    {
        if (_players.Find(c.SenderId) is not { } player) return [];
        // A name longer than any name names nobody in the party.
        if (System.Text.Encoding.UTF8.GetByteCount(target) > PartyWire.MaxNameBytes) return [ChatRules.SystemLine(c.SenderId, PartyText.Refusal(PartyRefusal.TargetNotInParty))];
        _linkSends.Add(new DungeonPartyCommand(player.CharacterId, command, target));
        return [];
    }

    private IEnumerable<DungeonPlayer> PartyPlayers(RosterMessage roster) =>
        _players.Players.Where(p => p is { Leaving: false, PeerId: not null } && !_leftParty.Contains(p.CharacterId)
            && roster.Members.Any(m => m.CharacterId == p.CharacterId));
}
