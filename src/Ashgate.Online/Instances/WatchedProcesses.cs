namespace Ashgate.Online.Instances;

/// <summary>
/// The dungeon processes a restarted town adopted from the last one (no pipes: another town started them), each matched by its
/// identity. One is reported exited only once the OS no longer runs it, also after the town stopped it: a stop kills it and keeps
/// watching, and a stop asked again kills it again. The OS calls come in (<paramref name="runs"/>, <paramref name="kill"/>), so the
/// rules run without a process. Cost: one OS lookup per watched process every <paramref name="intervalMs"/>, and one per stop.
/// </summary>
public sealed class WatchedProcesses(Func<ProcessIdentity, bool> runs, Action<int> kill, Action<string>? log = null, long intervalMs = 500)
{
    private readonly Func<ProcessIdentity, bool> _runs = runs ?? throw new ArgumentNullException(nameof(runs));
    private readonly Action<int> _kill = kill ?? throw new ArgumentNullException(nameof(kill));
    private readonly Dictionary<long, ProcessIdentity> _watched = [];
    private readonly HashSet<long> _stopping = [];
    private long? _checkedMs;

    public int Count => _watched.Count;

    public bool Contains(long instanceId) => _watched.ContainsKey(instanceId);

    public void Watch(long instanceId, ProcessIdentity process)
    {
        _watched[instanceId] = process;
        _stopping.Remove(instanceId);
        _checkedMs = null;
        log?.Invoke($"[server] watching dungeon process {process.Pid} (instance {instanceId}, from the last town)");
    }

    /// <summary>Kills a watched instance's process (again, when asked again); false when it isn't watched.</summary>
    public bool Stop(long instanceId, long nowMs, ICollection<long> exited)
    {
        ArgumentNullException.ThrowIfNull(exited);
        if (!_watched.TryGetValue(instanceId, out var process)) return false;
        var again = !_stopping.Add(instanceId);
        log?.Invoke($"[server] stopping dungeon process {process.Pid} (instance {instanceId}, from the last town){(again ? " again" : "")}");
        if (_runs(process)) _kill(process.Pid);
        _checkedMs = null;
        Pump(nowMs, exited);
        return true;
    }

    /// <summary>Adds to <paramref name="exited"/> each watched instance whose process the OS no longer runs (at most once per interval).</summary>
    public void Pump(long nowMs, ICollection<long> exited)
    {
        ArgumentNullException.ThrowIfNull(exited);
        if (_watched.Count == 0 || (_checkedMs is { } at && nowMs - at < intervalMs)) return;
        _checkedMs = nowMs;
        foreach (var (id, process) in _watched.ToList())
        {
            if (_runs(process)) continue;
            _watched.Remove(id);
            log?.Invoke($"[server] dungeon process {process.Pid} (instance {id}, from the last town) {(_stopping.Remove(id) ? "was stopped and is gone" : "is gone")}");
            exited.Add(id);
        }
    }
}
