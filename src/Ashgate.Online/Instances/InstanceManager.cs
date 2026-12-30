namespace Ashgate.Online.Instances;

/// <summary>Why the town refused to start an instance; the party is shown it.</summary>
public enum StartRefusal
{
    None,
    /// <summary>Every instance slot is in use.</summary>
    AtMaximum,
    /// <summary>Every port of the range is held (by live instances, or failed ones not yet confirmed gone).</summary>
    NoFreePort,
    /// <summary>The party already has a live instance.</summary>
    PartyHasInstance,
    EmptyRoster,
    RosterTooLarge,
    /// <summary>The roster names a character twice.</summary>
    DuplicateCharacter,
    /// <summary>A roster character is held by another live instance.</summary>
    CharacterHeld,
    /// <summary>A roster entry is missing, names no character (an empty id) or carries a role the backend doesn't define.</summary>
    InvalidMember,
    /// <summary>The party id is below 1.</summary>
    InvalidParty,
}

public readonly record struct StartResult(DungeonInstance? Instance, StartRefusal Refusal)
{
    public bool Ok => Instance is not null;
}

/// <summary>
/// The town's dungeon instances: ports, the instance limit, one instance per party, each instance's lifecycle and the
/// characters it holds (one holder per character). Engine-free: the glue starts and stops processes and reports what
/// they did (<see cref="ProcessGone"/>); the control link reports what they said. Call <see cref="Update"/> once per
/// tick. Cost per tick: one pass over at most <see cref="InstanceLimits.MaxInstances"/> instances.
/// </summary>
public sealed class InstanceManager
{
    private readonly Dictionary<long, DungeonInstance> _live = [];
    private readonly Dictionary<Guid, DungeonInstance> _holders = [];
    private readonly PortPool _ports;
    private readonly ISecretSource _secrets;
    private readonly Action<string>? _log;
    private long _nextId = 1;

    public InstanceManager(InstanceLimits? limits = null, ISecretSource? secrets = null, Action<string>? log = null)
    {
        Limits = (limits ?? new InstanceLimits()).Sanitized();
        _ports = new PortPool(Limits.FirstPort, Limits.LastPort);
        _secrets = secrets ?? CryptoSecretSource.Instance;
        _log = log;
    }

    public InstanceLimits Limits { get; }

    /// <summary>An instance changed state (the glue stops a <see cref="DungeonInstance.NeedsStop"/> one).</summary>
    public event Action<DungeonInstance>? StateChanged;

    /// <summary>A character is no longer held by any instance; the town may load it again.</summary>
    public event Action<CharacterRelease>? Released;

    /// <summary>Instances whose process isn't confirmed gone, in any state.</summary>
    /// <summary>A copy, so a caller may change instances while walking it.</summary>
    public IReadOnlyCollection<DungeonInstance> Live => [.. _live.Values];

    public DungeonInstance? Find(long instanceId) => _live.GetValueOrDefault(instanceId);

    /// <summary>The live instance holding <paramref name="characterId"/>, if any.</summary>
    public DungeonInstance? HolderOf(Guid characterId) => _holders.GetValueOrDefault(characterId);

    public DungeonInstance? OfParty(long partyId) => _live.Values.FirstOrDefault(i => i.PartyId == partyId);

    /// <summary>
    /// Takes a port (round robin over the range) and a new secret for a party's instance, which holds every roster character from now on. The glue
    /// then starts the process with the port, the instance id and the secret.
    /// </summary>
    public StartResult TryStart(long partyId, IReadOnlyList<RosterMember> roster, long tick)
    {
        if (partyId < 1) return Refuse(StartRefusal.InvalidParty);
        if (roster.Count == 0) return Refuse(StartRefusal.EmptyRoster);
        if (roster.Count > InstanceLimits.MaxRoster) return Refuse(StartRefusal.RosterTooLarge);
        if (roster.Any(m => m is null || m.CharacterId == Guid.Empty || !Enum.IsDefined(m.Role))) return Refuse(StartRefusal.InvalidMember);
        if (roster.Select(m => m.CharacterId).Distinct().Count() != roster.Count) return Refuse(StartRefusal.DuplicateCharacter);
        if (OfParty(partyId) is not null) return Refuse(StartRefusal.PartyHasInstance);
        if (roster.Any(m => _holders.ContainsKey(m.CharacterId))) return Refuse(StartRefusal.CharacterHeld);
        if (_live.Count >= Limits.MaxInstances) return Refuse(StartRefusal.AtMaximum);
        if (!_ports.TryTake(out var port)) return Refuse(StartRefusal.NoFreePort);

        var instance = new DungeonInstance(_nextId++, partyId, port, Secrets.New(_secrets), roster, tick);
        _live[instance.Id] = instance;
        foreach (var m in roster) _holders[m.CharacterId] = instance;
        _log?.Invoke($"[instances] {instance} starting for {roster.Count} player(s) at tick {tick}");
        return new StartResult(instance, StartRefusal.None);
    }

