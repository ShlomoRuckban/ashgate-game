using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ashgate.BackendClient;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Hits;
using Ashgate.Items;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Hosting;
using Ashgate.Online.Instances;
using Ashgate.Online.Motion;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Ashgate.Online.Storage;
using Ashgate.Skills;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// A dungeon process (<c>-- --server dungeon</c>, started by the town): links to the town's control link with its instance id and
/// secret, gets the roster, reports ready with a join token per member, and takes players on its own game port through the same
/// handshake as the town (<see cref="PeerRegistry"/>); a join must carry its token (<see cref="DungeonPlayers"/>). With the memory
/// store, characters are read and saved through the town over the link (one store, one log); with the backend, directly. It exits
/// once every roster character is let go and the link flushed, or when the town stops (after saving everyone), each time after its
/// game connections closed or a flush time (<see cref="DungeonExit"/>). When the link drops without the town's shutdown, or the town's
/// process (its parent) exits, the run goes on and the dungeon relinks for a window (<see cref="DungeonRelink"/>, <see cref="LinkRelink"/>):
/// a restarted town that adopted it takes it back; with none by the window's end it saves everyone and exits as before. Item and skill requests go through
/// <see cref="DungeonRequests"/>, and every trade message is refused (trades are town only). It runs the dungeon scene
/// (<see cref="LoadScene"/>: the rooms, quiet until the server spawns their enemies) with one <see cref="TownPlayer"/> node per
/// player under its <c>Players</c>; each player's own client simulates its body and reports it (question 1, answer (B)):
/// <see cref="DungeonMotion"/> judges each report against the movement limits and takes its pose, or sends the owner a forced state
/// back to the server's pose; <see cref="TownPresence"/> holds the poses taken and sends the others in snapshots, as in town. Every chat line is a party line,
/// routed by <see cref="DungeonChat"/> over the run's roster with the mutes it carries; the party's <c>/leave</c> and <c>/remove</c> go to the town.
/// A player's Leave run (<see cref="LeaveRunMessage"/>), or the town's word that it left the party during the run
/// (<see cref="DropPlayer"/>), sends it back to town; so does no input for a while after a clear (<see cref="DungeonPlayers.IdleReturnTicks"/>).
/// A connection that says goodbye, or that ENet drops after <see cref="ServerConfig.DeadConnectionTimeoutMs"/> of silence, leaves its
/// player held for its reconnect window (<see cref="DungeonPlayers.ReconnectWindowTicks"/>); its node stays where it was. A reconnect
/// or a relogin takeover comes back at the pose held, with the life held (<see cref="StartPoseMessage"/>, <see cref="DungeonReturn"/>).
/// </summary>
public partial class DungeonServer : Node
{
    public const string ReadyLine = "Ashgate dungeon OK";
    public const string StoppedLine = "Ashgate dungeon stopped";
    private const string Tag = "[dungeon]";

    /// <summary>The line a dungeon prints when the town tells it a roster member's mute changed.</summary>
    public static string MuteLine(Guid characterId, bool muted) => $"character {characterId} is {(muted ? "muted" : "unmuted")} by the town";

    // Once done, the link and the game connections get this long to flush and close before the process exits anyway.
    private const int FlushTicks = DungeonExit.DefaultFlushTicks;

    private ENetMultiplayerPeer? _peer;
    private PeerRegistry? _registry;
    private RefusedPacketLog? _log;
    private ConnectionLog? _connections;
    private ServerConsole? _console;
    private ControlLinkPeer? _link;
    private LinkCharacterStore? _linkStore;
    private GameServerBackendClient? _backend;
    private DungeonPlayers? _players;
    private DungeonRequests? _requests;
    private DungeonChat? _chat;
    private TownPresence? _presence;
    private DungeonMotion? _motion;
    private (DodgeTuning Dodge, MovementTuning Movement, AttackChainTuning Attacks)? _playerData;
    private DungeonRun? _scene;
    private readonly Dictionary<long, TownPlayer> _nodes = [];
    private readonly System.Diagnostics.Stopwatch _presenceWatch = new();
    private (int Port, long Instance, string Secret, string LinkHost, int LinkPort) _args;
    private readonly HashSet<int> _connected = [];
    // Connections closed after their goodbye or refusal, until ENet reports them gone.
    private readonly HashSet<int> _closing = [];
    private ForcedCloses? _forced;
    private readonly List<int> _dropped = [];
    private long _tick;
    private HitchMeter? _hitches;
    private long? _closeTick;
    private long? _doneTick;
    private bool _linked;
    private bool _exited;
    private DungeonRelink? _relink;
    // The characters the last relink named: a let-go queued while unlinked for any other one was told by the relink itself.
    private HashSet<Guid>? _relinkHeld;
    private bool _parentGoneSeen;
    // The dungeon's entry, where a first join starts, and the layers its floors are on (the player's ledge probe's).
    private PresencePose _entry;
    private uint _floorMask = 1;
    // What the players' bodies stand on (the scene's player's collision mask less the enemies, which the motor never counts as floor)
    // and their capsule's radius, for the movement limits' floor query.
    private uint _bodyMask = 1;
    private float _bodyRadius;
    private readonly PhysicsRayQueryParameters3D _floorQuery = new();

