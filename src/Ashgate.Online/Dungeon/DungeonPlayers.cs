using System.Text;
using Ashgate.Combat.Items;
using Ashgate.Online.Characters;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using StoreRelease = Ashgate.Online.Storage.CharacterRelease;

namespace Ashgate.Online.Dungeon;

/// <summary>Something the dungeon's glue acts on, from <see cref="DungeonPlayers.TakeEvents"/> in order.</summary>
public abstract record DungeonEvent;

/// <summary>
/// A join went through: send <see cref="Result"/>, <see cref="Items"/> and <see cref="Skills"/> to <see cref="PeerId"/>. <see cref="Resumed"/>:
/// the player was in the dungeon already (a relogin with a fresh token), so nothing was read and its older connection is ended.
/// </summary>
public sealed record DungeonJoined(int PeerId, DungeonPlayer Player, JoinResultMessage Result, ItemStateMessage Items, SkillStateMessage Skills,
    bool Resumed = false) : DungeonEvent;

/// <summary>A join was refused: send the refusal to <see cref="PeerId"/> and close it.</summary>
public sealed record DungeonJoinRefused(int PeerId, JoinRefusal Refusal, string Detail) : DungeonEvent;

/// <summary>End <see cref="PeerId"/>'s connection with a goodbye (once its player is saved: <see cref="DisconnectReason.ReturnedToTown"/>, or <see cref="DisconnectReason.ServerShutdown"/> when the town stops).</summary>
public sealed record DungeonKick(int PeerId, DisconnectReason Reason) : DungeonEvent;

/// <summary>A player left the dungeon (its save is out); its node and presence go.</summary>
public sealed record DungeonPlayerLeft(DungeonPlayer Player) : DungeonEvent;

/// <summary>One player in the dungeon: the character, its one <see cref="ServerPlayer"/> (made once at the join's load), and its connection.</summary>
public sealed class DungeonPlayer
{
    internal DungeonPlayer(CharacterRecord record, ServerPlayer player, int peerId)
    {
        Record = record;
        Player = player;
        PeerId = peerId;
    }

    public CharacterRecord Record { get; }
    public ServerPlayer Player { get; }
    public Guid CharacterId => Record.CharacterId;
    public long PlayerId => Record.PlayerId;
    /// <summary>The connection playing it; null once it left or was sent back.</summary>
    public int? PeerId { get; internal set; }
    /// <summary>Leaving: frozen, its last save out; <see cref="PlayerSaved"/> follows once it settled.</summary>
    public bool Leaving { get; internal set; }
    /// <summary>The dungeon tick of its last input (<see cref="DungeonPlayers.Input"/>), from its join on.</summary>
    public long LastInputTick { get; internal set; }
    /// <summary>The tick its connection ended while it is held for its reconnect window; null while connected or leaving.</summary>
    public long? DroppedTick { get; internal set; }
    /// <summary>Reconnect window ticks its earlier drops used this run (the window is one total per player per run).</summary>
    public long WindowUsed { get; internal set; }
    /// <summary>Its connection ended and it is held for the rest of its reconnect window.</summary>
    public bool Dropped => DroppedTick is not null;
    /// <summary>Its life as the dungeon holds it; a reconnect or a takeover comes back with it (<see cref="StartPoseMessage"/>).</summary>
    public DungeonLife Life { get; internal set; } = DungeonLife.Living;
    /// <summary>
    /// Made to leave by the dungeon (not a drop): the goodbye its connection hears once it is saved, <see cref="DisconnectReason.ReturnedToTown"/>
    /// for a send back or the run's end, <see cref="DisconnectReason.ServerShutdown"/> when the dungeon closes because the town stops or is gone,
    /// <see cref="DisconnectReason.ReplacedByNewerJoin"/> or <see cref="DisconnectReason.Kicked"/> when the town drops it.
    /// </summary>
    internal DisconnectReason? Goodbye { get; set; }
}

