using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Godot;

namespace Ashgate.Testing;

/// <summary>
/// A server child process a scenario starts: the same executable, headless, on a free localhost port, with its own
/// configuration file. Its output is read through pipes (never mixed into the scenario's log, so its error lines
/// can't fail the run) and kept as lines. Every started process is registered with <see cref="ScenarioChildren"/>,
/// which the runner stops when the scenario ends, also after a failure or timeout; the server also gets
/// <c>--exit-with-parent</c>, so it stops on its own if this run is killed.
/// </summary>
public sealed class ServerProcess
{
    private const int ReadChunk = 4096;

    /// <summary>
    /// The most a pump reads (256 KiB): a child flooding its output can't keep one frame reading forever, so the
    /// scenario's waits still time out. The rest is read on later frames.
    /// </summary>
    private const int MaxChunksPerPump = 64;

    /// <summary>A longer output is shown as its first and last lines when the scenario ends (all of it stays in <see cref="Lines"/>).</summary>
    public const int ShownHead = 200;
    public const int ShownTail = 300;

    private readonly FileAccess _stdio;
    private readonly FileAccess _stderr;
    private readonly StringBuilder _partialOut = new();
    private readonly StringBuilder _partialErr = new();
    private readonly List<string> _lines = [];
    private readonly string _configFile;
    private bool _closed;

    private ServerProcess(int pid, int port, string configFile, FileAccess stdio, FileAccess stderr)
    {
        Pid = pid;
        Port = port;
        _configFile = configFile;
        _stdio = stdio;
        _stderr = stderr;
    }

    public int Pid { get; }
    public int Port { get; }

    /// <summary>Everything the server printed so far, stdout and stderr, one entry per line.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>
    /// Set by a scenario that expects this server to log one particular engine error: lines containing it are allowed.
    /// Any other <c>ERROR:</c> or <c>SCRIPT ERROR:</c> line from the server fails the scenario, as the run's own errors do.
    /// </summary>
    public string? ExpectedEngineError { get; set; }

    /// <summary>The first engine error line the server printed that isn't the expected one, or null.</summary>
    public string? FirstEngineError => _lines.FirstOrDefault(l =>
        (l.StartsWith("ERROR:", StringComparison.Ordinal) || l.StartsWith("SCRIPT ERROR:", StringComparison.Ordinal))
        && !(ExpectedEngineError is { } expected && l.Contains(expected, StringComparison.Ordinal)));

    /// <summary>Whether the process is still running. Godot only knows its own children, so this is for processes this run started.</summary>
    public bool Running => ScenarioChildren.IsRunning(Pid);

    /// <summary>The exit code once it exited on its own; -1 while it runs or after this run killed it.</summary>
    public int ExitCode => ScenarioChildren.ExitCode(Pid);

    public bool Ready => _lines.Contains($"Ashgate server OK {Port}");

    /// <summary>
    /// Starts a town server with <paramref name="configJson"/> as its configuration (<c>{port}</c> is replaced by
    /// the port). <paramref name="port"/> null picks a free one. The server stops when <paramref name="parentPid"/>
    /// exits (default: this run). Returns null with <paramref name="error"/> when the process can't be started (a
    /// setup error).
    /// </summary>
    public static ServerProcess? StartTown(string configJson, out string? error, int? port = null, int? parentPid = null)
    {
        error = null;
        var chosen = port ?? FreeUdpPort();
        var dir = "user://scenario_servers";
        DirAccess.MakeDirRecursiveAbsolute(dir);
        var configFile = ProjectSettings.GlobalizePath($"{dir}/town_{chosen}_{Time.GetTicksUsec()}.json");
        System.IO.File.WriteAllText(configFile, configJson.Replace("{port}", chosen.ToString()));

        var args = new List<string> { "--headless" };
        // From the editor binary the child needs the project; an export carries it.
        if (!OS.HasFeature("template")) args.AddRange(["--path", ProjectSettings.GlobalizePath("res://")]);
        args.AddRange(["--", "--server", "town", "--config", configFile, "--exit-with-parent", (parentPid ?? OS.GetProcessId()).ToString()]);

        var result = OS.ExecuteWithPipe(OS.GetExecutablePath(), args.ToArray(), false);
        if (result.Count == 0 || !result.ContainsKey("pid"))
        {
            error = $"could not start {OS.GetExecutablePath()} as a server";
            System.IO.File.Delete(configFile);
            return null;
        }
        var process = new ServerProcess(result["pid"].AsInt32(), chosen, configFile,
            result["stdio"].As<FileAccess>(), result["stderr"].As<FileAccess>());
        ScenarioChildren.Add(process);
        GD.Print($"[scenario] started server pid {process.Pid} on port {chosen}");
        return process;
    }

    /// <summary>Reads what the server printed since the last call. The runner calls it every frame, so the pipes never fill.</summary>
    public void Pump()
    {
        if (_closed) return;
        Drain(_stdio, _partialOut);
        Drain(_stderr, _partialErr);
    }

    /// <summary>Writes one line to the server's standard input (a command such as <c>quit</c> or a test routine).</summary>
    public void Send(string line)
    {
        if (_closed) return;
        _stdio.StoreString(line + "\n");
        _stdio.Flush();
    }

