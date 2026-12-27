using System.Globalization;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Testing;

/// <summary>
/// A test link's conditions (scenario harness only): every packet is held back by <see cref="OneWayDelayMs"/> plus or
/// minus up to <see cref="JitterMs"/> in each direction, and a packet sent unreliable (either unreliable mode) is
/// dropped with <see cref="UnreliableDropRate"/>. Reliable packets are never dropped: the transport already
/// delivered them, so a drop here would be a loss ENet can't repair. Every choice comes from <see cref="Seed"/>.
/// </summary>
public sealed record NetworkConditions(int OneWayDelayMs, int JitterMs, double UnreliableDropRate, ulong Seed)
{
    // At both caps a hello (4 s one way) beats the server's 5 s handshake timeout (OnlineLimits.DefaultHandshakeTimeoutTicks)
    // and a round trip (8 s) the client's 10 s answer timeout (ClientConfig.DefaultAnswerTimeoutMs).
    public const int MaxDelayMs = 2000;
    public const int MaxJitterMs = 2000;

    public const string DelayArg = "--net-delay";
    public const string JitterArg = "--net-jitter";
    public const string DropArg = "--net-drop";
    public const string SeedArg = "--net-seed";

    public static NetworkConditions None { get; } = new(0, 0, 0, 0);

    public bool IsNone => OneWayDelayMs == 0 && JitterMs == 0 && UnreliableDropRate == 0;

    /// <summary>The command-line form, read back by <see cref="Parse"/>.</summary>
    public IEnumerable<string> ToArgs() =>
    [
        DelayArg, OneWayDelayMs.ToString(CultureInfo.InvariantCulture),
        JitterArg, JitterMs.ToString(CultureInfo.InvariantCulture),
        DropArg, UnreliableDropRate.ToString("R", CultureInfo.InvariantCulture),
        SeedArg, Seed.ToString(CultureInfo.InvariantCulture),
    ];

    public override string ToString() =>
        $"delay {OneWayDelayMs} ms, jitter {JitterMs} ms, unreliable drop {UnreliableDropRate.ToString("0.###", CultureInfo.InvariantCulture)}, seed {Seed}";

    /// <summary>
    /// Reads the conditions from command-line arguments. A missing setting is 0 (no delay, no jitter, no drop, seed
    /// 0); a setting given with a bad or out-of-range value returns null with <paramref name="error"/> naming it.
    /// </summary>
    public static NetworkConditions? Parse(IReadOnlyList<string> args, out string? error)
    {
        error = null;
        if (!Int(args, DelayArg, MaxDelayMs, out var delay, ref error)
            || !Int(args, JitterArg, MaxJitterMs, out var jitter, ref error)) return null;
        var drop = 0.0;
        if (ValueOf(args, DropArg, out var dropText))
        {
            if (!double.TryParse(dropText, NumberStyles.Float, CultureInfo.InvariantCulture, out drop) || double.IsNaN(drop) || drop < 0 || drop > 1)
            {
                error = $"{DropArg} '{dropText}' must be a number from 0 to 1";
                return null;
            }
        }
        ulong seed = 0;
        if (ValueOf(args, SeedArg, out var seedText) && !ulong.TryParse(seedText, NumberStyles.None, CultureInfo.InvariantCulture, out seed))
        {
            error = $"{SeedArg} '{seedText}' must be a whole number from 0 to {ulong.MaxValue}";
            return null;
        }
        return new NetworkConditions(delay, jitter, drop, seed);
    }

    private static bool Int(IReadOnlyList<string> args, string flag, int max, out int value, ref string? error)
    {
        value = 0;
        if (!ValueOf(args, flag, out var text)) return true;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= max) return true;
        error = $"{flag} '{text}' must be a whole number of milliseconds from 0 to {max}";
        return false;
    }

    /// <summary>False when the flag is absent; a flag with no value after it reads as an empty (bad) value.</summary>
    private static bool ValueOf(IReadOnlyList<string> args, string flag, out string value)
    {
        value = "";
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] != flag) continue;
            value = i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : "";
            return true;
        }
        return false;
    }
}

/// <summary>
/// One direction of a test link under <see cref="NetworkConditions"/>: packets go in with their delivery and channel
/// and come out when they are due, ordered as ENet orders them on the ENet channel Godot puts them on. On Godot channel 0
/// reliable and unreliable-ordered packets use two ENet channels, so they are never ordered against each other; on a
/// channel of 1 or more they share one. On an ENet channel, reliable packets leave in the order they came in;
/// an unreliable-ordered packet waits for the reliable ones sent before it, never delays a later one, and is dropped as
/// stale (<see cref="Stale"/>) when a packet sent after it on its ENet channel left first. Unreliable packets may
/// overtake anything. The choices are seeded: a drop depends only on the seed and how many unreliable packets came
/// before, a jitter only on the seed and how many packets came before.
/// The due times come from the caller's clock (real time in the game), so when a packet leaves is not repeatable.
/// </summary>
public sealed class ConditionedLink<T>
{
    private readonly NetworkConditions _conditions;
    private readonly SplitMix _dropRng;
    private readonly SplitMix _jitterRng;
    private readonly List<(long DueUs, long Order, T Item, PacketDelivery Delivery, int Lane)> _held = [];
    private readonly Dictionary<int, long> _lastReliableDue = [];
    private readonly Dictionary<int, long> _lastLeftOrder = [];
    private long _order;