/// <summary>
/// A dungeon process's players (M8.5b2a; their requests in <see cref="DungeonRequests"/>), engine-free. The town's roster arrives over the control link; once the dungeon's item
/// ids started in the first range the town hands it (<see cref="IdsGranted"/>; ids never come from the store) it issues one join
/// token per roster character (<see cref="JoinTokens"/>) and reports ready, so no character is loaded before it holds a range. It
/// asks for the next range (<see cref="IdRangeRequest"/>) once <see cref="InstanceLimits.IdRefillPercent"/> of the last one is
/// left, again after <see cref="SaveTuning.IdStartRetryTicks"/> while none came. A join (<see cref="Join"/>) must carry the character's open token; the character is then read through the store and
/// loaded under a new player id by the same rules as the town (<see cref="CharacterSaves.TryLoad"/>, one <see cref="ServerPlayer"/>
/// from the record and the session's generator). The town may ask for a fresh token for a roster character (<see cref="TokenRequested"/>,
/// a relogin it routed here); a join with it for a player already in the dungeon takes it over from its older connection with no
/// read (<see cref="DungeonJoined.Resumed"/>), its idle time starting again. A player leaves when the dungeon sends it back: its Leave run
/// (<see cref="LeaveRun"/>), the party's leave or removal (<see cref="Drop"/>), no input for <see cref="IdleReturnTicks"/> after a
/// clear, or a test routine (<see cref="SendBack"/>); when the town drops it (<see cref="Drop"/>: a same-account join elsewhere, a
/// kick); when its reconnect window ends; when the run's end timeout ran out;
/// or when the town stops: it is frozen and its last save goes out; once that settled the dungeon reports <see cref="PlayerSaved"/>, takes the
/// character off its roster (<see cref="JoinTokens.Remove"/>) and only then ends a sent-back player's connection. A roster
/// character whose token ran out unused, or that left the party before it was loaded (<see cref="Drop"/>), is let go unloaded and
/// reported saved (the store holds the town's save). A character
/// whose writes stopped is never reported saved. Once no roster character is left (or only ones that can't be saved) the dungeon
/// reports <see cref="ShuttingDown"/>, after every <see cref="PlayerSaved"/>, and is <see cref="Done"/>. A player whose connection
/// ends (a goodbye at once, a silent one once the transport's dead-connection timeout passed) is dropped, not sent back: it stays held
/// with its state for its reconnect window (<see cref="ReconnectWindowTicks"/>, one total per player per run, so a second drop gets
/// only what is left), and a fresh token's join takes it back as a relogin does; once the window is used up it leaves as a Leave run
/// (<see cref="LeaveReason.WindowEnded"/>). The town hears each drop and return (<see cref="PlayerConnection"/>). While no roster
/// player is connected and one is dropped the run is <see cref="Paused"/>; when the last of those windows ends the run fails
/// (<see cref="RunOutcome.Failed"/>, told to the town). Driven from the main
/// thread by <see cref="Update"/>; store calls may complete on any thread. Cost: one pass over the roster per tick (at most
/// <see cref="InstanceLimits.MaxRoster"/>) plus the save queue's (estimate, unmeasured).
/// </summary>
public sealed class DungeonPlayers
{
    private readonly ICharacterStore _store;
    private readonly ItemSession _session;
    private readonly CharacterRules _rules;
    private readonly InstanceLimits _limits;
    private readonly ISecretSource? _secrets;
    private readonly Action<string>? _log;
    private readonly List<IMessage> _linkSends = [];
    private readonly List<DungeonEvent> _events = [];
    private readonly Dictionary<Guid, DungeonPlayer> _players = [];
    private readonly Dictionary<int, DungeonPlayer> _byPeer = [];
    private readonly Dictionary<int, (Guid Character, Task<CharacterReadOutcome> Read)> _loading = [];
    // Roster characters off the roster now: saved and let go, or never joined.
    private readonly HashSet<Guid> _released = [];
    private readonly HashSet<Guid> _unsavable = [];
    // Roster characters the party's leave or removal reached before they were loaded: never loaded here, sent back at their join.
    private readonly HashSet<Guid> _leftBeforeJoin = [];
    private JoinTokens? _tokens;
    private RosterMessage? _roster;
    private long _lastRange;
    private long _highestRangeEnd;
    private bool _refillAsked;
    private long _refillAskedAt;
    private long _nextPlayerId = 1;
    private long _tick;
    private long? _runEndedTick;
    private long? _clearedTick;
    private bool _closing;
    private bool _loggedPaused;

    public DungeonPlayers(ICharacterStore store, ItemSession session, CharacterRules rules, InstanceLimits? limits = null, SaveTuning? tuning = null,
        ISecretSource? secrets = null, Action<string>? log = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _limits = (limits ?? new InstanceLimits()).Sanitized();
        _secrets = secrets;
        _log = log;
        Saves = new CharacterSaves(store, tuning, log);
        Saves.Released += OnReleased;
    }

    public CharacterSaves Saves { get; }

    /// <summary>The roster the town sent, once linked.</summary>
    public RosterMessage? Roster => _roster;