    public ServerConfig? Config { get; private set; }

    public DungeonPlayers? Players => _players;

    public DungeonRequests? Requests => _requests;

    /// <summary>The dungeon's party chat; null until the server started.</summary>
    public DungeonChat? Chat => _chat;

    /// <summary>The players' poses; null until the server started.</summary>
    public TownPresence? Presence => _presence;

    /// <summary>The players' movement as their reports gave it, within the limits; null until the server started.</summary>
    public DungeonMotion? Motion => _motion;

    /// <summary>The dungeon scene the server runs; null until the server started.</summary>
    public DungeonRun? Scene => _scene;

    /// <summary>One node per player in the dungeon, under the scene.</summary>
    public Node3D PlayerNodes { get; } = new() { Name = "Players" };

    /// <summary>Player reports from connections with no player in the dungeon (not joined yet, or leaving), ignored.</summary>
    public long ReportsNotInDungeon { get; private set; }

    /// <summary>Town pose reports sent here, ignored: a dungeon takes only player reports.</summary>
    public long TownReportsIgnored { get; private set; }

    /// <summary>Snapshot ticks so far, and the real time their presence updates and sends took in all (microseconds).</summary>
    public (long Ticks, double Micros) PresenceCost { get; private set; }

    /// <summary>The server's node of player <paramref name="playerId"/>, or null.</summary>
    public TownPlayer? NodeOf(long playerId) => _nodes.GetValueOrDefault(playerId);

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
        // The town going away isn't a stop: the run goes on and relinks (DungeonRelink).
        _console = new ServerConsole(parent, config.CloseWaitMs, stopWithParent: false);
        _relink = new DungeonRelink(config.Instances);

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
            IdleReturnTicks = config.DungeonIdleReturnTicks,
            ReconnectWindowTicks = config.DungeonReconnectWindowTicks,
        };
        _requests = new DungeonRequests(_players, config.Requests);
        _chat = new DungeonChat(_players, config.Chat);
        if (LoadScene() is not { } spawn) return $"{DungeonRun.DungeonScene} can't be loaded as a dungeon with a player to spawn from";
        _entry = spawn;
        var tuning = TownPresenceData.Load(Tag);
        _presence = new TownPresence(tuning, spawn, line => GD.Print($"{Tag} {line}"));
        var motionTuning = DungeonMotionData.Load(Tag);
        var (dodge, movement, attacks) = _playerData!.Value;
        var actions = DungeonActions.Build(attacks, movement);
        _motion = new DungeonMotion(motionTuning, dodge, id => actions.TryGetValue(id, out var timing) ? timing : null, line => GD.Print($"{Tag} {line}"),
            movement: movement, floorBelow: FloorBelow);
        // A hitch up to this long is caught up back to back, so the server's tick keeps to real time as its clients' own ticks do.
        Engine.MaxPhysicsStepsPerFrame = motionTuning.ServerCatchUpTicks;
        _hitches = new HitchMeter(Engine.MaxPhysicsStepsPerFrame, Engine.PhysicsTicksPerSecond);
        GD.Print($"{Tag} movement limits: view-lag cap {motionTuning.ViewLagCapTicks} ticks, {actions.Count} actions' frame data");
        GD.Print($"{Tag} scene {DungeonRun.DungeonScene}: {_scene!.Rooms.Count} rooms, quiet; players spawn at ({spawn.X:0.##}, {spawn.Y:0.##}, {spawn.Z:0.##}); "
            + $"snapshots every {tuning.SnapshotIntervalTicks} ticks");

        _log = new RefusedPacketLog(line => GD.Print($"{Tag} {line}"));
        _registry = new PeerRegistry(config.Limits, DataVersion.Current, _log);
        _connections = new ConnectionLog(line => GD.Print($"{Tag} {line}"), _registry.Limits.ConnectionLogLines);
        _forced = new ForcedCloses(_registry.Limits.LeavingTimeoutTicks);
        GD.Print($"{Tag} {TownServer.LimitsLine(_registry.Limits)}");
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

    /// <summary>
    /// Hitches so far (ticks run 2 or more late, with the catch-up after), the most ticks one ran late, the ticks the engine dropped,
    /// and the first tick of the last hitch (-1 before any).
    /// </summary>
    public (long Count, int MostBehind, long Lost, long LastTick) Hitches => (_hitchCount, _mostBehind, _hitches?.LostTotal ?? 0, _lastHitchStart);

    // A tick late by one is the engine's jitter, not a hitch.
    private const int HitchTicks = 2;
    private long _hitchCount;
    private int _mostBehind;
    private long? _lastHitchTick;
    private long _lastHitchStart = -1;

    // One hitch is its first late tick and the catch-up ticks after it: one line, and one for ticks dropped.
    private void NoteHitch(ServerLag lag)
    {
        _mostBehind = Math.Max(_mostBehind, lag.BehindTicks + lag.LostTicks);
        var fresh = _lastHitchTick is not { } last || _tick - last > 1;
        _lastHitchTick = _tick;
        if (!fresh && lag.LostTicks == 0) return;
        if (fresh)
        {
            _hitchCount++;
            _lastHitchStart = _tick;
        }
        GD.Print($"{Tag} hitch: tick {_tick} ran {lag.BehindTicks} ticks late{(lag.LostTicks > 0 ? $", {lag.LostTicks} ticks dropped" : "")}");
    }

