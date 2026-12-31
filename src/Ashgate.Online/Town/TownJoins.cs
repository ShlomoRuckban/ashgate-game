using System.Text;
using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Characters;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Town;

public enum LeaseState
{
    /// <summary>A connection plays the character.</summary>
    Online,

    /// <summary>The player left; the leave save is out, and the lease ends once it settled.</summary>
    Leaving,

    /// <summary>The leave save can't go through: the character stays held, unchanged and frozen, until the server restarts.</summary>
    Held,

    /// <summary>
    /// The character leaves for a dungeon (<see cref="TownJoins.MoveOut"/>): frozen, its last town save is out, and the connection
    /// stays for the handoff. Not saved, it turns <see cref="Held"/>.
    /// </summary>
    Moving,

    /// <summary>Saved and let go to a dungeon: the connection is about to leave for it, and the lease goes with the connection.</summary>
    Moved,
}

/// <summary>
/// One character the town holds for one account: the loaded record, the one <see cref="ServerPlayer"/> requests act on (made
/// once per lease, never a second one), the connection playing it, and the account as its latest join checked it (the role
/// is the one taken at that join).
/// </summary>
public sealed class TownLease
{
    internal TownLease(JoinedAccount account, CharacterRecord record, ServerPlayer player)
    {
        Account = account;
        Record = record;
        Player = player;
    }

    public JoinedAccount Account { get; internal set; }

    public CharacterRecord Record { get; }

    public ServerPlayer Player { get; }

    public Guid CharacterId => Record.CharacterId;

    public long PlayerId => Record.PlayerId;

    /// <summary>The connection playing the character; null once it left.</summary>
    public int? PeerId { get; internal set; }

    /// <summary>When the join that attached <see cref="PeerId"/> arrived (the town's arrival order); an older join is never let in over it.</summary>
    internal long JoinArrival { get; set; }

    public LeaseState State { get; internal set; } = LeaseState.Online;
}

/// <summary>Something the town's glue acts on, taken from <see cref="TownJoins.TakeEvents"/> in order.</summary>
public abstract record TownEvent;

/// <summary>
/// A join went through: send <see cref="Result"/>, then <see cref="Items"/> and <see cref="Skills"/>, to <see cref="PeerId"/>,
/// and put the player in the town if it isn't there. <see cref="Resumed"/>: the lease was already held (a newer join for the
/// same character), so nothing was read or loaded again.
/// </summary>
public sealed record PlayerJoined(int PeerId, TownLease Lease, bool Resumed, JoinResultMessage Result, ItemStateMessage Items, SkillStateMessage Skills)
    : TownEvent;

/// <summary>
/// A join was refused: send <see cref="Result"/> to <see cref="PeerId"/>, and close it when <see cref="Close"/> (not for a
/// second join on one connection, whose first join goes on). <see cref="Detail"/> is for the log.
/// </summary>
public sealed record JoinRefused(int PeerId, JoinResultMessage Result, string Detail, bool Close = true) : TownEvent;

/// <summary>
/// The town ends <see cref="PeerId"/>'s connection: send a goodbye with <see cref="Reason"/> and close it. Its joins are
/// ignored until <see cref="TownJoins.Leave"/> says it closed.
/// </summary>
public sealed record PeerKicked(int PeerId, DisconnectReason Reason) : TownEvent;

/// <summary>
/// The player left the town (its node goes); its leave save is out, and <see cref="LeaseEnded"/> follows once it settled.
/// <see cref="ToDungeon"/>: it left for a dungeon (the lease moved or is moving), not out of the game.
/// </summary>
public sealed record PlayerDeparted(TownLease Lease, bool ToDungeon = false) : TownEvent;

/// <summary>
/// A lease given to <see cref="TownJoins.MoveOut"/> was saved and let go: the character is the dungeon's now. The connection
/// (still attached unless it already closed) gets the dungeon's address and token next.
/// </summary>
public sealed record LeaseMoved(TownLease Lease) : TownEvent;

/// <summary>
/// A lease ended: saved and let go (<see cref="Saved"/>), the character deleted meanwhile, or (with <see cref="LeaseState.Held"/>)
/// not saved and kept held until the server restarts.
/// </summary>
public sealed record LeaseEnded(TownLease Lease, bool Saved, string? Problem) : TownEvent;

/// <summary>
/// A checked join for a character a dungeon holds is answered with that dungeon's address and a fresh token instead of a join
/// result: send <see cref="Handoff"/> to <see cref="PeerId"/>, which leaves for the dungeon. Nothing was read or loaded in town.
/// </summary>
public sealed record JoinRouted(int PeerId, Guid CharacterId, DungeonHandoffMessage Handoff) : TownEvent;