    /// <summary>The roster characters not let go yet (a relink tells the town these, <see cref="LinkRelink"/>); empty before the roster.</summary>
    public IReadOnlyList<Guid> Held => _roster is null ? [] : [.. _roster.Members.Select(m => m.CharacterId).Where(c => !_released.Contains(c))];

    /// <summary>Joins are taken: linked, ids started, the ready report sent.</summary>
    public bool Ready { get; private set; }

    /// <summary>Ticks from the run's end (<see cref="RunEnded"/>) until everyone still in is saved and the dungeon closes (plan assumption 8: 10 minutes, estimate).</summary>
    public int EndTimeoutTicks { get; init; } = DefaultEndTimeoutTicks;

    public const int DefaultEndTimeoutTicks = 10 * 60 * 60;

    /// <summary>Ticks without input after a clear before a player is returned to town (plan assumption 6: 2 minutes, estimate).</summary>
    public int IdleReturnTicks { get; init; } = DefaultIdleReturnTicks;

    public const int DefaultIdleReturnTicks = 2 * 60 * 60;

    /// <summary>Ticks a dropped player is held for a reconnect, in all per run (plan assumption 5: 60 s, estimate).</summary>
    public int ReconnectWindowTicks { get; init; } = DefaultReconnectWindowTicks;

    public const int DefaultReconnectWindowTicks = 60 * 60;

    /// <summary>No roster player is connected and one is dropped: the run waits for a reconnect (enemies and timers stop from M8.6c).</summary>
    public bool Paused => Ready && !_closing && _players.Values.Any(p => p.Dropped) && !_players.Values.Any(p => p is { Leaving: false, PeerId: not null });

    /// <summary>How the run ended, once it did (<see cref="RunEnded"/>, or its failure when the last reconnect window ended).</summary>
    public RunOutcome? Outcome { get; private set; }

    /// <summary>The ticks left of <paramref name="player"/>'s reconnect window at <paramref name="tick"/>.</summary>
    public long WindowLeft(DungeonPlayer player, long tick)
    {
        ArgumentNullException.ThrowIfNull(player);
        var used = player.WindowUsed + (player.DroppedTick is { } at ? Math.Max(0, tick - at) : 0);
        return Math.Max(0, ReconnectWindowTicks - used);
    }

    /// <summary>The players in the dungeon now, leaving ones included.</summary>
    public IReadOnlyCollection<DungeonPlayer> Players => _players.Values;

    public DungeonPlayer? PlayerOf(int peerId) => _byPeer.GetValueOrDefault(peerId);

    public DungeonPlayer? Find(long playerId) => _players.Values.FirstOrDefault(p => p.PlayerId == playerId);

    /// <summary>Every roster character is let go (or can't be saved), <see cref="ShuttingDown"/> is queued: flush the link and exit.</summary>
    public bool Done { get; private set; }

    public IReadOnlyList<IMessage> TakeLinkSends() => Take(_linkSends);

    public IReadOnlyList<DungeonEvent> TakeEvents() => Take(_events);

    /// <summary>The town's answer to the link hello. False for a second roster.</summary>
    public bool Linked(RosterMessage roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        if (_roster is not null) return false;
        _roster = roster;
        _tokens = new JoinTokens(roster.Members.Select(m => m.CharacterId), _limits, _secrets);
        Log($"roster of {roster.Members.Count} for party {roster.PartyId}");
        return true;
    }

    /// <summary><paramref name="peerId"/> asks to join with a token; the answer comes from a later <see cref="Update"/> (a refusal at once).</summary>
    public void Join(int peerId, JoinDungeonMessage join, long tick)
    {
        ArgumentNullException.ThrowIfNull(join);
        _tick = tick;
        if (_byPeer.ContainsKey(peerId) || _loading.ContainsKey(peerId))
        {
            Refuse(peerId, JoinRefusal.AlreadyJoining, "a second join on the same connection");
            return;
        }
        if (!Ready || _tokens is null || _closing)
        {
            Refuse(peerId, _closing ? JoinRefusal.ServerStopping : JoinRefusal.ServerStarting, "the dungeon isn't taking joins");
            return;
        }
        if (_leftBeforeJoin.Contains(join.CharacterId))
        {
            Refuse(peerId, JoinRefusal.BackToTown, $"character {join.CharacterId} left the party before it joined");
            return;
        }
        var check = _tokens.TryJoin(join.CharacterId, join.Token, tick);
        if (check != JoinCheck.Accepted)
        {
            Refuse(peerId, JoinRefusal.BadToken, $"character {join.CharacterId}: {check}");
            return;
        }
        var id = join.CharacterId;
        if (_players.TryGetValue(id, out var held))
        {
            Resume(peerId, held, tick);
            return;
        }
        // The newest join wins: an older connection's read for the character is dropped, so the character is loaded once.
        foreach (var (older, _) in _loading.Where(l => l.Value.Character == id).ToList())
        {
            _loading.Remove(older);
            Refuse(older, JoinRefusal.Replaced, $"character {id}: a newer join with a fresh token came in");
        }
        _loading[peerId] = (id, Run(() => _store.ReadAllAsync(id)));
    }

