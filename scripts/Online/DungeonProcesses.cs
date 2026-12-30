using System;
using System.Collections.Generic;
using System.Globalization;
using Ashgate.Online.Instances;
using Ashgate.Online.Testing;
using Ashgate.Online.Town;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The town's dungeon processes: the same executable, headless, started with <c>-- --server dungeon</c> and the instance's port,
/// id, secret and the town's control-link address (the town's configuration file too, when it has one), and stopped when the town
/// stops (<see cref="StopAll"/>); a town that dies leaves them to relink to the next (<c>--exit-with-parent</c> starts their relink
/// window). Their output is read through pipes every tick and copied into the town's log with a <c>[dungeon N]</c> prefix; their
/// engine errors are pushed as the town's own errors, so a scenario fails on them as on the town's. The secret is never logged. A
/// restarted town also watches the processes of the instances it adopted (<see cref="Watch"/>: another town started them, so there
/// are no pipes; each is matched by its id and start time) and stops them when asked. A stopped process is reported exited only once
/// the OS no longer runs it (matched by its id and start time too), so a failed dungeon's characters wait for that. Keyed by instance id. Cost: one pipe read per
/// process per tick, and one process lookup per watched process every 500 ms (estimates, unmeasured).
/// </summary>
public sealed class DungeonProcesses : IDungeonLauncher
{
    private const int ReadChunk = 4096;
    private const int MaxChunksPerPump = 16;

    private sealed class Child(long instanceId, int pid, FileAccess stdio, FileAccess stderr)
    {
        public long InstanceId { get; } = instanceId;
        public int Pid { get; } = pid;
        public FileAccess Stdio { get; } = stdio;
        public FileAccess Stderr { get; } = stderr;
        public Utf8LineReader Out { get; } = new();
        public Utf8LineReader Err { get; } = new();
        public ulong StartedMs { get; } = Time.GetTicksMsec();
        public bool ReadyLogged { get; set; }
        public ProcessIdentity? Identity { get; set; }
        /// <summary>Killed by the town and not yet confirmed gone; Godot is never asked about it again.</summary>
        public bool Stopping { get; set; }
    }

    /// <summary>How often a watched process (another town's, adopted) is checked (estimate: one OS lookup each).</summary>
    private const ulong WatchIntervalMs = 500;

    /// <summary>How far two reads of one process's start time may differ (Linux derives it from the boot time, read per process).</summary>
    private const long StartTimeToleranceMs = 2000;

    private readonly Dictionary<long, Child> _children = [];
    private readonly Dictionary<long, ProcessIdentity> _watched = [];
    private ulong _watchedCheckedMs;
    private readonly List<long> _exited = [];
    private readonly List<string> _read = [];
    private readonly int _linkPort;
    private readonly string? _configPath;

    public DungeonProcesses(int linkPort, string? configPath)
    {
        _linkPort = linkPort;
        _configPath = configPath;
    }

    /// <summary>Instances whose process exited since the last call (also one asked to stop that had no process).</summary>
    public IReadOnlyList<long> TakeExited()
    {
        if (_exited.Count == 0) return [];
        var taken = _exited.ToArray();
        _exited.Clear();
        return taken;
    }

    /// <summary>Processes running now.</summary>
    public int Count => _children.Count;

    /// <summary>The process id of an instance's process, or null.</summary>
    public int? PidOf(long instanceId) => _children.TryGetValue(instanceId, out var c) ? c.Pid : null;

    public bool Start(DungeonInstance instance, out string? error)
    {
        error = null;
        var args = new List<string> { "--headless" };
        // From the editor binary the child needs the project; an export carries it.
        if (!OS.HasFeature("template")) args.AddRange(["--path", ProjectSettings.GlobalizePath("res://")]);
        args.Add("--");
        args.AddRange([OnlineArgs.Server, "dungeon", OnlineArgs.Port, instance.Port.ToString(CultureInfo.InvariantCulture),
            OnlineArgs.Instance, instance.Id.ToString(CultureInfo.InvariantCulture), OnlineArgs.Secret, instance.Secret,
            OnlineArgs.Link, $"127.0.0.1:{_linkPort}", OnlineArgs.ExitWithParent, OS.GetProcessId().ToString(CultureInfo.InvariantCulture)]);
        if (_configPath is not null) args.AddRange([OnlineArgs.Config, _configPath]);
        var result = OS.ExecuteWithPipe(OS.GetExecutablePath(), [.. args], false);
        if (result.Count == 0 || !result.ContainsKey("pid"))
        {
            error = $"{OS.GetExecutablePath()} couldn't be started";
            return false;
        }
        var child = new Child(instance.Id, result["pid"].AsInt32(), result["stdio"].As<FileAccess>(), result["stderr"].As<FileAccess>());
        child.Identity = Identify(child.Pid);
        _children[instance.Id] = child;
        GD.Print($"[server] dungeon process {child.Pid} started for instance {instance.Id} on port {instance.Port} (link 127.0.0.1:{_linkPort})");
        return true;
    }

    public ProcessIdentity? IdentityOf(long instanceId) => _children.TryGetValue(instanceId, out var c) ? c.Identity : null;

    /// <summary>Watches an adopted instance's process (no pipes: another town started it); its exit is noted like a child's.</summary>
    public void Watch(long instanceId, ProcessIdentity process)
    {
        _watched[instanceId] = process;
        GD.Print($"[server] watching dungeon process {process.Pid} (instance {instanceId}, from the last town)");
        _watchedCheckedMs = 0;
    }

