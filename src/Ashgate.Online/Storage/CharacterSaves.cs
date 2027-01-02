using System.Diagnostics.CodeAnalysis;
using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Online.Characters;

namespace Ashgate.Online.Storage;

/// <summary>
/// The characters a server holds and their save queues, over one <see cref="ICharacterStore"/>. A character is loaded
/// once (<see cref="TryLoad"/> refuses one already held), saved with <see cref="Save"/>, and let go with
/// <see cref="Release"/> once its last write settled. Per character, at most one write is in flight across progress, skill
/// and item writes; <see cref="Save"/> takes the record's state at the call, and a change made while a write is out waits
/// for the next write (saves waiting together are merged, since every write carries absolute values). A save writes only
/// the parts that differ from what is stored, the progress write first, except that a level below 10 with a stored branch
/// clears the branch with the skill write first (the backend checks a branch against the stored level). A write with no
/// clear outcome (<see cref="BackendFailure.Unreachable"/>, <see cref="BackendFailure.UnexpectedStatus"/>, a cancelled call)
/// is resent unchanged after a growing delay (<see cref="SaveTuning"/>), and so is one met by a refused server key (401,
/// 403), with one log alert for the process the first time; a 409 on a resend, or an answer lost after a 2xx,
/// is settled by a fresh read of all three parts: it landed when the read holds what was sent and the other parts are as
/// stored. Any other 409, a fresh read that doesn't match, a <see cref="BackendFailure.NotFound"/> and every other failure
/// stop writing that character for good with an <see cref="Alerted"/> alert; its record stays in memory as it is, and the
/// queue never redoes a write from a read. Driven by <see cref="Update"/> once per tick; not thread-safe (call it from the
/// server's main thread; store calls may complete on any thread). Cost: one pass over the held characters per tick, and a
/// save copies the record's write shapes once (estimate, unmeasured).
/// </summary>
public sealed class CharacterSaves
{
    private readonly ICharacterStore _store;
    private readonly SaveTuning _tuning;
    private readonly Action<string>? _log;
    private readonly Dictionary<Guid, Queue> _queues = [];
    private readonly List<Queue> _stepping = [];
    // Trades begun here that aren't finished yet; one whose side stopped stays (that side stays held too).
    private readonly List<TradeBarrier> _barriers = [];
    private long _now;
    private long? _shutdownDeadline;
    private bool _keyRefusedLogged;

    public CharacterSaves(ICharacterStore store, SaveTuning? tuning = null, Action<string>? log = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _tuning = (tuning ?? new SaveTuning()).Sanitized();
        _log = log;
    }

    /// <summary>An alert about a character's saves; also written to the log.</summary>
    public event Action<SaveAlert>? Alerted;

    /// <summary>A character given to <see cref="Release"/> was let go (saved) or can't be (not saved, still held).</summary>
    public event Action<CharacterRelease>? Released;

    public SaveTuning Tuning => _tuning;

    /// <summary>
    /// What a player's item writes carry besides its live items, applied to each save's items (not a trade's given first phase)
    /// when the save is taken: a dungeon's thrown items a taker's write may not hold yet (<see cref="Loot.ThrownItems.AddHeld"/>). Null: none.
    /// </summary>
    public Func<long, StoredItems, StoredItems>? AddToItemWrites { get; set; }

    /// <summary>The characters held, released ones excluded.</summary>
    public IReadOnlyCollection<Guid> Held => [.. _queues.Keys];

    public bool IsHeld(Guid id) => _queues.ContainsKey(id);

    /// <summary>How a <see cref="TryLoad"/> problem starts when the record loads but the backend would refuse to store it.</summary>
    public const string CantBeSavedPrefix = "it can't be saved: ";

    // The backend's own 400 checks (they don't look at the version) on the writes the record's first save would send.
    private static string? Unsavable(CharacterRecord record) =>
        BackendLimits.SkillErrors(record.SkillWrite(1)) is { } skills ? $"its skill write: {skills}"
        : BackendLimits.ItemErrors(record.ItemWrite(1)) is { } items ? $"its item write: {items}"
        : null;

    /// <summary>The character's record, or null when it isn't held.</summary>
    public CharacterRecord? RecordOf(Guid id) => _queues.TryGetValue(id, out var q) ? q.Record : null;

