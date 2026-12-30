using Ashgate.BackendClient;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Instances;

public enum InstanceState
{
    /// <summary>The process is starting; no ready report yet.</summary>
    Starting,
    /// <summary>The dungeon reported ready: it holds its roster and accepts joins with its tokens.</summary>
    Ready,
    /// <summary>The town handed the members their address and tokens; the run is on.</summary>
    Running,
    /// <summary>The run ended (cleared or failed); players may still be in it until they leave.</summary>
    Ended,
    /// <summary>The process is confirmed gone after saving everyone. Terminal.</summary>
    Exited,
    /// <summary>
    /// The instance broke (see <see cref="DungeonInstance.Failure"/>). Its port and characters stay held until its
    /// process is confirmed gone. Terminal.
    /// </summary>
    Failed,
}

public enum InstanceFailure
{
    None,
    /// <summary>No ready report within the start timeout.</summary>
    StartTimeout,
    /// <summary>The process was gone while it still held characters it hadn't reported saved.</summary>
    ProcessGone,
    /// <summary>The control link closed before the process said it was shutting down.</summary>
    LinkLost,
    /// <summary>The link stopped answering.</summary>
    NotAnswering,
    /// <summary>The process announced its shutdown but wasn't confirmed gone within the exit timeout.</summary>
    ExitTimeout,
    /// <summary>The instance held nobody for the exit timeout and never announced its shutdown.</summary>
    EmptyTimeout,
    /// <summary>The town cancelled the start it was for before the handoff (a leave, a save that didn't go through, the hand-off deadline).</summary>
    StartCancelled,
    /// <summary>Its process couldn't be started, or stopped on its own before the town expected it.</summary>
    ProcessFailed,
    /// <summary>An instance a restarted town adopted from its range file didn't relink within <see cref="InstanceLimits.AdoptedRelinkWaitTicks"/>.</summary>
    NotRelinked,
}

/// <summary>One roster member as the dungeon needs it: the character, its account's role (taken at join) and whether it is muted.</summary>
public sealed record RosterMember(Guid CharacterId, AccountRole Role, bool Muted);

/// <summary>A character an instance let go: <see cref="Saved"/> when the instance reported it saved, false when its process went away holding it.</summary>
public readonly record struct CharacterRelease(long InstanceId, Guid CharacterId, bool Saved);

/// <summary>One dungeon instance as the town sees it. Changed only through <see cref="InstanceManager"/>.</summary>
public sealed class DungeonInstance
{
    private readonly HashSet<Guid> _held;

    internal DungeonInstance(long id, long partyId, int port, string secret, IReadOnlyList<RosterMember> roster, long startedTick)
    {
        Id = id;
        PartyId = partyId;
        Port = port;
        Secret = secret;
        Roster = ValueList<RosterMember>.Of(roster);
        StartedTick = startedTick;
        _held = [.. roster.Select(m => m.CharacterId)];
        SecretHash = secret.Length > 0 ? Secrets.Hash(secret) : null;
    }

    // An instance a restarted town took over from its range file: its process runs already, and only its secret's hash is known.
    internal DungeonInstance(long id, long partyId, int port, string? secretHash, IReadOnlyList<RosterMember> roster, long tick, long relinkBy)
        : this(id, partyId, port, "", roster, tick)
    {
        SecretHash = secretHash;
        Adopted = true;
        RelinkBy = relinkBy;
        State = InstanceState.Running;
    }

    public long Id { get; }
    public long PartyId { get; }
    public int Port { get; }

    /// <summary>Goes on the process's command line; the process proves itself with it on the control link. Never logged. Empty for an adopted instance.</summary>
    public string Secret { get; }

    /// <summary>The secret's <see cref="Secrets.Hash"/>, which the range file keeps; null for an adopted instance whose file entry had none (it can't relink).</summary>
    public string? SecretHash { get; }

    /// <summary>Taken over by a restarted town from its range file (<see cref="InstanceManager.Adopt"/>); the town didn't start its process.</summary>
    public bool Adopted { get; }

    /// <summary>An adopted instance not relinked yet fails at this tick (<see cref="InstanceFailure.NotRelinked"/>); null once relinked, and for any other instance.</summary>
    public long? RelinkBy { get; internal set; }

    // False for an adopted instance whose port was outside this town's range or taken: its port isn't the pool's to give back.
    internal bool HoldsPort { get; set; } = true;

    public IReadOnlyList<RosterMember> Roster { get; }
    public long StartedTick { get; }
    public InstanceState State { get; internal set; } = InstanceState.Starting;
    public InstanceFailure Failure { get; internal set; }

    /// <summary>A control link authenticated as this instance (one at a time).</summary>
    public bool Linked { get; internal set; }

    /// <summary>The process said it is shutting down, so its link closing next is no failure.</summary>
    public bool ShutdownAnnounced => ShutdownAnnouncedTick is not null;

    /// <summary>When the shutdown was announced; the exit timeout counts from it.</summary>
    public long? ShutdownAnnouncedTick { get; internal set; }

    /// <summary>When the instance's last held character was reported saved.</summary>
    public long? EmptySinceTick { get; internal set; }

    /// <summary>The process is confirmed gone; the instance is no longer live.</summary>
    public bool ProcessGone { get; internal set; }

    /// <summary>Failed with its process maybe still running: the town must stop it, then confirm it gone.</summary>
    public bool NeedsStop => State == InstanceState.Failed && !ProcessGone;

    public IReadOnlyCollection<Guid> Held => _held;

    public bool Holds(Guid characterId) => _held.Contains(characterId);

    public bool OnRoster(Guid characterId) => Roster.Any(m => m.CharacterId == characterId);

    internal bool Release(Guid characterId) => _held.Remove(characterId);

    internal List<Guid> ReleaseAll()
    {
        var all = _held.ToList();
        _held.Clear();
        return all;
    }

    public override string ToString() => $"instance {Id} (party {PartyId}, port {Port}, {State})";
}