    // A relogin (the town routed it here with a fresh token): the player goes on with the new connection from its in-memory record,
    // and the older connection, if any, is told why and ended. A leaving player's save is out: it goes back to the town as stored.
    private void Resume(int peerId, DungeonPlayer player, long tick)
    {
        if (player.Leaving)
        {
            Refuse(peerId, JoinRefusal.BackToTown, $"character {player.CharacterId} is leaving the dungeon; its save is out");
            return;
        }
        if (player.PeerId is { } old) Kick(player, old, DisconnectReason.ReplacedByNewerJoin);
        player.PeerId = peerId;
        _byPeer[peerId] = player;
        // The relogin counts as input, so the idle return after a clear can't send the player back right after it resumed.
        player.LastInputTick = tick;
        if (player.DroppedTick is { } dropped)
        {
            player.WindowUsed += Math.Max(0, tick - dropped);
            player.DroppedTick = null;
            _linkSends.Add(new PlayerConnection(player.CharacterId, true));
            Log($"player {player.PlayerId} is back within its reconnect window ({WindowLeft(player, tick)} ticks of it left)");
        }
        Log($"peer {peerId} plays character {player.CharacterId} as player {player.PlayerId} again (resumed, nothing read)");
        _events.Add(new DungeonJoined(peerId, player, new JoinResultMessage(JoinRefusal.None, player.PlayerId, player.CharacterId, player.Record.Name),
            PlayerStateMessages.Items(player.Player), PlayerStateMessages.Skills(player.Player), Resumed: true));
    }

    /// <summary>
    /// The town asks for a fresh join token for a roster character (a join routed back here, <see cref="TokenRequest"/>): it is issued
    /// (any older open one stops working) and queued for the town. Nothing is answered for a character let go or leaving (its release
    /// answers instead), or while the dungeon isn't taking joins. False when nothing was issued.
    /// </summary>
    public bool TokenRequested(Guid characterId, long tick)
    {
        _tick = tick;
        if (!Ready || _tokens is null || _closing || _released.Contains(characterId)) return false;
        if (_players.TryGetValue(characterId, out var player) && player.Leaving) return false;
        if (_tokens.Issue(characterId, tick) is not { } token) return false;
        _linkSends.Add(new TokenIssued(characterId, token));
        Log($"a fresh join token issued for character {characterId}");
        return true;
    }

    /// <summary>
    /// The town asks the dungeon to let a player go (<see cref="DropPlayer"/>). The party's leave or removal during the run
    /// (<see cref="DropReason.PartyLeft"/>) sends a loaded player back as a Leave run. A roster character not loaded yet never is: with
    /// its token unused it is let go unloaded at once (the store holds the town's save), with its read under way once the read is back;
    /// either way its join is refused <see cref="JoinRefusal.BackToTown"/>. Its account's join with another character
    /// (<see cref="DropReason.SameAccountJoin"/>) or a Moderator's kick (<see cref="DropReason.Kicked"/>) saves and lets a loaded player
    /// go, its connection hearing why once it is saved; a roster character not loaded here is let go at once, its read dropped. False
    /// when nothing was done (not held, or already leaving).
    /// </summary>
    public bool Drop(Guid characterId, DropReason reason) => reason switch
    {
        DropReason.PartyLeft => PartyLeft(characterId),
        DropReason.SameAccountJoin or DropReason.Kicked => LetGo(characterId, reason),
        _ => false,
    };

    private bool PartyLeft(Guid characterId)
    {
        if (_players.TryGetValue(characterId, out var player)) return !player.Leaving && SendBack(player, "left the party during the run");
        if (_tokens?.OnRoster(characterId) != true || _released.Contains(characterId) || !_leftBeforeJoin.Add(characterId)) return false;
        Log($"character {characterId} left the party before it joined");
        if (!_loading.Values.Any(l => l.Character == characterId)) LetGoUnloaded(characterId, "it left the party before it joined");
        return true;
    }

