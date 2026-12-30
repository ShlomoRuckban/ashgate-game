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
/// why the input was refused (already counted and logged). <see cref="Dropped"/> is the state of a session the
/// registry dropped or ended with this outcome (a duplicate connect's old session, a server-side leave), so the glue
/// tells the game "player left" only for a joined one.
/// </summary>
public readonly record struct PeerOutcome(IMessage? Message, IMessage? Reply, bool Close, RefusalReason? Refusal)
{
    public static readonly PeerOutcome None = new(null, null, false, null);

    public PeerState? Dropped { get; init; }
}

/// <summary>
/// A peer <see cref="PeerRegistry.Expire"/> acted on: send <see cref="Goodbye"/> and close (a handshake timeout; the
/// peer is now leaving), or, with <see cref="ForceClose"/>, close it at once (a leaving peer past the leaving
/// timeout, already forgotten by the registry).
/// </summary>
public readonly record struct PeerExpiry(int PeerId, Disconnect? Goodbye, bool ForceClose);

/// <summary>
/// The server's connected peers and their handshake. The glue calls <see cref="Connect"/> and <see cref="Remove"/>
/// from the transport's connect and disconnect signals, <see cref="Receive"/> for every packet, and
/// <see cref="Expire"/> once per tick. Cost per tick: one pass over at most <see cref="OnlineLimits.MaxPeers"/> peers.
/// </summary>
public sealed class PeerRegistry
{
    private sealed class Peer(long connectedTick, string? address)
    {
        public long ConnectedTick { get; } = connectedTick;
        public string? Address { get; } = address;
        public PeerState State { get; private set; } = PeerState.Connecting;
        public long LeavingSinceTick { get; private set; }
        public long WelcomedTick { get; private set; }
        public bool JoinStarted { get; set; }
        private long _windowStart;
        private int _windowPackets;

        public void Join(long tick)
        {
            State = PeerState.Joined;
            WelcomedTick = tick;
        }

        /// <summary>Counts one packet in the current fixed window; false once the window holds <paramref name="max"/> already.</summary>
        public bool TakePacket(long tick, int windowTicks, int max)
        {
            if (_windowPackets == 0 || tick - _windowStart >= windowTicks)
            {
                _windowStart = tick;
                _windowPackets = 0;
            }
            if (_windowPackets >= max) return false;
            _windowPackets++;
            return true;
        }

        public void Leave(long tick)
        {
            State = PeerState.Leaving;
            LeavingSinceTick = tick;
        }
    }

    private readonly Dictionary<int, Peer> _peers = [];
    private readonly OnlineLimits _limits;
    private readonly string _dataVersion;
    private readonly RefusedPacketLog _log;
    private readonly MessageCatalog _catalog;

    /// <summary>The server's protocol version is always <see cref="OnlineProtocol.Version"/>, the one this build's codec reads.</summary>
    /// <exception cref="ArgumentException">The data version is empty or longer than the hello can carry (a setup error).</exception>
    public PeerRegistry(OnlineLimits limits, string dataVersion, RefusedPacketLog log, MessageCatalog? catalog = null)
    {
        // The same field rules as the hello's, so every welcome and refusal can encode.
        if (!MessageCodec.TryEncode(new Hello(OnlineProtocol.Version, dataVersion), out _, out var bad))
            throw new ArgumentException($"The data version must be valid text of 1 to {OnlineProtocol.MaxDataVersionBytes} bytes ({bad}).", nameof(dataVersion));
        _limits = limits.Sanitized();
        _dataVersion = dataVersion;
        _log = log;
        _catalog = catalog ?? MessageCatalog.Protocol;
    }

    public OnlineLimits Limits => _limits;
    public int Count => _peers.Count;

    public PeerState? StateOf(int peerId) => _peers.TryGetValue(peerId, out var p) ? p.State : null;

