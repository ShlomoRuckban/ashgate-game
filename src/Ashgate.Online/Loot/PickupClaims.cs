using System.Numerics;

namespace Ashgate.Online.Loot;

/// <summary>
/// One R press as the server took it (plan assumption 16): its own tick and the view tick it saw, both already clamped by the
/// tick rules (M8.6b1), and <see cref="Pose"/>, the server's pose of the player at its own tick (the report history).
/// <see cref="SentOwnTick"/> is the own tick as the client sent it, before the clamp: the answer echoes it, so the client can
/// match the answer to its press.
/// </summary>
public sealed record PickupPress(long PlayerId, long OwnTick, long ViewTick, Vector3 Pose, long SentOwnTick);

/// <summary>What <see cref="PickupClaims.Add"/> did with a press.</summary>
public enum PressTaken
{
    /// <summary>Waiting for its tick to settle.</summary>
    Added,

    /// <summary>It replaced this player's press on the same view tick with a later own tick (<see cref="PressAnswer.Dropped"/>).</summary>
    Replaced,

    /// <summary>Refused: this player already has a press on that view tick (pending with an own tick no later, or settled).</summary>
    Duplicate,

    /// <summary>Refused: this player's claim on a later view tick has settled already.</summary>
    Late,

    /// <summary>Refused: this player has <see cref="PickupClaims.MaxPendingPerPlayer"/> presses waiting already.</summary>
    TooMany,
}

/// <summary>The answer to one press: what was done with it, and the press it pushed out, if any.</summary>
public readonly record struct PressAnswer(PressTaken Taken, PickupPress? Dropped = null);

/// <summary>The presses of one view tick that settle together, one per player, in the order they arrived.</summary>
public sealed record SettledClaims(long Tick, IReadOnlyList<PickupPress> Presses);

/// <summary>
/// The pick-up presses of one room waiting to settle (plan assumption 16). One claim per player per view tick: the earliest
/// own tick is kept, and of equal own ticks the first to arrive. View tick t settles once every member of the room has reported
/// a view tick past t, or the hold ran out (the server tick is <c>holdTicks</c> past t), then in the M6.2a order
/// (<see cref="PickupSettle"/>). A press for a tick that settled already (it arrived after every member's report passed it)
/// settles at the next <see cref="Due"/> on its own. A player leaving the room, the run or the connection is
/// <see cref="Remove"/>d: its presses not settled yet are voided. Cost: per player one reported tick and at most
/// <see cref="MaxPendingPerPlayer"/> presses; <see cref="Due"/> looks at the oldest waiting ticks only (estimate, unmeasured).
/// </summary>
public sealed class PickupClaims
{
    /// <summary>A player presses at most once per tick and the clamp keeps view ticks in a short window, far under this.</summary>
    public const int MaxPendingPerPlayer = 64;

    private readonly SortedDictionary<long, List<PickupPress>> _byTick = [];
    private readonly Dictionary<long, long> _viewOf = [];
    private readonly Dictionary<long, long> _lastSettled = [];
    private readonly Dictionary<long, int> _pending = [];

    /// <summary>The room's members, whose reported view ticks hold a tick back from settling.</summary>
    public IReadOnlyCollection<long> Members => _viewOf.Keys;

    /// <summary>Presses waiting to settle.</summary>
    public int Waiting => _pending.Values.Sum();

    /// <summary>The player is in the room now: until it reports a view tick, it holds every tick back (up to the hold).</summary>
    public void Enter(long playerId) => _viewOf.TryAdd(playerId, long.MinValue);

    /// <summary>The player's latest reported view tick (a lower one than reported before changes nothing). Ignored for a non-member.</summary>
    public void Report(long playerId, long viewTick)
    {
        if (_viewOf.TryGetValue(playerId, out var seen) && viewTick > seen) _viewOf[playerId] = viewTick;
    }

