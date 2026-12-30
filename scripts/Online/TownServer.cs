using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ashgate.BackendClient;
using Ashgate.Items;
using Ashgate.Online.Characters;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Hosting;
using Ashgate.Online.Instances;
using Ashgate.Online.Parties;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Ashgate.Online.Storage;
#if DEBUG
using Ashgate.Online.Testing;
#endif
using Ashgate.Online.Town;
using Ashgate.Skills;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The town server (<c>-- --server town</c>, ADR 0005): reads its configuration, listens with ENet, runs the
/// handshake through <see cref="PeerRegistry"/>, takes joins through <see cref="TownJoins"/> (the store and the join check
/// from the configuration), the joined players' item and skill requests through <see cref="TownRequests"/>, their chat lines
/// through <see cref="TownChat"/>, their party commands through <see cref="TownParties"/>, their trades through <see cref="TownTrades"/>
/// and their console lines through <see cref="TownCommands"/> (role-gated, run here; the Moderator tools through <see cref="TownModeration"/>,
/// which also keeps the log of chat and commands),
/// prints <c>Ashgate server OK &lt;port&gt;</c> when ready, and stops cleanly on a <c>quit</c> line,
/// a signal or its parent exiting (<see cref="ServerConsole"/>): the stop waits for every held character's save, and a
/// second stop request forces it. It polls the <see cref="ENetMultiplayerPeer"/> itself, with no <c>SceneMultiplayer</c>
/// on top, so every packet reaches the registry with its channel and transfer mode.
/// </summary>
public partial class TownServer : Node
{
    public const string ReadyLine = "Ashgate server OK";
    public const string StoppedLine = "Ashgate server stopped";
    public const string WaitingLine = "waiting for the saves of";
    public const string NotSavedLine = "NOT SAVED:";
    public const string ForceClosedLine = "force-closed (no answer to the close in time)";

    /// <summary>The memory store's first item id: the ids below it are left for characters a scenario adds to the store.</summary>
    public const long MemoryFirstItemId = 1_000_000;

    /// <summary>The exit code of a stop forced before the saves settled.</summary>
    public const int ForcedExitCode = 1;
    private const string Tag = "[server]";

    // The C# DEBUG symbol, not OS.IsDebugBuild: the routines that add memory-store sessions are compiled by it.
#if DEBUG
    private const bool IsDebugBuild = true;
#else
    private const bool IsDebugBuild = false;
#endif

    private ENetMultiplayerPeer? _peer;
    private PeerRegistry? _registry;
    private RefusedPacketLog? _log;
    private ConnectionLog? _connections;
    private ServerConsole? _console;
    private TownJoins? _joins;
    private TownPresence? _presence;
    private TownRequests? _requests;
    private TownCommands? _commands;
    private ServerLogFile? _serverLog;
    private TownModeration? _moderation;
    // An Admin's stop command, begun after the tick's packets.
    private string? _commandStop;
    private TownChat? _chat;
    private TownTrades? _trades;
    private TownParties? _parties;
    private ArchwayArea? _archway;
    private TownDungeons? _dungeons;
    private DungeonProcesses? _processes;
    private ControlLinkPeer? _linkPeer;
    private GameServerBackendClient? _backend;
    private readonly System.Diagnostics.Stopwatch _presenceWatch = new();

    // Ids ENet holds a connection for (its signals, minus force-closes): the glue never asks ENet about any other.
    private readonly HashSet<int> _connected = [];
    private readonly HashSet<int> _closing = [];
    private ForcedCloses? _forced;

    public const int MaxWarnedDataVersions = DataRefusalWarnings.DefaultMaxPerWindow;

    /// <summary>Distinct data versions warned per peer address in one window.</summary>
    public const int MaxWarnedDataVersionsPerAddress = DataRefusalWarnings.DefaultMaxPerSource;

    /// <summary>How long the data refusal warnings stay deduplicated: 10 minutes of server ticks.</summary>
    public const long DataWarnWindowTicks = 10 * 60 * OnlineLimits.TicksPerSecond;

    private readonly DataRefusalWarnings _dataWarnings = new(DataWarnWindowTicks);

#if DEBUG
    /// <summary>Test only: a shorter data refusal warning window, in ticks.</summary>
    public long? DataWarnWindowOverride
    {
        get => _dataWarnings.WindowTicks == DataWarnWindowTicks ? null : _dataWarnings.WindowTicks;
        set => _dataWarnings.WindowTicks = value ?? DataWarnWindowTicks;
    }

    /// <summary>Test only: the next join answer goes out without the player's item state.</summary>
    public bool DropNextItemState { get; set; }

    /// <summary>Test only: ENet's peer for connection <paramref name="id"/> (its statistics), or null.</summary>
    public ENetPacketPeer? EnetPeerForTest(int id) => _connected.Contains(id) ? _peer?.GetPeer(id) : null;

    /// <summary>Test only: when each peer's goodbye was read, on the clock every process of the PC shares (<see cref="MachineClock"/>).</summary>
    public Dictionary<int, long> GoodbyeHeardUs { get; } = [];