    /// <summary>Nothing of the character is waiting or in flight (false when it isn't held or stopped writing).</summary>
    public bool IsSettled(Guid id) => _queues.TryGetValue(id, out var q) && q.IsIdle && q.Stop is null;

    /// <summary>
    /// The character's later writes wait for good behind a trade whose other side stopped (<see cref="SaveAlertKind.TradeBlocked"/>):
    /// an item it gave away now would exist twice after a restart, so nothing may leave it (M8.7b review). False when it isn't held.
    /// </summary>
    public bool IsTradeBlocked(Guid id) => _queues.TryGetValue(id, out var q) && q.TradeBlocked;

    /// <summary>
    /// An item may leave the character now (a throw): it is held, its writes haven't stopped and aren't trade-blocked.
    /// Otherwise its stored record would still hold what it gave away, so the item would exist twice after the run or a restart.
    /// </summary>
    public bool CanGiveAway(Guid id) => _queues.TryGetValue(id, out var q) && q.Stop is null && !q.TradeBlocked;

    /// <summary>Why the character's writes stopped, or null while they run (or it isn't held).</summary>
    public string? StopReason(Guid id) => _queues.TryGetValue(id, out var q) ? q.Stop : null;

    /// <summary>After <see cref="BeginShutdown"/>: every held character was released, stopped writing or waits for good behind a blocked trade, or the timeout passed.</summary>
    public bool ShutdownDone { get; private set; }

    /// <summary>
    /// Loads <paramref name="reads"/> for <paramref name="playerId"/> through <see cref="CharacterRecord.TryLoad"/> and
    /// starts its queue, which first writes whatever the load changed (a new id, a seeded generator, a clamped level).
    /// Refused, with nothing loaded, when the character or the player id is already held here (a second copy would make
    /// its items legal duplicates), once <see cref="BeginShutdown"/> was called, when the record's load refuses it, or when
    /// the loaded record's skill or item write is one the backend refuses (<paramref name="problem"/> then starts with
    /// <see cref="CantBeSavedPrefix"/>).
    /// </summary>
    public bool TryLoad(CharacterReads reads, CharacterRules rules, ItemSession session, long playerId,
        [NotNullWhen(true)] out CharacterRecord? record, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(reads);
        record = null;
        if (_shutdownDeadline is not null)
        {
            problem = "the server is shutting down";
            return false;
        }
        if (reads.Character is null)
        {
            problem = "the character read is missing";
            return false;
        }
        var id = reads.Character.Id;
        if (_queues.TryGetValue(id, out var held))
        {
            problem = $"character {id} is already loaded here (player {held.PlayerId})";
            return false;
        }
        if (_queues.Values.FirstOrDefault(q => q.PlayerId == playerId) is { } other)
        {
            problem = $"player {playerId} already holds character {other.Id}";
            return false;
        }
        if (!CharacterRecord.TryLoad(reads, rules, session, playerId, _log, out record, out problem)) return false;
        // A record the backend would refuse to store (kept rows past its limits) is never played: no save of it could go through.
        if (Unsavable(record) is { } why)
        {
            session.Remove(playerId);
            record = null;
            problem = $"{CantBeSavedPrefix}{why}";
            return false;
        }
        var queue = new Queue(this, record, session, reads);
        _queues.Add(id, queue);
        queue.Enqueue(null);
        return true;
    }

    /// <summary>Takes the character's state now for its next write. False when it isn't held or stopped writing.</summary>
    public bool Save(Guid id)
    {
        if (!_queues.TryGetValue(id, out var q) || q.Stop is not null) return false;
        q.Enqueue(null);
        return true;
    }

    /// <summary>
    /// Starts a two-phase trade save between <paramref name="a"/> and <paramref name="b"/>: both characters' state now is
    /// their first-phase write, and every later save of either waits until both first-phase writes settled. Null when a side
    /// isn't held, stopped writing, or waits for good behind an earlier trade whose other side stopped (refuse the trade).
    /// </summary>
    /// <exception cref="ArgumentException">Both sides are the same character.</exception>
    public TradeBarrier? BeginTrade(Guid a, Guid b) => BeginTrade(a, b, null, null);

