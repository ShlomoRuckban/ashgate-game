namespace Ashgate.Online.Sessions;

/// <summary>
/// Hands a batch of packets that arrived on one connection to its session, one at a time, and stops once a handler replaced the
/// session (a reconnect from inside a packet handler): the rest were the old connection's, so they are dropped and none reaches
/// the new session (a stale welcome or goodbye would otherwise end or "welcome" a connection that never got an answer).
/// </summary>
public static class SessionPackets
{
    /// <summary>Hands <paramref name="packets"/> in order while <paramref name="current"/> is still the session it was at the start.</summary>
    /// <returns>How many were handed on.</returns>
    public static int HandOn<TSession, TPacket>(IReadOnlyList<TPacket> packets, Func<TSession?> current, Action<TPacket> hand) where TSession : class
    {
        ArgumentNullException.ThrowIfNull(packets);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(hand);
        var session = current();
        if (session is null) return 0;
        var handed = 0;
        foreach (var packet in packets)
        {
            if (!ReferenceEquals(current(), session)) break;
            hand(packet);
            handed++;
        }
        return handed;
    }
}
