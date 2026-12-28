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
/// id, secret and the town's control-link address (the town's configuration file too, when it has one), and stopped with the
/// town (<c>--exit-with-parent</c>). Their output is read through pipes every tick and copied into the town's log with a
/// <c>[dungeon N]</c> prefix; their engine errors are pushed as the town's own errors, so a scenario fails on them as on the
/// town's. The secret is never logged. Keyed by instance id. Cost: one pipe read per process per tick (estimate, unmeasured).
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
    }

    private readonly Dictionary<long, Child> _children = [];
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
        _children[instance.Id] = child;
        GD.Print($"[server] dungeon process {child.Pid} started for instance {instance.Id} on port {instance.Port} (link 127.0.0.1:{_linkPort})");
        return true;
    }

    public void Stop(long instanceId)
    {
        if (!_children.TryGetValue(instanceId, out var child))
        {
            if (!_exited.Contains(instanceId)) _exited.Add(instanceId);
            return;
        }
        if (!OS.IsProcessRunning(child.Pid)) return;
        GD.Print($"[server] stopping dungeon process {child.Pid} (instance {instanceId})");
        OS.Kill(child.Pid);
        // On Linux Godot still lists a killed child as running and logs an error when asked again: it is never asked again.
        Drain(child, child.Stdio, child.Out);
        Drain(child, child.Stderr, child.Err);
        Forget(child, "was stopped");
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
        foreach (var child in new List<Child>(_children.Values))
        {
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

    /// <summary>Stops every process (the town is going away).</summary>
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