    private bool LetGo(Guid characterId, DropReason reason)
    {
        if (_released.Contains(characterId) || _tokens?.OnRoster(characterId) != true) return false;
        var why = reason == DropReason.Kicked ? "kicked" : "its account joined with another character";
        if (_players.TryGetValue(characterId, out var player))
        {
            if (player.Leaving) return false;
            player.Goodbye = reason == DropReason.Kicked ? DisconnectReason.Kicked : DisconnectReason.ReplacedByNewerJoin;
            Log($"player {player.PlayerId} is dropped: {why}");
            Depart(player);
            return true;
        }
        foreach (var (loading, _) in _loading.Where(l => l.Value.Character == characterId).ToList())
        {
            _loading.Remove(loading);
            // A kick is a goodbye, not a refusal: the client turns BackToTown into a town join and would play on.
            if (reason == DropReason.Kicked)
            {
                Log($"peer {loading} is kicked while character {characterId} loads");
                _events.Add(new DungeonKick(loading, DisconnectReason.Kicked));
            }
            else Refuse(loading, JoinRefusal.Replaced, $"character {characterId}: dropped by the town ({why})");
        }
        LetGoUnloaded(characterId, $"dropped by the town ({why})");
        return true;
    }

    /// <summary>
    /// The dungeon sends the player back to the town (a test routine standing in for the run's Return): frozen, saved, then
    /// <see cref="PlayerSaved"/> and the goodbye. False unless it is in the dungeon and not leaving.
    /// </summary>
    public bool SendBack(long playerId) => Find(playerId) is { Leaving: false } player && SendBack(player, "sent back");

    /// <summary><paramref name="peerId"/>'s player used Leave run: sent back as <see cref="SendBack(long)"/>. False unless the connection plays a player here that isn't leaving.</summary>
    public bool LeaveRun(int peerId, long tick)
    {
        _tick = tick;
        return PlayerOf(peerId) is { Leaving: false } player && player.PeerId == peerId && SendBack(player, "used Leave run");
    }

    /// <summary>
    /// Sets the life the dungeon holds for <paramref name="characterId"/>'s player (a test routine, until the server decides deaths
    /// and revives). False when it isn't in the dungeon, is leaving, or the revives count doesn't fit a start pose.
    /// </summary>
    public bool SetLife(Guid characterId, DungeonLife life)
    {
        if (!life.IsInRange || !_players.TryGetValue(characterId, out var player) || player.Leaving) return false;
        player.Life = life;
        Log($"player {player.PlayerId} is held {life.State.ToString().ToLowerInvariant()}{(life.RevivesLeft is { } left ? $" with {left} revives left" : "")}");
        return true;
    }

    /// <summary>Input from <paramref name="peerId"/>'s player (a pose that changed, a request, a chat line): its idle time starts again.</summary>
    public void Input(int peerId, long tick)
    {
        if (PlayerOf(peerId) is { } player && tick > player.LastInputTick) player.LastInputTick = tick;
    }

    private bool SendBack(DungeonPlayer player, string why)
    {
        player.Goodbye = DisconnectReason.ReturnedToTown;
        Log($"player {player.PlayerId} {why}");
        Depart(player);
        return true;
    }

    /// <summary>
    /// <paramref name="peerId"/>'s connection is gone (its goodbye, or the transport ended it): a join being read is dropped (its
    /// token is used); its player is dropped and held for what is left of its reconnect window, or leaves at once when nothing is
    /// left of it, or when it was leaving or the dungeon closes.
    /// </summary>
    public void Leave(int peerId, long tick)
    {
        _tick = tick;
        _loading.Remove(peerId);
        if (!_byPeer.Remove(peerId, out var player)) return;
        player.PeerId = null;
        if (player.Leaving || _closing)
        {
            Depart(player);
            return;
        }
        player.DroppedTick = tick;
        _linkSends.Add(new PlayerConnection(player.CharacterId, false));
        var left = WindowLeft(player, tick);
        if (left <= 0)
        {
            WindowEnded(player, "nothing was left of it");
            return;
        }
        Log($"player {player.PlayerId} dropped; held for {left} more ticks of its reconnect window");
    }

    // The player leaves as a Leave run: its town hears why before the save's report.
    private void WindowEnded(DungeonPlayer player, string why)
    {
        Log($"player {player.PlayerId}'s reconnect window ended ({why}); it leaves as a Leave run");
        _linkSends.Add(new PlayerLeft(player.CharacterId, LeaveReason.WindowEnded));
        Depart(player);
    }