    /// <summary>Takes a press (see <see cref="PressTaken"/>).</summary>
    public PressAnswer Add(PickupPress press)
    {
        ArgumentNullException.ThrowIfNull(press);
        if (_lastSettled.TryGetValue(press.PlayerId, out var settled) && press.ViewTick <= settled)
            return new PressAnswer(press.ViewTick == settled ? PressTaken.Duplicate : PressTaken.Late);
        if (!_byTick.TryGetValue(press.ViewTick, out var presses)) presses = null;
        var index = presses?.FindIndex(p => p.PlayerId == press.PlayerId) ?? -1;
        if (index >= 0)
        {
            var held = presses![index];
            if (press.OwnTick >= held.OwnTick) return new PressAnswer(PressTaken.Duplicate);
            presses.RemoveAt(index);
            presses.Add(press);
            return new PressAnswer(PressTaken.Replaced, held);
        }
        if (_pending.GetValueOrDefault(press.PlayerId) >= MaxPendingPerPlayer) return new PressAnswer(PressTaken.TooMany);
        if (presses is null) _byTick[press.ViewTick] = presses = [];
        presses.Add(press);
        _pending[press.PlayerId] = _pending.GetValueOrDefault(press.PlayerId) + 1;
        return new PressAnswer(PressTaken.Added);
    }

    /// <summary>True when view tick <paramref name="tick"/> settles at <paramref name="serverTick"/>: every member reported past it, or the hold ran out.</summary>
    public bool Settles(long tick, long serverTick, long holdTicks) =>
        serverTick - tick >= Math.Max(0, holdTicks) || _viewOf.Values.All(v => v > tick);

    /// <summary>Takes every tick that settles now, oldest first, with its presses (one per player, in arrival order).</summary>
    public IReadOnlyList<SettledClaims> Due(long serverTick, long holdTicks)
    {
        var due = new List<SettledClaims>();
        // Settling is monotone in the tick (a later tick never settles before an earlier one), so stop at the first that waits.
        foreach (var (tick, presses) in _byTick)
        {
            if (!Settles(tick, serverTick, holdTicks)) break;
            due.Add(new SettledClaims(tick, [.. presses]));
        }
        foreach (var settled in due)
        {
            _byTick.Remove(settled.Tick);
            foreach (var press in settled.Presses)
            {
                _lastSettled[press.PlayerId] = Math.Max(_lastSettled.GetValueOrDefault(press.PlayerId, long.MinValue), settled.Tick);
                Unpend(press.PlayerId, 1);
            }
        }
        return due;
    }

    /// <summary>
    /// Voids the player's presses not settled yet and returns them; it stays a member, so its reports still hold ticks back.
    /// It is the part of <see cref="Remove"/> for a player still in the room whose waiting presses must not settle. A player
    /// that leaves the room or the run, or drops its connection, uses <see cref="Remove"/> (plan assumption 17).
    /// </summary>
    public IReadOnlyList<PickupPress> Void(long playerId)
    {
        var voided = new List<PickupPress>();
        foreach (var (tick, presses) in _byTick.ToList())
        {
            voided.AddRange(presses.Where(p => p.PlayerId == playerId));
            presses.RemoveAll(p => p.PlayerId == playerId);
            if (presses.Count == 0) _byTick.Remove(tick);
        }
        _pending.Remove(playerId);
        return voided;
    }

    /// <summary>
    /// The player leaves the room or the run, or drops its connection (a drop included): its unsettled presses are voided and
    /// it no longer holds ticks back.
    /// </summary>
    public IReadOnlyList<PickupPress> Remove(long playerId)
    {
        var voided = Void(playerId);
        _viewOf.Remove(playerId);
        _lastSettled.Remove(playerId);
        return voided;
    }

    private void Unpend(long playerId, int count)
    {
        var left = _pending.GetValueOrDefault(playerId) - count;
        if (left > 0) _pending[playerId] = left;
        else _pending.Remove(playerId);
    }
}