    /// <summary>
    /// Test only: forgets peer <paramref name="id"/>, sends it a <paramref name="reason"/> goodbye and force-closes it, all in this
    /// tick (what a kick that forces the close does); false when the registry doesn't hold it.
    /// </summary>
    public bool GoodbyeAndForceCloseForTest(int id, DisconnectReason reason)
    {
        if (_registry?.StateOf(id) is null || !_connected.Contains(id)) return false;
        if (_registry.Remove(id) == PeerState.Joined) _connections!.Line($"peer {id} left (kicked by a test routine)", _tick);
        Send(id, new Disconnect(reason, ""));
        ForceClose(id);
        return true;
    }
#endif

    // Disconnects seen during a poll are applied after that poll's packets, so a goodbye queued before the drop is read.
    private readonly List<int> _dropped = [];
    private long _tick;
    private long? _stopTick;
    private long? _savedTick;
    private int _signalsAtStop;
    private bool _done;

    public ServerConfig? Config { get; private set; }

    /// <summary>The game-server key, for the backend store; null with the memory store.</summary>
    public ServerKey? Key { get; private set; }

    public PeerRegistry? Registry => _registry;

    /// <summary>One <see cref="TownPlayer"/> per online player.</summary>
    public Node3D Players { get; } = new() { Name = "Players" };

    /// <summary>The town's joins and leases; null until the server started.</summary>
    public TownJoins? Joins => _joins;

    /// <summary>The town's copy of every player's pose; null until the server started.</summary>
    public TownPresence? Presence => _presence;

    /// <summary>Pose reports from connections with no player in town (not joined yet, or leaving), ignored.</summary>
    public long ReportsNotInTown { get; private set; }

    /// <summary>Snapshot ticks so far, and the real time their presence updates and sends took in all (microseconds).</summary>
    public (long Ticks, double Micros) PresenceCost { get; private set; }
    /// <summary>The players' item and skill requests and the saves they cause; null until the server started.</summary>
    public TownRequests? Requests => _requests;

    /// <summary>The town's chat; null until the server started.</summary>
    public TownChat? Chat => _chat;

    /// <summary>The town's trades; null until the server started.</summary>
    public TownTrades? Trades => _trades;

    /// <summary>The town's parties; null until the server started.</summary>
    public TownParties? Parties => _parties;

    /// <summary>The town's dungeons; null until the server started, or with dungeons off.</summary>
    public TownDungeons? Dungeons => _dungeons;

    /// <summary>The dungeon processes; null with dungeons off.</summary>
    public DungeonProcesses? DungeonProcesses => _processes;

    // Expired invites are swept this often (a quarter second), not every tick: an accept after the expiry is refused anyway.
    private const int PartySweepTicks = 15;

#if DEBUG
    /// <summary>Test only: the in-memory store and its join check (null with the backend store), for the scenarios' routines.</summary>
    public MemoryCharacterStore? MemoryStore { get; private set; }

    public MemoryJoinCheck? MemoryCheck { get; private set; }

    /// <summary>Test only: server ticks since the stop began; null before it.</summary>
    public long? TicksSinceStop => _stopTick is { } since ? _tick - since : null;
#endif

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
        AddChild(Players);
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

