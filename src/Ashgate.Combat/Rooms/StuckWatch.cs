using System.Numerics;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Rooms;

/// <summary>
/// Watches one living enemy for being stuck: it wants to walk (<see cref="WantsToWalk"/>) but stays within
/// <see cref="RoomTuning.StuckDistance"/> of one spot for <see cref="RoomTuning.StuckTicks"/> ticks in a row.
/// Any tick it doesn't want to walk starts the count again, so an enemy that stands still on purpose never counts.
/// </summary>
public sealed class StuckWatch
{
    private readonly int _ticks;
    private readonly float _distance;
    private Vector2 _anchor;
    private int _count;

    public StuckWatch(RoomTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _ticks = Math.Max(tuning.StuckTicks, 1);
        _distance = Math.Max(tuning.StuckDistance, 0f);
    }

    /// <summary>Ticks in a row it has wanted to walk without getting the stuck distance away from where the count started.</summary>
    public int Count => _count;

    /// <summary>
    /// Whether the stuck check applies on this tick: standing, chasing (not in a windup, attack or recovery, which stand
    /// still on purpose), with a move target farther than <paramref name="distance"/>. An enemy waiting for a slot counts
    /// too, walking to its hold point: a wedged enemy whose slot ran out must still be caught. The caller passes a move
    /// target it can reach (a hold point beyond a wall snapped onto the walkable floor).
    /// </summary>
    public static bool WantsToWalk(TargetState state, BrainPhase phase, Vector2? moveTarget, Vector2 position, float distance) =>
        state == TargetState.Standing && phase == BrainPhase.Chase
        && moveTarget is { } target && Vector2.Distance(target, position) > distance;

    /// <summary>One tick. Returns true on the tick it counts as stuck; the count then starts again.</summary>
    public bool Step(Vector2 position, bool wantsToWalk)
    {
        if (!wantsToWalk)
        {
            _count = 0;
            return false;
        }
        if (_count == 0 || Vector2.Distance(position, _anchor) >= _distance)
        {
            _anchor = position;
            _count = 1;
            return false;
        }
        if (++_count < _ticks) return false;
        _count = 0;
        return true;
    }

    public void Clear() => _count = 0;
}