    /// <summary>
    /// A transport connection opened. Over the peer limit the peer is told and closed. An id of 1 or less (1 is the
    /// server's own) or one already held is refused and closed; a held id's old session is dropped with it (its state
    /// in <see cref="PeerOutcome.Dropped"/>). A peer whose <paramref name="address"/> already holds
    /// <see cref="OnlineLimits.MaxPeersPerAddress"/> peers is told the server is full and closed; a null address (unknown) isn't counted.
    /// </summary>
    public PeerOutcome Connect(int peerId, long tick, string? address = null)
    {
        if (peerId <= 1 || _peers.ContainsKey(peerId))
        {
            PeerState? dropped = _peers.Remove(peerId, out var old) ? old.State : null;
            _log.Report(RefusalReason.BadPeerId, peerId, tick);
            return new PeerOutcome(null, null, true, RefusalReason.BadPeerId) { Dropped = dropped };
        }
        if (_peers.Count >= _limits.MaxPeers)
        {
            _log.Report(RefusalReason.PeerLimit, peerId, tick);
            return new PeerOutcome(null, new Disconnect(DisconnectReason.ServerFull, ""), true, RefusalReason.PeerLimit);
        }
        if (address is not null && PeersAt(address) >= _limits.MaxPeersPerAddress)
        {
            _log.Report(RefusalReason.AddressLimit, peerId, tick);
            return new PeerOutcome(null, new Disconnect(DisconnectReason.ServerFull, ""), true, RefusalReason.AddressLimit);
        }
        _peers[peerId] = new Peer(tick, address);
        return PeerOutcome.None;
    }

    /// <summary>Peers held from <paramref name="address"/>, in any state.</summary>
    public int PeersAt(string address)
    {
        var count = 0;
        foreach (var peer in _peers.Values)
            if (string.Equals(peer.Address, address, StringComparison.Ordinal)) count++;
        return count;
    }

    /// <summary>
    /// The game took a join from this welcomed peer (to the town or a dungeon), so the join deadline no longer applies to it.
    /// False for a peer not held or not welcomed.
    /// </summary>
    public bool StartJoin(int peerId)
    {
        if (!_peers.TryGetValue(peerId, out var peer) || peer.State != PeerState.Joined) return false;
        peer.JoinStarted = true;
        return true;
    }

    /// <summary>The transport dropped the connection. Returns the peer's state before, or null if it wasn't held (already forgotten).</summary>
    public PeerState? Remove(int peerId) => _peers.Remove(peerId, out var peer) ? peer.State : null;