    /// <summary>
    /// A restarted town takes over a live instance its range file recorded (the town that started it is gone; its process may still
    /// run): it holds the entry's characters, its port is reserved when it is this town's and free, and it waits
    /// <see cref="InstanceLimits.AdoptedRelinkWaitTicks"/> for the process to relink (<see cref="Relinked"/>) before it fails
    /// (<see cref="InstanceFailure.NotRelinked"/>). It keeps its id when the entry carries a secret's hash (the process relinks with that
    /// id); one without (it can't relink) gets a new id. Later instances get ids above every adopted one. A character another
    /// instance holds already stays with that one. Null, with <paramref name="problem"/>, for an entry that can't be adopted.
    /// </summary>
    public DungeonInstance? Adopt(LiveInstanceRanges entry, long tick, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(entry);
        problem = null;
        if (entry.InstanceId < 1 || entry.Held.Count > InstanceLimits.MaxRoster || entry.Held.Contains(Guid.Empty) || entry.Held.Distinct().Count() != entry.Held.Count)
        {
            problem = $"entry {entry.InstanceId} names no instance, or its characters aren't a roster";
            return null;
        }
        var keepsId = entry.SecretHash is not null && !_live.ContainsKey(entry.InstanceId);
        var id = keepsId ? entry.InstanceId : Math.Max(_nextId, _live.Keys.DefaultIfEmpty(0).Max() + 1);
        _nextId = Math.Max(_nextId, id + 1);
        var taken = entry.Held.Where(_holders.ContainsKey).ToList();
        var held = entry.Held.Where(c => !_holders.ContainsKey(c)).Select(c => new RosterMember(c, BackendClient.AccountRole.Player, false)).ToList();
        var instance = new DungeonInstance(id, entry.PartyId, entry.Port, keepsId ? entry.SecretHash : null, held, tick, tick + Limits.AdoptedRelinkWaitTicks)
        {
            HoldsPort = _ports.TryTake(entry.Port),
        };
        if (held.Count == 0) instance.EmptySinceTick = tick;
        _live[id] = instance;
        foreach (var m in held) _holders[m.CharacterId] = instance;
        _log?.Invoke($"[instances] {instance} adopted from the range file (entry {entry.InstanceId}) holding {held.Count} character(s)"
            + (keepsId ? "; waiting for it to relink" : "; it can't relink (no secret recorded)")
            + (taken.Count > 0 ? $"; {taken.Count} of its characters stay with the instance already holding them" : ""));
        return instance;
    }

    /// <summary>
    /// An adopted instance's process relinked with its secret (<see cref="InstanceLink"/>) and said which characters it still holds:
    /// every other one it was adopted with is released as saved (it let them go meanwhile, and its saves came first). False unless it is
    /// adopted, waiting for its relink and not failed.
    /// </summary>
    public bool Relinked(long instanceId, IReadOnlyCollection<Guid> stillHeld, long tick)
    {
        ArgumentNullException.ThrowIfNull(stillHeld);
        if (Find(instanceId) is not { Adopted: true, RelinkBy: not null, State: not InstanceState.Failed } i) return false;
        i.RelinkBy = null;
        var gone = i.Held.Where(c => !stillHeld.Contains(c)).ToList();
        _log?.Invoke($"[instances] {i} relinked; it still holds {i.Held.Count - gone.Count} character(s), {gone.Count} let go meanwhile");
        foreach (var c in gone) PlayerSaved(instanceId, c, tick);
        if (i.Held.Count == 0) i.EmptySinceTick ??= tick;
        return true;
    }

    /// <summary>The dungeon reported ready over its authenticated link. False when it isn't starting.</summary>
    public bool MarkReady(long instanceId) => Move(instanceId, InstanceState.Starting, InstanceState.Ready);

    /// <summary>The town handed the members their address and tokens. False when the instance isn't ready.</summary>
    public bool MarkRunning(long instanceId) => Move(instanceId, InstanceState.Ready, InstanceState.Running);

    /// <summary>The dungeon reported its run ended. False unless it was ready or running.</summary>
    public bool MarkRunEnded(long instanceId) =>
        Move(instanceId, InstanceState.Running, InstanceState.Ended) || Move(instanceId, InstanceState.Ready, InstanceState.Ended);

