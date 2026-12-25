using System;
using System.Collections.Generic;
using System.IO;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Hosting;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The town server (<c>-- --server town</c>, ADR 0005): reads its configuration, listens with ENet, runs the
/// handshake through <see cref="PeerRegistry"/>, prints <c>Ashgate server OK &lt;port&gt;</c> when ready, and stops
/// cleanly on a <c>quit</c> line, a signal or its parent exiting (<see cref="ServerConsole"/>). It polls the
/// <see cref="ENetMultiplayerPeer"/> itself, with no <c>SceneMultiplayer</c> on top, so every packet reaches the
/// registry with its channel and transfer mode. Saving before the stop comes with the save queue.
/// </summary>
public partial class TownServer : Node
{
    public const string ReadyLine = "Ashgate server OK";
    public const string StoppedLine = "Ashgate server stopped";
    private const string Tag = "[server]";

    private ENetMultiplayerPeer? _peer;
    private PeerRegistry? _registry;
    private RefusedPacketLog? _log;
    private ServerConsole? _console;

    // Ids ENet holds a connection for (its signals, minus force-closes): the glue never asks ENet about any other.
    private readonly HashSet<int> _connected = [];
    private readonly HashSet<int> _closing = [];

    public const int MaxWarnedDataVersions = 8;

    /// <summary>How long the data refusal warnings stay deduplicated: 10 minutes of server ticks.</summary>
    public const long DataWarnWindowTicks = 10 * 60 * OnlineLimits.TicksPerSecond;

    private readonly HashSet<string> _warnedDataVersions = new(StringComparer.Ordinal);
    private long _dataWarnWindowStart;

#if DEBUG
    /// <summary>Test only: a shorter data refusal warning window, in ticks.</summary>
    public long? DataWarnWindowOverride { get; set; }
#endif

    // Disconnects seen during a poll are applied after that poll's packets, so a goodbye queued before the drop is read.
    private readonly List<int> _dropped = [];
    private long _tick;
    private long? _stopTick;
    private bool _done;

    public ServerConfig? Config { get; private set; }

    /// <summary>The game-server key, for the backend store; null with the memory store.</summary>
    public ServerKey? Key { get; private set; }

    public PeerRegistry? Registry => _registry;

    public long Tick => _tick;

    /// <summary>Packets and connections refused so far, logged or not.</summary>
    public long RefusedTotal => _log?.Total ?? 0;

    /// <summary>Refusals so far for one reason.</summary>
    public long RefusedCount(RefusalReason reason) => _log?.Count(reason) ?? 0;

    /// <summary>Connections ENet holds, and those being closed: both 0 once every peer is gone.</summary>
    public (int Connected, int Closing) TransportCounts => (_connected.Count, _closing.Count);

    public override void _Ready()
    {
        // A server needs no frames beyond its ticks; without a cap the headless loop spins a core.
        Engine.MaxFps = Engine.PhysicsTicksPerSecond;
        GetTree().AutoAcceptQuit = false;
        var args = OnlineArgs.UserArgs();
        if (Start(args) is { } error)
        {
            GD.PrintErr($"{Tag} cannot start: {error}");
            _done = true;
            GetTree().Quit(1);
        }
    }

