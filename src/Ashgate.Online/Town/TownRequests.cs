using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Town;

/// <summary>
/// What the town sends a player for one request: the result, and after a request that changed the player (also a refused
/// one that caught up a level first) the new item and skill state, in that order.
/// </summary>
public sealed record TownRequestAnswer(RequestResultMessage Result, ItemStateMessage? Items, SkillStateMessage? Skills);

/// <summary>
/// The town's item and skill requests: each online player's request goes through <see cref="RequestHandler"/> against the
/// lease's one <see cref="ServerPlayer"/>, in town (nothing drops, no run), and a character a request changed is saved at most
/// once per <see cref="Storage.SaveTuning.ChangeSaveIntervalTicks"/> (plan assumption 4): the first change saves at once, a
/// change within the interval is saved when it ends, and a leave saves whatever is left (its own save). Driven by
/// <see cref="Update"/> once per tick from the server's main thread, after <see cref="TownJoins.Update"/>. Cost: one handler
/// call per request (at most the rate limit's, 20 a second per player) and one pass over the characters waiting for a save
/// per tick; the changed state sent is the whole item and skill state, about 2 KB for a 40-slot bag and up to about 75 KB at
/// the data caps per changed request (estimate, unmeasured).
/// </summary>
public sealed class TownRequests
{
    private readonly TownJoins _joins;
    // Characters changed since their last save, and when each was last saved for a change; both dropped once off line.
    private readonly HashSet<Guid> _waiting = [];
    private readonly Dictionary<Guid, long> _savedAt = [];
    private readonly List<Guid> _stepping = [];

    public TownRequests(TownJoins joins, RequestLimits? limits = null)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        Handler = new RequestHandler(limits);
    }

    public RequestHandler Handler { get; }

    private long Interval => _joins.Saves.Tuning.ChangeSaveIntervalTicks;

    /// <summary>Characters with a change waiting for its save.</summary>
    public int Waiting => _waiting.Count;

    /// <summary>
    /// <paramref name="peerId"/>'s request, handled against the character it plays; null (nothing to send) when the connection
    /// plays no online character, such as one still joining or one whose leave was taken.
    /// </summary>
    public TownRequestAnswer? Handle(int peerId, PlayerRequestMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_joins.LeaseOf(peerId) is not { State: LeaseState.Online } lease) return null;
        var result = Handler.Handle(lease.Player, message.Request, new RequestContext(tick) { InTown = true });
        if (!result.Changed) return new TownRequestAnswer(result.ToMessage(message.Sequence), null, null);
        Changed(lease.CharacterId, tick);
        return new TownRequestAnswer(result.ToMessage(message.Sequence), PlayerStateMessages.Items(lease.Player), PlayerStateMessages.Skills(lease.Player));
    }

    /// <summary>Saves the changed characters whose interval since their last change save has passed.</summary>
    public void Update(long tick)
    {
        _stepping.Clear();
        _stepping.AddRange(_waiting);
        foreach (var id in _stepping)
        {
            if (!IsOnline(id))
            {
                // The leave took the character's state for its own save.
                _waiting.Remove(id);
                _savedAt.Remove(id);
                continue;
            }
            if (tick - _savedAt.GetValueOrDefault(id, long.MinValue / 2) < Interval) continue;
            Save(id, tick);
        }
        _stepping.Clear();
        // A save older than the interval no longer limits anything.
        if (_savedAt.Count > _waiting.Count)
            foreach (var id in _savedAt.Where(e => !_waiting.Contains(e.Key) && (tick - e.Value >= Interval || !IsOnline(e.Key))).Select(e => e.Key).ToList())
                _savedAt.Remove(id);
    }

    /// <summary>Saves character <paramref name="id"/> for a change made outside a request (a console command), on the same interval as theirs.</summary>
    public void Changed(Guid id, long tick)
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
        _joins.Saves.Save(id);
    }

    private bool IsOnline(Guid id) => _joins.Leases.Any(l => l.CharacterId == id && l.State == LeaseState.Online);
}