    /// <summary>The process's identity now, or null when no process has that id (or it can't be read).</summary>
    private static ProcessIdentity? Identify(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return new ProcessIdentity(pid, new DateTimeOffset(p.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds());
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    // The same process, not one that took its id after it exited.
    private static bool Runs(ProcessIdentity process) =>
        Identify(process.Pid) is { } now && Math.Abs(now.StartedUnixMs - process.StartedUnixMs) <= StartTimeToleranceMs;

    private void PumpWatched()
    {
        if (_watched.Count == 0 || (_watchedCheckedMs != 0 && Time.GetTicksMsec() - _watchedCheckedMs < WatchIntervalMs)) return;
        _watchedCheckedMs = Time.GetTicksMsec();
        foreach (var (id, process) in new List<KeyValuePair<long, ProcessIdentity>>(_watched))
        {
            if (Runs(process)) continue;
            _watched.Remove(id);
            GD.Print($"[server] dungeon process {process.Pid} (instance {id}, from the last town) is gone");
            _exited.Add(id);
        }
    }

    public void Stop(long instanceId)
    {
        if (_watched.Remove(instanceId, out var watched))
        {
            if (Runs(watched))
            {
                GD.Print($"[server] stopping dungeon process {watched.Pid} (instance {instanceId}, from the last town)");
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById(watched.Pid);
                    p.Kill();
                    p.WaitForExit(2000);
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    GD.Print($"[server] dungeon process {watched.Pid} couldn't be stopped ({e.GetType().Name}); counted as gone");
                }
            }
            _exited.Add(instanceId);
            return;
        }
        if (!_children.TryGetValue(instanceId, out var child))
        {
            if (!_exited.Contains(instanceId)) _exited.Add(instanceId);
            return;
        }
        if (child.Stopping)
        {
            // Asked again: Godot's handle is gone, so the OS kills it by its identity.
            GD.Print($"[server] stopping dungeon process {child.Pid} (instance {instanceId}) again");
            if (child.Identity is { } id && Runs(id)) KillByOs(child.Pid);
            ConfirmStopped(child);
            return;
        }
        if (!OS.IsProcessRunning(child.Pid)) return;
        GD.Print($"[server] stopping dungeon process {child.Pid} (instance {instanceId})");
        OS.Kill(child.Pid);
        // On Linux Godot still lists a killed child as running and logs an error when asked again: it is never asked again.
        child.Stopping = true;
        ConfirmStopped(child);
    }

    // A killed process is gone only once the OS no longer runs it (Windows ends it after the kill returns); until then the town
    // keeps its port and characters. A child whose identity couldn't be read at start is taken as gone at once, as before.
    private void ConfirmStopped(Child child)
    {
        Drain(child, child.Stdio, child.Out);
        Drain(child, child.Stderr, child.Err);
        if (child.Identity is { } id && Runs(id)) return;
        Forget(child, "was stopped and is gone");
    }

    private static void KillByOs(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            p.Kill();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            GD.Print($"[server] dungeon process {pid} couldn't be stopped again ({e.GetType().Name})");
        }
    }

    /// <summary>Writes a line to an instance's process (a command such as a test routine). False when it has no process.</summary>
    public bool Send(long instanceId, string line)
    {
        if (!_children.TryGetValue(instanceId, out var child)) return false;
        child.Stdio.StoreString(line + "\n");
        child.Stdio.Flush();
        return true;
    }

    /// <summary>Reads each process's output since the last call and notes the processes that exited (after their last lines).</summary>
    public void Pump()
    {
        PumpWatched();
        foreach (var child in new List<Child>(_children.Values))
        {
            if (child.Stopping)
            {
                ConfirmStopped(child);
                continue;
            }
            var running = OS.IsProcessRunning(child.Pid);
            Drain(child, child.Stdio, child.Out);
            Drain(child, child.Stderr, child.Err);
            if (!running) Forget(child, $"exited with code {OS.GetProcessExitCode(child.Pid)}");
        }
    }

    private void Forget(Child child, string how)
    {
        _children.Remove(child.InstanceId);
        child.Stdio.Close();
        child.Stderr.Close();
        GD.Print($"[server] dungeon process {child.Pid} (instance {child.InstanceId}) {how}");
        _exited.Add(child.InstanceId);
    }

    /// <summary>Stops every process this town started (the town is going away). Watched ones from the last town are left to relink to the next.</summary>
    public void StopAll()
    {
        foreach (var id in new List<long>(_children.Keys)) Stop(id);
    }

    private void Drain(Child child, FileAccess pipe, Utf8LineReader reader)
    {
        for (var chunks = 0; chunks < MaxChunksPerPump; chunks++)
        {
            var chunk = pipe.GetBuffer(ReadChunk);
            if (chunk.Length == 0) return;
            _read.Clear();
            reader.Feed(chunk, _read);
            foreach (var line in _read) Forward(child, line);
            if (chunk.Length < ReadChunk) return;
        }
    }

    private static void Forward(Child child, string line)
    {
        var tagged = $"[dungeon {child.InstanceId}] {line}";
        if (line.StartsWith("ERROR:", StringComparison.Ordinal) || line.StartsWith("SCRIPT ERROR:", StringComparison.Ordinal)) GD.PushError(tagged);
        else GD.Print(tagged);
        if (!child.ReadyLogged && line.StartsWith(DungeonServer.ReadyLine, StringComparison.Ordinal))
        {
            child.ReadyLogged = true;
            GD.Print($"[server] dungeon process {child.Pid} (instance {child.InstanceId}) booted in {Time.GetTicksMsec() - child.StartedMs} ms");
        }
    }
}