/// <summary>
/// The town's joins and leases. A connection's join (<see cref="Join"/>) is checked (<see cref="IJoinCheck"/>), then the
/// character is read through the store and loaded into the town's <see cref="ItemSession"/> under a new player id (one back
/// from a dungeon gets the id it had, <see cref="ReturningPlayerId"/>) (<see cref="CharacterSaves.TryLoad"/>), and its one <see cref="ServerPlayer"/> is made from the record and the session's
/// generator. One character is online per account: a newer checked join for any of the account's characters ends the
/// older connection (told why); for the same character it takes over the held lease without reading it again, even while
/// its leave save is out, and for another one the older character leaves first, so it is never read while its save is
/// pending. A leave (<see cref="Leave"/>) freezes the player (<see cref="FreezeReason.Leaving"/>), saves it and ends the
/// lease once that save settled; a character whose save can't go through stays held, frozen, and refuses joins until the
/// server restarts, and one whose writes stop while online is removed with a notice. A join for a character a dungeon holds
/// is routed back to that dungeon (<see cref="RouteToDungeon"/>, then <see cref="TokenIssued"/>: <see cref="JoinRouted"/>), never
/// read in town; a join for another character of an account whose character a dungeon holds waits until the dungeon saved and
/// let that one go (<see cref="DropFromDungeon"/>), so one character per account is online across the town and its dungeons. A join
/// for a character whose dungeon is going away (<see cref="DungeonLettingGo"/>) waits for its release instead and reads it in town.
/// Either wait ends after <see cref="RouteWaitTicks"/> with <see cref="JoinRefusal.InDungeon"/>, or reads in town at once when the
/// dungeon let the character go meanwhile. Item ids start from the store's next id, or above the live dungeons' ranges when
/// those end higher (<see cref="IdFloor"/>), before the first join is taken; a join before that is refused (<see cref="JoinRefusal.ServerStarting"/>). Driven by <see cref="Update"/>
/// once per tick from the server's main thread; store and check calls may complete on any thread. Cost: one pass over the
/// joins being checked per tick, plus the save queue's (estimate, unmeasured).
/// </summary>
public sealed class TownJoins : IDisposable
{
    /// <summary>Extra joins a connection may send after its first and still keep the connection; the next one closes it.</summary>
    public const int MaxExtraJoins = 3;

    private readonly ICharacterStore _store;
    private readonly IJoinCheck _check;
    private readonly ItemSession _session;
    private readonly CharacterRules _rules;
    private readonly Action<string>? _log;
    private readonly Dictionary<int, Pending> _pending = [];
    private readonly Dictionary<int, TownLease> _byPeer = [];
    private readonly Dictionary<Guid, TownLease> _online = [];
    private readonly Dictionary<Guid, TownLease> _leases = [];
    // Kicked or refused-and-closed peers, until Leave says they closed.
    private readonly HashSet<int> _closing = [];
    private readonly Dictionary<int, int> _extraJoins = [];
    // Closing peers whose ignored join was logged: one line per connection, however many it sends.
    private readonly HashSet<int> _ignoredLogged = [];
    // Connections whose join was routed to a dungeon, with the tick they are closed at if they haven't left by then.
    private readonly Dictionary<int, long> _routed = [];
    private readonly List<Pending> _stepping = [];
    private readonly JoinLimits _limits;
    // Joins per address in its current window; entries whose window passed are dropped once per window.
    private readonly Dictionary<string, AddressWindow> _byAddress = new(StringComparer.Ordinal);
    private long _addressesPrunedAt;
    // Refusals at the caps are summed into one line per second, so a flood can't flood the log.
    private int _quietRefused;
    private long _quietLoggedAt;
    private List<TownEvent> _events = [];
    private Task<BackendResult<NextItemIdResponse>>? _idStart;
    private long _idRetryAt;
    private long _nextPlayerId = 1;
    private long _nextArrival;
    private long _tick;
    private bool _stopping;
    private bool _disposed;

    private sealed class Pending(int peerId, Guid characterId, CancellationTokenSource cts, Task<JoinCheckResult> check, long arrival)
    {
        public int PeerId { get; } = peerId;
        public long Arrival { get; } = arrival;
        public Guid CharacterId { get; } = characterId;
        public CancellationTokenSource Cts { get; } = cts;
        public Task<JoinCheckResult>? Check { get; set; } = check;
        public JoinedAccount? Account { get; set; }
        public Task<CharacterReadOutcome>? Read { get; set; }

        /// <summary>What the join waits for from a dungeon: its token for this character, or its release of <see cref="WaitFor"/>.</summary>
        public DungeonWait Wait { get; set; }
        public Guid WaitFor { get; set; }
        public long WaitUntil { get; set; }

        /// <summary>The account its check found: kept once taken, or peeked from a check that finished and isn't taken yet.</summary>
        public Guid? AccountId => Account?.AccountId ?? (Check is { IsCompletedSuccessfully: true } done ? done.Result.Account?.AccountId : null);
    }

    private enum DungeonWait
    {
        None,
        /// <summary>Routed: the dungeon holding the join's character was asked for a fresh token.</summary>
        Token,
        /// <summary>The dungeon holding another character of the account was asked to save and let it go.</summary>
        Release,
    }

    private sealed class AddressWindow(long start)
    {
        public long Start { get; set; } = start;
        public int Count { get; set; }
    }

    public TownJoins(ICharacterStore store, IJoinCheck check, ItemSession session, CharacterRules rules, SaveTuning? tuning = null,
        Action<string>? log = null, JoinLimits? limits = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _check = check ?? throw new ArgumentNullException(nameof(check));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _log = log;
        _limits = (limits ?? new JoinLimits()).Sanitized();
        Saves = new CharacterSaves(store, tuning, log);
        Saves.Released += OnReleased;
        Saves.Alerted += OnAlerted;
    }