    /// <summary>
    /// The run ended (cleared or failed); after <see cref="EndTimeoutTicks"/> everyone still in is saved and the dungeon closes. After a
    /// clear, a connected player with no input for <see cref="IdleReturnTicks"/> (counted from the clear at the earliest) is sent back.
    /// </summary>
    public void RunEnded(long tick, RunOutcome outcome)
    {
        if (_runEndedTick is not null) return;
        _runEndedTick = tick;
        Outcome = outcome;
        if (outcome == RunOutcome.Cleared) _clearedTick = tick;
    }

    /// <summary>
    /// The dungeon closes: everyone still in is saved and let go first. Each connection then hears <see cref="DisconnectReason.ReturnedToTown"/>
    /// when <paramref name="backToTown"/> (the run's end timeout: the town takes them back), else <see cref="DisconnectReason.ServerShutdown"/>
    /// (the town stops or is gone, so joining it again at once would fail).
    /// </summary>
    public void Close(string why, bool backToTown = false)
    {
        if (_closing) return;
        _closing = true;
        Log($"closing: {why}");
        foreach (var player in _players.Values.Where(p => !p.Leaving).ToList())
        {
            player.Goodbye = backToTown ? DisconnectReason.ReturnedToTown : DisconnectReason.ServerShutdown;
            Depart(player);
        }
        foreach (var peer in _loading.Keys.ToList()) Refuse(peer, JoinRefusal.ServerStopping, "the dungeon is closing");
        _loading.Clear();
        // Roster characters never loaded are the town's: nothing of them is here.
        if (_tokens is not null && _roster is not null)
            foreach (var m in _roster.Members.Where(m => !_released.Contains(m.CharacterId) && !_players.ContainsKey(m.CharacterId))) LetGoUnloaded(m.CharacterId, "never joined before the dungeon closed");
    }

    public void Update(long tick)
    {
        _tick = tick;
        StartIds();
        AskForIds();
        foreach (var (peer, (character, read)) in _loading.Where(l => l.Value.Read.IsCompleted).ToList())
        {
            _loading.Remove(peer);
            Loaded(peer, character, read);
        }
        Saves.Update(tick);
        if (_tokens is not null && _roster is not null && Ready)
        {
            // A roster character whose token ran out unused (dropped before reaching the dungeon) is let go, so it can't hold the instance.
            foreach (var m in _roster.Members)
            {
                var id = m.CharacterId;
                if (_released.Contains(id) || _players.ContainsKey(id) || _loading.Values.Any(l => l.Character == id)) continue;
                if (_tokens.ExpiresAt(id) is null || tick >= _tokens.ExpiresAt(id)) LetGoUnloaded(id, "its join token ran out unused");
            }
        }
        EndWindows(tick);
        FailWhenAllOut(tick);
        if (_clearedTick is { } cleared)
            foreach (var player in _players.Values.Where(p => p is { Leaving: false, PeerId: not null } && tick - Math.Max(p.LastInputTick, cleared) >= IdleReturnTicks).ToList())
                SendBack(player, $"had no input for {IdleReturnTicks} ticks after the clear");
        if (_runEndedTick is { } ended && tick - ended >= EndTimeoutTicks) Close("the run's end timeout ran out", backToTown: true);
        LogPause();
        CheckDone();
    }

    // Windows that ran out end; if they were the last while the run was paused, nobody can come back to it and it fails.
    private void EndWindows(long tick)
    {
        var ending = _players.Values.Where(p => p.Dropped && WindowLeft(p, tick) <= 0).ToList();
        if (ending.Count == 0) return;
        var last = Paused && ending.Count == _players.Values.Count(p => p.Dropped);
        foreach (var player in ending) WindowEnded(player, "it ran out");
        if (!last || _runEndedTick is not null) return;
        Log("the last reconnect window ended with no roster player connected; the run fails");
        RunEnded(tick, RunOutcome.Failed);
        _linkSends.Add(new Instances.RunEnded(RunOutcome.Failed));
    }

    // Plan assumption 5: the run fails when every connected roster player is out; a dropped one, or one never joined, doesn't count.
    private void FailWhenAllOut(long tick)
    {
        if (!Ready || _closing || _runEndedTick is not null) return;
        var connected = _players.Values.Where(p => p is { Leaving: false, PeerId: not null }).ToList();
        if (connected.Count == 0 || connected.Exists(p => p.Life.State != StartLife.Out)) return;
        Log($"every connected roster player is out ({connected.Count}); the run fails");
        RunEnded(tick, RunOutcome.Failed);
        _linkSends.Add(new Instances.RunEnded(RunOutcome.Failed));
    }