    /// <summary>
    /// The dungeon said it is exiting; its process must then be gone within the exit timeout. False before ready, for
    /// a failed instance, and for a second announcement.
    /// </summary>
    public bool MarkShutdownAnnounced(long instanceId, long tick)
    {
        if (Find(instanceId) is not { State: not (InstanceState.Starting or InstanceState.Failed), ShutdownAnnounced: false } i) return false;
        i.ShutdownAnnouncedTick = tick;
        return true;
    }

    /// <summary>
    /// The dungeon reported a character saved and let go: the town may load it again. False when the instance doesn't
    /// hold it, or has failed (a failed instance's characters wait for its process to be confirmed gone).
    /// </summary>
    public bool PlayerSaved(long instanceId, Guid characterId, long tick)
    {
        if (Find(instanceId) is not { } i || i.State is InstanceState.Starting or InstanceState.Failed || !i.Release(characterId)) return false;
        _holders.Remove(characterId);
        if (i.Held.Count == 0) i.EmptySinceTick = tick;
        Released?.Invoke(new CharacterRelease(instanceId, characterId, true));
        return true;
    }

    /// <summary>Marks a live instance failed (the glue's call for a lost or silent link). Its port and characters stay held until <see cref="ProcessGone"/>.</summary>
    public bool Fail(long instanceId, InstanceFailure failure)
    {
        if (failure == InstanceFailure.None || Find(instanceId) is not { } i || i.State == InstanceState.Failed) return false;
        i.State = InstanceState.Failed;
        i.Failure = failure;
        _log?.Invoke($"[instances] {i} failed: {failure}");
        StateChanged?.Invoke(i);
        return true;
    }

    /// <summary>
    /// The instance's process is confirmed gone (it exited, or the town stopped it). Frees its port. Characters it
    /// still holds are released unsaved and the instance counts as failed; with none left it exited cleanly.
    /// </summary>
    public bool ProcessGone(long instanceId)
    {
        if (Find(instanceId) is not { } i) return false;
        if (i.Held.Count > 0 && i.State != InstanceState.Failed)
        {
            i.State = InstanceState.Failed;
            i.Failure = InstanceFailure.ProcessGone;
        }
        else if (i.State != InstanceState.Failed) i.State = InstanceState.Exited;
        i.ProcessGone = true;
        _live.Remove(instanceId);
        if (i.HoldsPort) _ports.Return(i.Port);
        var unsaved = i.ReleaseAll();
        foreach (var c in unsaved) _holders.Remove(c);
        _log?.Invoke($"[instances] {i} process gone; {unsaved.Count} character(s) released unsaved");
        // Every change is made before any handler runs, so a throwing handler can't leave a character held.
        foreach (var c in unsaved) Released?.Invoke(new CharacterRelease(instanceId, c, false));
        StateChanged?.Invoke(i);
        return true;
    }

    /// <summary>
    /// Fails every starting instance past the start timeout, every announced shutdown past the exit timeout, and every
    /// instance that has held nobody for the exit timeout without announcing its shutdown (its slot comes back).
    /// </summary>
    public void Update(long tick)
    {
        List<(DungeonInstance, InstanceFailure)>? late = null;
        foreach (var i in _live.Values)
        {
            if (i.State == InstanceState.Failed) continue;
            if (i.State == InstanceState.Starting && tick - i.StartedTick >= Limits.StartTimeoutTicks)
                (late ??= []).Add((i, InstanceFailure.StartTimeout));
            else if (i.RelinkBy is { } by && tick >= by)
                (late ??= []).Add((i, InstanceFailure.NotRelinked));
            else if (i.ShutdownAnnouncedTick is { } since && tick - since >= Limits.ExitTimeoutTicks)
                (late ??= []).Add((i, InstanceFailure.ExitTimeout));
            else if (!i.ShutdownAnnounced && i.EmptySinceTick is { } empty && tick - empty >= Limits.ExitTimeoutTicks)
                (late ??= []).Add((i, InstanceFailure.EmptyTimeout));
        }
        if (late is null) return;
        foreach (var (i, failure) in late) Fail(i.Id, failure);
    }

    private bool Move(long instanceId, InstanceState from, InstanceState to)
    {
        if (Find(instanceId) is not { } i || i.State != from) return false;
        i.State = to;
        StateChanged?.Invoke(i);
        return true;
    }

    private static StartResult Refuse(StartRefusal refusal) => new(null, refusal);
}