    public CharacterSaves Saves { get; }

    /// <summary>The town's id authority (the PC's one): its own issuing and the ranges it hands to dungeons.</summary>
    public ItemIdAuthority Ids => _session.Ids;

    /// <summary>
    /// The lowest id the town may start at, above every range a live dungeon may still issue from (<see cref="Instances.IdRangeFile.Above"/>);
    /// set before the first <see cref="Update"/>. The start is the higher of it and the store's next id.
    /// </summary>
    public long IdFloor { get; set; } = 1;

    /// <summary>
    /// Whether a dungeon holds the character (the instance manager's holders, or a let-go character whose dungeon's store calls
    /// haven't ended yet); a join for one is refused <see cref="JoinRefusal.InDungeon"/>, routed, or waits.
    /// </summary>
    public Func<Guid, bool>? HeldByDungeon { get; set; }

    /// <summary>
    /// The player id a character coming back from a dungeon had in town (<see cref="TownDungeons"/>), so its party, which holds
    /// players by id, still knows it; null for any other character, which gets a new id.
    /// </summary>
    public Func<Guid, long?>? ReturningPlayerId { get; set; }

    /// <summary>
    /// Asks the dungeon holding a character for a fresh join token (<see cref="TownDungeons"/>); <see cref="TokenIssued"/> brings it.
    /// False when that dungeon can't take the character back now (its run not handed off, failing or closing): the join is then
    /// refused <see cref="JoinRefusal.InDungeon"/>, which the client tries again.
    /// </summary>
    public Func<Guid, bool>? RouteToDungeon { get; set; }

    /// <summary>
    /// Whether the dungeon holding a character is going away (it failed and its process is being stopped, or it announced its
    /// shutdown, or it let the character go with store calls not ended yet): a join for the character then waits for its release
    /// and reads in town, instead of being routed to it.
    /// </summary>
    public Func<Guid, bool>? DungeonLettingGo { get; set; }

    /// <summary>A character of the account (the first argument) other than the second that a dungeon holds, or null.</summary>
    public Func<Guid, Guid, Guid?>? DungeonCharacterOf { get; set; }

    /// <summary>Asks the dungeon holding a character to save and let it go: the account joined with another character.</summary>
    public Action<Guid>? DropFromDungeon { get; set; }

    /// <summary>Ticks a join waits for a dungeon's token or release before it is refused <see cref="JoinRefusal.InDungeon"/>.</summary>
    public int RouteWaitTicks { get; set; } = Instances.InstanceLimits.DefaultRouteWaitTicks;

    /// <summary>Ticks a routed connection may stay in town before it is closed (<see cref="DisconnectReason.HandoffNotFollowed"/>): its token's life.</summary>
    public int RoutedStayTicks { get; set; } = Instances.InstanceLimits.DefaultTokenExpiryTicks;

    /// <summary>Connections whose join was routed to a dungeon and that haven't left the town yet.</summary>
    public int RoutedPeers => _routed.Count;

    /// <summary>The caps on joins in force (sanitized).</summary>
    public JoinLimits Limits => _limits;

    /// <summary>Item ids are started, so joins are taken.</summary>
    public bool Ready { get; private set; }

    /// <summary>Every lease held: online, leaving and held ones.</summary>
    public IReadOnlyCollection<TownLease> Leases => _leases.Values;

    /// <summary>The lease <paramref name="peerId"/> plays, or null.</summary>
    public TownLease? LeaseOf(int peerId) => _byPeer.GetValueOrDefault(peerId);

    /// <summary>The account's online lease, or null.</summary>
    public TownLease? OnlineLeaseOf(Guid accountId) => _online.GetValueOrDefault(accountId);

    /// <summary>Joins being checked or read now.</summary>
    public int PendingJoins => _pending.Count;

    /// <summary>Whether a join for <paramref name="characterId"/> is being checked or read now.</summary>
    public bool IsJoining(Guid characterId) => _pending.Values.Any(p => p.CharacterId == characterId);

    /// <summary>Kicked or refused connections whose close <see cref="Leave"/> hasn't reported yet; 0 once every one did.</summary>
    public int ClosingPeers => _closing.Count;

    /// <summary>After <see cref="BeginShutdown"/>: every lease's save settled or can't, or the save queue's timeout passed.</summary>
    public bool ShutdownDone => _stopping && Saves.ShutdownDone;

    /// <summary>What happened since the last call, in order.</summary>
    public IReadOnlyList<TownEvent> TakeEvents()
    {
        if (_events.Count == 0) return [];
        var taken = _events;
        _events = [];
        return taken;
    }