    /// <summary>
    /// <see cref="BeginTrade(Guid, Guid)"/>, with each side's first-phase items given (<paramref name="itemsA"/>,
    /// <paramref name="itemsB"/>; null: the record's items now) instead of taken from the record, so the first phase can be
    /// laid out before the swap. With <paramref name="first"/>, the other side's later writes also wait for a later write of
    /// <paramref name="first"/> (<see cref="TradeBarrier.First"/>).
    /// </summary>
    /// <exception cref="ArgumentException">Both sides are the same character, or <paramref name="first"/> is neither.</exception>
    public TradeBarrier? BeginTrade(Guid a, Guid b, StoredItems? itemsA, StoredItems? itemsB, Guid? first = null)
    {
        if (a == b) throw new ArgumentException("a trade needs two characters", nameof(b));
        var barrier = new TradeBarrier(a, b, first);
        if (!CanBeginTrade(a, b)) return null;
        _queues[a].Enqueue(barrier, itemsA);
        _queues[b].Enqueue(barrier, itemsB);
        _barriers.Add(barrier);
        return barrier;
    }

    /// <summary>
    /// The character is a side of a trade begun here that isn't <see cref="TradeBarrier.Finished"/> (a side's write after its
    /// first phase hasn't settled yet, or never will), so a stored record may still hold what its side gave.
    /// </summary>
    public bool InOpenTrade(Guid id)
    {
        _barriers.RemoveAll(b => b.Finished);
        foreach (var barrier in _barriers)
            if (barrier.A == id || barrier.B == id) return true;
        return false;
    }

    /// <summary>Whether <see cref="BeginTrade(Guid, Guid)"/> would start a trade between <paramref name="a"/> and <paramref name="b"/> now.</summary>
    public bool CanBeginTrade(Guid a, Guid b) =>
        a != b && _queues.TryGetValue(a, out var qa) && _queues.TryGetValue(b, out var qb) && qa.Stop is null && qb.Stop is null
        && !qa.TradeBlocked && !qb.TradeBlocked;

    /// <summary>
    /// The character leaves: its state now is saved, and once its last write settled it is let go (its items leave the
    /// session) and <see cref="Released"/> says so. A character whose writes stopped is reported not saved and stays held.
    /// False when it isn't held.
    /// </summary>
    public bool Release(Guid id)
    {
        if (!_queues.TryGetValue(id, out var q)) return false;
        if (q.Stop is null) q.Enqueue(null);
        q.Leaving = true;
        return true;
    }

    /// <summary>
    /// Calls off <see cref="Release"/> for a character that is still held and writing (the player came back before its last
    /// write settled): it stays held, and the save already taken goes out as any save does. False when it isn't held, stopped
    /// writing, or the server is shutting down.
    /// </summary>
    public bool KeepHeld(Guid id)
    {
        if (!CanKeepHeld(id)) return false;
        _queues[id].Leaving = false;
        return true;
    }

    /// <summary>Whether <see cref="KeepHeld"/> would succeed now, changing nothing.</summary>
    public bool CanKeepHeld(Guid id) => _shutdownDeadline is null && _queues.TryGetValue(id, out var q) && q.Stop is null;

    /// <summary>The server stops: every held character is released, and <see cref="ShutdownDone"/> turns true once each settled, stopped writing or waits for good behind a blocked trade, or after the timeout.</summary>
    public void BeginShutdown(long tick)
    {
        if (_shutdownDeadline is not null) return;
        _now = tick;
        _shutdownDeadline = tick + _tuning.ShutdownTimeoutTicks;
        foreach (var id in _queues.Keys.ToList()) Release(id);
        CheckShutdown();
    }

    /// <summary>Advances every queue to <paramref name="tick"/>: takes finished store calls, starts the next write or resend.</summary>
    public void Update(long tick)
    {
        _now = tick;
        // A step can let its character go (removing it), so the pass runs over a copy kept from tick to tick.
        _stepping.Clear();
        _stepping.AddRange(_queues.Values);
        foreach (var queue in _stepping) queue.Step();
        _stepping.Clear();
        CheckShutdown();
    }

    private void CheckShutdown()
    {
        if (_shutdownDeadline is not { } deadline || ShutdownDone) return;
        if (_queues.Values.Any(q => q.Stop is null && !q.WaitsForGood) && _now < deadline) return;
        ShutdownDone = true;
        foreach (var q in _queues.Values)
            q.Alert(SaveAlertKind.UnsettledAtShutdown, q.Stop is { } stop ? $"not saved at shutdown: writing stopped ({stop})" : $"not saved at shutdown: {q.Describe()}");
    }