        ICharacterStore store;
        IJoinCheck check;
        if (config.Store == StoreKind.Backend)
        {
            Key = ServerKey.Read(config.KeyFile!, out var keyError);
            if (Key is null) return keyError;
            var options = new BackendClientOptions { BaseUrl = config.BackendUrl };
            _backend = new GameServerBackendClient(options, Key.Value);
            store = new BackendCharacterStore(_backend);
            check = new SessionJoinCheck(options);
            GD.Print($"{Tag} store: backend at {config.BackendUrl}; key read from {config.KeyFile}");
        }
        else
        {
            var memory = new MemoryCharacterStore { FirstItemId = MemoryFirstItemId };
            var memoryCheck = new MemoryJoinCheck(memory);
            store = memory;
            check = memoryCheck;
#if DEBUG
            MemoryStore = memory;
            MemoryCheck = memoryCheck;
#endif
            GD.Print($"{Tag} store: memory (nothing is saved when the server stops)");
            if (config.StoreWarning(IsDebugBuild) is { } warning) GD.PushWarning($"{Tag} {warning}");
        }
        var rangePath = config.IdRangeFile is { } named && (named.StartsWith("user://") || named.StartsWith("res://")) ? ProjectSettings.GlobalizePath(named) : config.IdRangeFile;
        var ranges = new IdRangeFile(rangePath);
        if (!ranges.TryLoad(out var rangeError)) return rangeError;
        GD.Print(ranges.Path is null ? $"{Tag} id ranges: no file (the memory store)"
            : $"{Tag} id ranges: {ranges.Path}, {ranges.Inherited.Count} live instance(s) from the last town; ids start at {ranges.Above} or above");
        _joins = new TownJoins(store, check, LootSession.Current, Rules(), config.Save, line => GD.Print($"{Tag} {line}"), config.Joins) { IdFloor = ranges.Above };
        _joins.Saves.Alerted += OnSaveAlert;
        var presence = TownPresenceData.Load(Tag);
        var spawn = TownSpawn();
        _presence = new TownPresence(presence, spawn, line => GD.Print($"{Tag} {line}"));
        GD.Print($"{Tag} presence: snapshots every {presence.SnapshotIntervalTicks} ticks, view range {presence.ViewRange:0.#} m, spawn at "
            + $"({spawn.X:0.##}, {spawn.Y:0.##}, {spawn.Z:0.##})");
        _requests = new TownRequests(_joins, config.Requests);
        var logPath = config.ServerLogFile is { } logFile && (logFile.StartsWith("user://") || logFile.StartsWith("res://")) ? ProjectSettings.GlobalizePath(logFile) : config.ServerLogFile;
        _serverLog = new ServerLogFile(logPath, config.ServerLogMaxBytes, line => GD.PushWarning($"{Tag} {line}"));
        _moderation = new TownModeration(_joins, config.Moderation, _serverLog, line => GD.Print($"{Tag} {line}"));
        GD.Print($"{Tag} log of chat and commands: {(logPath is null ? "kept in memory only (no file)" : $"{logPath}, moved aside at {_serverLog.MaxBytes} bytes")}; "
            + $"timed mutes up to {_moderation.Limits.MaxMuteMinutes} minutes");
        _commands = new TownCommands(_joins, _requests, line => _moderation.Write(line, _tick), reason => _commandStop ??= reason, config.Console, _moderation);
        GD.Print($"{Tag} console: {string.Join(", ", _commands.Registry.Commands.Select(c => $"{c.Name} ({c.MinRole})"))}");
        var registry = new PartyRegistry(config.Parties);
        _chat = new TownChat(_joins, _presence, registry, config.Chat, _moderation, log: line => GD.PushError($"{Tag} {line}"));
        _chat.Heard = (lease, channel, text, refusal) => _moderation.WriteQuietly(
            $"chat [{channel}] from player {lease.PlayerId} ({LogText.Clean(lease.Record.Name, 32)}, account {lease.Account.AccountId}): {LogText.Clean(text, 400)}"
            + (refusal == Online.Chat.ChatRefusal.None ? "" : $" -> refused: {refusal}"), _tick);
        _trades = new TownTrades(_joins, _presence, LootSession.Current, config.Trade, line => GD.Print($"{Tag} {line}"));
        _trades.Register(_chat);
        var trade = _trades.Rules.Limits;
        GD.Print($"{Tag} trade: range {trade.Range:0.#} m (kept to {trade.KeepRange:0.#} m), at most {trade.MaxOfferItems} items offered, requests wait "
            + $"{trade.RequestTimeoutTicks} ticks, {trade.MaxActionsPerSecond} actions per second");
        GD.Print($"{Tag} chat: nearby range {_chat.Rules.Limits.NearbyRange:0.#} m, at most {_chat.Rules.Limits.MaxMessageChars} characters, "
            + $"{_chat.Rules.Limits.MaxPerWindow} lines per {_chat.Rules.Limits.RateWindowTicks} ticks");
        _parties = new TownParties(_joins, registry, global::Ashgate.Characters.PlayerLifeData.Load(Tag), line => GD.PushError($"{Tag} {line}"), _moderation);
        _parties.Starts.Log = line => GD.Print($"{Tag} {line}");
        _parties.RegisterCommands(_chat);
        GD.Print($"{Tag} parties: up to {registry.Limits.MaxMembers} members, invites run out after {registry.Limits.InviteExpiryTicks} ticks");
        _archway = TownArchway();
        GD.Print($"{Tag} dungeon starts: countdown {registry.Limits.StartCountdownTicks} ticks, saves settle within {registry.Limits.StartSettleTicks} ticks, "
            + $"ready checks at most every {registry.Limits.ReadyCheckCooldownTicks} ticks"
            + (_archway is { } a ? FormattableString.Invariant($"; archway x {a.MinX:0.##}..{a.MaxX:0.##}, z {a.MinZ:0.##}..{a.MaxZ:0.##}") : ""));
        if (config.Dungeons)
        {
            var instances = config.Instances;
            _linkPeer = ControlLinkPeer.Listen(config.LinkPort, instances.MaxInstances + 1, out var linkError);
            if (_linkPeer is null) return linkError;
            _processes = new DungeonProcesses(config.LinkPort, OnlineArgs.HasConfig(args) ? source : null);
            // With the memory store the dungeons read and save through this town, so there is one store and one log.
            var served = store is MemoryCharacterStore ? new StoreLinkServer(store) : null;
            _dungeons = new TownDungeons(_joins, _parties, _processes, instances, served, config.DungeonAddress, line => GD.Print($"{Tag} {line}"),
                error: line => GD.PushError($"{Tag} {line}"), ranges: ranges);
            _chat.PartyLineSent = _dungeons.RelayPartyLine;
            _dungeons.AccountMuted = _moderation.IsAccountMuted;
            _dungeons.ChatHeard = line => _moderation.WriteQuietly(line, _tick);
            _moderation.Dungeons = _dungeons;
            if (ranges.Inherited.Count is var inherited and > 0)
                GD.Print($"{Tag} adopted {_dungeons.AdoptInherited(_tick)} of {inherited} live instance(s) from the last town; "
                    + $"each has {instances.AdoptedRelinkWaitTicks} ticks to relink");
            GD.Print($"{Tag} dungeons: ports {instances.FirstPort}..{instances.LastPort}, up to {instances.MaxInstances} at once, control link on "
                + $"127.0.0.1:{config.LinkPort}, starts hand off within {registry.Limits.StartHandOffTicks} ticks");
        }
        else
        {
            GD.Print($"{Tag} dungeons: off (a start ends at its countdown)");
            if (ranges.Inherited.Count > 0)
                GD.PushWarning($"{Tag} the id range file lists {ranges.Inherited.Count} live instance(s) from the last town, but dungeons are off: their characters aren't held for them");
        }