    /// <summary>
    /// The server ends a session (a shutdown, later a protocol error or a newer join): the peer starts leaving and the
    /// outcome carries the goodbye to send before closing, and the state it had. Nothing for a peer not held or
    /// already leaving.
    /// </summary>
    public PeerOutcome Leave(int peerId, DisconnectReason reason, long tick)
    {
        if (reason is DisconnectReason.Unknown or DisconnectReason.ClientQuit)
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "The server never sends this reason.");
        if (!_peers.TryGetValue(peerId, out var peer) || peer.State == PeerState.Leaving) return PeerOutcome.None;
        var before = peer.State;
        peer.Leave(tick);
        return new PeerOutcome(null, new Disconnect(reason, ""), true, null) { Dropped = before };
    }

    /// <summary>
    /// The server closes a peer after its own last message (a refused join) instead of a goodbye: the peer starts leaving, so its
    /// later packets are ignored and the leaving timeout frees it if the close never completes. False for a peer not held or
    /// already leaving.
    /// </summary>
    public bool EndQuietly(int peerId, long tick)
    {
        if (!_peers.TryGetValue(peerId, out var peer) || peer.State == PeerState.Leaving) return false;
        peer.Leave(tick);
        return true;
    }

    /// <summary>The ids held now, in any state.</summary>
    public IEnumerable<int> PeerIds => _peers.Keys;

    /// <summary>A packet that arrived reliable on channel 0 (how every handshake kind travels).</summary>
    public PeerOutcome Receive(int peerId, ReadOnlyMemory<byte> packet, long tick) =>
        Receive(peerId, packet, 0, PacketDelivery.Reliable, tick);

    /// <summary>A packet with the channel and delivery the transport reported for it.</summary>
    public PeerOutcome Receive(int peerId, ReadOnlyMemory<byte> packet, int channel, PacketDelivery delivery, long tick)
    {
        if (!_peers.TryGetValue(peerId, out var peer)) return Refuse(RefusalReason.UnexpectedMessage, peerId, tick);
        if (peer.State == PeerState.Leaving) return PeerOutcome.None;
        // Before anything is read, so a flood costs one count per packet.
        if (!peer.TakePacket(tick, _limits.PacketWindowTicks, _limits.MaxPacketsPerWindow)) return Refuse(RefusalReason.PacketRate, peerId, tick);
        // Checked on the kind byte before decoding, so even a malformed server-only kind counts as unexpected.
        var type = packet.Length > 0 ? _catalog.Find(packet.Span[0]) : null;
        if (type is { ClientMaySend: false }) return Refuse(RefusalReason.UnexpectedMessage, peerId, tick);
        if (type is not null && !type.ArrivedAsSent(channel, delivery)) return Refuse(RefusalReason.WrongChannel, peerId, tick);
        var decoded = MessageCodec.Decode(packet, _catalog);
        if (decoded.Message is not { } message) return Refuse(decoded.Refusal ?? RefusalReason.OutOfRange, peerId, tick);

        if (message is Disconnect bye)
        {
            // A client only ever says it is quitting; the other reasons (and unknown ones) are the server's.
            if (bye.Reason != DisconnectReason.ClientQuit) return Refuse(RefusalReason.UnexpectedMessage, peerId, tick);
            // The game only hears goodbyes from peers it was told had joined.
            var joined = peer.State == PeerState.Joined;
            peer.Leave(tick);
            return new PeerOutcome(joined ? message : null, null, true, null);
        }
        if (peer.State == PeerState.Connecting)
        {
            if (message is not Hello hello) return Refuse(RefusalReason.UnexpectedMessage, peerId, tick);
            if (Handshake.Check(hello, OnlineProtocol.Version, _dataVersion) is { } refused)
            {
                peer.Leave(tick);
                var reason = refused.Reason == HandshakeRefusal.ProtocolVersion
                    ? RefusalReason.WrongProtocolVersion
                    : RefusalReason.WrongDataVersion;
                _log.Report(reason, peerId, tick);
                return new PeerOutcome(null, refused, true, reason);
            }
            peer.Join(tick);
            return new PeerOutcome(null, new Welcome(peerId, Math.Max(tick, 0)), false, null);
        }
        return message switch
        {
            Hello => Refuse(RefusalReason.UnexpectedMessage, peerId, tick),
            Ping ping => new PeerOutcome(null, new Pong(ping.Sequence, ping.SentTick, Math.Max(tick, 0)), false, null),
            _ => new PeerOutcome(message, null, false, null),
        };
    }

    /// <summary>
    /// Connecting peers past the handshake timeout, and welcomed peers that sent no join (<see cref="StartJoin"/>) within the
    /// join deadline, start leaving with a goodbye; leaving peers past the leaving
    /// timeout are forgotten (their slot is free again) and must be force-closed.
    /// </summary>
    public IReadOnlyList<PeerExpiry> Expire(long tick)
    {
        List<PeerExpiry>? expired = null;
        foreach (var (id, peer) in _peers)
        {
            if (peer.State == PeerState.Connecting && tick - peer.ConnectedTick >= _limits.HandshakeTimeoutTicks)
            {
                peer.Leave(tick);
                _log.Report(RefusalReason.HandshakeTimeout, id, tick);
                (expired ??= []).Add(new PeerExpiry(id, new Disconnect(DisconnectReason.HandshakeTimeout, ""), false));
            }
            else if (peer.State == PeerState.Joined && !peer.JoinStarted && tick - peer.WelcomedTick >= _limits.JoinDeadlineTicks)
            {
                // The handshake's own goodbye: to the player it reads the same ("didn't hear from the game in time").
                peer.Leave(tick);
                _log.Report(RefusalReason.JoinTimeout, id, tick);
                (expired ??= []).Add(new PeerExpiry(id, new Disconnect(DisconnectReason.HandshakeTimeout, ""), false));
            }
            else if (peer.State == PeerState.Leaving && tick - peer.LeavingSinceTick >= _limits.LeavingTimeoutTicks)
            {
                _log.Report(RefusalReason.LeavingTimeout, id, tick);
                (expired ??= []).Add(new PeerExpiry(id, null, true));
            }
        }
        if (expired is null) return [];
        foreach (var e in expired)
            if (e.ForceClose) _peers.Remove(e.PeerId);
        return expired;
    }

    private PeerOutcome Refuse(RefusalReason reason, int peerId, long tick)
    {
        _log.Report(reason, peerId, tick);
        return new PeerOutcome(null, null, false, reason);
    }
}
