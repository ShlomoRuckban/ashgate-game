using Ashgate.BackendClient;

namespace Ashgate.Online.Storage;

/// <summary>A store call, as <see cref="MemoryCharacterStore.Log"/> records it and <see cref="MemoryCharacterStore.Inject"/> targets it.</summary>
public enum StoreCall
{
    GetCharacter,
    GetSkills,
    GetItems,
    SetProgress,
    SetSkills,
    SetItems,
    NextItemId,
}

/// <summary>One call as the in-memory store answered it: the version a write sent, the outcome, and whether it stored anything.</summary>
public sealed record StoreLogEntry(StoreCall Call, Guid? Id, uint? SentVersion, BackendFailure Outcome, bool Stored);

/// <summary>What an injected call does instead of answering normally.</summary>
public enum StoreInjectionKind
{
    /// <summary>Answers <see cref="StoreInjection.Failure"/> with <see cref="StoreInjection.Status"/>; nothing is stored.</summary>
    Fail,

    /// <summary>A write is stored as usual, but the answer is lost: <see cref="BackendFailure.Unreachable"/> with <see cref="StoreInjection.Status"/>.</summary>
    LoseAnswer,

    /// <summary>The call is cancelled (an <see cref="OperationCanceledException"/>), after storing a write when <see cref="StoreInjection.Stores"/>.</summary>
    Cancel,
}

/// <summary>A failure injected into the next matching call of <see cref="MemoryCharacterStore"/>.</summary>
public sealed record StoreInjection(StoreInjectionKind Kind, BackendFailure Failure, int? Status, bool Stores)
{
    /// <summary>Answers <paramref name="failure"/> (with <paramref name="status"/>) without storing anything.</summary>
    public static StoreInjection Fail(BackendFailure failure, int? status = null) => new(StoreInjectionKind.Fail, failure, status, false);

    /// <summary>Stores the write, then loses the answer: <see cref="BackendFailure.Unreachable"/> with <paramref name="status"/> (200: the headers came, the body didn't).</summary>
    public static StoreInjection LoseAnswer(int? status = null) => new(StoreInjectionKind.LoseAnswer, BackendFailure.Unreachable, status, true);

    /// <summary>Cancels the call, after storing the write when <paramref name="stores"/>.</summary>
    public static StoreInjection Cancel(bool stores) => new(StoreInjectionKind.Cancel, BackendFailure.Unreachable, null, stores);
}

/// <summary>
/// An in-memory <see cref="ICharacterStore"/> for scenarios and CI, which have no backend. It keeps one version per
/// character shared by the three parts and answers like the backend's game-server endpoints, in the backend's order:
/// a write past the backend's limits is <see cref="BackendFailure.Invalid"/> (400), an unknown character
/// <see cref="BackendFailure.NotFound"/>, a stale version <see cref="BackendFailure.Conflict"/>, the pending-chest cap
/// (400, checked against the stored count as the backend does), and the two level rules
/// <see cref="BackendFailure.Rejected"/> (422): an advanced class with a stored level below 10, and a level below 10 with
/// a stored advanced class. Every write stores a new version (wrapping, as the backend's does). Tests can inject a failure
/// per call (<see cref="Inject"/>), write as another server would (<see cref="ForeignWrite"/>), delete a character, and
/// hold writes until released (<see cref="HoldWrites"/>). <see cref="Log"/> lists the calls in order (the last
/// <see cref="LogLimit"/>). Safe to call from several tasks at once.
/// </summary>
public sealed class MemoryCharacterStore : ICharacterStore
{
    /// <summary>The level an advanced class needs (the backend's <c>CharacterLimits.AdvancedClassLevel</c>).</summary>
    public const int AdvancedClassLevel = 10;
    public const int MaxLevel = 20;
    public const int MaxSkills = 64;
    public const int SkillbarSlots = 9;
    public const int MaxRank = 10;
    public const int InventorySlots = 500;
    public const int RuneBoardSlots = 100;
    public const int MaxEquipmentSlots = 32;
    public const int MaxEquipmentSlotLength = 32;
    public const int MaxItemLevel = 20;
    public const int MaxCount = 9999;
    public const long MaxItemId = (1L << 53) - 1;
    public const int MaxChestRows = InventorySlots;
    public const int DefaultMaxPendingChests = 200;