    private string? Start(string[] args)
    {
        var parent = OnlineArgs.ParentPid(args);
        if (parent == -1) return $"{OnlineArgs.ExitWithParent} needs a process id";

        string? json = null;
        var source = "(no file)";
        if (OnlineArgs.HasConfig(args))
        {
            if (OnlineArgs.ConfigPath(args) is not { } path) return $"{OnlineArgs.Config} needs a file path";
            source = path.StartsWith("res://") || path.StartsWith("user://") ? ProjectSettings.GlobalizePath(path) : path;
            try
            {
                json = File.ReadAllText(source);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return $"configuration file {source} could not be read ({e.GetType().Name})";
            }
        }
        var result = ServerConfigReader.Parse(json, source);
        foreach (var note in result.Notes) GD.Print($"{Tag} {note}");
        if (result.Config is not { } config) return result.Error;
        Config = config;
        _console = new ServerConsole(parent, config.CloseWaitMs);

        if (config.Store == StoreKind.Backend)
        {
            Key = ServerKey.Read(config.KeyFile!, out var keyError);
            if (Key is null) return keyError;
            GD.Print($"{Tag} store: backend at {config.BackendUrl}; key read from {config.KeyFile}");
        }
        else
        {
            GD.Print($"{Tag} store: memory (nothing is saved when the server stops)");
        }

        _log = new RefusedPacketLog(line => GD.Print($"{Tag} {line}"));
        _registry = new PeerRegistry(config.Limits, DataVersion.Current, _log);

        // Kept only once it listens: _ExitTree then disconnects only signals that were connected.
        var peer = new ENetMultiplayerPeer();
        peer.SetBindIP(config.BindAddress);
        var err = peer.CreateServer(config.Port, config.Limits.TransportConnections, MessageCatalog.MaxChannel);
        if (err != Error.Ok)
            return $"port {config.Port} on {config.BindAddress} can't be opened ({err}); is another server using it, or is the address not one of this PC's?";
        _peer = peer;
        _peer.PeerConnected += OnPeerConnected;
        _peer.PeerDisconnected += OnPeerDisconnected;

        GD.Print($"{Tag} listening on {config.BindAddress}:{config.Port}, protocol {OnlineProtocol.Version}, up to {config.Limits.MaxPeers} players");
        GD.Print($"{ReadyLine} {config.Port}");
        return null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_done || _peer is null || _registry is null) return;
        _tick++;
        // Packets first, then the timeouts, so a hello on the exact timeout tick still joins.
        _peer.Poll();
        while (_peer.GetAvailablePacketCount() > 0)
        {
            // The packet's peer, channel and mode describe the front packet; GetPacket then takes it.
            var id = _peer.GetPacketPeer();
            var channel = _peer.GetPacketChannel();
            var delivery = EnetTransport.ToDelivery(_peer.GetPacketMode());
            OnPacket(id, _peer.GetPacket(), channel, delivery);
        }
        foreach (var id in _dropped) Forget(id);
        _dropped.Clear();

        foreach (var expiry in _registry.Expire(_tick))
        {
            if (expiry.ForceClose) ForceClose(expiry.PeerId);
            else if (expiry.Goodbye is { } bye)
            {
                Send(expiry.PeerId, bye);
                CloseLater(expiry.PeerId);
            }
        }
        _log!.Flush(_tick);

