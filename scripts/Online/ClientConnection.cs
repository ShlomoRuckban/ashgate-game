using System;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Hosting;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Godot;

namespace Ashgate.Online;

public enum ConnectionStatus
{
    Idle,
    Connecting,
    /// <summary>Welcomed by the server.</summary>
    Connected,
    /// <summary>
    /// The server refused the hello (<see cref="ClientConnection.Refusal"/>) or turned the connection away before the
    /// welcome (<see cref="ClientConnection.Goodbye"/>: server full, handshake timeout). Not worth retrying as is.
    /// </summary>
    Refused,
    /// <summary>The server couldn't be reached, or didn't answer the hello in time.</summary>
    Failed,
    /// <summary>A joined connection dropped, or the server said goodbye after the welcome (<see cref="ClientConnection.Goodbye"/>).</summary>
    Lost,
    /// <summary>This client quit.</summary>
    Closed,
}

/// <summary>
/// The client's connection to a server. The <c>OnlineConnection</c> autoload is one, idle until asked to connect (the
/// login screen); scenarios add more. It connects to the address in <c>user://online.json</c> (or one given), sends
/// the hello with this build's versions, and reports connected, refused (with the reason) or lost through
/// <see cref="StatusChanged"/>. It polls its own <see cref="ENetMultiplayerPeer"/> (no <c>SceneMultiplayer</c>), and
/// every packet goes through <see cref="ClientSession"/> with its channel and mode, which refuses anything a server may
/// not send.
/// </summary>
public partial class ClientConnection : Node
{
    public const string ConfigPath = "user://online.json";
    private const string Tag = "[online]";
    private const int ServerId = 1;

    private ENetMultiplayerPeer? _peer;
    private ClientSession? _session;
    private bool _transportUp;
    private bool _serverGone;
    private RefusedPacketLog? _log;

    // The file digests go out once per process; later data refusals log the short line.
    private static bool _dataDescribed;

    private static void WarnDataRefusal()
    {
        var data = _dataDescribed ? $"data version {DataVersion.Current} ({DataVersion.FileCount} files)" : DataVersion.Describe();
        _dataDescribed = true;
        GD.PushWarning($"{Tag} refused for its data; this client's {data}");
    }
    private ulong _helloSentMs;
    private long _tick;

    public event Action<ConnectionStatus>? StatusChanged;

    public ConnectionStatus Status { get; private set; } = ConnectionStatus.Idle;

    /// <summary>Why the connection is not up, for the player (placeholder text); empty while idle, connecting or connected.</summary>
    public string StatusText { get; private set; } = "";

    public Welcome? Welcome => _session?.Welcome;
    public HelloRefused? Refusal => _session?.Refusal;
    public Disconnect? Goodbye => _session?.Goodbye;
    public long? RoundTripTicks => _session?.LastRoundTripTicks;
    public long RefusedPackets => _log?.Total ?? 0;

    /// <summary>How long the hello waits for its answer, in real time (<see cref="ClientConfig.AnswerTimeoutMs"/>).</summary>
    public int AnswerTimeoutMs { get; set; } = ClientConfig.DefaultAnswerTimeoutMs;

#if DEBUG
    /// <summary>Test only: send this protocol version instead of the build's (a refusal check).</summary>
    public ushort? ProtocolVersionOverride { get; set; }

    /// <summary>Test only: send this data version instead of the computed one (a refusal check).</summary>
    public string? DataVersionOverride { get; set; }
#endif

    public override void _Ready() => SetPhysicsProcess(false);

    /// <summary>Connects to the address and port in <see cref="ConfigPath"/> (or the defaults).</summary>
    public void ConnectConfigured()
    {
        string? json = null;
        if (FileAccess.FileExists(ConfigPath)) json = FileAccess.GetFileAsString(ConfigPath);
        var config = ClientConfigReader.Parse(json, ConfigPath, out var notes);
        foreach (var note in notes) GD.Print($"{Tag} {note}");
        AnswerTimeoutMs = config.AnswerTimeoutMs;
        ConnectTo(config.Address, config.Port);
    }

    public void ConnectTo(string address, int port)
    {
        Close();
        _tick = 0;
        _log = new RefusedPacketLog(line => GD.Print($"{Tag} {line}"));
        var protocol = OnlineProtocol.Version;
        var data = DataVersion.Current;
#if DEBUG
        protocol = ProtocolVersionOverride ?? protocol;
        data = DataVersionOverride ?? data;
#endif
        _session = new ClientSession(protocol, data, _log);
        _peer = new ENetMultiplayerPeer();
        var err = _peer.CreateClient(address, port, MessageCatalog.MaxChannel);
        if (err != Error.Ok)
        {
            GD.Print($"{Tag} can't connect to {address}:{port} ({err})");
            _peer = null;
            SetStatus(ConnectionStatus.Failed, ConnectionText.CouldNotConnect);
            return;
        }
        _transportUp = false;
        _serverGone = false;
        _peer.PeerConnected += OnPeerConnected;
        _peer.PeerDisconnected += OnPeerDisconnected;
        _helloSentMs = Time.GetTicksMsec();
        SetPhysicsProcess(true);
        GD.Print($"{Tag} connecting to {address}:{port}");
        SetStatus(ConnectionStatus.Connecting, "");
    }

    /// <summary>Sends a ping; its round trip shows in <see cref="RoundTripTicks"/> when the pong comes back. False unless connected.</summary>
    public bool SendPing()
    {
        if (_session?.NextPing(_tick) is not { } ping) return false;
        Send(ping);
        return true;
    }