    private void Log(string line) => _log?.Invoke(line);

    private void KeyRefused(string detail)
    {
        if (_keyRefusedLogged) return;
        _keyRefusedLogged = true;
        Log($"ALERT the backend refused this server's key ({detail}); character writes are resent until it is accepted");
    }

    private enum Part
    {
        Progress,
        Skills,
        Items,
    }

    private sealed record Snapshot(ProgressRequest Progress, SkillStateRequest Skills, ItemStateRequest Items);

    private sealed class Pending(Snapshot snapshot, TradeBarrier? phase1Of, TradeBarrier[] blockedBy)
    {
        public Snapshot Snapshot { get; } = snapshot;
        public TradeBarrier? Phase1Of { get; } = phase1Of;
        public TradeBarrier[] BlockedBy { get; } = blockedBy;
    }

    private sealed class Queue
    {
        private readonly CharacterSaves _owner;
        private readonly ItemSession _session;
        private readonly List<Pending> _pending = [];
        private readonly List<TradeBarrier> _open = [];
        private readonly Queue<Part> _parts = new();
        private CharacterResponse _character;
        private SkillStateResponse _skills;
        private ItemStateResponse _items;
        private Pending? _current;
        private Part _part;
        private object? _request;
        private Task<BackendResult>? _write;
        private Task<CharacterReadOutcome>? _read;
        private bool _resend;
        private int _tries;
        private long? _retryAt;
        private bool _retryRead;
        private bool _released;
        private bool _blockAlerted;
        private bool _unsettledAlerted;
        private SaveAlertKind? _stopKind;

        public Queue(CharacterSaves owner, CharacterRecord record, ItemSession session, CharacterReads reads)
        {
            _owner = owner;
            Record = record;
            _session = session;
            _character = reads.Character;
            _skills = reads.Skills;
            _items = reads.Items;
            Version = reads.Character.Version;
        }

        public CharacterRecord Record { get; }

        public Guid Id => Record.CharacterId;

        public long PlayerId => Record.PlayerId;

        public uint Version { get; private set; }

        public string? Stop { get; private set; }

        public bool Leaving { get; set; }

        public bool IsIdle => _current is null && _pending.Count == 0;

        /// <summary>An earlier trade's other side stopped before its first phase settled, so this side's later writes never start.</summary>
        public bool TradeBlocked => _open.Any(b => b.Blocked);

        /// <summary>Nothing is in flight and the next save waits behind a blocked trade, so it never goes out.</summary>
        public bool WaitsForGood => _current is null && _pending.Count > 0 && _pending[0].BlockedBy.Any(b => b.Blocked);

        public void Enqueue(TradeBarrier? phase1Of, StoredItems? items = null)
        {
            _open.RemoveAll(b => b.Done);
            var blockedBy = _open.ToArray();
            // A waiting save is replaced by the newer one (absolute values), unless it is a trade's first phase.
            if (_pending.Count > 0 && _pending[^1] is { Phase1Of: null } last && last.BlockedBy.SequenceEqual(blockedBy)) _pending.RemoveAt(_pending.Count - 1);
            _pending.Add(new Pending(Take(items), phase1Of, blockedBy));
            if (phase1Of is not null) _open.Add(phase1Of);
        }

        private Snapshot Take(StoredItems? items)
        {
            if (items is null && _owner.AddToItemWrites is { } add) items = add(PlayerId, _session.Save(PlayerId));
            return new(Record.ProgressWrite(0), Record.SkillWrite(0), items is null ? Record.ItemWrite(0) : ItemStateMapping.ToRequest(items, 0));
        }

        public void Step()
        {
            // Each pass finishes a call or starts one; a store answering at once lets a whole save run in one tick.
            for (var pass = 0; pass < 16 && Stop is null && Advance(); pass++)
            {
            }
            if (!Leaving) return;
            if (Stop is not null) Let(saved: false, Stop);
            else if (IsIdle) Let(saved: true, null);
        }

