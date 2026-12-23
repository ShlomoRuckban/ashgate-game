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
    /// <summary>The server refused the hello (<see cref="ClientConnection.Refusal"/>).</summary>
    Refused,
    /// <summary>The server couldn't be reached, or didn't answer the hello in time.</summary>
    Failed,
    /// <summary>The connection dropped, or the server said goodbye (<see cref="ClientConnection.Goodbye"/>).</summary>
    Lost,
    /// <summary>This client quit.</summary>
    Closed,
}

/// <summary>
/// The client's connection to a server. The <c>OnlineConnection</c> autoload is one, idle until asked to connect (the
/// login, M8.2d); scenarios add more. It connects to the address in <c>user://online.json</c> (or one given), sends
/// the hello with this build's versions, and reports connected, refused (with the reason) or lost through
/// <see cref="StatusChanged"/>. Every packet goes through <see cref="ClientSession"/>, which refuses anything a
/// server may not send.
/// </summary>
public partial class ClientConnection : Node
{
    public const string ConfigPath = "user://online.json";
    private const string Tag = "[online]";

    /// <summary>
    /// How long the hello may wait for its answer, in real time: the handshake runs at the network's pace, not the
    /// game's, which scenarios run faster than real time.
    /// </summary>
    public const ulong AnswerTimeoutMs = 10_000;

    private ENetMultiplayerPeer? _peer;
    private SceneMultiplayer? _multiplayer;
    private ClientSession? _session;
    private RefusedPacketLog? _log;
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
        var err = _peer.CreateClient(address, port);
        if (err != Error.Ok)
        {
            GD.Print($"{Tag} can't connect to {address}:{port} ({err})");
            _peer = null;
            SetStatus(ConnectionStatus.Failed, ConnectionText.CouldNotConnect);
            return;
        }
        _multiplayer = new SceneMultiplayer { RootPath = GetPath(), MultiplayerPeer = _peer };
        _multiplayer.ConnectedToServer += OnConnected;
        _multiplayer.ConnectionFailed += OnConnectionFailed;
        _multiplayer.ServerDisconnected += OnServerDisconnected;
        _multiplayer.PeerPacket += OnPacket;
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
        if (_session?.Quit() is { } bye)
        {
            Send(bye);
            DisconnectLater();
            SetStatus(ConnectionStatus.Closed, ConnectionText.Goodbye(bye));
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_multiplayer is null || _session is null) return;
        _tick++;
        _multiplayer.Poll();
        _log!.Flush(_tick);
        if (Status == ConnectionStatus.Connecting && Time.GetTicksMsec() - _helloSentMs > AnswerTimeoutMs)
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

    private void OnConnected()
    {
        if (_session is null) return;
        _multiplayer!.SendBytes(_session.HelloPacket, 1, MultiplayerPeer.TransferModeEnum.Reliable, 0);
    }

    private void OnConnectionFailed()
    {
        GD.Print($"{Tag} the server could not be reached");
        Close();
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

    private void OnPacket(long id, byte[] packet)
    {
        if (_session is null || id != 1) return;
        var outcome = _session.Receive(packet, _tick);
        if (outcome.Reply is { } reply) Send(reply);
        switch (outcome.Message)
        {
            case Welcome welcome:
                GD.Print($"{Tag} welcomed as peer {welcome.PeerId}");
                SetStatus(ConnectionStatus.Connected, "");
                break;
            case HelloRefused refused:
                GD.Print($"{Tag} refused: {refused.Reason} (server protocol {refused.ServerProtocolVersion}, data {LogText.Clean(refused.ServerDataVersion)})");
                SetStatus(ConnectionStatus.Refused, ConnectionText.Refused(refused));
                break;
            case Disconnect bye:
                GD.Print($"{Tag} the server said goodbye: {bye.Reason} {LogText.Clean(bye.Detail)}");
                SetStatus(ConnectionStatus.Lost, ConnectionText.Goodbye(bye));
                break;
        }
        if (outcome.Close) DisconnectLater();
    }

    private void Send(IMessage message)
    {
        if (_multiplayer is null || _peer?.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected) return;
        if (!MessageCodec.TryEncode(message, out var bytes, out var refusal))
        {
            GD.PushError($"{Tag} could not encode {message.Kind}: {refusal}");
            return;
        }
        _multiplayer.SendBytes(bytes, 1, MultiplayerPeer.TransferModeEnum.Reliable, 0);
    }

    private void DisconnectLater()
    {
        if (_peer?.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected && _peer.GetPeer(1) is { } server)
            server.PeerDisconnectLater();
    }

    private void Close()
    {
        SetPhysicsProcess(false);
        if (_multiplayer is not null)
        {
            _multiplayer.ConnectedToServer -= OnConnected;
            _multiplayer.ConnectionFailed -= OnConnectionFailed;
            _multiplayer.ServerDisconnected -= OnServerDisconnected;
            _multiplayer.PeerPacket -= OnPacket;
            _multiplayer.MultiplayerPeer = null;
            _multiplayer = null;
        }
        _peer?.Close();
        _peer = null;
    }

    private void SetStatus(ConnectionStatus status, string text)
    {
        if (Status == status && StatusText == text) return;
        Status = status;
        StatusText = text;
        StatusChanged?.Invoke(status);
    }
}
