using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Sessions;

public enum ClientState
{
    /// <summary>The hello is sent; waiting for the server's welcome or refusal.</summary>
    Connecting,
    /// <summary>Welcomed.</summary>
    Joined,
    /// <summary>
    /// The server refused the hello (<see cref="ClientSession.Refusal"/> says why) or turned the connection away with
    /// a goodbye before the welcome (<see cref="ClientSession.Goodbye"/>: server full, handshake timeout).
    /// </summary>
    Refused,
    /// <summary>A side said goodbye after the welcome (<see cref="ClientSession.Goodbye"/> holds the server's, if it sent one).</summary>
    Closed,
    /// <summary>The connection dropped without a refusal or goodbye.</summary>
    Lost,
}

/// <summary>
/// What the client glue does with a packet from the server: hand <see cref="Message"/> to the game, send
/// <see cref="Reply"/> back, close the connection when <see cref="Close"/> is set. <see cref="Refusal"/> says why
/// the packet was refused (already counted and logged).
/// </summary>
public readonly record struct ClientOutcome(IMessage? Message, IMessage? Reply, bool Close, RefusalReason? Refusal)
{
    public static readonly ClientOutcome None = new(null, null, false, null);
}

/// <summary>
/// The client's side of one connection: sends the hello, accepts only what a server may send (the reverse of the
/// registry's direction check), and matches each pong to a ping it sent before measuring the round trip. Every
/// packet is untrusted; nothing here throws on input.
/// </summary>
public sealed class ClientSession
{
    /// <summary>Pings waiting for their pong; an older one is forgotten (its pong is then refused).</summary>
    public const int MaxPendingPings = 16;

    private const int ServerPeerId = 1;
    private readonly RefusedPacketLog _log;
    private readonly MessageCatalog _catalog;
    private readonly List<Ping> _pending = [];
    private uint _nextSequence = 1;

    /// <summary>
    /// The versions are this build's own (<see cref="OnlineProtocol.Version"/> and the computed data version) except
    /// in tests that check a refusal.
    /// </summary>
    /// <exception cref="ArgumentException">The hello can't carry the data version (a setup error).</exception>
    public ClientSession(ushort protocolVersion, string dataVersion, RefusedPacketLog log, MessageCatalog? catalog = null)
    {
        _catalog = catalog ?? MessageCatalog.Protocol;
        if (!MessageCodec.TryEncode(new Hello(protocolVersion, dataVersion), out var hello, out var bad, _catalog))
            throw new ArgumentException($"The data version must be valid text of 1 to {OnlineProtocol.MaxDataVersionBytes} bytes ({bad}).", nameof(dataVersion));
        HelloPacket = hello;
        _log = log;
    }

    /// <summary>The first packet to send once the transport connects.</summary>
    public byte[] HelloPacket { get; }

    public ClientState State { get; private set; } = ClientState.Connecting;
    public Welcome? Welcome { get; private set; }
    public HelloRefused? Refusal { get; private set; }
    public Disconnect? Goodbye { get; private set; }

    /// <summary>The last measured round trip in this client's ticks, or null before the first matched pong.</summary>
    public long? LastRoundTripTicks { get; private set; }

    public int PendingPings => _pending.Count;

    /// <summary>A packet that arrived reliable on channel 0 (how every handshake kind travels).</summary>
    public ClientOutcome Receive(ReadOnlyMemory<byte> packet, long tick) => Receive(packet, 0, PacketDelivery.Reliable, tick);

    /// <summary>A packet with the channel and delivery the transport reported for it.</summary>
    public ClientOutcome Receive(ReadOnlyMemory<byte> packet, int channel, PacketDelivery delivery, long tick)
    {
        // After the session ended, late packets are dropped uncounted.
        if (State is not (ClientState.Connecting or ClientState.Joined)) return ClientOutcome.None;
        var type = packet.Length > 0 ? _catalog.Find(packet.Span[0]) : null;
        if (type is { ServerMaySend: false }) return Refuse(RefusalReason.UnexpectedMessage, tick);
        if (type is not null && !type.ArrivedAsSent(channel, delivery)) return Refuse(RefusalReason.WrongChannel, tick);
        var decoded = MessageCodec.Decode(packet, _catalog);
        if (decoded.Message is not { } message) return Refuse(decoded.Refusal ?? RefusalReason.OutOfRange, tick);

        if (message is Disconnect bye)
        {
            // Before the welcome a goodbye (server full, handshake timeout) turns the client away: a refusal, not a loss.
            State = State == ClientState.Connecting ? ClientState.Refused : ClientState.Closed;
            Goodbye = bye;
            _pending.Clear();
            return new ClientOutcome(message, null, true, null);
        }
        if (State == ClientState.Connecting)
        {
            switch (message)
            {
                case Welcome welcome:
                    State = ClientState.Joined;
                    Welcome = welcome;
                    return new ClientOutcome(message, null, false, null);
                case HelloRefused refused:
                    State = ClientState.Refused;
                    Refusal = refused;
                    return new ClientOutcome(message, null, true, null);
                default:
                    return Refuse(RefusalReason.UnexpectedMessage, tick);
            }
        }
        switch (message)
        {
            case Welcome _:
            case HelloRefused _:
                return Refuse(RefusalReason.UnexpectedMessage, tick);
            case Ping ping:
                return new ClientOutcome(null, new Pong(ping.Sequence, ping.SentTick, Math.Max(tick, 0)), false, null);
            case Pong pong:
                var i = _pending.FindIndex(p => p.Sequence == pong.Sequence && p.SentTick == pong.PingSentTick);
                if (i < 0) return Refuse(RefusalReason.UnexpectedMessage, tick);
                _pending.RemoveAt(i);
                LastRoundTripTicks = Math.Max(tick - pong.PingSentTick, 0);
                return new ClientOutcome(message, null, false, null);
            default:
                return new ClientOutcome(message, null, false, null);
        }
    }

    /// <summary>A ping to send now, remembered until its pong; null unless joined.</summary>
    public Ping? NextPing(long tick)
    {
        if (State != ClientState.Joined) return null;
        var ping = new Ping(_nextSequence++, Math.Max(tick, 0));
        if (_pending.Count >= MaxPendingPings) _pending.RemoveAt(0);
        _pending.Add(ping);
        return ping;
    }

    /// <summary>The client quits: the goodbye to send before closing, or null when the session already ended.</summary>
    public Disconnect? Quit()
    {
        if (State is not (ClientState.Connecting or ClientState.Joined)) return null;
        State = ClientState.Closed;
        _pending.Clear();
        return new Disconnect(DisconnectReason.ClientQuit, "");
    }

    /// <summary>The transport dropped the connection: lost, unless the server already refused or said goodbye.</summary>
    public void TransportClosed()
    {
        if (State is ClientState.Connecting or ClientState.Joined) State = ClientState.Lost;
        _pending.Clear();
    }

    private ClientOutcome Refuse(RefusalReason reason, long tick)
    {
        _log.Report(reason, ServerPeerId, tick);
        return new ClientOutcome(null, null, false, reason);
    }
}