        _log = new RefusedPacketLog(line => GD.Print($"{Tag} {line}"));
        _registry = new PeerRegistry(config.Limits, DataVersion.Current, _log);
        _connections = new ConnectionLog(line => GD.Print($"{Tag} {line}"), _registry.Limits.ConnectionLogLines);
        _forced = new ForcedCloses(_registry.Limits.LeavingTimeoutTicks);
        GD.Print($"{Tag} {LimitsLine(_registry.Limits)}");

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
        PumpDungeons();
        _joins!.Update(_tick);
        ApplyJoinEvents();
        _moderation!.Update(_tick);
        SendDungeons();
        _trades!.Update(_tick);
        SendTrades();
        if (_stopTick is null) SendPresence();
        _requests!.Update(_tick);
        _parties!.Tick(_tick);
        SendParties();
        if (_tick % PartySweepTicks == 0)
        {
            _parties!.Update(_tick);
            SendParties();
        }

        foreach (var expiry in _registry.Expire(_tick))
        {
            if (expiry.ForceClose) ForceClose(expiry.PeerId);
            else if (expiry.Goodbye is { } bye)
            {
                Send(expiry.PeerId, bye);
                CloseLater(expiry.PeerId);
            }
        }
        foreach (var id in _forced!.Due(_tick)) ForceCloseNow(id);
        _log!.Flush(_tick);
        _connections!.Flush(_tick);
        _commands!.Flush(_tick);