    /// <summary>
    /// <paramref name="peerId"/> asks to join. Refused at once while ids aren't started, while stopping, or when the
    /// connection already joined or is joining (after <see cref="MaxExtraJoins"/> such refusals the next one also closes the
    /// connection); refused with <see cref="JoinRefusal.CheckUnavailable"/> while <see cref="JoinLimits.MaxPendingJoins"/>
    /// joins are being checked or read, or once <paramref name="address"/> sent <see cref="JoinLimits.JoinsPerAddress"/>
    /// joins in the current window (null: not counted); otherwise the check starts, and the answer comes from a later <see cref="Update"/>.
    /// </summary>
    public void Join(int peerId, JoinTownMessage join, long tick, string? address = null)
    {
        ArgumentNullException.ThrowIfNull(join);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _tick = tick;
        if (_closing.Contains(peerId) || _routed.ContainsKey(peerId))
        {
            // Its goodbye, refusal or dungeon is out; a join from it could take the character back from the connection that replaced it.
            if (_ignoredLogged.Add(peerId)) Log($"peer {peerId} join ignored: the connection was ended, refused or routed to a dungeon");
            return;
        }
        if (_pending.ContainsKey(peerId) || _byPeer.ContainsKey(peerId))
        {
            var extra = _extraJoins[peerId] = _extraJoins.GetValueOrDefault(peerId) + 1;
            if (extra <= MaxExtraJoins)
            {
                Add(new JoinRefused(peerId, JoinResultMessage.Refused(JoinRefusal.AlreadyJoining), "a second join on the same connection", Close: false));
                return;
            }
            // A client sends one join per connection; a joined player leaves through the close, as on any drop.
            if (_pending.TryGetValue(peerId, out var joining)) Drop(joining);
            Refuse(peerId, JoinRefusal.AlreadyJoining, $"more than {MaxExtraJoins} extra joins on the same connection");
            return;
        }
        if (_stopping)
        {
            Refuse(peerId, JoinRefusal.ServerStopping, "the server is stopping");
            return;
        }
        if (!Ready)
        {
            Refuse(peerId, JoinRefusal.ServerStarting, "item ids aren't started yet");
            return;
        }
        if (address is not null && !CountAddress(address))
        {
            RefuseQuietly(peerId, $"more than {_limits.JoinsPerAddress} joins from {address} in {_limits.JoinWindowTicks} ticks");
            return;
        }
        if (_pending.Count >= _limits.MaxPendingJoins)
        {
            RefuseQuietly(peerId, $"{_pending.Count} joins are being checked already");
            return;
        }
        var cts = new CancellationTokenSource();
        _pending[peerId] = new Pending(peerId, join.CharacterId, cts, Run(() => _check.CheckAsync(join.SessionToken, join.CharacterId, cts.Token)), _nextArrival++);
    }

    /// <summary>
    /// <paramref name="peerId"/>'s connection is gone (a goodbye, a drop, the dead-connection timeout): a join still being
    /// checked or read is dropped; a joined player leaves (frozen, saved, its lease ended once the save settled).
    /// </summary>
    public void Leave(int peerId, long tick)
    {
        _tick = tick;
        _closing.Remove(peerId);
        _routed.Remove(peerId);
        _ignoredLogged.Remove(peerId);
        _extraJoins.Remove(peerId);
        if (_pending.TryGetValue(peerId, out var pending))
        {
            Drop(pending);
            return;
        }
        if (_byPeer.TryGetValue(peerId, out var lease)) Depart(lease);
    }

