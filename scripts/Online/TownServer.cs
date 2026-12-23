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
/// handshake through <see cref="PeerRegistry"/> (its connecting state and handshake timeout; <see cref="SceneMultiplayer"/>'s
/// own authentication is not used), prints <c>Ashgate server OK &lt;port&gt;</c> when ready, and stops cleanly on a
/// <c>quit</c> line, Ctrl+C, SIGTERM or the console closing (<see cref="ServerConsole"/>). Saving before the stop
/// comes with the save queue (M8.2c).
/// </summary>
public partial class TownServer : Node
{
    public const string ReadyLine = "Ashgate server OK";
    public const string StoppedLine = "Ashgate server stopped";
    private const string Tag = "[server]";

    /// <summary>ENet takes this many connections over the peer limit, so a refused peer still hears "server full" (estimate).</summary>
    public const int SpareConnections = 4;

    /// <summary>Ticks the stop waits for goodbyes to go out before closing anyway (1 s).</summary>
    private const int StopFlushTicks = 60;

    private ENetMultiplayerPeer? _peer;
    private SceneMultiplayer? _multiplayer;
    private PeerRegistry? _registry;
    private RefusedPacketLog? _log;
    private ServerConsole? _console;
    private readonly HashSet<int> _closing = [];
    private long _tick;
    private long? _stopTick;
    private bool _done;

    public ServerConfig? Config { get; private set; }

    /// <summary>The game-server key, for the backend store (M8.2c); null with the memory store.</summary>
    public ServerKey? Key { get; private set; }

    public PeerRegistry? Registry => _registry;

    public long Tick => _tick;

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
        _console = new ServerConsole(parent);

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

        _peer = new ENetMultiplayerPeer();
        _peer.SetBindIP(config.BindAddress);
        var err = _peer.CreateServer(config.Port, config.Limits.MaxPeers + SpareConnections);
        if (err != Error.Ok)
            return $"port {config.Port} on {config.BindAddress} can't be opened ({err}); is another server using it?";

        _multiplayer = new SceneMultiplayer
        {
            // Godot defaults it on; it would let clients reach each other past the registry (ADR 0005).
            ServerRelay = false,
            RootPath = GetPath(),
            MultiplayerPeer = _peer,
        };
        _multiplayer.PeerConnected += OnPeerConnected;
        _multiplayer.PeerDisconnected += OnPeerDisconnected;
        _multiplayer.PeerPacket += OnPeerPacket;

        GD.Print($"{Tag} listening on {config.BindAddress}:{config.Port}, protocol {OnlineProtocol.Version}, up to {config.Limits.MaxPeers} players");
        GD.Print($"{ReadyLine} {config.Port}");
        return null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_done || _multiplayer is null || _registry is null) return;
        _tick++;
        // Packets first, then the timeouts, so a hello on the exact timeout tick still joins.
        _multiplayer.Poll();
        foreach (var expiry in _registry.Expire(_tick))
        {
            if (expiry.ForceClose)
            {
                _closing.Remove(expiry.PeerId);
                _peer!.DisconnectPeer(expiry.PeerId, true);
            }
            else if (expiry.Goodbye is { } bye)
            {
                Send(expiry.PeerId, bye);
                CloseLater(expiry.PeerId);
            }
        }
        _log!.Flush(_tick);

        while (_console!.TryReadLine(out var line)) RunCommand(line);
        if (_stopTick is null && _console.StopReason is { } reason) BeginStop(reason);
        if (_stopTick is { } since && (_registry.Count == 0 || _tick - since >= StopFlushTicks)) FinishStop();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) BeginStop("close request");
    }

    public override void _ExitTree()
    {
        if (_multiplayer is not null)
        {
            _multiplayer.PeerConnected -= OnPeerConnected;
            _multiplayer.PeerDisconnected -= OnPeerDisconnected;
            _multiplayer.PeerPacket -= OnPeerPacket;
        }
        _peer?.Close();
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
        _multiplayer!.RefuseNewConnections = true;
        foreach (var id in new List<int>(_registry.PeerIds)) Apply(id, _registry.Leave(id, DisconnectReason.ServerShutdown, _tick));
    }

    private void FinishStop()
    {
        _done = true;
        _peer!.Close();
        GD.Print(StoppedLine);
        _console!.MarkStopped();
        GetTree().Quit(0);
    }

    private void OnPeerConnected(long id)
    {
        var outcome = _registry!.Connect((int)id, _tick);
        if (outcome.Dropped == PeerState.Joined) GD.Print($"{Tag} peer {id} left (replaced by a new connection with its id)");
        Apply((int)id, outcome);
    }

    private void OnPeerDisconnected(long id)
    {
        _closing.Remove((int)id);
        if (_registry!.Remove((int)id) == PeerState.Joined) GD.Print($"{Tag} peer {id} left (connection closed)");
    }

    private void OnPeerPacket(long id, byte[] packet)
    {
        // A peer refused at the limit isn't held; its packets until the close are expected, not counted.
        if (_closing.Contains((int)id) && _registry!.StateOf((int)id) is null) return;
        var outcome = _registry!.Receive((int)id, packet, _tick);
        if (outcome.Message is Disconnect) GD.Print($"{Tag} peer {id} left (said goodbye)");
        Apply((int)id, outcome);
    }

    private void Apply(int id, PeerOutcome outcome)
    {
        if (outcome.Message is null && outcome.Reply is Welcome) GD.Print($"{Tag} peer {id} joined");
        if (outcome.Dropped == PeerState.Joined && outcome.Reply is Disconnect { Reason: DisconnectReason.ServerShutdown })
            GD.Print($"{Tag} peer {id} left (server stopping)");
        if (outcome.Reply is { } reply) Send(id, reply);
        if (outcome.Close) CloseLater(id);
    }

    private void Send(int id, IMessage message)
    {
        if (!MessageCodec.TryEncode(message, out var bytes, out var refusal))
        {
            GD.PushError($"{Tag} could not encode {message.Kind} for peer {id}: {refusal}");
            return;
        }
        _multiplayer!.SendBytes(bytes, id, MultiplayerPeer.TransferModeEnum.Reliable, 0);
    }

    /// <summary>Closes after the queued packets (a refusal or goodbye) are sent.</summary>
    private void CloseLater(int id)
    {
        if (!_closing.Add(id)) return;
        if (_peer!.GetPeer(id) is { } enet) enet.PeerDisconnectLater();
    }
}