    /// <param name="salt">Tells the two directions of one link apart, so they don't make the same choices.</param>
    public ConditionedLink(NetworkConditions conditions, ulong salt)
    {
        _conditions = conditions;
        _dropRng = new SplitMix(conditions.Seed ^ salt ^ 0xD1B54A32D192ED03UL);
        _jitterRng = new SplitMix(conditions.Seed ^ salt ^ 0x9E3779B97F4A7C15UL);
    }

    public NetworkConditions Conditions => _conditions;

    public long Submitted { get; private set; }
    public long SubmittedUnreliable { get; private set; }
    public long Dropped { get; private set; }

    /// <summary>Unreliable-ordered packets dropped because a later packet on their ENet channel left first (not in <see cref="Dropped"/>).</summary>
    public long Stale { get; private set; }

    /// <summary>Packets held back, not yet due.</summary>
    public int Held => _held.Count;

    // The ENet channel a packet travels on: Godot channel 0 splits reliable from the rest, channels above 0 share one each.
    private static int LaneOf(PacketDelivery delivery, int channel) => channel == 0 ? (delivery == PacketDelivery.Reliable ? -1 : -2) : channel;

    /// <summary>Takes a packet in at <paramref name="nowUs"/>; false when it is dropped (never for a reliable one).</summary>
    public bool Submit(T item, PacketDelivery delivery, int channel, long nowUs)
    {
        Submitted++;
        if (delivery != PacketDelivery.Reliable)
        {
            SubmittedUnreliable++;
            if (_conditions.UnreliableDropRate > 0 && _dropRng.NextDouble() < _conditions.UnreliableDropRate)
            {
                Dropped++;
                return false;
            }
        }
        var delayUs = _conditions.OneWayDelayMs * 1000L;
        if (_conditions.JitterMs > 0)
        {
            var span = _conditions.JitterMs * 1000L;
            delayUs += (long)(_jitterRng.NextDouble() * (2 * span + 1)) - span;
        }
        // A jitter larger than the delay is cut at no delay, so such a link's spread is lopsided.
        var due = nowUs + Math.Max(delayUs, 0);
        var lane = LaneOf(delivery, channel);
        if (delivery != PacketDelivery.Unreliable)
        {
            // Both ordered kinds wait for the reliable packets sent before them; only a reliable one holds back later ones.
            if (_lastReliableDue.TryGetValue(lane, out var last)) due = Math.Max(due, last);
            if (delivery == PacketDelivery.Reliable) _lastReliableDue[lane] = due;
        }
        var entry = (due, _order++, item, delivery, lane);
        var at = _held.Count;
        while (at > 0 && Later(_held[at - 1], entry)) at--;
        _held.Insert(at, entry);
        return true;
    }

    /// <summary>Moves every packet due by <paramref name="nowUs"/> into <paramref name="into"/>, in order, leaving out stale ones.</summary>
    public void TakeDue(long nowUs, List<T> into)
    {
        var n = 0;
        while (n < _held.Count && _held[n].DueUs <= nowUs) Leave(_held[n++], into);
        _held.RemoveRange(0, n);
    }

    /// <summary>Moves every held packet into <paramref name="into"/> in order, due or not (the link is closing), leaving out stale ones.</summary>
    public void TakeAll(List<T> into)
    {
        foreach (var h in _held) Leave(h, into);
        _held.Clear();
    }

    private void Leave((long DueUs, long Order, T Item, PacketDelivery Delivery, int Lane) h, List<T> into)
    {
        if (h.Delivery != PacketDelivery.Unreliable)
        {
            if (_lastLeftOrder.TryGetValue(h.Lane, out var newest) && h.Order < newest)
            {
                // A reliable packet is never overtaken on its lane, so only an unreliable-ordered one gets here.
                Stale++;
                return;
            }
            _lastLeftOrder[h.Lane] = h.Order;
        }
        into.Add(h.Item);
    }

    private static bool Later((long DueUs, long Order, T Item, PacketDelivery Delivery, int Lane) a,
        (long DueUs, long Order, T Item, PacketDelivery Delivery, int Lane) b) =>
        a.DueUs > b.DueUs || (a.DueUs == b.DueUs && a.Order > b.Order);

    /// <summary>SplitMix64: small, fast and the same on every platform and .NET version.</summary>
    private sealed class SplitMix(ulong state)
    {
        private ulong _state = state;

        public double NextDouble() => (Next() >> 11) * (1.0 / (1UL << 53));

        private ulong Next()
        {
            var z = _state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}