    /// <summary>Takes finished checks and reads, starts the item ids, and advances the save queue.</summary>
    public void Update(long tick)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _tick = tick;
        StartIds();
        _stepping.Clear();
        _stepping.AddRange(_pending.Values);
        // In arrival order, and every check before any read: of two joins of one account checked on the same tick the newer wins.
        _stepping.Sort(static (a, b) => a.Arrival.CompareTo(b.Arrival));
        foreach (var pending in _stepping)
            if (IsCurrent(pending) && pending.Check is { IsCompleted: true } check) Checked(pending, check);
        foreach (var pending in _stepping)
            if (IsCurrent(pending) && pending.Wait != DungeonWait.None) StepWait(pending);
        // A read that answered at once finishes the join in the same tick.
        foreach (var pending in _stepping)
            if (IsCurrent(pending) && pending.Read is { IsCompleted: true } read) Loaded(pending, read);
        _stepping.Clear();
        foreach (var peer in _routed.Where(r => tick >= r.Value).Select(r => r.Key).ToList())
        {
            _routed.Remove(peer);
            Log($"peer {peer} stayed in town {RoutedStayTicks} ticks after its join was routed to a dungeon; closing it");
            Kick(peer, DisconnectReason.HandoffNotFollowed);
        }
        Saves.Update(tick);
        if (_quietRefused > 0 && tick - _quietLoggedAt >= Sessions.OnlineLimits.TicksPerSecond)
        {
            Log($"{_quietRefused} joins refused (CheckUnavailable) at the join caps in the last second or more");
            _quietRefused = 0;
            _quietLoggedAt = tick;
        }
        if (tick - _addressesPrunedAt >= _limits.JoinWindowTicks)
        {
            _addressesPrunedAt = tick;
            foreach (var key in _byAddress.Where(e => tick - e.Value.Start >= _limits.JoinWindowTicks).Select(e => e.Key).ToList()) _byAddress.Remove(key);
        }
    }

    // False once the address used up its joins for the window.
    private bool CountAddress(string address)
    {
        if (!_byAddress.TryGetValue(address, out var window) || _tick - window.Start >= _limits.JoinWindowTicks)
            _byAddress[address] = window = new AddressWindow(_tick);
        window.Count++;
        return window.Count <= _limits.JoinsPerAddress;
    }

    // Closes like any refusal; the log gets a count once a second instead of a line each.
    private void RefuseQuietly(int peerId, string detail)
    {
        if (_quietRefused++ == 0 && _tick - _quietLoggedAt >= Sessions.OnlineLimits.TicksPerSecond)
        {
            _quietLoggedAt = _tick;
            Log($"peer {peerId} join refused (CheckUnavailable): {detail}; more such refusals are counted once a second");
            _quietRefused = 0;
        }
        _closing.Add(peerId);
        Add(new JoinRefused(peerId, JoinResultMessage.Refused(JoinRefusal.CheckUnavailable), detail));
    }

    /// <summary>
    /// The character leaves for a dungeon (the start's saves settled and its instance is ready): its player is frozen
    /// (<see cref="FreezeReason.Leaving"/>), its last town save goes out and it is let go once that settled (#258's order);
    /// <see cref="LeaseMoved"/> follows, or a not-saved <see cref="LeaseEnded"/> (the lease then stays <see cref="LeaseState.Held"/>,
    /// frozen, and its connection is told and closed). The connection stays attached until it leaves. False unless the lease is online with a connection.
    /// </summary>
    public bool MoveOut(Guid characterId)
    {
        if (!_leases.TryGetValue(characterId, out var lease) || lease is not { State: LeaseState.Online, PeerId: not null }) return false;
        lease.State = LeaseState.Moving;
        lease.Player.Freeze(FreezeReason.Leaving);
        Saves.Release(characterId);
        return true;
    }

    /// <summary>
    /// Ends an online lease's connection with <paramref name="reason"/> (a Moderator's kick): <see cref="PeerKicked"/>, then the
    /// player leaves as on any drop (frozen, saved, let go). False unless the lease is online with a connection.
    /// </summary>
    public bool KickOnline(Guid characterId, DisconnectReason reason)
    {
        if (!_leases.TryGetValue(characterId, out var lease) || lease is not { State: LeaseState.Online, PeerId: { } peer }) return false;
        Kick(peer, reason);
        Depart(lease);
        return true;
    }

    /// <summary>The server stops: joins being checked are refused, every lease's player is frozen and saved (<see cref="ShutdownDone"/> says when it settled).</summary>
    public void BeginShutdown(long tick)
    {
        if (_stopping) return;
        _stopping = true;
        _tick = tick;
        foreach (var pending in _pending.Values.ToList())
        {
            Drop(pending);
            Refuse(pending.PeerId, JoinRefusal.ServerStopping, "the server is stopping");
        }
        foreach (var lease in _leases.Values.Where(l => l.State == LeaseState.Online).ToList())
        {
            if (lease.PeerId is { } peer)
            {
                _byPeer.Remove(peer);
                Kick(peer, DisconnectReason.ServerShutdown);
            }
            lease.PeerId = null;
            _online.Remove(lease.Account.AccountId);
            lease.State = LeaseState.Leaving;
            lease.Player.Freeze(FreezeReason.Leaving);
            Add(new PlayerDeparted(lease));
        }
        Saves.BeginShutdown(tick);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var pending in _pending.Values.ToList()) Drop(pending);
    }

    private void StartIds()
    {
        if (Ready) return;
        if (_idStart is null)
        {
            if (_tick < _idRetryAt) return;
            _idStart = Run(() => _store.GetNextItemIdAsync());
        }
        if (!_idStart.IsCompleted) return;
        var task = _idStart;
        _idStart = null;
        var result = task.IsCompletedSuccessfully ? task.Result : null;
        if (result is { IsOk: true, Value.NextId: >= 1 and <= ItemIdAuthority.MaxNext } ok)
        {
            var start = Math.Max(ok.Value!.NextId, Math.Clamp(IdFloor, 1, ItemIdAuthority.MaxNext));
            _session.StartIds(start);
            Ready = true;
            Log($"item ids start at {start} (the store's next id {ok.Value.NextId}, above the live dungeon ranges from {IdFloor}); joins are taken");
            return;
        }
        var retry = Saves.Tuning.IdStartRetryTicks;
        _idRetryAt = _tick + retry;
        var why = result is null ? Fault(task) : result.IsOk ? $"next id {result.Value?.NextId} is out of range" : result.ToString();
        Log($"the item id start couldn't be read ({why}); trying again in {retry} ticks, joins are refused until then");
    }

    private void Checked(Pending pending, Task<JoinCheckResult> task)
    {
        pending.Check = null;
        if (!task.IsCompletedSuccessfully)
        {
            Drop(pending);
            Refuse(pending.PeerId, JoinRefusal.CheckUnavailable, $"the join check failed: {Fault(task)}");
            return;
        }
        var check = task.Result;
        if (check.Account is not { } account)
        {
            Drop(pending);
            Refuse(pending.PeerId, check.Refusal == JoinRefusal.None ? JoinRefusal.CheckUnavailable : check.Refusal, check.Detail ?? "the join check refused it");
            return;
        }
        // The newest join sent wins, not the newest checked: an older one whose check finished on the same tick as a newer one's,
        // or after a newer one went online, is refused without ever being attached.
        if ((_online.TryGetValue(account.AccountId, out var newerOnline) && newerOnline.JoinArrival > pending.Arrival)
            || _pending.Values.Any(p => p != pending && p.Arrival > pending.Arrival && p.AccountId == account.AccountId))
        {
            Drop(pending);
            Refuse(pending.PeerId, JoinRefusal.Replaced, $"a newer join for account {account.AccountId} came in first");
            return;
        }
        pending.Account = account;

        // Refused before anything is replaced, so a join for a held character can't take the account's online one away.
        _leases.TryGetValue(pending.CharacterId, out var held);
        // A moved lease's connection hasn't left yet (or lost its handoff): the dungeon holds the character either way.
        var routed = held is { State: LeaseState.Moved } || (held is null && HeldByDungeon?.Invoke(pending.CharacterId) == true);
        // A dungeon going away gives the character back without a token: the join waits for that and reads in town.
        var lettingGo = routed && held is null && DungeonLettingGo?.Invoke(pending.CharacterId) == true;
        if (held is { State: LeaseState.Moving } || (routed && !lettingGo && RouteToDungeon?.Invoke(pending.CharacterId) != true))
        {
            Drop(pending);
            Refuse(pending.PeerId, JoinRefusal.InDungeon, $"character {pending.CharacterId} is held by a dungeon that can't take it back now");
            return;
        }
        if (!routed && (held is { State: LeaseState.Held } || (held is { State: LeaseState.Leaving } && !Saves.CanKeepHeld(held.CharacterId))))
        {
            Drop(pending);
            Refuse(pending.PeerId, JoinRefusal.HeldUntilRestart, $"character {held!.CharacterId} wasn't saved or its writes stopped; it stays held until the server restarts");
            return;
        }
        var inDungeon = routed ? null : DungeonCharacterOf?.Invoke(account.AccountId, pending.CharacterId);

        // This is the account's newest join sent (checked above): an older one still being checked or read for it is refused.
        foreach (var other in _pending.Values.Where(p => p != pending && p.Account?.AccountId == account.AccountId).ToList())
        {
            Drop(other);
            Refuse(other.PeerId, JoinRefusal.Replaced, $"a newer join for account {account.AccountId} came in");
        }
        if (_online.TryGetValue(account.AccountId, out var current))
        {
            if (current.PeerId is { } old)
            {
                Kick(old, DisconnectReason.ReplacedByNewerJoin);
                Log($"peer {old} replaced by peer {pending.PeerId}: account {account.AccountId} joined again");
            }
            // Depart takes the old connection off itself: a moving or moved lease departs only while it still has one.
            if (current.CharacterId != pending.CharacterId || routed) Depart(current);
            else if (current.PeerId is { } same)
            {
                _byPeer.Remove(same);
                current.PeerId = null;
            }
        }

        if (lettingGo)
        {
            Wait(pending, DungeonWait.Release, pending.CharacterId);
            Log($"peer {pending.PeerId}: character {pending.CharacterId} is held by a dungeon that is going away; waiting for it to let go before reading it in town");
            return;
        }
        if (routed)
        {
            Wait(pending, DungeonWait.Token, pending.CharacterId);
            Log($"peer {pending.PeerId}: character {pending.CharacterId} is held by a dungeon; asked it for a fresh token");
            return;
        }
        if (inDungeon is { } dungeonHeld)
        {
            Wait(pending, DungeonWait.Release, dungeonHeld);
            Log($"peer {pending.PeerId}: account {account.AccountId}'s character {dungeonHeld} is in a dungeon; asked it to save and let go before reading {pending.CharacterId}");
            DropFromDungeon?.Invoke(dungeonHeld);
            return;
        }
        if (held is not null)
        {
            Drop(pending);
            Resume(pending.PeerId, account, held, pending.Arrival);
            return;
        }
        var id = pending.CharacterId;
        pending.Read = Run(() => _store.ReadAllAsync(id, ct: pending.Cts.Token));
    }

    /// <summary>
    /// The dungeon holding <paramref name="characterId"/> issued the fresh token a routed join waits for: that join is answered with
    /// <paramref name="handoff"/> (<see cref="JoinRouted"/>) and its connection may stay in town for <see cref="RoutedStayTicks"/> to
    /// leave for the dungeon. False when no join waits for one (it left, was replaced, or read in town once the dungeon let go).
    /// </summary>
    public bool TokenIssued(Guid characterId, DungeonHandoffMessage handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        if (_pending.Values.FirstOrDefault(p => p.Wait == DungeonWait.Token && p.CharacterId == characterId) is not { } pending) return false;
        Drop(pending);
        _routed[pending.PeerId] = _tick + RoutedStayTicks;
        Log($"peer {pending.PeerId} is routed back to the dungeon holding character {characterId}");
        Add(new JoinRouted(pending.PeerId, characterId, handoff));
        return true;
    }

    private void Wait(Pending pending, DungeonWait wait, Guid characterId)
    {
        pending.Wait = wait;
        pending.WaitFor = characterId;
        pending.WaitUntil = _tick + RouteWaitTicks;
    }

    // A join waiting on a dungeon: read in town once the dungeon let the character go, refused once the wait ran out.
    private void StepWait(Pending pending)
    {
        if (HeldByDungeon?.Invoke(pending.WaitFor) != true)
        {
            Log($"peer {pending.PeerId}: the dungeon let character {pending.WaitFor} go; reading character {pending.CharacterId} in town");
            pending.Wait = DungeonWait.None;
            var id = pending.CharacterId;
            pending.Read = Run(() => _store.ReadAllAsync(id, ct: pending.Cts.Token));
            return;
        }
        if (_tick < pending.WaitUntil) return;
        Drop(pending);
        Refuse(pending.PeerId, JoinRefusal.InDungeon, pending.Wait == DungeonWait.Token
            ? $"the dungeon holding character {pending.WaitFor} sent no token within {RouteWaitTicks} ticks"
            : $"the dungeon holding character {pending.WaitFor} didn't let it go within {RouteWaitTicks} ticks");
    }

    // The held lease goes on with the new connection: no read, no second ServerPlayer.
    private void Resume(int peerId, JoinedAccount account, TownLease lease, long arrival)
    {
        if (lease.State == LeaseState.Held)
        {
            Refuse(peerId, JoinRefusal.HeldUntilRestart, $"character {lease.CharacterId} wasn't saved and stays held until the server restarts");
            return;
        }
        if (lease.State == LeaseState.Leaving)
        {
            if (!Saves.KeepHeld(lease.CharacterId))
            {
                Refuse(peerId, JoinRefusal.HeldUntilRestart, $"character {lease.CharacterId}'s writes stopped; it stays held until the server restarts");
                return;
            }
            lease.Player.Thaw(FreezeReason.Leaving);
            lease.State = LeaseState.Online;
        }
        Attach(peerId, account, lease, arrival);
        Add(Joined(peerId, lease, resumed: true));
    }

    private void Loaded(Pending pending, Task<CharacterReadOutcome> task)
    {
        Drop(pending);
        var id = pending.CharacterId;
        if (!task.IsCompletedSuccessfully)
        {
            Refuse(pending.PeerId, JoinRefusal.CharacterUnavailable, $"character {id}: the read failed: {Fault(task)}");
            return;
        }
        var read = task.Result;
        if (read.Reads is not { } reads)
        {
            Refuse(pending.PeerId, read.Failure == BackendFailure.NotFound ? JoinRefusal.CharacterGone : JoinRefusal.CharacterUnavailable,
                read.Message ?? $"character {id}: the read failed");
            return;
        }
        if (reads.Character.Id != id || _leases.ContainsKey(id))
        {
            Refuse(pending.PeerId, JoinRefusal.CharacterUnavailable, $"character {id}: the read doesn't match the join, or it is held already");
            return;
        }
        // The join answer carries the name; one it can't encode would leave the player online with no answer sent.
        if (reads.Character.Name is not { Length: > 0 } stored || Encoding.UTF8.GetByteCount(stored) > JoinResultMessage.MaxNameBytes)
        {
            Refuse(pending.PeerId, JoinRefusal.CharacterUnavailable, $"character {id}: its name is empty or longer than {JoinResultMessage.MaxNameBytes} bytes");
            return;
        }
        var playerId = ReturningPlayerId?.Invoke(id) is { } back && back > 0 && back < _nextPlayerId && !_leases.Values.Any(l => l.PlayerId == back)
            ? back
            : _nextPlayerId++;
        if (!Saves.TryLoad(reads, _rules, _session, playerId, out var record, out var problem))
        {
            var unsavable = problem.StartsWith(CharacterSaves.CantBeSavedPrefix, StringComparison.Ordinal);
            Refuse(pending.PeerId, unsavable ? JoinRefusal.CantBeSaved : JoinRefusal.CharacterUnavailable,
                $"character {id} can't be loaded: {problem}{(unsavable ? " (the backend refuses this data; fix it before the character can play)" : "")}");
            return;
        }
        var player = new ServerPlayer(record.Items, record.Progress, record.Tree, record.Skillbar, _session.EnhancementOf(playerId));
        var lease = new TownLease(pending.Account!, record, player);
        _leases[id] = lease;
        Attach(pending.PeerId, pending.Account!, lease, pending.Arrival);
        Add(Joined(pending.PeerId, lease, resumed: false));
    }

    private void Attach(int peerId, JoinedAccount account, TownLease lease, long arrival)
    {
        lease.Account = account;
        lease.PeerId = peerId;
        lease.JoinArrival = arrival;
        _byPeer[peerId] = lease;
        _online[account.AccountId] = lease;
        Log($"peer {peerId} plays character {lease.CharacterId} as player {lease.PlayerId} (account {account.AccountId}, {account.Role})");
    }

    private static PlayerJoined Joined(int peerId, TownLease lease, bool resumed) => new(peerId, lease, resumed,
        new JoinResultMessage(JoinRefusal.None, lease.PlayerId, lease.CharacterId, lease.Record.Name),
        PlayerStateMessages.Items(lease.Player), PlayerStateMessages.Skills(lease.Player));

    // Taken before the save, so a request handled after it can't change what is stored.
    private void Depart(TownLease lease)
    {
        var hadPeer = lease.PeerId is not null;
        if (lease.PeerId is { } peer) _byPeer.Remove(peer);
        lease.PeerId = null;
        if (_online.TryGetValue(lease.Account.AccountId, out var online) && ReferenceEquals(online, lease)) _online.Remove(lease.Account.AccountId);
        // A moved lease ends with its connection; a moving one ends when its release settles (OnReleased).
        if (lease.State is LeaseState.Moving or LeaseState.Moved && hadPeer)
        {
            if (lease.State == LeaseState.Moved) _leases.Remove(lease.CharacterId);
            Add(new PlayerDeparted(lease, ToDungeon: true));
            return;
        }
        if (lease.State != LeaseState.Online) return;
        lease.State = LeaseState.Leaving;
        lease.Player.Freeze(FreezeReason.Leaving);
        Saves.Release(lease.CharacterId);
        Add(new PlayerDeparted(lease));
    }

    private void OnReleased(CharacterRelease release)
    {
        if (!_leases.TryGetValue(release.CharacterId, out var lease)) return;
        if (lease.State == LeaseState.Moving && release.Saved)
        {
            // Its connection may have closed meanwhile; then nothing waits for the handoff and the lease ends here.
            if (lease.PeerId is null) _leases.Remove(release.CharacterId);
            else lease.State = LeaseState.Moved;
            Add(new LeaseMoved(lease));
            return;
        }
        if (lease.State == LeaseState.Moving && lease.PeerId is { } stuck)
        {
            // Its handoff won't come (deleted meanwhile, or not saved and held): the connection is told and closed instead of
            // waiting frozen in town, and the player leaves the town as on any leave.
            _byPeer.Remove(stuck);
            lease.PeerId = null;
            if (_online.TryGetValue(lease.Account.AccountId, out var on) && ReferenceEquals(on, lease)) _online.Remove(lease.Account.AccountId);
            Kick(stuck, Saves.IsHeld(release.CharacterId) ? DisconnectReason.ProgressNotSaved : DisconnectReason.CharacterGone);
            Add(new PlayerDeparted(lease));
        }
        if (release.Saved || !Saves.IsHeld(release.CharacterId))
        {
            _leases.Remove(release.CharacterId);
            Add(new LeaseEnded(lease, release.Saved, release.Problem));
            return;
        }
        // Not saved and still held: the frozen player stays, so a rejoin can't load a second copy over it.
        lease.State = LeaseState.Held;
        Log($"character {lease.CharacterId} (player {lease.PlayerId}) wasn't saved ({release.Problem}); held, frozen, until the server restarts");
        Add(new LeaseEnded(lease, false, release.Problem));
    }

    private void OnAlerted(SaveAlert alert)
    {
        // Writing stopped, so nothing more the player does would be stored: deleted (the release lets it go), or refused or
        // written by someone else (the release keeps it held until restart).
        var reason = alert.Kind switch
        {
            SaveAlertKind.NotFound => DisconnectReason.CharacterGone,
            SaveAlertKind.Refused or SaveAlertKind.UnexplainedConflict => DisconnectReason.ProgressNotSaved,
            // Not "right now": the backend refuses this data on every try, also after the server restarts.
            SaveAlertKind.Rejected => DisconnectReason.SaveRefused,
            _ => DisconnectReason.Unknown,
        };
        if (reason == DisconnectReason.Unknown || !_leases.TryGetValue(alert.CharacterId, out var lease) || lease.State != LeaseState.Online) return;
        if (lease.PeerId is { } peer) Kick(peer, reason);
        Depart(lease);
    }

    private void Kick(int peerId, DisconnectReason reason)
    {
        _closing.Add(peerId);
        Add(new PeerKicked(peerId, reason));
    }

    private bool IsCurrent(Pending pending) => _pending.TryGetValue(pending.PeerId, out var current) && ReferenceEquals(current, pending);

    // A late answer is never looked at. The source is disposed once the call it serves ended, since that call may still register on its token.
    private void Drop(Pending pending)
    {
        _pending.Remove(pending.PeerId);
        pending.Cts.Cancel();
        var call = (Task?)pending.Read ?? pending.Check;
        if (call is null || call.IsCompleted) pending.Cts.Dispose();
        else call.ContinueWith(static (_, cts) => ((CancellationTokenSource)cts!).Dispose(), pending.Cts, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // Closes the connection, so it is closing like a kicked one: a join sent before the close would otherwise be taken.
    private void Refuse(int peerId, JoinRefusal refusal, string detail)
    {
        _closing.Add(peerId);
        Log($"peer {peerId} join refused ({refusal}): {detail}");
        Add(new JoinRefused(peerId, JoinResultMessage.Refused(refusal), detail));
    }

    private void Add(TownEvent e) => _events.Add(e);

    private void Log(string line) => _log?.Invoke(line);

    // A call that throws at once still gives a task, so its fault is handled like any other.
    private static async Task<T> Run<T>(Func<Task<T>> call) => await call().ConfigureAwait(false);

    private static string Fault(Task task) =>
        task.IsCanceled ? "cancelled" : task.Exception?.InnerException is { } e ? $"{e.GetType().Name}: {e.Message}" : "unknown fault";
}
