namespace Ashgate.Online.Sessions;

/// <summary>
/// Keeps a forced close from eating the goodbye just sent to the same peer. A client drops what arrives in the poll that sees
/// the disconnect (ENet resets the peer's queues, and Godot's client-mode <c>close()</c> clears the packets not yet read), and a
/// forced close sends its disconnect right behind the goodbye. So a forced close within <see cref="GraceTicks"/> of the peer's
/// goodbye is held: the glue closes it with disconnect-later (sent once the goodbye is acknowledged) and forces it only once
/// <see cref="Due"/> hands it back. The glue calls <see cref="GoodbyeSent"/> for every goodbye it sends and <see cref="Forget"/>
/// once the transport dropped the peer. Cost: one entry per peer told goodbye, until it is dropped or forced.
/// </summary>
public sealed class ForcedCloses(int graceTicks)
{
    private readonly Dictionary<int, long> _goodbyes = [];
    private readonly Dictionary<int, long> _held = [];

    /// <summary>Ticks a goodbye has before a forced close may follow it (the leaving timeout, so the client can acknowledge it).</summary>
    public int GraceTicks { get; } = Math.Max(1, graceTicks);

    /// <summary>Peers whose forced close is held for their goodbye.</summary>
    public int HeldCount => _held.Count;

    public void GoodbyeSent(int peerId, long tick) => _goodbyes[peerId] = tick;

    /// <summary>
    /// True: force the close now. False: the peer heard a goodbye less than <see cref="GraceTicks"/> ago, so the glue closes it
    /// with disconnect-later instead, and <see cref="Due"/> hands it back once the goodbye had its time.
    /// The leaving timeout's own forced close goes at once only because every goodbye is sent on the tick of the registry's leave.
    /// </summary>
    public bool CloseNow(int peerId, long tick)
    {
        if (_goodbyes.TryGetValue(peerId, out var sent) && tick - sent < GraceTicks)
        {
            _held[peerId] = sent + GraceTicks;
            return false;
        }
        _goodbyes.Remove(peerId);
        _held.Remove(peerId);
        return true;
    }

    /// <summary>Held closes whose goodbye had its time by <paramref name="tick"/>, in peer id order; each is forgotten as it is returned.</summary>
    public IReadOnlyList<int> Due(long tick)
    {
        if (_held.Count == 0) return [];
        List<int>? due = null;
        foreach (var (id, at) in _held)
            if (tick >= at) (due ??= []).Add(id);
        if (due is null) return [];
        due.Sort();
        foreach (var id in due)
        {
            _held.Remove(id);
            _goodbyes.Remove(id);
        }
        return due;
    }

    /// <summary>The transport dropped the peer (or a new connection took its id): nothing is held for it any more.</summary>
    public void Forget(int peerId)
    {
        _goodbyes.Remove(peerId);
        _held.Remove(peerId);
    }
}