    /// <summary>The first line holding <paramref name="text"/>, or null.</summary>
    public string? LineWith(string text) => _lines.FirstOrDefault(l => l.Contains(text, StringComparison.Ordinal));

    /// <summary>The last line starting with <paramref name="prefix"/>, or null.</summary>
    public string? LastLineStartingWith(string prefix) => _lines.LastOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Kills the process if it still runs and closes the pipes; true when it is gone afterwards (checked by the OS, not Godot's list).</summary>
    public bool Stop()
    {
        // Killed first, so its output has an end to read up to.
        if (ScenarioChildren.IsRunning(Pid)) ScenarioChildren.Kill(Pid);
        Pump();
        if (!_closed)
        {
            _closed = true;
            _stdio.Close();
            _stderr.Close();
            try
            {
                System.IO.File.Delete(_configFile);
            }
            catch (System.IO.IOException)
            {
            }
        }
        return IsGone(Pid);
    }

    /// <summary>Whether no process with this id runs, asked of the OS (Godot's own check knows nothing of a process it killed).</summary>
    public static bool IsGone(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            // A killed process can take a moment to go.
            return p.WaitForExit(5000);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private void Drain(FileAccess pipe, StringBuilder partial)
    {
        for (var chunks = 0; chunks < MaxChunksPerPump; chunks++)
        {
            var chunk = pipe.GetBuffer(ReadChunk);
            if (chunk.Length == 0) return;
            partial.Append(Encoding.UTF8.GetString(chunk));
            var text = partial.ToString();
            var lastBreak = text.LastIndexOf('\n');
            if (lastBreak < 0) continue;
            foreach (var line in text[..lastBreak].Split('\n')) _lines.Add(line.TrimEnd('\r'));
            partial.Clear().Append(text[(lastBreak + 1)..]);
            if (chunk.Length < ReadChunk) return;
        }
    }

    private static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }
}

/// <summary>The child processes of the running scenario, stopped by the runner when the scenario ends.</summary>
public static class ScenarioChildren
{
    private static readonly List<ServerProcess> Processes = [];
    private static readonly List<(int Pid, string What)> Others = [];
    private static readonly HashSet<int> Killed = [];

    public static IReadOnlyList<ServerProcess> All => Processes;

    /// <summary>
    /// Kills a child of this run. On Linux <c>OS.Kill</c> reaps the child but Godot still lists it as running, so a
    /// later <c>OS.IsProcessRunning</c> or <c>OS.GetProcessExitCode</c> on it logs an engine error: a killed id is
    /// never asked of Godot again (on Windows Godot drops it and answers "not running").
    /// </summary>
    public static void Kill(int pid)
    {
        OS.Kill(pid);
        Killed.Add(pid);
    }

    public static bool IsRunning(int pid) => !Killed.Contains(pid) && OS.IsProcessRunning(pid);

    public static int ExitCode(int pid) => Killed.Contains(pid) ? -1 : OS.GetProcessExitCode(pid);

    public static void Add(ServerProcess process) => Processes.Add(process);

    /// <summary>Another child process (started with <c>OS.CreateProcess</c>) to stop with the scenario.</summary>
    public static void AddOther(int pid, string what) => Others.Add((pid, what));

    public static void PumpAll()
    {
        foreach (var p in Processes) p.Pump();
    }

    /// <summary>The first engine error a server child logged that its scenario didn't expect, as "server &lt;pid&gt;: &lt;line&gt;", or null.</summary>
    public static string? FirstUnexpectedEngineError() =>
        Processes.Select(p => p.FirstEngineError is { } line ? $"server {p.Pid}: {line}" : null)
            .FirstOrDefault(e => e is not null);

    /// <summary>
    /// Stops every child; returns the ids still running afterwards (each a scenario error) and the first engine error a
    /// server logged without expecting it (its last output is read by the stop).
    /// </summary>
    public static (List<int> Left, string? EngineError) StopAll()
    {
        var left = new List<int>();
        string? engineError = null;
        foreach (var p in Processes)
        {
            var gone = p.Stop();
            if (p.FirstEngineError is { } line) engineError ??= $"server {p.Pid}: {line}";
            // The server's output, prefixed so none of its lines reads as this run's own error.
            var lines = p.Lines;
            var shortOutput = lines.Count <= ServerProcess.ShownHead + ServerProcess.ShownTail;
            for (var i = 0; i < lines.Count; i++)
            {
                if (!shortOutput && i == ServerProcess.ShownHead)
                {
                    GD.Print($"[scenario] server {p.Pid} | ... {lines.Count - ServerProcess.ShownHead - ServerProcess.ShownTail} lines not shown ...");
                    i = lines.Count - ServerProcess.ShownTail;
                }
                GD.Print($"[scenario] server {p.Pid} | {lines[i]}");
            }
            if (gone) GD.Print($"[scenario] stopped server pid {p.Pid}");
            else left.Add(p.Pid);
        }
        Processes.Clear();
        foreach (var (pid, what) in Others)
        {
            if (IsRunning(pid)) Kill(pid);
            if (ServerProcess.IsGone(pid)) GD.Print($"[scenario] stopped {what} pid {pid}");
            else left.Add(pid);
        }
        Others.Clear();
        Killed.Clear();
        return (left, engineError);
    }
}
