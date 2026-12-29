using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Trading;

namespace Ashgate.Online.Dungeon;

/// <summary>What the dungeon sends a player for one request: the result, and after a change the new item and skill state, in that order.</summary>
public sealed record DungeonRequestAnswer(RequestResultMessage Result, ItemStateMessage? Items, SkillStateMessage? Skills);

/// <summary>
/// A dungeon process's item and skill requests and trade messages (M8.5b2b1), engine-free. Each player's request goes through
/// <see cref="RequestHandler"/> against its one <see cref="ServerPlayer"/>, with the whole stay counted as a run (no rune board,
/// enhancement or tree reset) and no drop (<see cref="RequestContext.InDungeon"/>); a split or chest opening takes its new ids
/// from the dungeon's ranges, and is refused <see cref="RequestRefusal.NoItemIds"/> when too few are left. A changed
/// character is saved at most once per <see cref="Storage.SaveTuning.ChangeSaveIntervalTicks"/>, as in town; its leave saves the
/// rest. Trades are town only: every trade message from a player gets <see cref="TradeRefusal.NotInTown"/>. Driven by
/// <see cref="Update"/> once per tick after <see cref="DungeonPlayers.Update"/>. Cost: one handler call per request (at most the
/// rate limit's per player) and one pass over the characters waiting for a save per tick (estimate, unmeasured).
/// </summary>
public sealed class DungeonRequests
{
    private readonly DungeonPlayers _players;
    private readonly HashSet<Guid> _waiting = [];
    private readonly Dictionary<Guid, long> _savedAt = [];
    private readonly List<Guid> _stepping = [];

    public DungeonRequests(DungeonPlayers players, RequestLimits? limits = null)
    {
        _players = players ?? throw new ArgumentNullException(nameof(players));
        Handler = new RequestHandler(limits);
    }

    public RequestHandler Handler { get; }

    /// <summary>Characters with a change waiting for its save.</summary>
    public int Waiting => _waiting.Count;

    private long Interval => _players.Saves.Tuning.ChangeSaveIntervalTicks;

    /// <summary><paramref name="peerId"/>'s request against the player it plays; null (nothing to send) when it plays none or that player is leaving.</summary>
    public DungeonRequestAnswer? Handle(int peerId, PlayerRequestMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_players.PlayerOf(peerId) is not { Leaving: false } player) return null;
        var result = Handler.Handle(player.Player, message.Request, new RequestContext(tick) { InDungeon = true, RunActive = true });
        if (!result.Changed) return new DungeonRequestAnswer(result.ToMessage(message.Sequence), null, null);
        Changed(player.CharacterId, tick);
        return new DungeonRequestAnswer(result.ToMessage(message.Sequence), PlayerStateMessages.Items(player.Player), PlayerStateMessages.Skills(player.Player));
    }

    /// <summary>The answer to a trade message from <paramref name="peerId"/>: refused, trades being town only; null for any other message or a connection that plays no one.</summary>
    public TradeRefusedMessage? Trade(int peerId, IMessage message)
    {
        if (_players.PlayerOf(peerId) is null) return null;
        return message switch
        {
            TradeRequestMessage or TradeAnswerMessage => new TradeRefusedMessage(TradeRefusal.NotInTown),
            TradeActionMessage action => new TradeRefusedMessage(TradeRefusal.NotInTown, action.Action),
            _ => null,
        };
    }

    /// <summary>Saves the changed characters whose interval since their last change save has passed; a leaving one's leave took its state.</summary>
    public void Update(long tick)
    {
        _stepping.Clear();
        _stepping.AddRange(_waiting);
        foreach (var id in _stepping)
        {
            if (!InDungeon(id))
            {
                _waiting.Remove(id);
                _savedAt.Remove(id);
                continue;
            }
            if (tick - _savedAt.GetValueOrDefault(id, long.MinValue / 2) < Interval) continue;
            Save(id, tick);
        }
        _stepping.Clear();
        if (_savedAt.Count > _waiting.Count)
            foreach (var id in _savedAt.Where(e => !_waiting.Contains(e.Key) && (tick - e.Value >= Interval || !InDungeon(e.Key))).Select(e => e.Key).ToList())
                _savedAt.Remove(id);
    }

    private void Changed(Guid id, long tick)
    {
        if (_savedAt.TryGetValue(id, out var at) && tick - at < Interval)
        {
            _waiting.Add(id);
            return;
        }
        Save(id, tick);
    }

    private void Save(Guid id, long tick)
    {
        _waiting.Remove(id);
        _savedAt[id] = tick;
        _players.Saves.Save(id);
    }

    private bool InDungeon(Guid id) => _players.Players.Any(p => p.CharacterId == id && !p.Leaving);
}