        private bool Advance()
        {
            if (_write is { } write) return write.IsCompleted && Took(write);
            if (_read is { } read) return read.IsCompleted && Settled(read);
            if (_retryAt is { } at)
            {
                if (_owner._now < at) return false;
                _retryAt = null;
                if (_retryRead) StartRead();
                else Send();
                return true;
            }
            if (_current is not null) return NextPart();
            if (_pending.Count == 0) return false;
            var head = _pending[0];
            if (head.BlockedBy.Any(b => b.Blocked))
            {
                if (!_blockAlerted)
                {
                    _blockAlerted = true;
                    Alert(SaveAlertKind.TradeBlocked, "a trade's other side stopped writing before its first phase settled; this character's later writes wait for good");
                }
                // This side's own waiting first phases never go out now, so their partners must see the block too.
                foreach (var pending in _pending) pending.Phase1Of?.SideStopped(Id);
                foreach (var open in _open) open.SideStopped(Id);
                if (Leaving) Let(saved: false, "a trade's other side stopped writing, so this character's last changes can't be written");
                return false;
            }
            if (head.BlockedBy.Any(b => !b.MayStart(Id))) return false;
            _pending.RemoveAt(0);
            _current = head;
            foreach (var part in Order(head.Snapshot)) _parts.Enqueue(part);
            return true;
        }

        // Only the parts that differ from what is stored; a branch cleared for a level below 10 goes out before the level.
        private IEnumerable<Part> Order(Snapshot s)
        {
            var progress = !StoredState.Holds(_character, s.Progress);
            var skills = !StoredState.Holds(_skills, s.Skills);
            if (progress && skills && s.Progress.Level < SkillTreeData.StoredAdvancedLevel && _skills.AdvancedClass is not null)
            {
                yield return Part.Skills;
                yield return Part.Progress;
            }
            else
            {
                if (progress) yield return Part.Progress;
                if (skills) yield return Part.Skills;
            }
            if (!StoredState.Holds(_items, s.Items)) yield return Part.Items;
        }

        private bool NextPart()
        {
            if (_parts.TryDequeue(out var part))
            {
                _part = part;
                var s = _current!.Snapshot;
                _request = part switch
                {
                    Part.Progress => s.Progress with { Version = Version },
                    Part.Skills => s.Skills with { Version = Version },
                    _ => s.Items with { Version = Version },
                };
                _resend = false;
                _tries = 0;
                _unsettledAlerted = false;
                Send();
                return true;
            }
            var done = _current!;
            _current = null;
            done.Phase1Of?.SideSettled(Id);
            foreach (var barrier in done.BlockedBy) barrier.SideWroteAfter(Id);
            return true;
        }

        private void Send()
        {
            var id = Id;
            var store = _owner._store;
            _write = _request switch
            {
                ProgressRequest p => Run(() => store.SetProgressAsync(id, p)),
                SkillStateRequest s => Run(() => store.SetSkillsAsync(id, s)),
                ItemStateRequest i => Run(() => store.SetItemsAsync(id, i)),
                _ => throw new InvalidOperationException("no write to send"),
            };
        }

        private void StartRead()
        {
            _read = Run(() => _owner._store.ReadAllAsync(Id));
        }

        // A store that throws at the call still gives a task, so its fault is handled like any other.
        private static async Task<BackendResult> Run<T>(Func<Task<BackendResult<T>>> call) where T : class => await call().ConfigureAwait(false);

        private static async Task<CharacterReadOutcome> Run(Func<Task<CharacterReadOutcome>> call) => await call().ConfigureAwait(false);