    /// <summary>The most entries <see cref="Log"/> keeps; older ones are dropped, so a long-running memory server doesn't grow.</summary>
    public const int LogLimit = 10_000;

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Entry> _characters = [];
    private readonly Dictionary<Guid, Guid> _owners = [];
    private readonly Dictionary<(Guid, StoreCall), Queue<StoreInjection>> _injections = [];
    private readonly Queue<StoreLogEntry> _log = new();
    private readonly List<TaskCompletionSource> _held = [];
    private readonly Dictionary<Guid, int> _inFlight = [];
    private readonly Dictionary<Guid, int> _maxInFlight = [];
    private long _nextItemId = 1;
    private bool _holding;

    private sealed class Entry(CharacterResponse character, SkillStateResponse skills, ItemStateResponse items)
    {
        public CharacterResponse Character = character;
        public SkillStateResponse Skills = skills;
        public ItemStateResponse Items = items;
    }

    /// <summary>
    /// The backend's <c>Items:MaxPendingChests</c>: an item write with more chests than this and than the stored count is
    /// <see cref="BackendFailure.Invalid"/> (a character already over a lowered cap can save while its count doesn't grow).
    /// </summary>
    public int MaxPendingChests { get; init; } = DefaultMaxPendingChests;

    /// <summary>The calls answered so far, oldest first (at most <see cref="LogLimit"/>).</summary>
    public IReadOnlyList<StoreLogEntry> Log
    {
        get { lock (_lock) return [.. _log]; }
    }

    /// <summary>The writes waiting for <see cref="ReleaseHeld"/>.</summary>
    public int HeldCount
    {
        get { lock (_lock) return _held.Count; }
    }

    /// <summary>The most writes for <paramref name="id"/> that were ever in flight at once.</summary>
    public int MaxWritesInFlight(Guid id)
    {
        lock (_lock) return _maxInFlight.GetValueOrDefault(id);
    }

