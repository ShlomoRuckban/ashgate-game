using System;
using System.Collections.Generic;
using System.IO;
using Ashgate.BackendClient;
using Ashgate.Items;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Hosting;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Ashgate.Online.Storage;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// A dungeon process (<c>-- --server dungeon</c>, started by the town): links to the town's control link with its instance id and
/// secret, gets the roster, reports ready with a join token per member, and takes players on its own game port through the same
/// handshake as the town (<see cref="PeerRegistry"/>); a join must carry its token (<see cref="DungeonPlayers"/>). With the memory
/// store, characters are read and saved through the town over the link (one store, one log); with the backend, directly. It exits
/// once every roster character is let go and the link flushed, when the town stops (after saving everyone), or when its parent is
/// gone, each time after its game connections closed or a flush time (<see cref="DungeonExit"/>). Item and skill requests go through
/// <see cref="DungeonRequests"/>, and every trade message is refused (trades are town only). The scene and presence come later
/// (M8.5b2b2); until then other game messages (pose reports, chat, party commands) are ignored.
/// </summary>
public partial class DungeonServer : Node
{
    public const string ReadyLine = "Ashgate dungeon OK";
    public const string StoppedLine = "Ashgate dungeon stopped";
    private const string Tag = "[dungeon]";

    // Once done, the link and the game connections get this long to flush and close before the process exits anyway.
    private const int FlushTicks = DungeonExit.DefaultFlushTicks;

    private ENetMultiplayerPeer? _peer;
    private PeerRegistry? _registry;
    private RefusedPacketLog? _log;
    private ServerConsole? _console;
    private ControlLinkPeer? _link;
    private LinkCharacterStore? _linkStore;
    private GameServerBackendClient? _backend;
    private DungeonPlayers? _players;
    private DungeonRequests? _requests;
    private (int Port, long Instance, string Secret, string LinkHost, int LinkPort) _args;
    private readonly HashSet<int> _connected = [];
    private readonly List<int> _dropped = [];
    private long _tick;
    private long? _closeTick;
    private long? _doneTick;
    private bool _linked;
    private bool _exited;

    public ServerConfig? Config { get; private set; }

    public DungeonPlayers? Players => _players;

    public DungeonRequests? Requests => _requests;

    public long Tick => _tick;

    public override void _Ready()
    {
        Engine.MaxFps = Engine.PhysicsTicksPerSecond;
        GetTree().AutoAcceptQuit = false;
        if (Start(OnlineArgs.UserArgs()) is { } error)
        {
            GD.PrintErr($"{Tag} cannot start: {error}");
            _exited = true;
            GetTree().Quit(1);
        }
    }

    private string? Start(string[] args)
    {
        var parent = OnlineArgs.ParentPid(args);
        if (parent == -1) return $"{OnlineArgs.ExitWithParent} needs a process id";
        if (OnlineArgs.Dungeon(args, out var argError) is not { } dungeon) return argError;
        _args = dungeon;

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
        if (result.Config is not { } config) return result.Error;
        Config = config;
        _console = new ServerConsole(parent, config.CloseWaitMs);

        ICharacterStore store;
        if (config.Store == StoreKind.Backend)
        {
            if (ServerKey.Read(config.KeyFile!, out var keyError) is not { } key) return keyError;
            _backend = new GameServerBackendClient(new BackendClientOptions { BaseUrl = config.BackendUrl }, key.Value);
            store = new BackendCharacterStore(_backend);
            GD.Print($"{Tag} store: backend at {config.BackendUrl}");
        }
        else
        {
            _linkStore = new LinkCharacterStore();
            store = _linkStore;
            GD.Print($"{Tag} store: the town's, over the control link");
        }
        _players = new DungeonPlayers(store, LootSession.Current, TownServer.Rules(), config.Instances, config.Save, log: line => GD.Print($"{Tag} {line}"))
        {
            EndTimeoutTicks = config.DungeonEndTimeoutTicks,
        };
        _requests = new DungeonRequests(_players, config.Requests);

        _log = new RefusedPacketLog(line => GD.Print($"{Tag} {line}"));
        _registry = new PeerRegistry(config.Limits, DataVersion.Current, _log);
        var peer = new ENetMultiplayerPeer();
        peer.SetBindIP(config.BindAddress);
        var err = peer.CreateServer(dungeon.Port, config.Limits.TransportConnections, MessageCatalog.MaxChannel);
        if (err != Error.Ok) return $"port {dungeon.Port} on {config.BindAddress} can't be opened ({err})";
        _peer = peer;
        _peer.PeerConnected += OnPeerConnected;
        _peer.PeerDisconnected += OnPeerDisconnected;

        _link = ControlLinkPeer.Connect(dungeon.LinkHost, dungeon.LinkPort, out var linkError);
        if (_link is null) return linkError;
        GD.Print($"{Tag} instance {dungeon.Instance} listening on {config.BindAddress}:{dungeon.Port}; linking to {dungeon.LinkHost}:{dungeon.LinkPort}");
        GD.Print($"{ReadyLine} {dungeon.Port}");
        return null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_exited || _peer is null || _registry is null || _players is null || _link is null) return;
        _tick++;
        _link.Poll(OnLinkConnected, OnLinkPacket, OnLinkClosed);
        // A closed link can end the process (Exit closed the peer); polling a closed peer logs an engine error.
        if (_exited) return;
        _peer.Poll();
        while (_peer.GetAvailablePacketCount() > 0)
        {
            var id = _peer.GetPacketPeer();
            var channel = _peer.GetPacketChannel();
            var delivery = EnetTransport.ToDelivery(_peer.GetPacketMode());
            OnPacket(id, _peer.GetPacket(), channel, delivery);
        }
        foreach (var id in _dropped) Forget(id);
        _dropped.Clear();

