using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Online.Chat;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Trading;

namespace Ashgate.Online.Town;

/// <summary>One message for one connection.</summary>
public readonly record struct TownSend(int PeerId, IMessage Message);

/// <summary>
/// The town's trades: <c>/trade &lt;name&gt;</c> (a chat command, so a muted player can't send it) and the trade messages of each
/// online player go through <see cref="TradeRules"/> with the server's own tick, the players in town (online leases with a pose in
/// <see cref="TownPresence"/>) and their positions there, never a value from the client. Every <see cref="Trader"/> is built from
/// the server's own lease (player, character id and name). After each change both sides get the trade view; a refused action
/// answers its sender (a refused confirm also tells the partner, since it unlocked both); an ended trade tells both sides, and a
/// completed one then sends both players their item and skill state, since the swap raised their revisions. A prompt whose
/// request is replaced, dropped or expired is withdrawn. Sends collect in an outbox the server takes after each call
/// (<see cref="TakeSends"/>). Driven from the server's main thread; <see cref="Update"/> once per tick after the joins. Cost: an
/// idle tick checks one flag; while anything is open or cooling down, one pass over the leases and the presence to fill the
/// context (two reused collections, no allocation once warm) and <see cref="TradeRules.Watch"/> (estimates, unmeasured).
/// </summary>
public sealed class TownTrades
{
    /// <summary>The chat command that asks a player to trade.</summary>
    public const string CommandName = "trade";

    private readonly TownJoins _joins;
    private readonly TownPresence _presence;
    private readonly List<TownSend> _outbox = [];
    // The prompts sent, by asker: the target and the asker's name then, so a request that is gone withdraws its prompt.
    private readonly Dictionary<long, (long To, string FromName)> _prompts = [];
    private readonly HashSet<long> _inTown = [];
    private readonly Dictionary<long, Vector3> _positions = [];