        private bool Took(Task<BackendResult> write)
        {
            _write = null;
            if (Cancelled(write))
            {
                Retry(read: false, "the write was cancelled");
                return true;
            }
            if (write.IsFaulted)
            {
                Halt(SaveAlertKind.Refused, $"the {Name} write failed: {Fault(write)}");
                return true;
            }
            var result = write.Result;
            switch (result.Failure)
            {
                case BackendFailure.None when Store(result):
                    return true;
                case BackendFailure.None:
                    // A store breaking its own contract must not throw out of the server's tick.
                    Halt(SaveAlertKind.Refused, $"the {Name} write answered success without its answer; writing stopped");
                    return true;
                case BackendFailure.Unreachable when result.Status is >= 200 and < 300:
                    // Answered with success, but the body never arrived: stored, with the new version unknown.
                    _owner.Log($"character {Id}: the {Name} write's answer was lost after {result.Status}; reading to settle it");
                    _tries++;
                    AlertIfUnsettled($"the answer was lost after {result.Status}");
                    StartRead();
                    return true;
                case BackendFailure.Unreachable or BackendFailure.UnexpectedStatus:
                    Retry(read: false, result.ToString());
                    return true;
                case BackendFailure.Unauthorized or BackendFailure.Forbidden:
                    _owner.KeyRefused(result.ToString());
                    Retry(read: false, result.ToString());
                    return true;
                case BackendFailure.Conflict when _resend:
                    _owner.Log($"character {Id}: the {Name} resend met a 409; reading to see whether an earlier try landed");
                    StartRead();
                    return true;
                case BackendFailure.Conflict:
                    Halt(SaveAlertKind.UnexplainedConflict, $"the {Name} write at version {Version} met a 409 that no resend of ours explains: another writer; writing stopped, state kept in memory");
                    return true;
                case BackendFailure.NotFound:
                    Halt(SaveAlertKind.NotFound, $"the {Name} write found no character: deleted while online; writing stopped, the player must be removed");
                    return true;
                case BackendFailure.Invalid or BackendFailure.Rejected:
                    Halt(SaveAlertKind.Rejected, $"the {Name} write{(_resend ? " (a resend)" : "")} was refused: {Describe(result)}; the backend refuses this data on every try, so writing stopped");
                    return true;
                default:
                    // A bad answer (a contract or proxy fault) says nothing about the data: the backend may even have stored it.
                    Halt(SaveAlertKind.Refused, $"the {Name} write{(_resend ? " (a resend)" : "")} was refused: {Describe(result)}; writing stopped");
                    return true;
            }
        }

        private bool Store(BackendResult result)
        {
            switch (result)
            {
                case BackendResult<CharacterResponse> { Value: { } c }:
                    _character = c;
                    Version = c.Version;
                    break;
                case BackendResult<SkillStateResponse> { Value: { } s }:
                    _skills = s;
                    _character = _character with { AdvancedClass = s.AdvancedClass?.ToString() };
                    Version = s.Version;
                    break;
                case BackendResult<ItemStateResponse> { Value: { } i }:
                    _items = i;
                    Version = i.Version;
                    break;
                default:
                    return false;
            }
            _request = null;
            return true;
        }

        private bool Settled(Task<CharacterReadOutcome> read)
        {
            _read = null;
            if (Cancelled(read))
            {
                Retry(read: true, "the settling read was cancelled");
                return true;
            }
            if (read.IsFaulted)
            {
                Halt(SaveAlertKind.Refused, $"the read settling the {Name} write failed: {Fault(read)}");
                return true;
            }
            var outcome = read.Result;
            if (outcome.Reads is not { } reads)
            {
                switch (outcome.Failure)
                {
                    case BackendFailure.NotFound:
                        Halt(SaveAlertKind.NotFound, $"the read settling the {Name} write found no character: deleted while online; writing stopped, the player must be removed");
                        break;
                    case BackendFailure.Unreachable or BackendFailure.UnexpectedStatus or BackendFailure.Conflict:
                        Retry(read: true, outcome.Message ?? outcome.Failure.ToString());
                        break;
                    case BackendFailure.Unauthorized or BackendFailure.Forbidden:
                        _owner.KeyRefused(outcome.Message ?? outcome.Failure.ToString());
                        Retry(read: true, outcome.Message ?? outcome.Failure.ToString());
                        break;
                    default:
                        Halt(SaveAlertKind.Refused, $"the read settling the {Name} write was refused: {outcome.Message}; writing stopped");
                        break;
                }
                return true;
            }
            var sentVersion = _request switch
            {
                ProgressRequest p => p.Version,
                SkillStateRequest s => s.Version,
                ItemStateRequest i => i.Version,
                _ => throw new InvalidOperationException("no write to settle"),
            };
            if (reads.Character.Version == sentVersion)
            {
                // Nothing landed since our version: the write didn't store, so it goes out again unchanged.
                Retry(read: false, "the fresh read still has the version sent");
                return true;
            }
            if (!Holds(reads))
            {
                Halt(SaveAlertKind.UnexplainedConflict, $"a fresh read at version {reads.Character.Version} doesn't hold the {Name} write sent at version {sentVersion} with the rest as stored: another writer; writing stopped, state kept in memory");
                return true;
            }
            _owner.Log($"character {Id}: the {Name} write sent at version {sentVersion} landed (fresh read at version {reads.Character.Version})");
            _character = reads.Character;
            _skills = reads.Skills;
            _items = reads.Items;
            Version = reads.Character.Version;
            _request = null;
            return true;
        }