        _players.Update(_tick);
        _requests!.Update(_tick);
        // The town hears a player saved before its connection hears the goodbye.
        SendLink();
        ApplyEvents();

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
        if (_console.StopReason is { } reason) Close(reason);
        if (_console.ForceReason is { } force) Exit(1, force);
        if (_exited) return;

        // Unlinked, nothing it saves reaches the town: it gives up once the saves had their time.
        if (_closeTick is { } closed && !_linked && _tick - closed >= _players.Saves.Tuning.ShutdownTimeoutTicks) Exit(1, "the saves didn't settle without the link");
        if (!_players.Done || _exited) return;
        if (_doneTick is null)
        {
            _doneTick = _tick;
            _peer.RefuseNewConnections = true;
            if (_linked) _link.CloseLater(ControlLinkPeer.ServerPeer);
        }
        // The last goodbyes are only queued: the host stays up until they are through or the flush time passed.
        if (DungeonExit.Due(_tick - _doneTick.Value, _link.IsConnected(ControlLinkPeer.ServerPeer), _connected.Count, FlushTicks))
            Exit(0, _connected.Count == 0 ? "every character is let go" : $"every character is let go; {_connected.Count} game connections didn't close in time");
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) Close("close request");
    }

    public override void _ExitTree()
    {
        if (_peer is not null)
        {
            _peer.PeerConnected -= OnPeerConnected;
            _peer.PeerDisconnected -= OnPeerDisconnected;
            _peer.Close();
        }
        _link?.Dispose();
        _backend?.Dispose();
        _console?.Dispose();
    }

    private void Close(string why)
    {
        if (_closeTick is not null || _players is null) return;
        _closeTick = _tick;
        _peer!.RefuseNewConnections = true;
        _players.Close(why);
        ApplyEvents();
    }

    private void Exit(int code, string why)
    {
        if (_exited) return;
        _exited = true;
        GD.Print($"{Tag} {StoppedLine} ({why})");
        _peer?.Close();
        _connected.Clear();
        _console?.MarkStopped();
        GetTree().Quit(code);
    }

    private void RunCommand(string line)
    {
        if (line.Length == 0) return;
        if (line == "quit")
        {
            Close("quit command");
            return;
        }
#if DEBUG
        if (line.StartsWith(ServerRoutines.Command + " ", StringComparison.Ordinal))
        {
            DungeonRoutines.Run(this, line[(ServerRoutines.Command.Length + 1)..]);
            return;
        }
#endif
        GD.Print($"{Tag} unknown command '{LogText.Clean(line)}'");
    }

    private void OnLinkConnected(int id)
    {
        GD.Print($"{Tag} control link open; sending the hello");
        if (!_link!.Send(id, new LinkHello(_args.Instance, _args.Secret), out var error)) GD.PushError($"{Tag} the link hello couldn't be sent: {error}");
    }

    private void OnLinkPacket(int id, byte[] packet)
    {
        var decoded = MessageCodec.Decode(packet, ControlLink.Catalog);
        var type = packet.Length > 0 ? ControlLink.Catalog.Find(packet[0]) : null;
        if (decoded.Message is not { } message || type is { ServerMaySend: false })
        {
            GD.Print($"{Tag} control link packet refused ({decoded.Refusal?.ToString() ?? "not the town's to send"})");
            return;
        }
        switch (message)
        {
            case RosterMessage roster when roster.InstanceId == _args.Instance:
                if (!_players!.Linked(roster)) break;
                _linked = true;
                _linkStore?.SetUp(true);
                break;
            case StoreAnswerMessage answer:
                if (_linkStore?.Receive(answer) != true) GD.Print($"{Tag} store answer {answer.RequestId} part {answer.Part} matched no call");
                break;
            case ShuttingDown down:
                Close($"the town is stopping ({down.Reason})");
                break;
            case Disconnect bye:
                GD.Print($"{Tag} the town closed the link ({bye.Reason})");
                break;
            case Ping ping:
                _link!.Send(id, new Pong(ping.Sequence, ping.SentTick, _tick), out _);
                break;
            default:
                GD.Print($"{Tag} control link: {message.Kind} not handled");
                break;
        }
    }

    private void OnLinkClosed(int id)
    {
        if (!_linked && _players!.Roster is null) GD.Print($"{Tag} the control link closed before the town sent the roster (refused or unreachable)");
        else if (!_players!.Done) GD.Print($"{Tag} the control link closed");
        _linked = false;
        _linkStore?.SetUp(false);
        if (_players.Roster is null)
        {
            Exit(1, "no roster");
            return;
        }
        if (_players.Done) return;
        Close("the control link to the town closed");
        // The town's store was reached only through the link: nothing more can be saved or reported, so waiting helps no one.
        if (_linkStore is not null) Exit(1, "the town's store can't be reached any more");
    }

    private void SendLink()
    {
        if (!_link!.IsConnected(ControlLinkPeer.ServerPeer)) return;
        // Store calls first: a report after a save follows that save's call in the link's order anyway.
        if (_linkStore is not null && _linked)
            foreach (var part in _linkStore.TakeOutgoing()) SendToTown(part);
        foreach (var message in _players!.TakeLinkSends()) SendToTown(message);
    }

    private void SendToTown(IMessage message)
    {
        if (!_link!.Send(ControlLinkPeer.ServerPeer, message, out var error)) GD.PushError($"{Tag} {message.Kind} couldn't go to the town: {error}");
    }

    private void ApplyEvents()
    {
        foreach (var e in _players!.TakeEvents())
        {
            switch (e)
            {
                case DungeonJoined joined:
                    Send(joined.PeerId, joined.Result);
                    Send(joined.PeerId, joined.Items);
                    Send(joined.PeerId, joined.Skills);
                    GD.Print($"{Tag} peer {joined.PeerId} joined the dungeon as player {joined.Player.PlayerId}");
                    break;
                case DungeonJoinRefused refused:
                    Send(refused.PeerId, JoinResultMessage.Refused(refused.Refusal));
                    if (_registry!.EndQuietly(refused.PeerId, _tick)) CloseLater(refused.PeerId);
                    break;
                case DungeonKick kick:
                    if (_registry!.StateOf(kick.PeerId) is not null) Apply(kick.PeerId, _registry.Leave(kick.PeerId, kick.Reason, _tick));
                    break;
                case DungeonPlayerLeft left:
                    GD.Print($"{Tag} player {left.Player.PlayerId} left; saving character {left.Player.CharacterId}");
                    break;
            }
        }
    }

    private void OnPeerConnected(long id)
    {
        _connected.Add((int)id);
        var outcome = _registry!.Connect((int)id, _tick);
        if (outcome.Dropped is not null) _players!.Leave((int)id, _tick);
        Apply((int)id, outcome);
    }

    private void OnPeerDisconnected(long id)
    {
        _connected.Remove((int)id);
        _dropped.Add((int)id);
    }

    private void Forget(int id)
    {
        if (_connected.Contains(id)) return;
        _registry!.Remove(id);
        _players!.Leave(id, _tick);
    }

    private void OnPacket(int id, byte[] packet, int channel, PacketDelivery delivery)
    {
        var outcome = _registry!.Receive(id, packet, channel, delivery, _tick);
        Apply(id, outcome);
        if (outcome.Message is JoinDungeonMessage join) _players!.Join(id, join, _tick);
        else if (outcome.Message is PlayerRequestMessage request) Answer(id, request);
        else if (outcome.Message is TradeRequestMessage or TradeAnswerMessage or TradeActionMessage && _requests!.Trade(id, outcome.Message) is { } refused) Send(id, refused);
        else if (outcome.Message is Disconnect) _players!.Leave(id, _tick);
        ApplyEvents();
    }

    /// <summary>A player's item or skill request: the result, then the new state when it changed something.</summary>
    private void Answer(int id, PlayerRequestMessage request)
    {
        if (_requests!.Handle(id, request, _tick) is not { } answer) return;
        Send(id, answer.Result);
        if (answer.Items is { } items) Send(id, items);
        if (answer.Skills is { } skills) Send(id, skills);
    }

    private void Apply(int id, PeerOutcome outcome)
    {
        if (outcome.Reply is { } reply) Send(id, reply);
        if (outcome.Close) CloseLater(id);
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

    private void CloseLater(int id)
    {
        if (_connected.Contains(id)) _peer!.GetPeer(id)?.PeerDisconnectLater();
    }

    private void ForceClose(int id)
    {
        _players!.Leave(id, _tick);
        if (!_connected.Remove(id)) return;
        var enet = _peer!.GetPeer(id);
        _peer.DisconnectPeer(id, true);
        enet?.PeerDisconnectNow();
    }
}
