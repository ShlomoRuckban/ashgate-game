using System.Numerics;

namespace Ashgate.Combat.Rooms;

/// <summary>Where an enemy spawns (or is put back) so it doesn't appear on a player: its spawn point pushed clear of every player.</summary>
public static class SpawnClearance
{
    /// <summary>The default spacing, in metres, of the rings of candidate spots around the spawn point.</summary>
    public const float DefaultRingStep = 0.5f;

    /// <summary>Candidate spots per ring.</summary>
    public const int Directions = 16;

    /// <summary>The default farthest ring, in metres from the spawn point.</summary>
    public const float DefaultMaxPush = 8f;

    /// <summary>
    /// <paramref name="point"/> when it is at least <paramref name="clearance"/> from every player and
    /// <paramref name="isFree"/> accepts it. Otherwise the nearest such spot on rings <paramref name="ringStep"/> apart around
    /// it (up to <paramref name="maxPush"/>), each ring tried starting from the direction away from the nearest player.
    /// Returns false (and <paramref name="point"/>) when no spot qualifies.
    /// </summary>
    public static bool TryPlace(Vector2 point, IReadOnlyList<Vector2> players, float clearance, Func<Vector2, bool> isFree, out Vector2 placed,
        float ringStep = DefaultRingStep, float maxPush = DefaultMaxPush)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(isFree);
        clearance = float.IsFinite(clearance) ? Math.Max(clearance, 0f) : 0f;
        ringStep = float.IsFinite(ringStep) && ringStep >= RoomTuning.MinRingStep ? ringStep : DefaultRingStep;
        maxPush = float.IsFinite(maxPush) ? Math.Clamp(maxPush, ringStep, RoomTuning.MaxDistance) : DefaultMaxPush;
        if (Clear(point, players, clearance) && isFree(point))
        {
            placed = point;
            return true;
        }
        var away = AwayFromNearest(point, players);
        var start = MathF.Atan2(away.Y, away.X);
        for (var ring = 1; ring * ringStep <= maxPush + 1e-4f; ring++)
        {
            for (var i = 0; i < Directions; i++)
            {
                // 0, +1, -1, +2, -2, ... steps from the away direction, so the push goes away from the player first.
                var step = (i + 1) / 2 * (i % 2 == 1 ? 1 : -1);
                var angle = start + step * (2f * MathF.PI / Directions);
                var candidate = point + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (ring * ringStep);
                if (!Clear(candidate, players, clearance) || !isFree(candidate)) continue;
                placed = candidate;
                return true;
            }
        }
        placed = point;
        return false;
    }

    private static bool Clear(Vector2 spot, IReadOnlyList<Vector2> players, float clearance)
    {
        foreach (var p in players)
            if (Vector2.Distance(p, spot) < clearance) return false;
        return true;
    }

    /// <summary>The unit direction from the nearest player to the point; +X when there is no player or it stands on the point.</summary>
    private static Vector2 AwayFromNearest(Vector2 point, IReadOnlyList<Vector2> players)
    {
        var best = float.MaxValue;
        var away = Vector2.UnitX;
        foreach (var p in players)
        {
            var d = Vector2.Distance(p, point);
            if (d >= best) continue;
            best = d;
            away = d > 1e-4f ? (point - p) / d : Vector2.UnitX;
        }
        return away;
    }
}
