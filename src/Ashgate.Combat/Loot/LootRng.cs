using System.Diagnostics.CodeAnalysis;

namespace Ashgate.Combat.Loot;

/// <summary>What a derived seed is for, so one seed and player give separate streams for each use.</summary>
public enum LootStream
{
    /// <summary>A dungeon run's ground drops (shared by the party: <see cref="LootRng.SharedPlayerId"/>).</summary>
    GroundLoot,
    Chest,
    Enhancement,

    /// <summary>The session's ground drops outside a run (test room), apart from any run's.</summary>
    Session,
}

/// <summary>A <see cref="LootRng"/>'s whole state: a plain value a server can save and load (never all zero).</summary>
public readonly record struct LootRngState(ulong S0, ulong S1, ulong S2, ulong S3)
{
    public bool IsZero => (S0 | S1 | S2 | S3) == 0;

    /// <summary>How many of the four words are not zero.</summary>
    public int NonZeroWords => (S0 != 0 ? 1 : 0) + (S1 != 0 ? 1 : 0) + (S2 != 0 ? 1 : 0) + (S3 != 0 ? 1 : 0);
}

/// <summary>
/// The seeded generator behind every loot roll (drops, rarity, scatter, enhancement, chests). Its algorithm is fixed here
/// (xoshiro256**, seeded by SplitMix64), not <c>System.Random</c> or the engine's, so one seed gives the same results on
/// every .NET version, on the client and the server.
/// </summary>
public sealed class LootRng
{
    private const ulong Gamma = 0x9E3779B97F4A7C15;

    /// <summary>The player id that drops shared by the whole party (ground loot) derive their seed with; real ids start at 1.</summary>
    public const long SharedPlayerId = 0;

    private ulong _s0, _s1, _s2, _s3;

    public LootRng(ulong seed)
    {
        var x = seed;
        _s0 = Mix(x);
        _s1 = Mix(x += Gamma);
        _s2 = Mix(x += Gamma);
        _s3 = Mix(x + Gamma);
    }

    private LootRng(LootRngState state) => (_s0, _s1, _s2, _s3) = (state.S0, state.S1, state.S2, state.S3);

    /// <summary>
    /// A generator that continues from a saved <paramref name="state"/>. False when fewer than two of its words are not
    /// zero: all zero only gives zeros and is what a missing save field reads as, and a real state with one word left is
    /// far likelier a partly missing save. The caller then seeds a new generator instead.
    /// </summary>
    public static bool TryRestore(LootRngState state, [NotNullWhen(true)] out LootRng? rng)
    {
        rng = state.NonZeroWords < 2 ? null : new LootRng(state);
        return rng is not null;
    }

    public LootRngState State => new(_s0, _s1, _s2, _s3);

    /// <summary>A generator that continues exactly as this one would, without moving this one.</summary>
    public LootRng Copy() => new(State);

    /// <summary>Fixed salt per stream, part of the algorithm: changing one changes every derived seed of that stream.</summary>
    public static ulong Salt(LootStream stream) => stream switch
    {
        LootStream.GroundLoot => 0x47524F554E44_0001,
        LootStream.Chest => 0x434845535400_0002,
        LootStream.Enhancement => 0x454E48414E43_0003,
        LootStream.Session => 0x53455353494F_0004,
        _ => throw new ArgumentOutOfRangeException(nameof(stream), stream, "unknown loot stream"),
    };

    /// <summary>One SplitMix64 step from state <paramref name="x"/>: add the golden gamma, then mix the bits.</summary>
    public static ulong Mix(ulong x)
    {
        unchecked
        {
            var z = x + Gamma;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }
    }

    /// <summary>
    /// A seed derived from <paramref name="seed"/> and a player: <c>Mix(Mix(seed) + playerId)</c>. The seed is mixed before
    /// the id is added, so seed 1 with player 2 and seed 2 with player 1 differ. Never use <c>HashCode</c> or
    /// <c>GetHashCode</c> for this: .NET seeds them per process.
    /// </summary>
    public static ulong Derive(ulong seed, long playerId) => unchecked(Mix(Mix(seed) + (ulong)playerId));

    /// <summary>
    /// A seed for one use (<paramref name="stream"/>) and a player: <c>Derive(seed ^ Salt(stream), playerId)</c>, so a
    /// player's chest, enhancement and ground loot rolls, and the session's and a run's ground loot, never share a stream
    /// even when they start from one seed.
    /// </summary>
    public static ulong Derive(ulong seed, long playerId, LootStream stream) => Derive(seed ^ Salt(stream), playerId);

    /// <summary>A new generator seeded from this one's next value: one draw here, however many the new one makes.</summary>
    public LootRng Split() => new(NextUInt64());

    public ulong NextUInt64()
    {
        unchecked
        {
            var result = RotateLeft(_s1 * 5, 7) * 9;
            var t = _s1 << 17;
            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;
            _s2 ^= t;
            _s3 = RotateLeft(_s3, 45);
            return result;
        }
    }

    /// <summary>A whole number from 0 to <paramref name="count"/> - 1, each equally likely (no modulo bias).</summary>
    public ulong NextBelow(ulong count)
    {
        if (count == 0) throw new ArgumentOutOfRangeException(nameof(count), "count must be at least 1");
        // Draws at or above the last whole multiple of count are redrawn.
        var skip = (ulong.MaxValue % count + 1) % count;
        var limit = ulong.MaxValue - skip;
        ulong x;
        do x = NextUInt64();
        while (x > limit);
        return x % count;
    }

    /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/>, both included, each equally likely.</summary>
    public int Next(int min, int max)
    {
        if (min > max) throw new ArgumentOutOfRangeException(nameof(max), $"max {max} is below min {min}");
        var span = (ulong)((long)max - min) + 1;
        return (int)(min + (long)NextBelow(span));
    }

    /// <summary>
    /// An index into <paramref name="weights"/>, each picked with its share of the total; weights of 0 or less are never
    /// picked. -1 when no weight is above 0.
    /// </summary>
    public int PickWeighted(IReadOnlyList<int> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        long total = 0;
        foreach (var w in weights)
            if (w > 0) total += w;
        if (total == 0) return -1;
        var roll = (long)NextBelow((ulong)total);
        for (var i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            if (roll < weights[i]) return i;
            roll -= weights[i];
        }
        throw new InvalidOperationException("weights changed during the pick");
    }

    private static ulong RotateLeft(ulong x, int k) => (x << k) | (x >> (64 - k));
}