        // The part sent is in the read, and the two others are as this queue last stored them.
        private bool Holds(CharacterReads reads) => _request switch
        {
            ProgressRequest p => StoredState.Holds(reads.Character, p) && StoredState.Holds(reads.Skills, _skills) && StoredState.Holds(reads.Items, _items),
            SkillStateRequest s => StoredState.Holds(reads.Skills, s) && StoredState.Holds(reads.Character, _character) && StoredState.Holds(reads.Items, _items),
            ItemStateRequest i => StoredState.Holds(reads.Items, i) && StoredState.Holds(reads.Character, _character) && StoredState.Holds(reads.Skills, _skills),
            _ => false,
        };

        private void Retry(bool read, string why)
        {
            _tries++;
            _resend = _resend || !read;
            _retryRead = read;
            var delay = _owner._tuning.ResendDelayTicks(_tries);
            _retryAt = _owner._now + delay;
            _owner.Log($"character {Id}: the {Name} {(read ? "settling read" : "write")} has no clear outcome ({why}); try {_tries + 1} in {delay} ticks");
            AlertIfUnsettled(why);
        }

        private void AlertIfUnsettled(string why)
        {
            if (_unsettledAlerted || _tries < _owner._tuning.AlertAfterTries) return;
            _unsettledAlerted = true;
            Alert(SaveAlertKind.StillUnsettled, $"the {Name} write is still unsettled after {_tries} tries ({why}); still trying");
        }

        private void Halt(SaveAlertKind kind, string text)
        {
            Stop = text;
            _stopKind = kind;
            if (_current?.Phase1Of is { } barrier) barrier.SideStopped(Id);
            foreach (var pending in _pending) pending.Phase1Of?.SideStopped(Id);
            foreach (var open in _open) open.SideStopped(Id);
            _pending.Clear();
            _parts.Clear();
            _current = null;
            _retryAt = null;
            Alert(kind, text);
        }

        private void Let(bool saved, string? problem)
        {
            if (_released) return;
            _released = true;
            // A deleted character has nothing left to protect; any other one stays held so it can't be loaded over.
            if (saved || _stopKind == SaveAlertKind.NotFound)
            {
                _owner._queues.Remove(Id);
                _session.Remove(PlayerId);
            }
            _owner.Released?.Invoke(new CharacterRelease(Id, PlayerId, saved, problem));
        }

        public void Alert(SaveAlertKind kind, string text)
        {
            _owner.Log($"character {Id} (player {PlayerId}) ALERT {kind}: {text}");
            _owner.Alerted?.Invoke(new SaveAlert(Id, PlayerId, kind, text));
        }

        public string Describe() =>
            _write is not null ? $"the {Name} write is in flight (try {_tries + 1})"
            : _read is not null ? $"a read settling the {Name} write is in flight"
            : _retryAt is not null ? $"the {Name} write waits for its try {_tries + 1}"
            : WaitsForGood ? "a save waits for good: a trade's other side stopped writing before its first phase settled"
            : _pending.Count > 0 ? (_pending[0].BlockedBy.Any(b => !b.MayStart(Id)) ? "a save waits for a trade's earlier phase" : "a save waits")
            : "settled";

        private string Name => _part switch
        {
            Part.Progress => "progress",
            Part.Skills => "skill",
            _ => "item",
        };

        private static bool Cancelled(Task task) => task.IsCanceled || task.Exception?.InnerException is OperationCanceledException;

        private static string Fault(Task task) => task.Exception?.InnerException is { } e ? $"{e.GetType().Name}: {e.Message}" : "unknown fault";

        // The alert tells "too big, nothing sent" apart from a backend refusal and a request too large for the backend or a proxy.
        private static string Describe(BackendResult result)
        {
            var errors = result.Errors.Count == 0 ? "" : " (" + string.Join("; ", result.Errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")) + ")";
            return (result.Failure, result.Status) switch
            {
                (BackendFailure.Invalid, null) => $"too big, nothing sent: {result.Message}",
                (BackendFailure.Invalid, 400) => $"the backend refused a value: {result.Message}{errors}",
                (BackendFailure.Invalid, _) => $"the request was too large for the backend or a proxy ({result.Status}): {result.Message}",
                (BackendFailure.Rejected, _) => $"the backend refused a stored rule (422): {result.Message}",
                _ => result.ToString(),
            };
        }
    }
}