    /// <summary>Adds a character as stored. The three parts take the character's version.</summary>
    public void Add(CharacterResponse character, SkillStateResponse skills, ItemStateResponse items)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(items);
        lock (_lock)
        {
            if (_characters.ContainsKey(character.Id)) throw new ArgumentException($"character {character.Id} is already stored", nameof(character));
            _characters[character.Id] = new Entry(character, skills with { Version = character.Version }, items with { Version = character.Version });
            NoteIds(items.Inventory.Select(s => s.Item).Concat(items.Equipment.Select(s => s.Item)).Concat(items.RuneBoard.Select(s => s.Item)));
        }
    }

    /// <summary>Adds a new character as the backend creates one: level 1, no EXP or currency, no skills, no items, no generator, version 1.</summary>
    public CharacterResponse AddNew(Guid id, string name, CharacterClass characterClass = CharacterClass.Warrior)
    {
        var character = new CharacterResponse(id, name, characterClass, null, 1, 0, 0, DateTimeOffset.UnixEpoch, 1);
        Add(character, new SkillStateResponse(null, [], [], 1), new ItemStateResponse([], [], [], [], null, 1));
        return character;
    }

    /// <summary>Deletes a character: every later call for it is <see cref="BackendFailure.NotFound"/>, and no account lists it.</summary>
    public bool Delete(Guid id)
    {
        lock (_lock) return _characters.Remove(id);
    }

    /// <summary>Gives <paramref name="characterId"/> to <paramref name="accountId"/>, as the backend's character list sees it.</summary>
    public void SetOwner(Guid characterId, Guid accountId)
    {
        lock (_lock) _owners[characterId] = accountId;
    }

    /// <summary>The account's stored characters now, as the backend's character list answers (a deleted one is gone).</summary>
    public IReadOnlyList<Guid> CharactersOf(Guid accountId)
    {
        lock (_lock) return [.. _owners.Where(o => o.Value == accountId && _characters.ContainsKey(o.Key)).Select(o => o.Key)];
    }

    /// <summary>Another server's progress write: one more XP and a new version, so the holder's version is stale.</summary>
    public void ForeignWrite(Guid id)
    {
        lock (_lock)
        {
            var entry = _characters[id];
            var version = unchecked(entry.Character.Version + 1);
            entry.Character = entry.Character with { Xp = entry.Character.Xp + 1, Version = version };
            Restamp(entry, version);
        }
    }

    /// <summary>The stored character, skills and items, or null.</summary>
    public (CharacterResponse Character, SkillStateResponse Skills, ItemStateResponse Items)? Stored(Guid id)
    {
        lock (_lock) return _characters.TryGetValue(id, out var e) ? (e.Character, e.Skills, e.Items) : null;
    }

    /// <summary>The next call <paramref name="call"/> for <paramref name="id"/> does <paramref name="injection"/> (several queue up in order).</summary>
    public void Inject(Guid id, StoreCall call, StoreInjection injection)
    {
        ArgumentNullException.ThrowIfNull(injection);
        lock (_lock)
        {
            if (!_injections.TryGetValue((id, call), out var queue)) _injections[(id, call)] = queue = new Queue<StoreInjection>();
            queue.Enqueue(injection);
        }
    }

    /// <summary>Holds every later write until <see cref="ReleaseHeld"/>; a held write is answered (and checked) when released.</summary>
    public void HoldWrites()
    {
        lock (_lock) _holding = true;
    }

    /// <summary>Stops holding and answers the held writes, oldest first.</summary>
    public void ReleaseHeld()
    {
        TaskCompletionSource[] held;
        lock (_lock)
        {
            _holding = false;
            held = [.. _held];
            _held.Clear();
        }
        foreach (var gate in held) gate.SetResult();
    }

    public Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default) =>
        Read(StoreCall.GetCharacter, id, e => e.Character);

    public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) =>
        Read(StoreCall.GetSkills, id, e => e.Skills);

    public Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default) =>
        Read(StoreCall.GetItems, id, e => e.Items);

    public Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (TakeInjection(Guid.Empty, StoreCall.NextItemId) is { } injection)
                return Injected<NextItemIdResponse>(StoreCall.NextItemId, null, injection);
            Note(StoreCall.NextItemId, null, null, BackendFailure.None, false);
            return Task.FromResult(BackendResult<NextItemIdResponse>.Ok(new NextItemIdResponse(_nextItemId), 200));
        }
    }

    public Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return Write(StoreCall.SetProgress, id, progress.Version, () => ProgressErrors(progress), entry =>
        {
            if (entry.Character.AdvancedClass is not null && progress.Level < AdvancedClassLevel)
                return "the character has an advanced class, which needs level 10 or more; clear it with a skill write first";
            return null;
        }, (entry, version) =>
        {
            entry.Character = entry.Character with { Level = progress.Level, Xp = progress.Xp, Currency = progress.Currency, Version = version };
            Restamp(entry, version);
            return entry.Character;
        });
    }

    public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest skills, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(skills);
        var sent = skills with { Skills = [.. skills.Skills], Skillbar = [.. skills.Skillbar] };
        return Write(StoreCall.SetSkills, id, sent.Version, () => SkillErrors(sent), entry =>
        {
            if (sent.AdvancedClass is not null && entry.Character.Level < AdvancedClassLevel)
                return $"the character is level {entry.Character.Level}; an advanced class needs level 10 or more";
            return null;
        }, (entry, version) =>
        {
            entry.Skills = new SkillStateResponse(sent.AdvancedClass, sent.Skills, sent.Skillbar, version);
            entry.Character = entry.Character with { AdvancedClass = sent.AdvancedClass?.ToString(), Version = version };
            Restamp(entry, version);
            return entry.Skills;
        });
    }

    public Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest items, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var sent = items with
        {
            Inventory = [.. items.Inventory], Equipment = [.. items.Equipment], RuneBoard = [.. items.RuneBoard],
            PendingChests = [.. items.PendingChests.Select(c => new ChestState([.. c.Contents]))],
        };
        return Write(StoreCall.SetItems, id, sent.Version, () => ItemErrors(sent), _ => null, (entry, version) =>
        {
            entry.Items = new ItemStateResponse(sent.Inventory, sent.Equipment, sent.RuneBoard, sent.PendingChests, sent.EnhancementRng, version);
            Restamp(entry, version);
            NoteIds(sent.Inventory.Select(s => s.Item).Concat(sent.Equipment.Select(s => s.Item)).Concat(sent.RuneBoard.Select(s => s.Item)));
            return entry.Items;
        }, entry => sent.PendingChests.Count > MaxPendingChests && sent.PendingChests.Count > entry.Items.PendingChests.Count
            ? $"at most {MaxPendingChests} pending chests, or no more than the {entry.Items.PendingChests.Count} already stored"
            : null);
    }

    private Task<BackendResult<T>> Read<T>(StoreCall call, Guid id, Func<Entry, T> part) where T : class
    {
        lock (_lock)
        {
            if (TakeInjection(id, call) is { } injection) return Injected<T>(call, id, injection);
            if (!_characters.TryGetValue(id, out var entry))
            {
                Note(call, id, null, BackendFailure.NotFound, false);
                return Task.FromResult(Failure<T>(BackendFailure.NotFound, 404, "no such character"));
            }
            Note(call, id, null, BackendFailure.None, false);
            return Task.FromResult(BackendResult<T>.Ok(part(entry), 200));
        }
    }

    private async Task<BackendResult<T>> Write<T>(StoreCall call, Guid id, uint sentVersion, Func<string?> invalid, Func<Entry, string?> rejected,
        Func<Entry, uint, T> store, Func<Entry, string?>? invalidForStored = null) where T : class
    {
        TaskCompletionSource? gate = null;
        lock (_lock)
        {
            _inFlight[id] = _inFlight.GetValueOrDefault(id) + 1;
            _maxInFlight[id] = Math.Max(_maxInFlight.GetValueOrDefault(id), _inFlight[id]);
            if (_holding)
            {
                gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _held.Add(gate);
            }
        }
        try
        {
            if (gate is not null) await gate.Task.ConfigureAwait(false);
            StoreInjection? injection;
            lock (_lock)
            {
                injection = TakeInjection(id, call);
                if (injection is not null && !injection.Stores)
                {
                    var outcome = injection.Kind == StoreInjectionKind.Fail ? injection.Failure : BackendFailure.Unreachable;
                    Note(call, id, sentVersion, outcome, false);
                    if (injection.Kind == StoreInjectionKind.Cancel) throw new OperationCanceledException("memory store: injected cancel");
                    return Failure<T>(outcome, injection.Status, $"injected {injection.Kind}");
                }
                // The log keeps the outcome the store reached; the caller of a lost answer sees only the injected one.
                var answer = Apply(call, id, sentVersion, invalid, rejected, store, invalidForStored, out _);
                if (injection is null) return answer;
            }
            if (injection.Kind == StoreInjectionKind.Cancel) throw new OperationCanceledException("memory store: injected cancel after storing");
            return Failure<T>(BackendFailure.Unreachable, injection.Status, "injected: the answer was lost");
        }
        finally
        {
            lock (_lock) _inFlight[id]--;
        }
    }

    // The backend's order: the body's shape (400), the character (404), the version (409), a limit against what is stored
    // (400), the level rules (422).
    private BackendResult<T> Apply<T>(StoreCall call, Guid id, uint sentVersion, Func<string?> invalid, Func<Entry, string?> rejected,
        Func<Entry, uint, T> store, Func<Entry, string?>? invalidForStored, out bool stored) where T : class
    {
        stored = false;
        BackendResult<T> answer;
        if (invalid() is { } error) answer = Failure<T>(BackendFailure.Invalid, 400, error);
        else if (!_characters.TryGetValue(id, out var entry)) answer = Failure<T>(BackendFailure.NotFound, 404, "no such character");
        else if (entry.Character.Version != sentVersion) answer = Failure<T>(BackendFailure.Conflict, 409, "the character changed since it was read");
        else if (invalidForStored?.Invoke(entry) is { } limit) answer = Failure<T>(BackendFailure.Invalid, 400, limit);
        else if (rejected(entry) is { } rule) answer = Failure<T>(BackendFailure.Rejected, 422, rule);
        else
        {
            answer = BackendResult<T>.Ok(store(entry, unchecked(entry.Character.Version + 1)), 200);
            stored = true;
        }
        Note(call, id, sentVersion, answer.Failure, stored);
        return answer;
    }

    // A read (or the next-id call) with an injection: nothing to store, so every kind only changes the answer.
    private Task<BackendResult<T>> Injected<T>(StoreCall call, Guid? id, StoreInjection injection) where T : class
    {
        Note(call, id, null, injection.Failure, false);
        return injection.Kind == StoreInjectionKind.Cancel
            ? Task.FromCanceled<BackendResult<T>>(new CancellationToken(true))
            : Task.FromResult(Failure<T>(injection.Failure, injection.Status, $"injected {injection.Kind}"));
    }

    private StoreInjection? TakeInjection(Guid id, StoreCall call) =>
        _injections.TryGetValue((id, call), out var queue) && queue.TryDequeue(out var injection) ? injection : null;

    private void Note(StoreCall call, Guid? id, uint? version, BackendFailure outcome, bool stored)
    {
        _log.Enqueue(new StoreLogEntry(call, id, version, outcome, stored));
        while (_log.Count > LogLimit) _log.Dequeue();
    }

    private void NoteIds(IEnumerable<ItemState> items)
    {
        foreach (var item in items)
            if (item.Id >= _nextItemId) _nextItemId = Math.Min(item.Id + 1, MaxItemId + 1);
    }

    private static void Restamp(Entry entry, uint version)
    {
        entry.Character = entry.Character with { Version = version };
        entry.Skills = entry.Skills with { Version = version };
        entry.Items = entry.Items with { Version = version };
    }

    private static BackendResult<T> Failure<T>(BackendFailure failure, int? status, string message) where T : class =>
        BackendResult<T>.From(BackendResult.Fail(failure, status, $"memory store: {message}"));

    private static string? ProgressErrors(ProgressRequest p) =>
        p.Level is < 1 or > MaxLevel ? $"level must be 1 to {MaxLevel}"
        : p.Xp < 0 ? "xp can't be negative"
        : p.Currency < 0 ? "currency can't be negative"
        : null;

    private static string? SkillErrors(SkillStateRequest s)
    {
        if (s.Skills.Count > MaxSkills) return $"at most {MaxSkills} learned skills";
        if (s.Skills.Any(k => k is null || string.IsNullOrEmpty(k.SkillId) || k.Modifiers is null)) return "a skill entry is missing";
        if (s.Skills.Select(k => k.SkillId).Distinct(StringComparer.Ordinal).Count() != s.Skills.Count) return "a skill is listed twice";
        if (s.Skills.Any(k => k.Rank is < 1 or > MaxRank)) return $"rank must be 1 to {MaxRank}";
        if (s.Skills.Any(k => k.Modifiers.Count > Math.Clamp(k.Rank, 1, MaxRank) - 1)) return "more modifiers than the rank allows";
        if (s.Skillbar.Any(b => b is null || string.IsNullOrEmpty(b.SkillId))) return "a skillbar entry is missing";
        if (s.Skillbar.Any(b => b.Slot is < 1 or > SkillbarSlots)) return $"skillbar slots are 1 to {SkillbarSlots}";
        if (s.Skillbar.Select(b => b.Slot).Distinct().Count() != s.Skillbar.Count) return "a skillbar slot is listed twice";
        return null;
    }

    private string? ItemErrors(ItemStateRequest s)
    {
        if (s.Inventory.Any(e => e?.Item is null) || s.Equipment.Any(e => e?.Item is null || string.IsNullOrEmpty(e.Slot)) || s.RuneBoard.Any(e => e?.Item is null))
            return "an entry is missing";
        if (s.Inventory.Any(e => e.Slot is < 0 or >= InventorySlots) || s.Inventory.Select(e => e.Slot).Distinct().Count() != s.Inventory.Count)
            return $"inventory slots are 0 to {InventorySlots - 1}, each listed once";
        if (s.Equipment.Count > MaxEquipmentSlots) return $"at most {MaxEquipmentSlots} worn items";
        if (s.Equipment.Any(e => e.Slot.Length > MaxEquipmentSlotLength) || s.Equipment.Select(e => e.Slot).Distinct(StringComparer.Ordinal).Count() != s.Equipment.Count)
            return $"equipment slot ids are at most {MaxEquipmentSlotLength} characters, each listed once";
        if (s.RuneBoard.Any(e => e.Slot is < 0 or >= RuneBoardSlots) || s.RuneBoard.Select(e => e.Slot).Distinct().Count() != s.RuneBoard.Count)
            return $"rune board slots are 0 to {RuneBoardSlots - 1}, each listed once";
        var items = s.Inventory.Select(e => e.Item).Concat(s.Equipment.Select(e => e.Item)).Concat(s.RuneBoard.Select(e => e.Item)).ToList();
        if (items.Any(i => i.Id is < 1 or > MaxItemId)) return $"item ids are 1 to {MaxItemId}";
        if (items.Select(i => i.Id).Distinct().Count() != items.Count) return "an item id is held twice";
        if (items.Any(i => string.IsNullOrEmpty(i.DefinitionId) || i.Level is < 0 or > MaxItemLevel || i.Count is < 1 or > MaxCount))
            return "an item's definition, level or count is out of range";
        if (s.PendingChests.Any(c => c?.Contents is null || c.Contents.Count is 0 or > MaxChestRows || c.Contents.Any(r => r is null || string.IsNullOrEmpty(r.DefinitionId) || r.Count is < 1 or > MaxCount)))
            return $"a chest holds 1 to {MaxChestRows} rows";
        if (s.EnhancementRng is { } rng && new[] { rng.S0, rng.S1, rng.S2, rng.S3 }.Count(w => w != 0) < 2)
            return "a generator state needs at least two non-zero words";
        return null;
    }
}