#if DEBUG
    /// <summary>What sets off a test hitch (the <c>hitch_on</c> routine).</summary>
    public enum HitchTrigger { DodgePress, DodgeStart, AttackStart }

    private int _hitchTicksForTest;
    private long? _hitchAtForTest;
    private (long PlayerId, HitchTrigger On, int Left, int Delay, int Ticks)? _hitchOnForTest;

    /// <summary>Test only (the <c>hitch</c> routine): at the start of the next tick the main loop stalls for <paramref name="ticks"/> ticks of real time.</summary>
    public void HitchForTest(int ticks)
    {
        _hitchTicksForTest = ticks;
        _hitchAtForTest = _tick + 1;
    }

    /// <summary>
    /// Test only (the <c>hitch_on</c> routine): once the <paramref name="nth"/> press or start of <paramref name="on"/> in player
    /// <paramref name="playerId"/>'s taken reports is seen, the main loop stalls for <paramref name="ticks"/> ticks, <paramref name="delay"/> ticks later.
    /// </summary>
    public void HitchOnForTest(long playerId, HitchTrigger on, int nth, int delay, int ticks) => _hitchOnForTest = (playerId, on, Math.Max(nth, 1), delay, ticks);

    private void StepHitchForTest()
    {
        if (_playerData is not null) CountDodgeFramesForTest();
        if (_hitchAtForTest is not { } at || _tick < at) return;
        _hitchAtForTest = null;
        GD.Print($"{Tag} hitching now (test): {_hitchTicksForTest} ticks");
        System.Threading.Thread.Sleep(_hitchTicksForTest * 1000 / Engine.PhysicsTicksPerSecond);
    }

    private readonly List<(long PlayerId, int Index, long DueTick)> _dodgesDueForTest = [];
    private readonly Dictionary<long, List<(StartKind Kind, long Start, bool Refused, int Frames)>> _startsForTest = [];

    /// <summary>
    /// Test only (the <c>starts</c> routine): the player's last starts judged, oldest first: kind, clamped own tick, refused, and for a
    /// dodge the invulnerable ticks its history holds (those whose report, or the nearest one after, belongs to it), counted once its
    /// window passed (-1 until then and for other kinds).
    /// </summary>
    public IReadOnlyList<(StartKind Kind, long Start, bool Refused, int Frames)> StartsForTest(long playerId) =>
        _startsForTest.TryGetValue(playerId, out var list) ? list : [];

    private void NoteStartsForTest(long playerId, MotionResult result)
    {
        if (!_startsForTest.TryGetValue(playerId, out var list)) _startsForTest[playerId] = list = [];
        foreach (var (start, refused) in result.Starts.Select(s => (s, false)).Concat(result.RefusedStarts.Select(s => (s, true))).OrderBy(x => x.Item1.OwnTick))
        {
            list.Add((start.Kind, start.OwnTick, refused, -1));
            if (start.Kind == StartKind.Dodge) _dodgesDueForTest.Add((playerId, list.Count - 1, _tick + _playerData!.Value.Dodge.TotalTicks));
        }
        // Kept short; an index still due is dropped with it.
        while (list.Count > 16)
        {
            list.RemoveAt(0);
            for (var i = _dodgesDueForTest.Count - 1; i >= 0; i--)
            {
                var d = _dodgesDueForTest[i];
                if (d.PlayerId != playerId) continue;
                if (d.Index == 0) _dodgesDueForTest.RemoveAt(i);
                else _dodgesDueForTest[i] = d with { Index = d.Index - 1 };
            }
        }
    }

    private void CountDodgeFramesForTest()
    {
        var dodge = _playerData!.Value.Dodge;
        for (var i = _dodgesDueForTest.Count - 1; i >= 0; i--)
        {
            var d = _dodgesDueForTest[i];
            if (d.DueTick > _tick) continue;
            _dodgesDueForTest.RemoveAt(i);
            var list = _startsForTest[d.PlayerId];
            var s = list[d.Index];
            var frames = 0;
            if (!s.Refused && _motion?.HistoryOf(d.PlayerId) is { } history)
                for (var t = s.Start + dodge.StartupTicks; t < s.Start + dodge.StartupTicks + dodge.InvulnerableTicks; t++)
                    if (history.At(t)?.DodgeStartTick == s.Start) frames++;
            list[d.Index] = s with { Frames = frames };
        }
    }

    private void ArmHitchForTest(long playerId, MotionResult result)
    {
        NoteStartsForTest(playerId, result);
        if (_hitchOnForTest is not { } arm || arm.PlayerId != playerId || result.Outcome != MotionOutcome.Taken) return;
        var seen = arm.On switch
        {
            HitchTrigger.DodgePress => result.Frames.Sum(f => f.Presses.Count(p => p.Kind == Ashgate.Combat.Input.CommandKind.Dodge)),
            HitchTrigger.DodgeStart => result.Starts.Count(s => s.Kind == StartKind.Dodge),
            _ => result.Starts.Count(s => s.Kind == StartKind.Attack),
        };
        if (seen == 0) return;
        if (arm.Left > seen)
        {
            _hitchOnForTest = arm with { Left = arm.Left - seen };
            return;
        }
        _hitchOnForTest = null;
        _hitchTicksForTest = arm.Ticks;
        _hitchAtForTest = _tick + Math.Max(arm.Delay, 1);
    }

    /// <summary>Test only (the <c>hang</c> routine): from the next tick the main loop blocks for good, as a stuck process's does.</summary>
    public bool HangForTest { get; set; }

    private static void Hang()
    {
        while (true) System.Threading.Thread.Sleep(1000);
    }