    private void LogPause()
    {
        var paused = Paused;
        if (paused == _loggedPaused) return;
        _loggedPaused = paused;
        Log(paused ? "the run is paused: no roster player is connected" : "the run is no longer paused");
    }

    /// <summary>
    /// The town handed the dungeon an item id range (<see cref="IdRange"/>): the first starts its ids, a later one adds to them. Ids
    /// come only from these ranges, never from the store. False, with nothing changed, for a range the ids can't take (out of
    /// bounds, or overlapping one held).
    /// </summary>
    public bool IdsGranted(IdRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        // The town's counter only rises, so a range starting below the end of one held before is a fault (it may hold issued ids).
        if (range.First < _highestRangeEnd)
        {
            Log($"item id range {range.First} (+{range.Count}) refused: it starts below the end of a range held before ({_highestRangeEnd})");
            return false;
        }
        try
        {
            if (_session.Ids.Started) _session.Ids.AddRange(range.First, range.Count);
            else _session.StartIdsInRange(range.First, range.Count);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or InvalidOperationException)
        {
            Log($"item id range {range.First} (+{range.Count}) refused: {e.Message}");
            return false;
        }
        _lastRange = range.Count;
        _highestRangeEnd = range.First + range.Count;
        _refillAsked = false;
        Log($"item ids {range.First} to {range.First + range.Count - 1} handed over; {_session.Ids.Remaining} left");
        return true;
    }

    /// <summary>The dungeon asked the town for its next id range and is waiting for it.</summary>
    public bool RefillAsked => _refillAsked;

    private void StartIds()
    {
        if (Ready || _roster is null || _tokens is null || !_session.Ids.Started) return;
        var tokens = _roster.Members.Select(m => new JoinTokenEntry(m.CharacterId, _tokens.Issue(m.CharacterId, _tick)!)).ToList();
        _linkSends.Add(new InstanceReady(tokens));
        Ready = true;
        Log($"item ids start at {_session.Ids.Next}; ready, {tokens.Count} join token(s) issued");
    }

    // The next range is asked for while a share of the last one is left, so a refill normally lands before the ids run out.
    private void AskForIds()
    {
        if (!Ready || _closing || _session.Ids.Remaining > _limits.RefillAt(_lastRange)) return;
        if (_refillAsked && _tick - _refillAskedAt < Saves.Tuning.IdStartRetryTicks) return;
        _refillAsked = true;
        _refillAskedAt = _tick;
        _linkSends.Add(new IdRangeRequest(_session.Ids.Remaining));
        Log($"{_session.Ids.Remaining} item id(s) left; asking the town for the next range");
    }

    private void Loaded(int peer, Guid id, Task<CharacterReadOutcome> task)
    {
        if (_leftBeforeJoin.Contains(id))
        {
            Refuse(peer, JoinRefusal.BackToTown, $"character {id} left the party while its join was read");
            LetGoUnloaded(id, "it left the party before it joined");
            return;
        }
        if (!task.IsCompletedSuccessfully || task.Result.Reads is not { } reads)
        {
            var why = task.IsCompletedSuccessfully ? task.Result.Message : task.Exception?.InnerException?.Message ?? "cancelled";
            // Its token is used, so a retry here could only be refused: nothing of it is loaded, it goes back to the town as stored.
            Refuse(peer, JoinRefusal.BackToTown, $"character {id}: the read failed: {why}");
            LetGoUnloaded(id, "its read failed");
            return;
        }
        if (_players.ContainsKey(id))
        {
            Refuse(peer, JoinRefusal.CharacterUnavailable, $"character {id} is loaded already");
            return;
        }
        if (_closing || reads.Character.Id != id || reads.Character.Name is not { Length: > 0 } name || Encoding.UTF8.GetByteCount(name) > JoinResultMessage.MaxNameBytes)
        {
            Refuse(peer, JoinRefusal.BackToTown, $"character {id}: the read doesn't match the join, or the dungeon is closing");
            LetGoUnloaded(id, "it couldn't be loaded");
            return;
        }
        // A load can give each stored item a new id (a duplicate's repair); never past the ranges held.
        var stored = (reads.Items?.Inventory?.Count ?? 0) + (reads.Items?.Equipment?.Count ?? 0) + (reads.Items?.RuneBoard?.Count ?? 0);
        if (_session.Ids.Remaining < stored)
        {
            Refuse(peer, JoinRefusal.BackToTown, $"character {id}: too few item ids left to load it ({_session.Ids.Remaining} for {stored} items)");
            LetGoUnloaded(id, "too few item ids were left to load it");
            return;
        }
        var playerId = _nextPlayerId++;
        if (!Saves.TryLoad(reads, _rules, _session, playerId, out var record, out var problem))
        {
            Refuse(peer, problem.StartsWith(CharacterSaves.CantBeSavedPrefix, StringComparison.Ordinal) ? JoinRefusal.CantBeSaved : JoinRefusal.BackToTown,
                $"character {id} can't be loaded: {problem}");
            LetGoUnloaded(id, "it couldn't be loaded");
            return;
        }
        var server = new ServerPlayer(record.Items, record.Progress, record.Tree, record.Skillbar, _session.EnhancementOf(playerId));
        var player = new DungeonPlayer(record, server, peer) { LastInputTick = _tick };
        _players[id] = player;
        _byPeer[peer] = player;
        Log($"peer {peer} plays character {id} as player {playerId}");
        _events.Add(new DungeonJoined(peer, player, new JoinResultMessage(JoinRefusal.None, playerId, id, record.Name),
            PlayerStateMessages.Items(server), PlayerStateMessages.Skills(server)));
    }