        while (_console!.TryReadLine(out var line)) RunCommand(line);
        if (_commandStop is { } commandStop)
        {
            _commandStop = null;
            BeginStop(_stopTick is null ? commandStop : $"second {commandStop}");
        }
        if (_done) return;
        if (_stopTick is null && _console.StopReason is { } reason) BeginStop(reason);
        else if (_stopTick is not null && _console.ForceReason is { } force) BeginStop(force);
        else if (_stopTick is not null && _console.SignalCount > _signalsAtStop) BeginStop($"second stop request: {_console.LastSignal}");
        // The dungeons save through this town's store link (or the backend) too: a restart before their saves land would read old data.
        if (_done || _stopTick is null || !_joins.ShutdownDone || _dungeons?.ShutdownDone(_tick) == false) return;
        // The goodbyes get their flush time once the saves are done.
        _savedTick ??= _tick;
        if (_registry.Count == 0 || _tick - _savedTick >= Config!.StopFlushTicks) FinishStop(0);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) BeginStop(_stopTick is null ? "close request" : "second close request");
    }

    public override void _ExitTree()
    {
        if (_peer is not null)
        {
            _peer.PeerConnected -= OnPeerConnected;
            _peer.PeerDisconnected -= OnPeerDisconnected;
            _peer.Close();
        }
        _linkPeer?.Dispose();
        if (_joins is not null) _joins.Saves.Alerted -= OnSaveAlert;
        _joins?.Dispose();
        _backend?.Dispose();
        _console?.Dispose();
        _serverLog?.Dispose();
    }

    /// <summary>The level curve and the Warrior's skills as the game loads them, so characters load by the rules the client plays by.</summary>
    internal static CharacterRules Rules()
    {
        var skills = SkillCatalog.Current;
        return new CharacterRules(skills.Levels, new Dictionary<CharacterClass, ClassRules>
        {
            [CharacterClass.Warrior] = new(skills.TreeOf(SkillSession.DefaultClass), skills.SkillsOf(SkillSession.DefaultClass)),
        });
    }

    private void RunCommand(string line)
    {
        if (line.Length == 0) return;
        if (line == "quit")
        {
            BeginStop(_stopTick is null ? "quit command" : "second quit command");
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

    /// <summary>The first request stops cleanly (saves first); a second one while the saves are out forces the stop.</summary>
    private void BeginStop(string reason)
    {
        if (_done || _registry is null || _joins is null) return;
        if (_stopTick is not null)
        {
            var dungeonsLeft = _dungeons?.ShutdownDone(_tick) == false ? _dungeons.Manager.Live.Count(i => !i.ProcessGone) : 0;
            if (_joins.ShutdownDone && dungeonsLeft == 0) return;
            var unsaved = _joins.Saves.Held.Where(id => !_joins.Saves.IsSettled(id)).ToList();
            GD.PushWarning($"{Tag} stop forced ({reason}): {unsaved.Count} characters may not be saved{(unsaved.Count > 0 ? ": " + string.Join(", ", unsaved) : "")}"
                + (dungeonsLeft > 0 ? $"; {dungeonsLeft} dungeons still running may not have saved theirs" : ""));
            FinishStop(ForcedExitCode);
            return;
        }
        GD.Print($"{Tag} stopping ({reason})");
        _stopTick = _tick;
        _signalsAtStop = _console!.SignalCount;
        _peer!.RefuseNewConnections = true;
        _joins.BeginShutdown(_tick);
        _dungeons?.BeginShutdown(_tick);
        ApplyJoinEvents();
        SendDungeons();
        foreach (var id in new List<int>(_registry.PeerIds)) Apply(id, _registry.Leave(id, DisconnectReason.ServerShutdown, _tick));
        // Characters held until restart aren't saved by the stop, so they aren't counted as waited for.
        var waiting = _joins.Leases.Count(l => l.State == LeaseState.Leaving);
        if (waiting > 0)
            GD.Print($"{Tag} {WaitingLine} {waiting} characters (up to {_joins.Saves.Tuning.ShutdownTimeoutTicks / (double)OnlineLimits.TicksPerSecond:0.#} s); stop again to force it");
        if (_dungeons is { } dungeons && dungeons.Manager.Live.Count(i => !i.ProcessGone) is var running and > 0)
            GD.Print($"{Tag} waiting for {running} dungeons to save and exit (up to "
                + $"{(dungeons.Manager.Limits.ExitTimeoutTicks + TownDungeons.DrainTicks) / (double)OnlineLimits.TicksPerSecond:0.#} s); stop again to force it");
    }

    private void FinishStop(int exitCode)
    {
        _done = true;
        // No dungeon process outlives the town, also on a forced stop.
        _processes?.StopAll();
        _peer!.Close();
        _connected.Clear();
        _closing.Clear();
        GD.Print(StoppedLine);
        _console!.MarkStopped();
        GetTree().Quit(exitCode);
    }

    // Every alert is logged; one at shutdown is the notice that a character's last changes may not be stored.
    private void OnSaveAlert(SaveAlert alert)
    {
        if (alert.Kind == SaveAlertKind.UnsettledAtShutdown)
            GD.PushWarning($"{Tag} {NotSavedLine} character {alert.CharacterId} (player {alert.PlayerId}): {alert.Text}");
        else GD.Print($"{Tag} ALERT {alert.Kind}: character {alert.CharacterId} (player {alert.PlayerId}): {alert.Text}");
        // Sent with the tick's other trade messages.
        _trades?.Alert(alert);
    }

    /// <summary>Sends what the joins decided: join answers with the player's state, refusals, and goodbyes for ended connections.</summary>
    private void ApplyJoinEvents()
    {
        foreach (var e in _joins!.TakeEvents())
        {
            _dungeons?.Observe(e);
            switch (e)
            {
                case PlayerJoined joined:
                    _connections!.Line($"peer {joined.PeerId} joined the town as player {joined.Lease.PlayerId}{(joined.Resumed ? " (resumed)" : "")}", _tick);
                    // The old connection's trade ends in this step, before either side's next trade message: the new one has no window.
                    if (joined.Resumed) _trades!.Leave(joined.Lease.PlayerId);
                    Send(joined.PeerId, joined.Result);
#if DEBUG
                    if (DropNextItemState)
                    {
                        DropNextItemState = false;
                        GD.Print($"{Tag} peer {joined.PeerId}: item state dropped (test)");
                    }
                    else
#endif
                    Send(joined.PeerId, joined.Items);
                    Send(joined.PeerId, joined.Skills);
                    Send(joined.PeerId, _chat!.Setup);
                    Send(joined.PeerId, _commands!.SetupFor(joined.Lease));
                    AddPlayerNode(joined.Lease);
                    _presence!.Join(joined.Lease.PlayerId, joined.PeerId, joined.Result.CharacterName, _tick);
                    _parties!.Joined(joined.Lease, joined.Resumed, _tick);
                    SendParties();
                    break;
                case JoinRefused refused:
                    Send(refused.PeerId, refused.Result);
                    if (!refused.Close)
                    {
                        _connections!.Line($"peer {refused.PeerId} join refused ({refused.Result.Refusal}), connection kept: {refused.Detail}", _tick);
                        break;
                    }
                    if (_registry!.EndQuietly(refused.PeerId, _tick)) CloseLater(refused.PeerId);
                    // Gone or already closing: a gone one is told to the joins now, or they would wait for it forever.
                    else if (_registry.StateOf(refused.PeerId) is null) _joins.Leave(refused.PeerId, _tick);
                    break;
                case PeerKicked kicked:
                    if (_registry!.StateOf(kicked.PeerId) is null) _joins.Leave(kicked.PeerId, _tick);
                    else Apply(kicked.PeerId, _registry.Leave(kicked.PeerId, kicked.Reason, _tick));
                    break;
                case PlayerDeparted departed:
                    _connections!.Line($"player {departed.Lease.PlayerId} left the town; "
                        + (departed.ToDungeon ? "its character is the dungeon's" : $"saving character {departed.Lease.CharacterId}"), _tick);
                    _presence!.Leave(departed.Lease.PlayerId);
                    _chat!.Leave(departed.Lease.PlayerId);
                    _trades!.Leave(departed.Lease.PlayerId);
                    // Gone to a dungeon, the player stays in its party; the dungeon's release tells the party it left.
                    if (!departed.ToDungeon) _parties!.Departed(departed.Lease.PlayerId, _tick);
                    SendParties();
                    if (Players.GetNodeOrNull(TownPlayer.NodeName(departed.Lease.PlayerId)) is { } node)
                    {
                        Players.RemoveChild(node);
                        node.QueueFree();
                    }
                    break;
                case LeaseMoved moved:
                    GD.Print($"{Tag} character {moved.Lease.CharacterId} (player {moved.Lease.PlayerId}) saved and moved to its dungeon");
                    break;
                case JoinRouted routed:
                    GD.Print($"{Tag} peer {routed.PeerId}'s join for character {routed.CharacterId} is routed back to its dungeon (port {routed.Handoff.Port})");
                    Send(routed.PeerId, routed.Handoff);
                    break;
                case LeaseEnded ended:
                    GD.Print($"{Tag} character {ended.Lease.CharacterId} (player {ended.Lease.PlayerId}) "
                        + (ended.Saved ? "saved and let go" : $"not saved: {ended.Problem}{(ended.Lease.State == LeaseState.Held ? "; held until the server restarts" : "")}"));
                    break;
            }
        }
    }

    /// <summary>The control link's connects, packets and closes, the dungeon processes' output and exits, and the instances' timeouts.</summary>
    private void PumpDungeons()
    {
        if (_dungeons is null || _linkPeer is null || _processes is null) return;
        _linkPeer.Poll(_dungeons.LinkConnected, (id, packet) => _dungeons.LinkPacket(id, packet, _tick), _dungeons.LinkClosed);
        _processes.Pump();
        foreach (var id in _processes.TakeExited()) _dungeons.ProcessExited(id, _tick);
        _dungeons.Update(_tick);
    }

    /// <summary>What the dungeons decided: control-link messages and closes, handoffs, and goodbyes for starts that failed after the move.</summary>
    private void SendDungeons()
    {
        if (_dungeons is null || _linkPeer is null) return;
        foreach (var (link, message) in _dungeons.TakeLinkSends())
            if (!_linkPeer.Send(link, message, out var error)) GD.Print($"{Tag} control link {link}: {message.Kind} not sent ({error})");
        foreach (var link in _dungeons.TakeLinkCloses()) _linkPeer.CloseLater(link);
        foreach (var send in _dungeons.TakeSends()) Send(send.PeerId, send.Message);
        foreach (var (peer, reason) in _dungeons.TakeKicks())
        {
            if (_registry!.StateOf(peer) is null) _joins!.Leave(peer, _tick);
            else Apply(peer, _registry.Leave(peer, reason, _tick));
        }
        SendParties();
    }

    // A resumed lease (a newer join for the same character) keeps the node it has.
    private void AddPlayerNode(TownLease lease)
    {
        var name = TownPlayer.NodeName(lease.PlayerId);
        if (Players.GetNodeOrNull(name) is not null) return;
        // The id is set before the node enters the tree, as every player node's is.
        Players.AddChild(new TownPlayer { Name = name, PlayerId = lease.PlayerId, CharacterId = lease.CharacterId });
    }

    private void OnPeerConnected(long id)
    {
        _connected.Add((int)id);
        _forced!.Forget((int)id);
        EnetTransport.KeepSendingAll(_peer!.GetPeer((int)id));
        EnetTransport.DropWhenSilent(_peer.GetPeer((int)id), Config!.DeadConnectionTimeoutMs);
        var outcome = _registry!.Connect((int)id, _tick, AddressOf((int)id));
        if (outcome.Dropped == PeerState.Joined) _connections!.Line($"peer {id} left (replaced by a new connection with its id)", _tick);
        // The old session with this id is gone, and so is anything it joined.
        if (outcome.Dropped is not null) _joins!.Leave((int)id, _tick);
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
        _forced!.Forget(id);
        if (_registry!.Remove(id) == PeerState.Joined) _connections!.Line($"peer {id} left (connection closed)", _tick);
        _joins!.Leave(id, _tick);
    }

    private void OnPacket(int id, byte[] packet, int channel, PacketDelivery delivery)
    {
        // A peer refused at the limit isn't held; its packets until the close are expected, not counted.
        if (_closing.Contains(id) && _registry!.StateOf(id) is null) return;
        var outcome = _registry!.Receive(id, packet, channel, delivery, _tick);
        if (outcome.Message is Disconnect)
        {
            _connections!.Line($"peer {id} left (said goodbye)", _tick);
#if DEBUG
            GoodbyeHeardUs[id] = MachineClock.NowUs();
#endif
        }
        Apply(id, outcome);
        if (outcome.Message is JoinTownMessage join)
        {
            _registry.StartJoin(id);
            _joins!.Join(id, join, _tick, AddressOf(id));
        }
        else if (outcome.Message is PoseReportMessage report) OnPoseReport(id, report);
        else if (outcome.Message is PlayerRequestMessage request) Answer(id, request);
        else if (outcome.Message is ConsoleSendMessage consoleLine) AnswerCommand(id, consoleLine);
        // The server's own tick, never one from the client: the rules reset a sender's rate window on an earlier tick.
        else if (outcome.Message is ChatSendMessage line) HandleChat(id, line);
        // A request sent as a message runs as the /trade command, so a mute and the command rate limit hold for it too.
        else if (outcome.Message is TradeRequestMessage asked)
            HandleChat(id, new ChatSendMessage(Online.Chat.ChatChannel.Nearby, $"/{TownTrades.CommandName} {asked.Name}"));
        else if (outcome.Message is TradeAnswerMessage answer) _trades!.Handle(id, answer, _tick);
        else if (outcome.Message is TradeActionMessage action) _trades!.Handle(id, action, _tick);
        else if (outcome.Message is PartyCommandMessage command)
        {
            _parties!.Handle(id, command, _tick);
            SendParties();
        }
        // A goodbye is the player leaving; its connection closes after it.
        else if (outcome.Message is Disconnect) _joins!.Leave(id, _tick);
        SendTrades();
    }

    private void HandleChat(int id, ChatSendMessage line)
    {
        foreach (var send in _chat!.Handle(id, line, _tick)) Send(send.PeerId, send.Message);
        SendParties();
    }

    /// <summary>The trade messages the last calls made: views, prompts, refusals, ends and the states after a swap.</summary>
    private void SendTrades()
    {
        foreach (var send in _trades!.TakeSends()) Send(send.PeerId, send.Message);
    }

    // Only an online lease's connection reports for its player; a report from any other is ignored. The archway is judged on the
    // server's pose (after the speed caps), never the client's.
    private void OnPoseReport(int id, PoseReportMessage report)
    {
        if (_joins!.LeaseOf(id) is not { State: LeaseState.Online } lease || lease.PeerId != id)
        {
            ReportsNotInTown++;
            return;
        }
        var outcome = _presence!.Report(lease.PlayerId, report, _tick);
        if (outcome == ReportOutcome.NotInTown) ReportsNotInTown++;
        if (outcome is not (ReportOutcome.Taken or ReportOutcome.Clamped) || _archway is not { } archway || _presence.PoseOf(lease.PlayerId) is not { } pose) return;
        _parties!.Archway(lease.PlayerId, archway.Contains(pose), _tick);
        SendParties();
    }

    /// <summary>On a snapshot tick, sends each player the others near it (shown, hidden, then the snapshot).</summary>
    private void SendPresence()
    {
        _presenceWatch.Restart();
        var sends = _presence!.Update(_tick);
        if (sends.Count == 0) return;
        foreach (var send in sends) Send(send.PeerId, send.Message);
        _presenceWatch.Stop();
        PresenceCost = (PresenceCost.Ticks + 1, PresenceCost.Micros + _presenceWatch.Elapsed.TotalMicroseconds);
    }

    /// <summary>
    /// The town scene's spawn point (<see cref="WorldEntry.TownScene"/>'s <c>SpawnPoint</c>), read from the scene's state without
    /// instancing it: where every client puts its player at Enter world. The origin, with a warning, if it can't be read.
    /// </summary>
    private static PresencePose TownSpawn()
    {
        // Disposed here rather than by the GC's thread.
        using var state = SceneCache.Load(WorldEntry.TownScene)?.GetState();
        if (state is not null)
        {
            for (var i = 0; i < state.GetNodeCount(); i++)
            {
                if (state.GetNodeName(i) != "SpawnPoint") continue;
                for (var k = 0; k < state.GetNodePropertyCount(i); k++)
                {
                    if (state.GetNodePropertyName(i, k) != Node3D.PropertyName.Transform) continue;
                    var t = state.GetNodePropertyValue(i, k).AsTransform3D();
                    return new PresencePose(t.Origin.X, t.Origin.Y, t.Origin.Z, t.Basis.GetEuler().Y, PoseState.Idle, PoseFlags.None);
                }
            }
        }
        GD.PushWarning($"{Tag} {WorldEntry.TownScene} has no readable SpawnPoint; players are judged from the origin");
        return new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None);
    }

    /// <summary>
    /// The archway's trigger (<see cref="WorldEntry.TownScene"/>'s <c>DungeonArchway/Trigger/Shape</c> box) in world space, read
    /// from the scene's state without instancing it; null, with a warning, if it can't be read (no ready check opens then).
    /// </summary>
    private static ArchwayArea? TownArchway()
    {
        using var state = SceneCache.Load(WorldEntry.TownScene)?.GetState();
        if (state is not null)
        {
            var transform = Transform3D.Identity;
            Vector3? size = null;
            foreach (var path in new[] { "DungeonArchway", "DungeonArchway/Trigger", "DungeonArchway/Trigger/Shape" })
            {
                if (NodeIndex(state, path) is not { } i) break;
                for (var k = 0; k < state.GetNodePropertyCount(i); k++)
                {
                    var name = state.GetNodePropertyName(i, k);
                    if (name == Node3D.PropertyName.Transform) transform *= state.GetNodePropertyValue(i, k).AsTransform3D();
                    else if (name == CollisionShape3D.PropertyName.Shape)
                    {
                        // Disposed here rather than by the GC's thread.
                        using var shape = state.GetNodePropertyValue(i, k).As<BoxShape3D>();
                        size = shape?.Size;
                    }
                }
            }
            if (size is { } s)
            {
                var box = transform * new Aabb(-s / 2, s);
                var area = new ArchwayArea(box.Position.X, box.Position.Y, box.Position.Z, box.End.X, box.End.Y, box.End.Z);
                if (area.Valid) return area;
            }
        }
        GD.PushWarning($"{Tag} {WorldEntry.TownScene} has no readable DungeonArchway/Trigger/Shape box; the archway opens no ready check");
        return null;
    }

    private static int? NodeIndex(SceneState state, string path)
    {
        for (var i = 0; i < state.GetNodeCount(); i++)
        {
            var at = state.GetNodePath(i).ToString();
            if (at == path || at == "./" + path) return i;
        }
        return null;
    }

    private void Apply(int id, PeerOutcome outcome)
    {
        if (outcome.Message is null && outcome.Reply is Welcome) _connections!.Line($"peer {id} joined", _tick);
        if (outcome.Reply is HelloRefused { Reason: HandshakeRefusal.DataVersion } refused) WarnDataRefusal(id, refused.ClientDataVersion);
        if (outcome.Dropped == PeerState.Joined && outcome.Reply is Disconnect { Reason: DisconnectReason.ServerShutdown })
            GD.Print($"{Tag} peer {id} left (server stopping)");
        if (outcome.Reply is { } reply) Send(id, reply);
        if (outcome.Close) CloseLater(id);
    }

    /// <summary>
    /// One warning per distinct client data version, up to <see cref="MaxWarnedDataVersions"/> per
    /// <see cref="DataWarnWindowTicks"/> and <see cref="MaxWarnedDataVersionsPerAddress"/> of them per peer address, the
    /// window's first with this server's file digests; the refused-packet log counts every refusal.
    /// </summary>
    private void WarnDataRefusal(int id, string clientVersion)
    {
        if (!_dataWarnings.ShouldWarn(AddressOf(id) ?? $"peer {id}", clientVersion, _tick, out var withDigests)) return;
        var server = withDigests ? DataVersion.Describe() : $"data version {DataVersion.Current} ({DataVersion.FileCount} files)";
        GD.PushWarning($"{Tag} peer {id} refused: its data version {LogText.Clean(clientVersion)} differs; this server's {server}");
    }

    /// <summary>A player's item or skill request: the result, then the new state when it changed something.</summary>
    private void Answer(int id, PlayerRequestMessage request)
    {
        if (_requests!.Handle(id, request, _tick) is not { } answer) return;
        Send(id, answer.Result);
        if (answer.Items is { } items) Send(id, items);
        if (answer.Skills is { } skills)
        {
            Send(id, skills);
            // A learned or reset passive can change max HP, which the party frame shows.
            if (_joins!.LeaseOf(id) is { } lease) _parties!.Refresh(lease.PlayerId);
            SendParties();
        }
    }

    /// <summary>A console line, run on the server with the role it holds: the new state when the command changed the player, then the answer.</summary>
    private void AnswerCommand(int id, ConsoleSendMessage line)
    {
        var answer = _commands!.Handle(id, line, _tick);
        if (answer.Items is { } items) Send(id, items);
        if (answer.Skills is { } skills)
        {
            Send(id, skills);
            // A level or a passive can change max HP, which the party frame shows.
            _parties!.Refresh(answer.PlayerId);
            SendParties();
        }
        // None for a refused line the throttled log only counted, so a flood isn't answered line by line.
        if (answer.Result is { } result) Send(id, result);
    }

    private void SendParties()
    {
        foreach (var send in _parties!.TakeSends()) Send(send.PeerId, send.Message);
    }

    /// <summary>The boot line naming the connection limits both servers apply.</summary>
    public static string LimitsLine(OnlineLimits l) =>
        $"connections: up to {l.MaxPeersPerAddress} per address, {l.MaxPacketsPerWindow} packets per {l.PacketWindowTicks} ticks per peer, "
        + $"a join within {l.JoinDeadlineTicks} ticks of the welcome, {l.ConnectionLogLines} join and leave lines logged per second";

    /// <summary>The connection's remote IP address, or null when ENet doesn't hold it.</summary>
    private string? AddressOf(int id) =>
        _connected.Contains(id) && _peer?.GetPeer(id) is { } enet && enet.GetRemoteAddress() is { Length: > 0 } address ? address : null;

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
        if (message is Protocol.Disconnect or HelloRefused) _forced!.GoodbyeSent(id, _tick);
    }

    /// <summary>Closes after the queued packets (a refusal or goodbye) are sent.</summary>
    private void CloseLater(int id)
    {
        if (!_connected.Contains(id) || !_closing.Add(id)) return;
        _peer!.GetPeer(id)?.PeerDisconnectLater();
    }

    /// <summary>
    /// Drops a connection the registry already forgot, freeing its ENet slot at once, unless the peer heard a goodbye within the
    /// leaving timeout (<see cref="ForcedCloses"/>): then it closes after the goodbye and is forced only once that time passed.
    /// </summary>
    private void ForceClose(int id)
    {
        _joins!.Leave(id, _tick);
        if (_connected.Contains(id) && !_forced!.CloseNow(id, _tick))
        {
            _closing.Remove(id);
            CloseLater(id);
            return;
        }
        ForceCloseNow(id);
    }

    /// <summary>
    /// No disconnect signal follows: Godot 4.8's forced <c>disconnect_peer</c> erases the peer, and its later disconnect event is
    /// skipped for a peer it no longer holds.
    /// </summary>
    private void ForceCloseNow(int id)
    {
        _closing.Remove(id);
        if (!_connected.Remove(id)) return;
        _connections!.Line($"peer {id} {ForceClosedLine}", _tick);
        var enet = _peer!.GetPeer(id);
        _peer.DisconnectPeer(id, true);
        enet?.PeerDisconnectNow();
    }
}