#endif

    public override void _PhysicsProcess(double delta)
    {
        if (_exited || _peer is null || _registry is null || _players is null || _link is null) return;
#if DEBUG
        if (HangForTest)
        {
            GD.Print($"{Tag} hanging now (test): nothing is polled or answered any more");
            Hang();
        }
#endif
        _tick++;
#if DEBUG
        StepHitchForTest();
#endif
        // Real time, not ticks: how late this tick runs is what a hitch credit measures (the dungeon process runs at real time).
        if (_hitches is not null && _motion is not null)
        {
            var lag = _hitches.Tick(_tick, (long)Time.GetTicksUsec());
            _motion.ServerClock(_tick, lag.BehindTicks, lag.LostTicks);
            if (lag.BehindTicks >= HitchTicks || lag.LostTicks > 0) NoteHitch(lag);
        }
        _link.Poll(OnLinkConnected, OnLinkPacket, OnLinkClosed);
        // A closed link can end the process (Exit closed the peer); polling a closed peer logs an engine error.
        if (_exited) return;
        StepRelink();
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
        StepMotion();
        // The town hears a player saved before its connection hears the goodbye.
        SendLink();
        ApplyEvents();
        SendPresence();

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
        _floorQuery.Dispose();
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
        if (_relink is { Active: true })
        {
            var held = _players!.Held;
            _relinkHeld = [.. held];
            GD.Print($"{Tag} control link open again; asking the town to relink instance {_args.Instance} holding {held.Count} character(s)");
            if (!_link!.Send(id, new LinkRelink(_args.Instance, _args.Secret, held), out var relinkError)) GD.PushError($"{Tag} the relink couldn't be sent: {relinkError}");
            return;
        }
        GD.Print($"{Tag} control link open; sending the hello");
        if (!_link!.Send(id, new LinkHello(_args.Instance, _args.Secret), out var error)) GD.PushError($"{Tag} the link hello couldn't be sent: {error}");
    }

    /// <summary>
    /// The relink window (<see cref="DungeonRelink"/>): the town's exit (this process's parent) counts as the link dropping at once, since
    /// the transport would notice only at its timeout; while the window is open a new link is opened whenever none is; once it passed, the
    /// dungeon closes as it did before relinking existed.
    /// </summary>
    private void StepRelink()
    {
        if (_relink is null || _players is null || _link is null) return;
        if (!_parentGoneSeen && _console!.ParentExited)
        {
            _parentGoneSeen = true;
            GD.Print($"{Tag} the town's process exited");
            if (_link.IsConnected(ControlLinkPeer.ServerPeer) || _linked) DropLink();
            else if (_players.Roster is null) Exit(1, "the town exited before it sent the roster");
            if (_exited) return;
        }
        if (!_relink.Active) return;
        if (_relink.Expired(_tick))
        {
            _relink.End();
            Close($"no town took the relink within {_relink.WindowTicks} ticks");
            if (_linkStore is not null) Exit(1, "the town's store can't be reached any more");
            return;
        }
        if (!_relink.AttemptDue(_tick, _link.IsConnected(ControlLinkPeer.ServerPeer))) return;
        _relink.Attempted(_tick);
        var next = ControlLinkPeer.Connect(_args.LinkHost, _args.LinkPort, out var error);
        if (next is null)
        {
            GD.Print($"{Tag} relink attempt failed: {error}");
            return;
        }
        _link.Dispose();
        _link = next;
    }

    // The town is gone though the transport hasn't noticed: the old link is closed here and handled as dropped.
    private void DropLink()
    {
        _link!.Dispose();
        OnLinkClosed(ControlLinkPeer.ServerPeer);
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
            case LinkRelinked relinked when relinked.InstanceId == _args.Instance && _relink is { Active: true }:
                _relink.End();
                _linked = true;
                _linkStore?.SetUp(true);
                GD.Print($"{Tag} relinked to the town; the run goes on");
                break;
            case IdRange range:
                _players!.IdsGranted(range);
                break;
            case MuteChanged mute:
                _chat!.MuteChanged(mute.CharacterId, mute.Muted);
                GD.Print($"{Tag} {MuteLine(mute.CharacterId, mute.Muted)}");
                break;
            case PartyMemberLeft left:
                _chat!.LeftParty(left.CharacterId);
                break;
            case PartyChatLine line:
                foreach (var send in _chat!.FromTown(line)) Send(send.PeerId, send.Message);
                break;
            case TokenRequest request:
                if (!_players!.TokenRequested(request.CharacterId, _tick)) GD.Print($"{Tag} no fresh token for character {request.CharacterId}: it isn't held here or is leaving");
                break;
            case DungeonSystemLine line:
                foreach (var send in _chat!.FromTown(line)) Send(send.PeerId, send.Message);
                break;
            case DropPlayer drop:
                if (!_players!.Drop(drop.CharacterId, drop.Reason)) GD.Print($"{Tag} the town's drop of character {drop.CharacterId} ({drop.Reason}) changed nothing");
                ApplyEvents();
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
        var relinking = _relink is { Active: true };
        if (!_linked && _players!.Roster is null) GD.Print($"{Tag} the control link closed before the town sent the roster (refused or unreachable)");
        else if (!_players!.Done && !relinking) GD.Print($"{Tag} the control link closed");
        _linked = false;
        _linkStore?.SetUp(false);
        if (_players.Roster is null)
        {
            Exit(1, "no roster");
            return;
        }
        if (_players.Done || relinking) return;
        // Closing already (the town's shutdown, a quit): the link isn't needed back.
        if (_closeTick is null && _relink is not null)
        {
            _relink.Lost(_tick);
            GD.Print($"{Tag} the run goes on; relinking to the town for up to {_relink.WindowTicks} ticks");
            return;
        }
        Close("the control link to the town closed");
        // The town's store was reached only through the link: nothing more can be saved or reported, so waiting helps no one.
        if (_linkStore is not null) Exit(1, "the town's store can't be reached any more");
    }

    private void SendLink()
    {
        // Taken even with the link down, so lines for a town that can't be reached don't pile up.
        var lines = _chat?.TakeLinkSends() ?? [];
        if (!_link!.IsConnected(ControlLinkPeer.ServerPeer)) return;
        // Store calls first: a report after a save follows that save's call in the link's order anyway.
        // Until the town took the hello or the relink nothing else may go: the town ends a link whose first message is anything else.
        if (!_linked) return;
        if (_linkStore is not null)
            foreach (var part in _linkStore.TakeOutgoing()) SendToTown(part);
        foreach (var message in _players!.TakeLinkSends())
        {
            // A let-go queued while unlinked for a character the relink didn't name: the relink told the town already.
            if (message is PlayerSaved saved && _relinkHeld is { } named && !named.Contains(saved.CharacterId)) continue;
            SendToTown(message);
        }
        _relinkHeld = null;
        foreach (var line in lines) SendToTown(line);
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
                    var start = Start(joined);
                    var forcedId = _motion!.Join(joined.Player.PlayerId, start.Pose, _tick);
                    Send(joined.PeerId, joined.Result);
                    // Before the item and skill state: the client enters the scene once those came, so it holds its start by then.
                    Send(joined.PeerId, DungeonReturn.Message(start, joined.Player.Life, forcedId));
                    Send(joined.PeerId, joined.Items);
                    Send(joined.PeerId, joined.Skills);
                    Send(joined.PeerId, _chat!.Setup);
                    Spawn(joined.Player.PlayerId, joined.Player.CharacterId, joined.PeerId, joined.Result.CharacterName, start.Pose);
                    _connections!.Line($"peer {joined.PeerId} joined the dungeon as player {joined.Player.PlayerId}{(joined.Resumed ? " (resumed)" : "")}", _tick);
                    break;
                case DungeonJoinRefused refused:
                    Send(refused.PeerId, JoinResultMessage.Refused(refused.Refusal));
                    if (_registry!.EndQuietly(refused.PeerId, _tick)) CloseLater(refused.PeerId);
                    break;
                case DungeonKick kick:
                    if (_registry!.StateOf(kick.PeerId) is not null) Apply(kick.PeerId, _registry.Leave(kick.PeerId, kick.Reason, _tick));
                    break;
                case DungeonPlayerLeft left:
                    _connections!.Line($"player {left.Player.PlayerId} left; saving character {left.Player.CharacterId}", _tick);
                    _motion!.Leave(left.Player.PlayerId);
                    Despawn(left.Player.PlayerId);
                    _chat!.Leave(left.Player.PlayerId);
                    break;
            }
        }
    }

    private void OnPeerConnected(long id)
    {
        _connected.Add((int)id);
        _closing.Remove((int)id);
        _forced!.Forget((int)id);
        EnetTransport.KeepSendingAll(_peer!.GetPeer((int)id));
        EnetTransport.DropWhenSilent(_peer.GetPeer((int)id), Config!.DeadConnectionTimeoutMs);
        var outcome = _registry!.Connect((int)id, _tick, AddressOf((int)id));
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
        _closing.Remove(id);
        _forced!.Forget(id);
        _registry!.Remove(id);
        _players!.Leave(id, _tick);
    }

    private void OnPacket(int id, byte[] packet, int channel, PacketDelivery delivery)
    {
        // As in town: a closing connection the registry no longer holds sends expected packets until the close, not refusals to count.
        if (_closing.Contains(id) && _registry!.StateOf(id) is null) return;
        var outcome = _registry!.Receive(id, packet, channel, delivery, _tick);
        Apply(id, outcome);
        if (outcome.Message is PlayerRequestMessage or ChatSendMessage or LeaveRunMessage || outcome.Message is PlayerReportMessage r && r.Frames.Any(f => f.Active))
            _players!.Input(id, _tick);
        if (outcome.Message is JoinDungeonMessage join)
        {
            _registry.StartJoin(id);
            _players!.Join(id, join, _tick);
        }
        else if (outcome.Message is PlayerReportMessage report) OnPlayerReport(id, report);
        else if (outcome.Message is PoseReportMessage) TownReportsIgnored++;
        else if (outcome.Message is PlayerRequestMessage request) Answer(id, request);
        else if (outcome.Message is LeaveRunMessage) _players!.LeaveRun(id, _tick);
        else if (outcome.Message is ChatSendMessage line)
            foreach (var send in _chat!.Handle(id, line, _tick)) Send(send.PeerId, send.Message);
        else if (outcome.Message is TradeRequestMessage or TradeAnswerMessage or TradeActionMessage && _requests!.Trade(id, outcome.Message) is { } refused) Send(id, refused);
        else if (outcome.Message is Disconnect) _players!.Leave(id, _tick);
        ApplyEvents();
    }

    /// <summary>
    /// The dungeon scene as the server runs it, added under this node: its rooms quiet (their enemies spawn on the server from
    /// M8.6c), and the client's own player, camera, input, screens and ground drops taken out before it enters the tree. Players
    /// start where the client puts its own (the scene's <c>SpawnPoint</c>, else its player's place); null if it can't be loaded.
    /// </summary>
    private PresencePose? LoadScene()
    {
        if (SceneCache.Load(DungeonRun.DungeonScene)?.Instantiate() is not Node node) return null;
        if (node is not DungeonRun scene || scene.GetNodeOrNull<PlayerController>("Player") is not { } player)
        {
            node.Free();
            return null;
        }
        var spawn = scene.GetNodeOrNull<Node3D>("SpawnPoint")?.Transform ?? player.Transform;
        _floorMask = player.LedgeProbeMask;
        _bodyMask = player.CollisionMask & ~TrainingDummy.EnemiesLayer;
        _bodyRadius = BodyContacts.FlatRadius(player);
        // The scene's own player carries the data every client's player moves by.
        _playerData = player.ReportData();
        foreach (var child in scene.GetChildren())
        {
            if (child is not (PlayerController or PlayerInput or ThirdPersonCamera or CanvasLayer or ComboTracker or GroundDrops)) continue;
            scene.RemoveChild(child);
            FreeBuiltNodes(child);
            child.Free();
        }
        // Set before it enters the tree: the run and its rooms stay quiet from their first tick.
        scene.Online = true;
        scene.AddChild(PlayerNodes);
        AddChild(scene);
        _scene = scene;
        return new PresencePose(spawn.Origin.X, spawn.Origin.Y, spawn.Origin.Z, spawn.Basis.GetEuler().Y, PoseState.Idle, PoseFlags.None);
    }

    /// <summary>
    /// Frees the nodes <paramref name="node"/> and its children built in their fields but never parented: the screens build their
    /// labels and panels as they are made and add them in <c>_Ready</c>, which a node taken out before entering the tree never runs,
    /// so freeing it alone would leak them (and their text server data) until the process exits.
    /// </summary>
    private static void FreeBuiltNodes(Node node)
    {
        foreach (var child in node.GetChildren(true)) FreeBuiltNodes(child);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        for (var type = node.GetType(); type is not null && type.Assembly == typeof(DungeonServer).Assembly; type = type.BaseType)
        {
            foreach (var field in type.GetFields(fields))
            {
                if (field.GetValue(node) is not Node built || built == node || !IsInstanceValid(built) || built.GetParent() is not null) continue;
                FreeBuiltNodes(built);
                built.Free();
            }
        }
    }

    /// <summary>A player joined: its node at <paramref name="at"/>, where its client starts too, and its pose held from there.</summary>
    private void Spawn(long playerId, Guid characterId, int peerId, string name, PresencePose at)
    {
        _presence!.Join(playerId, peerId, name, _tick, at);
        if (_nodes.TryGetValue(playerId, out var known))
        {
            Place(known, at);
            return;
        }
        // The id is set before the node enters the tree, as every player node's is.
        var node = new TownPlayer { Name = TownPlayer.NodeName(playerId), PlayerId = playerId, CharacterId = characterId };
        Place(node, at);
        _nodes[playerId] = node;
        PlayerNodes.AddChild(node);
    }

    /// <summary>
    /// Where a joined player starts (<see cref="DungeonReturn"/>): a reconnect or a relogin takeover at the pose the dungeon held, unless
    /// it is living and that pose has no floor below it; a first join at the entry.
    /// </summary>
    private DungeonStart Start(DungeonJoined joined)
    {
        var id = joined.Player.PlayerId;
        var start = DungeonReturn.Choose(joined.Resumed, _presence!.PoseOf(id), _entry, joined.Player.Life, HasFloor);
        var life = joined.Player.Life;
        var lifeText = $"{life.State.ToString().ToLowerInvariant()}{(life.RevivesLeft is { } left ? $", {left} revives left" : "")}";
        var p = start.Pose;
        var at = FormattableString.Invariant($"({p.X:0.###}, {p.Y:0.###}, {p.Z:0.###})");
        switch (start.Reason)
        {
            case StartReason.Held:
                GD.Print($"{Tag} player {id} comes back at its held pose {at}, {lifeText}");
                break;
            case StartReason.NoFloor when _presence.PoseOf(id) is { } held:
                GD.Print(FormattableString.Invariant($"{Tag} player {id}'s held pose ({held.X:0.###}, {held.Y:0.###}, {held.Z:0.###}) has no floor within {Config!.DungeonFloorCheckM} m below; ")
                    + $"it comes back at the dungeon's entry {at}, {lifeText}");
                break;
            case StartReason.NoHeldPose:
                GD.Print($"{Tag} player {id} has no held pose; it comes back at the dungeon's entry {at}, {lifeText}");
                break;
        }
        return start;
    }

    // From just above the feet, so a body resting on the floor still finds it.
    private const float FloorProbeLift = 0.05f;

    /// <summary>Whether the dungeon's floor is within <see cref="ServerConfig.DungeonFloorCheckM"/> below <paramref name="pose"/>.</summary>
    private bool HasFloor(PresencePose pose)
    {
        var at = new Vector3(pose.X, pose.Y, pose.Z);
        using var query = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * FloorProbeLift, at + Vector3.Down * Config!.DungeonFloorCheckM, _floorMask);
        return _scene!.GetWorld3D().DirectSpaceState.IntersectRay(query).Count > 0;
    }

    private static readonly Vector3[] RimDirections = [Vector3.Zero, Vector3.Right, Vector3.Left, Vector3.Forward, Vector3.Back];

    /// <summary>
    /// The height of the highest floor below <paramref name="pose"/> (what a player's body stands on) under the middle of its capsule or
    /// four points on its rim, within <see cref="MotionTuning.FloorProbeDepthM"/>, or null; for <see cref="DungeonMotion"/>'s limits.
    /// Each ray starts a radius above the feet, so a rim point over a slope that rises above them still finds it.
    /// Cost: 5 ray casts per judged report (estimate, unmeasured).
    /// </summary>
    private float? FloorBelow(PresencePose pose)
    {
        var space = _scene!.GetWorld3D().DirectSpaceState;
        var lift = _bodyRadius + FloorProbeLift;
        var depth = _motion?.Tuning.FloorProbeDepthM ?? new MotionTuning().FloorProbeDepthM;
        float? highest = null;
        foreach (var direction in RimDirections)
        {
            var at = new Vector3(pose.X, pose.Y, pose.Z) + direction * _bodyRadius;
            _floorQuery.From = at + Vector3.Up * lift;
            _floorQuery.To = at + Vector3.Down * depth;
            _floorQuery.CollisionMask = _bodyMask;
            using var hit = space.IntersectRay(_floorQuery);
            if (hit.Count > 0 && hit["position"].AsVector3().Y is var y && (highest is null || y > highest)) highest = y;
        }
        return highest;
    }