    // Taken before the save, so nothing the player sends after it can change what is stored. A sent-back player keeps its
    // connection for the goodbye after the save.
    private void Depart(DungeonPlayer player)
    {
        if (player.Leaving) return;
        player.Leaving = true;
        if (player.DroppedTick is { } dropped)
        {
            player.WindowUsed += Math.Max(0, _tick - dropped);
            player.DroppedTick = null;
        }
        player.Player.Freeze(FreezeReason.Leaving);
        Saves.Release(player.CharacterId);
        _events.Add(new DungeonPlayerLeft(player));
        Log($"player {player.PlayerId} leaves the dungeon{(player.Goodbye is { } bye ? $" ({bye})" : "")}; saving character {player.CharacterId}");
    }

    private void OnReleased(StoreRelease release)
    {
        if (!_players.TryGetValue(release.CharacterId, out var player)) return;
        if (!release.Saved)
        {
            // Never reported saved: the town gets it back only once this process is gone (and reads the store's last save).
            _unsavable.Add(release.CharacterId);
            Log($"character {release.CharacterId} wasn't saved ({release.Problem}); it stays held until the dungeon exits");
            if (player.PeerId is { } p && player.Goodbye is not null) Kick(player, p, DisconnectReason.ProgressNotSaved);
            return;
        }
        _players.Remove(release.CharacterId);
        Report(release.CharacterId);
        // The goodbye goes after the report, so the town holds the character again before the client can ask to join it.
        if (player.PeerId is { } peer) Kick(player, peer, player.Goodbye ?? DisconnectReason.ReturnedToTown);
        Log($"character {release.CharacterId} saved and let go");
    }

    private void Kick(DungeonPlayer player, int peer, DisconnectReason reason)
    {
        _byPeer.Remove(peer);
        player.PeerId = null;
        _events.Add(new DungeonKick(peer, reason));
    }

    private void LetGoUnloaded(Guid id, string why)
    {
        if (_released.Contains(id) || _tokens?.OnRoster(id) != true) return;
        Log($"character {id} let go unloaded: {why}");
        Report(id);
    }

    private void Report(Guid id)
    {
        _released.Add(id);
        _linkSends.Add(new PlayerSaved(id));
        _tokens?.Remove(id);
    }

    private void CheckDone()
    {
        if (Done || _roster is null || !Ready && !_closing) return;
        if (_loading.Count > 0) return;
        if (_roster.Members.Any(m => !_released.Contains(m.CharacterId) && !_unsavable.Contains(m.CharacterId))) return;
        Done = true;
        _linkSends.Add(new ShuttingDown(ShutdownReason.RunOver));
        Log($"every roster character is let go{(_unsavable.Count > 0 ? $" ({_unsavable.Count} couldn't be saved)" : "")}; shutting down");
    }

    private void Refuse(int peer, JoinRefusal refusal, string detail)
    {
        Log($"peer {peer} join refused ({refusal}): {detail}");
        _events.Add(new DungeonJoinRefused(peer, refusal, detail));
    }

    private void Log(string line) => _log?.Invoke(line);

    // A call that throws at once still gives a task, so its fault is handled like any other.
    private static async Task<T> Run<T>(Func<Task<T>> call) => await call().ConfigureAwait(false);

    private static T[] Take<T>(List<T> list)
    {
        if (list.Count == 0) return [];
        var taken = list.ToArray();
        list.Clear();
        return taken;
    }
}