        while (_console!.TryReadLine(out var line)) RunCommand(line);
        if (_stopTick is null && _console.StopReason is { } reason) BeginStop(reason);
        if (_stopTick is { } since && (_registry.Count == 0 || _tick - since >= Config!.StopFlushTicks)) FinishStop();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) BeginStop("close request");
    }

    public override void _ExitTree()
    {
        if (_peer is not null)
        {
            _peer.PeerConnected -= OnPeerConnected;
            _peer.PeerDisconnected -= OnPeerDisconnected;
            _peer.Close();
        }
        _console?.Dispose();
    }

    private void RunCommand(string line)
    {
        if (line.Length == 0) return;
        if (line == "quit")
        {
            BeginStop("quit command");
            return;
        }
#if DEBUG
        if (line.StartsWith(ServerRoutines.Command + " ", StringComparison.Ordinal))
        {
            ServerRoutines.Run(this, line[(ServerRoutines.Command.Length + 1)..]);
            return;
        }
#endif
        GD.Print($"{Tag} unknown command '{LogText.Clean(line)}' (type quit to stop the server)");
    }

    private void BeginStop(string reason)
    {
        if (_stopTick is not null || _done || _registry is null) return;
        GD.Print($"{Tag} stopping ({reason})");
        _stopTick = _tick;
        _peer!.RefuseNewConnections = true;
        foreach (var id in new List<int>(_registry.PeerIds)) Apply(id, _registry.Leave(id, DisconnectReason.ServerShutdown, _tick));
    }

    private void FinishStop()
    {
        _done = true;
        _peer!.Close();
        _connected.Clear();
        _closing.Clear();
        GD.Print(StoppedLine);
        _console!.MarkStopped();
        GetTree().Quit(0);
    }

    private void OnPeerConnected(long id)
    {
        _connected.Add((int)id);
        var outcome = _registry!.Connect((int)id, _tick);
        if (outcome.Dropped == PeerState.Joined) GD.Print($"{Tag} peer {id} left (replaced by a new connection with its id)");
        Apply((int)id, outcome);
    }

    private void OnPeerDisconnected(long id)
    {
        // ENet already forgot the connection; the registry forgets it after this poll's packets.
        _connected.Remove((int)id);
        _dropped.Add((int)id);
    }

    private void Forget(int id)
    {
        if (_connected.Contains(id)) return; // reconnected with the same id in the same poll
        _closing.Remove(id);
        if (_registry!.Remove(id) == PeerState.Joined) GD.Print($"{Tag} peer {id} left (connection closed)");
    }

    private void OnPacket(int id, byte[] packet, int channel, PacketDelivery delivery)
    {
        // A peer refused at the limit isn't held; its packets until the close are expected, not counted.
        if (_closing.Contains(id) && _registry!.StateOf(id) is null) return;
        var outcome = _registry!.Receive(id, packet, channel, delivery, _tick);
        if (outcome.Message is Disconnect) GD.Print($"{Tag} peer {id} left (said goodbye)");
        Apply(id, outcome);
    }

    private void Apply(int id, PeerOutcome outcome)
    {
        if (outcome.Message is null && outcome.Reply is Welcome) GD.Print($"{Tag} peer {id} joined");
        if (outcome.Reply is HelloRefused { Reason: HandshakeRefusal.DataVersion } refused) WarnDataRefusal(id, refused.ClientDataVersion);
        if (outcome.Dropped == PeerState.Joined && outcome.Reply is Disconnect { Reason: DisconnectReason.ServerShutdown })
            GD.Print($"{Tag} peer {id} left (server stopping)");
        if (outcome.Reply is { } reply) Send(id, reply);
        if (outcome.Close) CloseLater(id);
    }

    /// <summary>
    /// One warning per distinct client data version, up to <see cref="MaxWarnedDataVersions"/> per
    /// <see cref="DataWarnWindowTicks"/>, the window's first with this server's file digests; the refused-packet log
    /// counts every refusal.
    /// </summary>
    private void WarnDataRefusal(int id, string clientVersion)
    {
        var window = DataWarnWindowTicks;
#if DEBUG
        window = DataWarnWindowOverride ?? window;
#endif
        if (_tick - _dataWarnWindowStart >= window)
        {
            _warnedDataVersions.Clear();
            _dataWarnWindowStart = _tick;
        }
        if (_warnedDataVersions.Count >= MaxWarnedDataVersions || !_warnedDataVersions.Add(clientVersion)) return;
        var server = _warnedDataVersions.Count == 1 ? DataVersion.Describe() : $"data version {DataVersion.Current} ({DataVersion.FileCount} files)";
        GD.PushWarning($"{Tag} peer {id} refused: its data version {LogText.Clean(clientVersion)} differs; this server's {server}");
    }

    private void Send(int id, IMessage message)
    {
        if (!_connected.Contains(id)) return;
        if (!EnetTransport.TryEncode(message, out var bytes, out var type, out var refusal))
        {
            GD.PushError($"{Tag} could not encode {message.Kind} for peer {id}: {refusal}");
            return;
        }
        _peer!.SetTargetPeer(id);
        EnetTransport.Put(_peer, bytes, type);
    }

    /// <summary>Closes after the queued packets (a refusal or goodbye) are sent.</summary>
    private void CloseLater(int id)
    {
        if (!_connected.Contains(id) || !_closing.Add(id)) return;
        _peer!.GetPeer(id)?.PeerDisconnectLater();
    }

    /// <summary>Drops a connection the registry already forgot, freeing its ENet slot at once (no disconnect signal follows).</summary>
    private void ForceClose(int id)
    {
        _closing.Remove(id);
        if (!_connected.Remove(id)) return;
        var enet = _peer!.GetPeer(id);
        _peer.DisconnectPeer(id, true);
        enet?.PeerDisconnectNow();
    }
}
