using Ashgate.Combat.Combo;
using Ashgate.Combat.Damage;

namespace Ashgate.Online.Hits;

/// <summary>
/// The dungeon server's combo counters, one per player (M3.7, design.md "Combo counter"): each counts the server's hit events of
/// its own player only, and its <see cref="ComboCounter.Max"/> is that player's max combo for the grade. As in solo the timeout runs
/// on the player's gameplay clock, which hit-stop pauses: here the server's ticks less the ticks the player was frozen, by the first
/// landed hit of its own swings (<see cref="HitEvent.StopsAttacker"/>) and by hits it takes (<see cref="Freeze"/>); overlapping
/// freezes count once (the longest, never the sum).
/// </summary>
public sealed class PlayerCombos
{
    private sealed class Entry(ulong id, ComboTuning tuning, long serverTick)
    {
        public ComboCounter Counter { get; } = new(id, tuning);
        public long Clock { get; set; }
        public long SteppedTo { get; set; } = serverTick;
        public long FrozenThrough { get; set; } = long.MinValue;
    }

    private readonly ComboTuning _tuning;
    private readonly Dictionary<long, Entry> _players = [];

    public PlayerCombos(ComboTuning tuning) => _tuning = tuning.Sanitized(out _);

    public ComboTuning Tuning => _tuning;

    /// <summary>The player joined the run (a reconnect keeps its counter).</summary>
    public void Join(long playerId, long serverTick)
    {
        if (!_players.ContainsKey(playerId)) _players[playerId] = new Entry((ulong)playerId, _tuning, serverTick);
    }

    /// <summary>The player left the run for good; its max goes with it, so read it for the grade first.</summary>
    public void Leave(long playerId) => _players.Remove(playerId);

    public int CountOf(long playerId) => _players.TryGetValue(playerId, out var e) ? e.Counter.Count : 0;

    /// <summary>The player's max combo this run (the grade's).</summary>
    public int MaxOf(long playerId) => _players.TryGetValue(playerId, out var e) ? e.Counter.Max : 0;

    /// <summary>Brings every counter up to <paramref name="serverTick"/>: its clock runs on the ticks the player wasn't frozen, and a combo times out on it.</summary>
    public void Step(long serverTick)
    {
        foreach (var e in _players.Values)
        {
            Advance(e, serverTick);
            e.Counter.Advance(e.Clock);
        }
    }

    /// <summary>
    /// A hit event the server resolved on <paramref name="serverTick"/>: it adds to its attacker's combo only (a landed
    /// <see cref="HitOutcome.Hit"/>), and its attacker freezes for the swing's first landed hit.
    /// </summary>
    public void Register(in HitEvent hit, long serverTick)
    {
        if (hit.AttackerId > long.MaxValue || !_players.TryGetValue((long)hit.AttackerId, out var e)) return;
        Advance(e, serverTick);
        e.Counter.Register(hit, e.Clock);
        if (hit.StopsAttacker) FreezeFrom(e, serverTick, hit.Reaction.HitStopTicks);
    }

    /// <summary>The player is frozen for <paramref name="ticks"/> from <paramref name="serverTick"/> by a hit it took (M8.6e).</summary>
    public void Freeze(long playerId, long serverTick, int ticks)
    {
        if (!_players.TryGetValue(playerId, out var e)) return;
        Advance(e, serverTick);
        FreezeFrom(e, serverTick, ticks);
    }

    /// <summary>The player died: its combo ends, its max stays.</summary>
    public void EndCombo(long playerId)
    {
        if (_players.TryGetValue(playerId, out var e)) e.Counter.EndCombo();
    }

    private static void FreezeFrom(Entry e, long serverTick, int ticks)
    {
        if (ticks > 0) e.FrozenThrough = Math.Max(e.FrozenThrough, serverTick + Math.Min(ticks, HitReaction.MaxHitStopTicks));
    }

    // The clock gains the ticks after SteppedTo up to the tick that aren't inside the freeze.
    private static void Advance(Entry e, long serverTick)
    {
        if (serverTick <= e.SteppedTo) return;
        var frozenUntil = Math.Clamp(e.FrozenThrough, e.SteppedTo, serverTick);
        e.Clock += serverTick - frozenUntil;
        e.SteppedTo = serverTick;
    }
}