#if DEBUG
    /// <summary>Test only: the server moves player <paramref name="playerId"/> to the pose it holds, as a room seal would; the forced state's id, or null.</summary>
    public uint? ForceForTest(long playerId)
    {
        if (_motion?.PoseOf(playerId) is not { } pose || _motion.Force(playerId, pose, _tick, "test routine") is not { } forced) return null;
        if (PeerOf(playerId) is { } peer && !_closing.Contains(peer)) Send(peer, forced);
        return forced.Id;
    }

    /// <summary>Test only: puts player <paramref name="playerId"/>'s held pose and node at <paramref name="pose"/>. False when it has no pose here.</summary>
    public bool PlaceForTest(long playerId, PresencePose pose)
    {
        if (_presence?.Place(playerId, pose) != true) return false;
        // Its next report is judged from here.
        _motion?.Join(playerId, pose, _tick);
        if (_nodes.TryGetValue(playerId, out var node)) Place(node, pose);
        return true;
    }
#endif

    private void Despawn(long playerId)
    {
        _presence!.Leave(playerId);
        if (!_nodes.Remove(playerId, out var node)) return;
        PlayerNodes.RemoveChild(node);
        node.QueueFree();
    }

    private static void Place(Node3D node, PresencePose pose)
    {
        node.Position = new Vector3(pose.X, pose.Y, pose.Z);
        node.Rotation = new Vector3(0, pose.Yaw, 0);
    }

    // Only a joined player's connection reports for it, until it starts leaving; any other report is ignored.
    private void OnPlayerReport(int id, PlayerReportMessage report)
    {
        if (_players!.PlayerOf(id) is not { Leaving: false } player)
        {
            ReportsNotInDungeon++;
            return;
        }
        var result = _motion!.Report(player.PlayerId, report, _tick);
#if DEBUG
        ArmHitchForTest(player.PlayerId, result);
#endif
        switch (result.Outcome)
        {
            case MotionOutcome.NotHere:
                ReportsNotInDungeon++;
                return;
            case MotionOutcome.Refused:
                _log!.Report(RefusalReason.OutOfRange, id, _tick);
                return;
            case MotionOutcome.Forced when result.Forced is { } forced:
                Send(id, forced);
                break;
        }
        if (result.Outcome is not (MotionOutcome.Taken or MotionOutcome.Forced) || _motion.PoseOf(player.PlayerId) is not { } pose) return;
        _presence!.Taken(player.PlayerId, pose, _motion.LastSequenceOf(player.PlayerId) ?? 0, _tick);
        if (_nodes.TryGetValue(player.PlayerId, out var node)) Place(node, pose);
    }

    /// <summary>
    /// Each tick: forced states still unacknowledged are sent again, a player that never acknowledged one is dropped, and each
    /// player's round trip follows its reports (it sizes forced states' cancel windows and hit reactions' windows).
    /// </summary>
    private void StepMotion()
    {
        _motion!.ApplyMeasuredRoundTrips();
        var step = _motion.Step(_tick);
        // As for presence: nothing more goes to a closing peer.
        foreach (var send in step.Sends)
            if (PeerOf(send.PlayerId) is { } peer && !_closing.Contains(peer)) Send(peer, send.Message);
        foreach (var playerId in step.Drops)
            if (PeerOf(playerId) is { } peer) ForceClose(peer);
    }

    private int? PeerOf(long playerId) => _players!.Players.FirstOrDefault(p => p.PlayerId == playerId && p.PeerId is not null)?.PeerId;

    /// <summary>On a snapshot tick, sends each player the others near it (shown, hidden, then the snapshot).</summary>
    private void SendPresence()
    {
        _presenceWatch.Restart();
        var sends = _presence!.Update(_tick);
        if (sends.Count == 0) return;
        // A closing peer (a quit, a drop) is already disconnecting in ENet: a send to it fails with an engine error.
        foreach (var send in sends)
            if (!_closing.Contains(send.PeerId)) Send(send.PeerId, send.Message);
        _presenceWatch.Stop();
        PresenceCost = (PresenceCost.Ticks + 1, PresenceCost.Micros + _presenceWatch.Elapsed.TotalMicroseconds);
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
        if (message is Protocol.Disconnect or HelloRefused) _forced!.GoodbyeSent(id, _tick);
    }

    /// <summary>The connection's remote IP address, or null when ENet doesn't hold it.</summary>
    private string? AddressOf(int id) =>
        _connected.Contains(id) && _peer?.GetPeer(id) is { } enet && enet.GetRemoteAddress() is { Length: > 0 } address ? address : null;

    private void CloseLater(int id)
    {
        if (_connected.Contains(id) && _closing.Add(id)) _peer!.GetPeer(id)?.PeerDisconnectLater();
    }

    /// <summary>As the town's: a peer told goodbye within the leaving timeout closes after the goodbye and is forced once that time passed.</summary>
    private void ForceClose(int id)
    {
        _players!.Leave(id, _tick);
        if (_connected.Contains(id) && !_forced!.CloseNow(id, _tick))
        {
            CloseLater(id);
            return;
        }
        ForceCloseNow(id);
    }

    private void ForceCloseNow(int id)
    {
        _closing.Remove(id);
        if (!_connected.Remove(id)) return;
        var enet = _peer!.GetPeer(id);
        _peer.DisconnectPeer(id, true);
        enet?.PeerDisconnectNow();
    }
}
