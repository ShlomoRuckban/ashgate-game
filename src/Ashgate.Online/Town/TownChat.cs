using System.Numerics;
using Ashgate.Online.Chat;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Town;

/// <summary>One chat message for one connection.</summary>
public readonly record struct TownChatSend(int PeerId, IMessage Message);

/// <summary>
/// The town's chat: each online player's line goes through <see cref="ChatRules"/> (place town) with the server's own tick and
/// the server's position of every player in town (<see cref="TownPresence"/>), never a value from the client. A refused line
/// answers the sender with the reason; a routed one goes to every recipient that plays an online lease here. Party members
/// the town isn't connected to (on a dungeon process) are left out here: each party line is handed to <see cref="PartyLineSent"/>,
/// which relays it over the control link (<see cref="TownDungeons.RelayPartyLine"/>), and a dungeon routes its own players' lines
/// (<see cref="Dungeon.DungeonChat"/>). Each player's rate windows live in a <see cref="ChatSender"/> kept by
/// player id until <see cref="Leave"/>, so a newer join for the same character keeps them. Driven from the server's main
/// thread. Cost per line: one pass over the leases and the presence (estimate: a few microseconds at 40 players, unmeasured),
/// at most the rate limit's lines per player.
/// </summary>
public sealed class TownChat
{
    private readonly TownJoins _joins;
    private readonly TownPresence _presence;
    private readonly Dictionary<long, ChatSender> _senders = [];
    private readonly Action<string>? _log;

    /// <param name="log">Where a command handler's exception is reported.</param>
    public TownChat(TownJoins joins, TownPresence presence, IPartyLookup parties, ChatLimits? limits = null, IMuteLookup? mutes = null,
        Action<string>? log = null)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        _presence = presence ?? throw new ArgumentNullException(nameof(presence));
        _log = log;
        Rules = new ChatRules(ChatPlace.Town, parties, limits, mutes);
    }

    /// <summary>The rules lines go through; commands are registered through <see cref="Register"/>.</summary>
    public ChatRules Rules { get; }

    /// <summary>Each party line routed here, with its sender's player and character id: the dungeons' relay, when the town runs dungeons.</summary>
    public Action<long, Guid, ChatLineMessage>? PartyLineSent { get; set; }

    /// <summary>
    /// Each line a player said (nearby or party, with <see cref="ChatRefusal.None"/>) and each line refused because the player is
    /// muted (with <see cref="ChatRefusal.Muted"/>): the server's log of chat. Other refusals and command answers aren't told.
    /// </summary>
    public Action<TownLease, ChatChannel, string, ChatRefusal>? Heard { get; set; }

    /// <summary>
    /// Registers a <c>/</c> command whose handler's exception is caught: logged, and answered with a system line to the sender,
    /// so a broken command never stops the server's tick.
    /// </summary>
    public void Register(string name, Func<ChatCommand, IReadOnlyList<ChatDelivery>> handler, bool allowWhenMuted = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Rules.Commands.Register(name, command =>
        {
            try
            {
                return handler(command);
            }
            catch (Exception e)
            {
                _log?.Invoke($"chat command /{name} from player {command.SenderId} failed: {e.GetType().Name}: {Diagnostics.LogText.Clean(e.Message, 200)}");
                return [ChatRules.SystemLine(command.SenderId, Parties.PartyText.CommandFailed)];
            }
        }, allowWhenMuted);
    }

    /// <summary>Players with chat state kept (those who sent a line since they joined and haven't left).</summary>
    public int Senders => _senders.Count;

    /// <summary>What a joined client needs of the limits: its input line caps at the town's message length.</summary>
    public ChatSetupMessage Setup => new(Rules.Limits.MaxMessageChars);

    /// <summary>
    /// <paramref name="peerId"/>'s line at server tick <paramref name="tick"/>: the messages to send, the sender's own line
    /// included; empty when the connection plays no online character here (one still joining, or leaving).
    /// </summary>
    public IReadOnlyList<TownChatSend> Handle(int peerId, ChatSendMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_joins.LeaseOf(peerId) is not { State: LeaseState.Online } lease || lease.PeerId != peerId) return [];
        if (!_senders.TryGetValue(lease.PlayerId, out var sender))
            _senders[lease.PlayerId] = sender = new ChatSender(lease.PlayerId, lease.Record.Name);
        var peers = OnlinePeers();
        var positions = new Dictionary<long, Vector3>(peers.Count);
        foreach (var id in peers.Keys)
            if (_presence.PoseOf(id) is { } pose) positions[id] = new Vector3(pose.X, pose.Y, pose.Z);
        var result = Rules.Send(sender, message.Channel, message.Text, new ChatContext(tick) { Positions = positions });
        if (result.Refusal == ChatRefusal.Muted) Heard?.Invoke(lease, message.Channel, message.Text, ChatRefusal.Muted);
        if (!result.Ok) return [new TownChatSend(peerId, new ChatRefusedMessage(result.Refusal))];
        foreach (var delivery in result.Deliveries)
            if (delivery.Line.Channel != ChatChannel.System) Heard?.Invoke(lease, delivery.Line.Channel, delivery.Line.Text, ChatRefusal.None);
        if (result.Deliveries.FirstOrDefault(d => d.Line.Channel == ChatChannel.Party) is { } party)
            PartyLineSent?.Invoke(lease.PlayerId, lease.CharacterId, party.Line);
        return Route(result.Deliveries, peers);
    }

    /// <summary>The player left the town: its chat state goes with it.</summary>
    public void Leave(long playerId) => _senders.Remove(playerId);

    private Dictionary<long, int> OnlinePeers()
    {
        var peers = new Dictionary<long, int>();
        foreach (var lease in _joins.Leases)
            if (lease is { State: LeaseState.Online, PeerId: { } peer }) peers[lease.PlayerId] = peer;
        return peers;
    }

    private static List<TownChatSend> Route(IReadOnlyList<ChatDelivery> deliveries, Dictionary<long, int> peers)
    {
        var sends = new List<TownChatSend>();
        foreach (var delivery in deliveries)
            foreach (var id in delivery.Recipients)
                if (peers.TryGetValue(id, out var peer)) sends.Add(new TownChatSend(peer, delivery.Line));
        return sends;
    }
}
