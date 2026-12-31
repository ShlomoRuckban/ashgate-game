using Ashgate.Combat.Damage;

namespace Ashgate.Online.Hits;

/// <summary>An enemy as the wire names it: its room and its id in that room (M4.4a).</summary>
public readonly record struct EnemyRef(int Room, int EnemyId);

/// <summary>An enemy as the server held it from server tick <see cref="Tick"/> on: its posture and where it stood.</summary>
public readonly record struct TargetEntry(long Tick, TargetPosture Posture, float X, float Y, float Z);

/// <summary>
/// The enemies' postures and positions by server tick, so a claim's target is judged as the attacker's client saw it, at the
/// claim's view tick (question 1). The caller records each enemy every server tick (one entry per tick, a later record of the same
/// tick replacing the earlier). Entries older than <c>capacityTicks</c> before an enemy's newest are dropped, but the newest of them
/// is kept, so every tick inside the capacity still reads a state. Cost: one entry per enemy per tick (estimate, unmeasured: 32
/// enemies times 60 ticks is about 1,900 entries of 24 bytes).
/// </summary>
public sealed class TargetHistory
{
    private readonly int _capacity;
    private readonly Dictionary<EnemyRef, List<TargetEntry>> _targets = [];
    private readonly HashSet<EnemyRef> _trimmed = [];

    public TargetHistory(int capacityTicks) => _capacity = Math.Max(capacityTicks, 1);

    public int Count => _targets.Count;

    public int CapacityTicks => _capacity;

    /// <summary>Records <paramref name="enemy"/> on <paramref name="serverTick"/>; a tick older than its newest is ignored (false).</summary>
    public bool Record(EnemyRef enemy, long serverTick, TargetPosture posture, float x, float y, float z)
    {
        if (!_targets.TryGetValue(enemy, out var entries)) _targets[enemy] = entries = [];
        var entry = new TargetEntry(serverTick, posture, x, y, z);
        if (entries.Count > 0 && serverTick < entries[^1].Tick) return false;
        if (entries.Count > 0 && serverTick == entries[^1].Tick) entries[^1] = entry;
        else entries.Add(entry);
        var oldest = serverTick - _capacity;
        var drop = 0;
        while (drop + 1 < entries.Count && entries[drop + 1].Tick <= oldest) drop++;
        if (drop > 0)
        {
            entries.RemoveRange(0, drop);
            _trimmed.Add(enemy);
        }
        return true;
    }

    /// <summary>
    /// True when the enemy's state at server tick <paramref name="tick"/> was dropped for age: <see cref="At"/>'s null there means
    /// "forgotten", not "didn't exist yet".
    /// </summary>
    public bool Forgot(EnemyRef enemy, long tick) =>
        _trimmed.Contains(enemy) && _targets.TryGetValue(enemy, out var entries) && entries.Count > 0 && tick < entries[0].Tick;

    /// <summary>
    /// The enemy as it was at server tick <paramref name="tick"/>: the newest entry at or before it. Null when it has no entry that
    /// old (it spawned later, so the client can't have seen it) or isn't known.
    /// </summary>
    public TargetEntry? At(EnemyRef enemy, long tick)
    {
        if (!_targets.TryGetValue(enemy, out var entries)) return null;
        int lo = 0, hi = entries.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (entries[mid].Tick <= tick) lo = mid + 1;
            else hi = mid;
        }
        return lo > 0 ? entries[lo - 1] : null;
    }

    /// <summary>Forgets the enemy (its room was left behind, or it died longer ago than the hold).</summary>
    public void Remove(EnemyRef enemy)
    {
        _targets.Remove(enemy);
        _trimmed.Remove(enemy);
    }
}