    /// <summary>Says goodbye and closes.</summary>
    public void Quit()
    {
        if (_session?.Quit() is not { } bye) return;
        if (_transportUp)
        {
            Send(bye);
            DisconnectLater();
        }
        // Before ENet connects there is no one to say goodbye to; closing now keeps a late connect from joining.
        else Close();
        SetStatus(ConnectionStatus.Closed, ConnectionText.Goodbye(bye));
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_peer is null || _session is null) return;
        _tick++;
        _peer.Poll();
        // ENet stores the packets and closes on a drop within the poll, so the packets still queued are read first.
        while (_peer is not null && _peer.GetAvailablePacketCount() > 0)
        {
            var from = _peer.GetPacketPeer();
            var channel = _peer.GetPacketChannel();
            var delivery = EnetTransport.ToDelivery(_peer.GetPacketMode());
            OnPacket(from, _peer.GetPacket(), channel, delivery);
        }
        if (_peer is null) return;
        if (_serverGone) OnServerDisconnected();
        // A connect that fails emits no signal: ENet just closes, so the status says it.
        else if (!_transportUp && _peer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Disconnected) OnConnectionFailed();
        if (_peer is null) return;
        _log!.Flush(_tick);
        if (Status == ConnectionStatus.Connecting && Time.GetTicksMsec() - _helloSentMs > (ulong)AnswerTimeoutMs)
        {
            GD.Print($"{Tag} no answer from the server within {AnswerTimeoutMs / 1000} s");
            Close();
            SetStatus(ConnectionStatus.Failed, ConnectionText.CouldNotConnect);
        }
    }

    public override void _ExitTree()
    {
        Quit();
        // The goodbye goes out now; the peer is closed right after.
        _peer?.Host?.Flush();
        Close();
    }

    private void OnPeerConnected(long id)
    {
        if (id != ServerId || _session is not { State: ClientState.Connecting } || _peer is null) return;
        _transportUp = true;
        _peer.SetTargetPeer(ServerId);
        EnetTransport.Put(_peer, _session.HelloPacket, MessageCatalog.Protocol.Find((byte)MessageKind.Hello)!);
    }

    private void OnPeerDisconnected(long id)
    {
        if (id == ServerId) _serverGone = true;
    }

    private void OnConnectionFailed()
    {
        Close();
        // Defensive: a quit closes the peer at once, so no failure should follow it; if one does, it isn't shown.
        if (Status == ConnectionStatus.Closed) return;
        GD.Print($"{Tag} the server could not be reached");
        SetStatus(ConnectionStatus.Failed, ConnectionText.CouldNotConnect);
    }

    private void OnServerDisconnected()
    {
        _session?.TransportClosed();
        var state = _session?.State;
        Close();
        // A refusal or goodbye already set the status; a drop without either is a loss.
        if (state == ClientState.Lost) SetStatus(ConnectionStatus.Lost, ConnectionText.Lost);
    }

    private void OnPacket(int id, byte[] packet, int channel, PacketDelivery delivery)
    {
        if (_session is null || id != ServerId) return;
        var outcome = _session.Receive(packet, channel, delivery, _tick);
        if (outcome.Reply is { } reply) Send(reply);
        switch (outcome.Message)
        {
            case Welcome welcome:
                GD.Print($"{Tag} welcomed as peer {welcome.PeerId}");
                SetStatus(ConnectionStatus.Connected, "");
                break;
            case HelloRefused refused:
                GD.Print($"{Tag} refused: {refused.Reason} (server protocol {refused.ServerProtocolVersion}, data {LogText.Clean(refused.ServerDataVersion)})");
                if (refused.Reason == HandshakeRefusal.DataVersion) WarnDataRefusal();
                SetStatus(ConnectionStatus.Refused, ConnectionText.Refused(refused));
                break;
            case Disconnect bye:
                GD.Print($"{Tag} the server said goodbye: {bye.Reason} {LogText.Clean(bye.Detail)}");
                // Before the welcome the goodbye turns this client away (the session says refused); after it, the connection is lost.
                SetStatus(_session.State == ClientState.Refused ? ConnectionStatus.Refused : ConnectionStatus.Lost, ConnectionText.Goodbye(bye));
                break;
        }
        if (outcome.Close) DisconnectLater();
    }

    private void Send(IMessage message)
    {
        if (_peer?.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected) return;
        if (!EnetTransport.TryEncode(message, out var bytes, out var type, out var refusal))
        {
            GD.PushError($"{Tag} could not encode {message.Kind}: {refusal}");
            return;
        }
        _peer.SetTargetPeer(ServerId);
        EnetTransport.Put(_peer, bytes, type);
    }

    private void DisconnectLater()
    {
        if (_peer?.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected && _peer.GetPeer(ServerId) is { } server)
            server.PeerDisconnectLater();
    }

    private void Close()
    {
        SetPhysicsProcess(false);
        if (_peer is not null)
        {
            _peer.PeerConnected -= OnPeerConnected;
            _peer.PeerDisconnected -= OnPeerDisconnected;
            _peer.Close();
            _peer = null;
        }
    }

    private void SetStatus(ConnectionStatus status, string text)
    {
        if (Status == status && StatusText == text) return;
        Status = status;
        StatusText = text;
        StatusChanged?.Invoke(status);
    }
}