    public TownTrades(TownJoins joins, TownPresence presence, ItemSession session, TradeLimits? limits = null, Action<string>? log = null)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        _presence = presence ?? throw new ArgumentNullException(nameof(presence));
        Rules = new TradeRules(joins.Saves, session, limits, log);
    }

    public TradeRules Rules { get; }

    /// <summary>Prompts sent whose request still waits (or whose withdrawal wasn't checked yet).</summary>
    public int Prompts => _prompts.Count;

    /// <summary>Registers <c>/trade</c> on <paramref name="commands"/>, refused for a muted sender (the default).</summary>
    public void Register(ChatCommands commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        commands.Register(CommandName, Command);
    }

    /// <summary>The messages to send since the last call, in order.</summary>
    public IReadOnlyList<TownSend> TakeSends()
    {
        if (_outbox.Count == 0) return [];
        var sends = _outbox.ToArray();
        _outbox.Clear();
        return sends;
    }

    // Placeholder text (PROVENANCE.md).
    public const string UsageText = "Type /trade and a name, for example /trade Ana.";

    public static string NoSuchPlayerText(string name) => $"No one called {name} is in town.";

    public static string SentText(string name) => $"Trade request sent to {name}.";

    public static string RepeatText(string name) => $"You already asked {name}. Wait for an answer.";

    public static string DeclinedText(string name) => $"{name} declined your trade request.";

    public const string TradeBlockedText =
        "The other side of your last trade couldn't be saved, so nothing you change now can be saved until the server restarts.";

    private IReadOnlyList<ChatDelivery> Command(ChatCommand command)
    {
        if (command.Arguments.Count != 1) return [ChatRules.SystemLine(command.SenderId, UsageText)];
        if (OnlineLeaseOfPlayer(command.SenderId) is not { } from) return [];
        var name = command.Arguments[0];
        if (Named(name) is not { } to) return [ChatRules.SystemLine(from.PlayerId, NoSuchPlayerText(name))];
        var result = Rules.Request(Trader(from), Trader(to), Context(command.Tick));
        if (!result.Done)
        {
            Send(from, new TradeRefusedMessage(result.Refusal));
            Reconcile();
            return [];
        }
        Reconcile();
        if (result.Trade is { } trade)
        {
            Views(trade);
            return [];
        }
        if (result.Repeat) return [ChatRules.SystemLine(from.PlayerId, RepeatText(to.Record.Name))];
        _prompts[from.PlayerId] = (to.PlayerId, from.Record.Name);
        Send(to, new TradeAskedMessage(from.Record.Name, Rules.Limits.RequestTimeoutTicks));
        return [ChatRules.SystemLine(from.PlayerId, SentText(to.Record.Name))];
    }

    /// <summary><paramref name="peerId"/> accepts or declines a request; ignored when the connection plays no online character.</summary>
    public void Handle(int peerId, TradeAnswerMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (OnlineLeaseOfPeer(peerId) is not { } lease) return;
        if (Named(message.FromName) is not { } asker)
        {
            Send(lease, new TradeRefusedMessage(TradeRefusal.NoSuchRequest));
            return;
        }
        if (message.Accept)
        {
            var result = Rules.Accept(Trader(lease), asker.PlayerId, Context(tick));
            if (!result.Done)
            {
                Send(lease, new TradeRefusedMessage(result.Refusal));
                // The client dropped its prompt on answering; a request that still waits gets it back, with the time it has left.
                if (Rules.RequestFrom(asker.PlayerId) is { } waiting && waiting.To.PlayerId == lease.PlayerId)
                    Send(lease, new TradeAskedMessage(asker.Record.Name,
                        (int)Math.Clamp(Rules.Limits.RequestTimeoutTicks - (tick - waiting.Tick), 0, Rules.Limits.RequestTimeoutTicks)));
            }
            Reconcile();
            if (result is { Done: true, Trade: { } trade }) Views(trade);
            return;
        }
        var refusal = Rules.Decline(Trader(lease), asker.PlayerId, tick);
        if (refusal != TradeRefusal.None)
        {
            Send(lease, new TradeRefusedMessage(refusal));
            return;
        }
        // The decliner answered its own prompt: nothing to withdraw there.
        if (_prompts.TryGetValue(asker.PlayerId, out var prompt) && prompt.To == lease.PlayerId) _prompts.Remove(asker.PlayerId);
        Send(asker, ChatRules.SystemLine(asker.PlayerId, DeclinedText(lease.Record.Name)).Line);
        Reconcile();
    }

    /// <summary><paramref name="peerId"/>'s action in its open trade; ignored when the connection plays no online character.</summary>
    public void Handle(int peerId, TradeActionMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (OnlineLeaseOfPeer(peerId) is not { } lease) return;
        var playerId = lease.PlayerId;
        if (message.Action == TradeAction.Cancel)
        {
            if (Rules.Cancel(playerId) is { } cancelled) Ended(cancelled);
            else Send(lease, new TradeRefusedMessage(TradeRefusal.NotTrading, TradeAction.Cancel));
            return;
        }
        var revision = Rules.TradeOf(playerId)?.Revision;
        var context = Context(tick);
        var result = message.Action switch
        {
            TradeAction.Offer => Rules.Offer(playerId, message.ItemId, context),
            TradeAction.Withdraw => Rules.Withdraw(playerId, message.ItemId, context),
            TradeAction.Lock => Rules.Lock(playerId, message.Revision, context),
            TradeAction.Confirm => Rules.Confirm(playerId, message.Revision, context),
            _ => new TradeResult(TradeRefusal.NotTrading, null),
        };
        if (!result.Done)
        {
            Send(lease, new TradeRefusedMessage(result.Refusal, message.Action));
            // A refused swap unlocked both: the partner learns why, in its own words.
            if (message.Action == TradeAction.Confirm && result is { Ended: null, Trade: { } refused } && refused.Revision != revision
                && OnlineLeaseOfPlayer(refused.PartnerOf(playerId).PlayerId) is { } partner)
                Send(partner, new TradeRefusedMessage(Mirrored(result.Refusal), TradeAction.Confirm));
        }
        if (result.Ended is { } ended) Ended(ended);
        else if (result.Trade is { } trade && trade.Revision != revision) Views(trade);
    }

    /// <summary>
    /// Once per tick: ends the trades whose sides left town, moved apart or were frozen (<see cref="TradeRules.Watch"/>) and
    /// withdraws the prompts of requests that expired.
    /// </summary>
    public void Update(long tick)
    {
        if (Rules.Idle && _prompts.Count == 0) return;
        foreach (var ended in Rules.Watch(Context(tick))) Ended(ended);
        Reconcile();
    }

    /// <summary>
    /// The player leaves the town, or its character's lease went to a newer connection (call it in the same step, before any
    /// trade message is handled): its open trade ends <see cref="TradeEnd.Disconnected"/> for the partner, and the prompts of its
    /// requests are withdrawn. The leaving player itself is told nothing (its connection is gone or is a new one with no window).
    /// </summary>
    public void Leave(long playerId)
    {
        if (Rules.Leave(playerId) is { } ended) Ended(ended, skip: playerId);
        Reconcile();
    }

    /// <summary>A save alert: the player whose trade partner's saves stopped is told that its later changes can't be saved.</summary>
    public void Alert(SaveAlert alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        if (alert.Kind != SaveAlertKind.TradeBlocked) return;
        foreach (var lease in _joins.Leases)
            if (lease is { State: LeaseState.Online, PeerId: not null } && lease.CharacterId == alert.CharacterId)
                Send(lease, ChatRules.SystemLine(lease.PlayerId, TradeBlockedText).Line);
    }

    // Both sides see the trade as it is now.
    private void Views(Trade trade)
    {
        foreach (var side in new[] { trade.A, trade.B })
            if (OnlineLeaseOfPlayer(side.PlayerId) is { } lease) Send(lease, TradeViewMessage.For(trade, side.PlayerId));
    }

    // Both sides hear how it ended; a swap is followed by both players' new state, since it raised their revisions.
    private void Ended(TradeEnded ended, long? skip = null)
    {
        foreach (var side in new[] { ended.Trade.A, ended.Trade.B })
        {
            if (side.PlayerId == skip || OnlineLeaseOfPlayer(side.PlayerId) is not { } lease) continue;
            Send(lease, new TradeEndedMessage(ended.Reason));
            if (ended.Reason != TradeEnd.Completed) continue;
            Send(lease, PlayerStateMessages.Items(side.Trader.Player));
            Send(lease, PlayerStateMessages.Skills(side.Trader.Player));
        }
    }

    // A prompt whose request no longer waits (replaced, declined, expired, dropped) is withdrawn, unless it opened the trade.
    private void Reconcile()
    {
        if (_prompts.Count == 0) return;
        List<long>? gone = null;
        foreach (var (from, prompt) in _prompts)
        {
            if (Rules.RequestFrom(from) is { } waiting && waiting.To.PlayerId == prompt.To) continue;
            (gone ??= []).Add(from);
            var opened = Rules.TradeOf(prompt.To) is { } trade && trade.PartnerOf(prompt.To).PlayerId == from;
            if (!opened && OnlineLeaseOfPlayer(prompt.To) is { } target) Send(target, new TradeWithdrawnMessage(prompt.FromName));
        }
        if (gone is null) return;
        foreach (var from in gone) _prompts.Remove(from);
    }

    private static TradeRefusal Mirrored(TradeRefusal refusal) => refusal switch
    {
        TradeRefusal.OwnBagFull => TradeRefusal.PartnerBagFull,
        TradeRefusal.PartnerBagFull => TradeRefusal.OwnBagFull,
        TradeRefusal.PlayerFrozen => TradeRefusal.PartnerBusy,
        _ => refusal,
    };

    // The server's own map: a lease's player, character and name, never a value a client sent.
    private static Trader Trader(TownLease lease) => new(lease.Player, lease.CharacterId, lease.Record.Name);

    // In town: an online lease with a pose in the town's presence (a player in a dungeon or leaving has none).
    private TradeContext Context(long tick)
    {
        _inTown.Clear();
        _positions.Clear();
        foreach (var lease in _joins.Leases)
        {
            if (lease.State != LeaseState.Online || _presence.PoseOf(lease.PlayerId) is not { } pose) continue;
            _inTown.Add(lease.PlayerId);
            _positions[lease.PlayerId] = new Vector3(pose.X, pose.Y, pose.Z);
        }
        return new TradeContext(tick) { InTown = _inTown, Positions = _positions };
    }

    private TownLease? OnlineLeaseOfPeer(int peerId) =>
        _joins.LeaseOf(peerId) is { State: LeaseState.Online } lease && lease.PeerId == peerId ? lease : null;

    private TownLease? OnlineLeaseOfPlayer(long playerId)
    {
        foreach (var lease in _joins.Leases)
            if (lease is { State: LeaseState.Online, PeerId: not null } && lease.PlayerId == playerId) return lease;
        return null;
    }

    // An exact name first, then one that differs only in case.
    private TownLease? Named(string name)
    {
        TownLease? folded = null;
        foreach (var lease in _joins.Leases)
        {
            if (lease is not { State: LeaseState.Online, PeerId: not null }) continue;
            if (string.Equals(lease.Record.Name, name, StringComparison.Ordinal)) return lease;
            if (folded is null && string.Equals(lease.Record.Name, name, StringComparison.OrdinalIgnoreCase)) folded = lease;
        }
        return folded;
    }

    private void Send(TownLease lease, IMessage message)
    {
        if (lease.PeerId is { } peer) _outbox.Add(new TownSend(peer, message));
    }
}
