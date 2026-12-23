using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Sessions;

public enum PeerState
{
    /// <summary>Connected, no accepted hello yet.</summary>
    Connecting,
    /// <summary>The handshake is done.</summary>
    Joined,
    /// <summary>Being disconnected (refused, timed out or said goodbye); waiting for the transport to drop it.</summary>
    Leaving,
}

/// <summary>
/// What the network glue does with something a peer sent: hand <see cref="Message"/> to the game, send
/// <see cref="Reply"/> back, then close the connection when <see cref="Close"/> is set. <see cref="Refusal"/> says
/// why the input was refused (already counted and logged).
/// </summary>
public readonly record struct PeerOutcome(IMessage? Message, IMessage? Reply, bool Close, RefusalReason? Refusal)
{
    public static readonly PeerOutcome None = new(null, null, false, null);
}

/// <summary>
/// The server's connected peers and their handshake. The glue calls <see cref="Connect"/> and <see cref="Remove"/>
/// from the transport's connect and disconnect signals, <see cref="Receive"/> for every packet, and
/// <see cref="Expire"/> once per tick. Cost per tick: one pass over at most <see cref="OnlineLimits.MaxPeers"/> peers.
/// </summary>
public sealed class PeerRegistry
{
    private sealed class Peer(long connectedTick)
    {
        public long ConnectedTick { get; } = connectedTick;
        public PeerState State { get; set; } = PeerState.Connecting;
    }

    private readonly Dictionary<int, Peer> _peers = [];
    private readonly OnlineLimits _limits;
    private readonly ushort _protocolVersion;
    private readonly string _dataVersion;
    private readonly RefusedPacketLog _log;
    private readonly MessageCatalog _catalog;

    public PeerRegistry(OnlineLimits limits, string dataVersion, RefusedPacketLog log,
        ushort protocolVersion = OnlineProtocol.Version, MessageCatalog? catalog = null)
    {
        _limits = limits.Sanitized();
        _dataVersion = dataVersion;
        _log = log;
        _protocolVersion = protocolVersion;
        _catalog = catalog ?? MessageCatalog.Protocol;
    }

    public OnlineLimits Limits => _limits;
    public int Count => _peers.Count;

    public PeerState? StateOf(int peerId) => _peers.TryGetValue(peerId, out var p) ? p.State : null;

    /// <summary>A transport connection opened. Over the peer limit the peer is told and closed.</summary>
    public PeerOutcome Connect(int peerId, long tick)
    {
        if (_peers.ContainsKey(peerId)) return Refuse(RefusalReason.UnexpectedMessage, peerId, tick);
        if (_peers.Count >= _limits.MaxPeers)
        {
            _log.Report(RefusalReason.PeerLimit, peerId, tick);
            return new PeerOutcome(null, new Disconnect(DisconnectReason.ServerFull, ""), true, RefusalReason.PeerLimit);
        }
        _peers[peerId] = new Peer(tick);
        return PeerOutcome.None;
    }

    /// <summary>The transport dropped the connection.</summary>
    public void Remove(int peerId) => _peers.Remove(peerId);

    public PeerOutcome Receive(int peerId, ReadOnlyMemory<byte> packet, long tick)
    {
        if (!_peers.TryGetValue(peerId, out var peer)) return Refuse(RefusalReason.UnexpectedMessage, peerId, tick);
        if (peer.State == PeerState.Leaving) return PeerOutcome.None;
        var decoded = MessageCodec.Decode(packet, _catalog);
        if (decoded.Message is not { } message) return Refuse(decoded.Refusal ?? RefusalReason.OutOfRange, peerId, tick);

        if (message is Disconnect)
        {
            peer.State = PeerState.Leaving;
            return new PeerOutcome(message, null, true, null);
        }
        if (peer.State == PeerState.Connecting)
        {
            if (message is not Hello hello) return Refuse(RefusalReason.UnexpectedMessage, peerId, tick);
            if (Handshake.Check(hello, _protocolVersion, _dataVersion) is { } refused)
            {
                peer.State = PeerState.Leaving;
                var reason = refused.Reason == HandshakeRefusal.ProtocolVersion
                    ? RefusalReason.WrongProtocolVersion
                    : RefusalReason.WrongDataVersion;
                _log.Report(reason, peerId, tick);
                return new PeerOutcome(null, refused, true, reason);
            }
            peer.State = PeerState.Joined;
            return new PeerOutcome(null, new Welcome(peerId, Math.Max(tick, 0)), false, null);
        }
        return message switch
        {
            Hello => Refuse(RefusalReason.UnexpectedMessage, peerId, tick),
            Ping ping => new PeerOutcome(null, new Pong(ping.Sequence, ping.SentTick, Math.Max(tick, 0)), false, null),
            _ => new PeerOutcome(message, null, false, null),
        };
    }

    /// <summary>Peers that didn't say hello within the handshake timeout, now leaving, each with the message to send before closing.</summary>
    public IReadOnlyList<(int PeerId, Disconnect Message)> Expire(long tick)
    {
        List<(int, Disconnect)>? expired = null;
        foreach (var (id, peer) in _peers)
        {
            if (peer.State != PeerState.Connecting || tick - peer.ConnectedTick < _limits.HandshakeTimeoutTicks) continue;
            peer.State = PeerState.Leaving;
            _log.Report(RefusalReason.HandshakeTimeout, id, tick);
            (expired ??= []).Add((id, new Disconnect(DisconnectReason.HandshakeTimeout, "")));
        }
        return expired ?? (IReadOnlyList<(int, Disconnect)>)[];
    }

    private PeerOutcome Refuse(RefusalReason reason, int peerId, long tick)
    {
        _log.Report(reason, peerId, tick);
        return new PeerOutcome(null, null, false, reason);
    }
}
