using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Ashgate.Online.Hosting;
using Ashgate.Online.Testing;
using Godot;

namespace Ashgate.Testing;

/// <summary>
/// A child process a scenario starts (a server or a bot): the same executable, headless. Its output is read through
/// pipes (never mixed into the scenario's log, so its error lines can't fail the run by themselves) and kept as
/// lines. Every started process is registered with <see cref="ScenarioChildren"/>, which the runner stops when the
/// scenario ends, also after a failure or timeout; the child also gets <c>--exit-with-parent</c>, so it stops on its
/// own if this run is killed.
/// </summary>
public abstract class ChildProcess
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
    // One decoder per pipe: a character whose bytes a chunk edge splits is kept until the rest arrives.
    private readonly Utf8LineReader _out = new();
    private readonly Utf8LineReader _err = new();
    private readonly List<string> _read = [];
    private readonly List<string> _lines = [];
    private readonly string? _tempFile;
    private bool _closed;
    private string? _expectedEngineError;
    private int _scannedForErrors;
    private string? _firstEngineError;

    /// <summary>
    /// Environment variable naming a folder (set by <c>tools/run-scenarios.sh</c>): each child's lines are also written there as
    /// they are read, one file per child, so a run that times out or crashes before the scenario's end still leaves them.
    /// </summary>
    public const string LogDirVariable = "ASHGATE_CHILD_LOG_DIR";

    private readonly System.IO.StreamWriter? _logFile;

    protected ChildProcess(string kind, int pid, string? tempFile, FileAccess stdio, FileAccess stderr)
    {
        Kind = kind;
        Pid = pid;
        _tempFile = tempFile;
        _stdio = stdio;
        _stderr = stderr;
        if (System.Environment.GetEnvironmentVariable(LogDirVariable) is { Length: > 0 } dir && System.IO.Directory.Exists(dir))
        {
            try
            {
                _logFile = new System.IO.StreamWriter(System.IO.Path.Combine(dir, $"{kind}-{pid}.log")) { AutoFlush = true };
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                GD.Print($"[scenario] {kind} {pid}: its lines can't be copied to {dir} ({e.GetType().Name})");
            }
        }
    }

    /// <summary>"server" or "bot", for log lines.</summary>
    public string Kind { get; }

    public int Pid { get; }

    /// <summary>Everything the child printed so far, stdout and stderr, one entry per line.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>
    /// Set by a scenario that expects this child to log one particular engine error: lines containing it are allowed.
    /// Any other <c>ERROR:</c> or <c>SCRIPT ERROR:</c> line from the child fails the scenario, as the run's own errors do.
    /// </summary>
    public string? ExpectedEngineError
    {
        get => _expectedEngineError;
        set
        {
            _expectedEngineError = value;
            // The lines already read are judged again under the new rule.
            _scannedForErrors = 0;
            _firstEngineError = null;
        }
    }

    /// <summary>The first engine error line the child printed that isn't the expected one, or null. Each line is read once.</summary>
    public string? FirstEngineError
    {
        get
        {
            for (; _firstEngineError is null && _scannedForErrors < _lines.Count; _scannedForErrors++)
                if (IsUnexpectedEngineError(_lines[_scannedForErrors])) _firstEngineError = _lines[_scannedForErrors];
            return _firstEngineError;
        }
    }

    /// <summary>Whether the process is still running. Godot only knows its own children, so this is for processes this run started.</summary>
    public bool Running => ScenarioChildren.IsRunning(Pid);

    /// <summary>The exit code once it exited on its own; -1 while it runs or after this run killed it.</summary>
    public int ExitCode => ScenarioChildren.ExitCode(Pid);

    /// <summary>Reads what the child printed since the last call. The runner calls it every frame, so the pipes never fill.</summary>
    public void Pump()
    {
        if (_closed) return;
        Drain(_stdio, _out);
        Drain(_stderr, _err);
    }

    /// <summary>Writes one line to the child's standard input (a command such as <c>quit</c> or a test routine).</summary>
    public void Send(string line)
    {
        if (_closed) return;
        _stdio.StoreString(line + "\n");
        _stdio.Flush();
    }

    /// <summary>The first line holding <paramref name="text"/>, or null.</summary>
    public string? LineWith(string text) => _lines.FirstOrDefault(l => l.Contains(text, StringComparison.Ordinal));

    /// <summary>How many lines hold <paramref name="text"/>.</summary>
    public int CountLinesWith(string text) => _lines.Count(l => l.Contains(text, StringComparison.Ordinal));

    /// <summary>The last line starting with <paramref name="prefix"/>, or null.</summary>
    public string? LastLineStartingWith(string prefix) => _lines.LastOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>The last few lines, for a failure message.</summary>
    public string Tail(int count = 5) => string.Join(" | ", _lines.TakeLast(count));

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
            _logFile?.Dispose();
            if (_tempFile is not null)
            {
                try
                {
                    System.IO.File.Delete(_tempFile);
                }
                catch (System.IO.IOException)
                {
                }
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

    /// <summary>Called once for each line as it is read.</summary>
    protected virtual void OnLine(string line)
    {
    }

    /// <summary>
    /// Starts the running executable headless with <paramref name="engineArgs"/> and then <paramref name="userArgs"/>
    /// after <c>--</c>. Null with <paramref name="error"/> when it can't be started (a setup error).
    /// </summary>
    protected static (int Pid, FileAccess Stdio, FileAccess Stderr)? Launch(string what, IEnumerable<string> engineArgs, IEnumerable<string> userArgs, out string? error)
    {
        error = null;
        var args = new List<string> { "--headless" };
        args.AddRange(engineArgs);
        // From the editor binary the child needs the project; an export carries it.
        if (!OS.HasFeature("template")) args.AddRange(["--path", ProjectSettings.GlobalizePath("res://")]);
        args.Add("--");
        args.AddRange(userArgs);
        var result = OS.ExecuteWithPipe(OS.GetExecutablePath(), args.ToArray(), false);
        if (result.Count == 0 || !result.ContainsKey("pid"))
        {
            error = $"could not start {OS.GetExecutablePath()} as a {what}";
            return null;
        }
        return (result["pid"].AsInt32(), result["stdio"].As<FileAccess>(), result["stderr"].As<FileAccess>());
    }

    private bool IsUnexpectedEngineError(string line) =>
        (line.StartsWith("ERROR:", StringComparison.Ordinal) || line.StartsWith("SCRIPT ERROR:", StringComparison.Ordinal))
        && !(_expectedEngineError is { } expected && line.Contains(expected, StringComparison.Ordinal));

    private void Drain(FileAccess pipe, Utf8LineReader reader)
    {
        for (var chunks = 0; chunks < MaxChunksPerPump; chunks++)
        {
            var chunk = pipe.GetBuffer(ReadChunk);
            if (chunk.Length == 0) return;
            _read.Clear();
            reader.Feed(chunk, _read);
            foreach (var line in _read)
            {
                _lines.Add(line);
                _logFile?.WriteLine(line);
                OnLine(line);
            }
            if (chunk.Length < ReadChunk) return;
        }
    }

    public static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    /// <summary>
    /// <paramref name="count"/> distinct free ports, none for which <paramref name="exclude"/> holds. Separate
    /// <see cref="FreeUdpPort"/> calls can return one port twice (seen on CI), so every probe stays open until all are picked.
    /// </summary>
    public static int[] FreeUdpPorts(int count, Func<int, bool>? exclude = null)
    {
        var probes = new List<UdpClient>();
        var ports = new List<int>();
        try
        {
            while (ports.Count < count)
            {
                if (probes.Count >= count + 100) throw new ScenarioSetupError($"no {count} free UDP ports outside the excluded ones");
                var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                probes.Add(probe);
                var port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
                if (exclude?.Invoke(port) != true) ports.Add(port);
            }
            return ports.ToArray();
        }
        finally
        {
            foreach (var probe in probes) probe.Dispose();
        }
    }
}

/// <summary>A town server child on a free localhost port, with its own configuration file.</summary>
public sealed class ServerProcess : ChildProcess
{
    private ServerProcess(int pid, int port, string configFile, FileAccess stdio, FileAccess stderr)
        : base("server", pid, configFile, stdio, stderr)
    {
        Port = port;
    }

    public int Port { get; }

    /// <summary>The per-address connection limit a scenario's servers get unless its configuration names one.</summary>
    public const int ScenarioPeersPerAddress = 64;

    /// <summary>The per-peer packet limit (per 60 ticks) a scenario's servers get unless its configuration names one.</summary>
    public const int ScenarioPacketsPerWindow = 100_000;

    public bool Ready => Lines.Contains($"Ashgate server OK {Port}");

    /// <summary>
    /// Starts a town server with <paramref name="configJson"/> as its configuration (<c>{port}</c> is replaced by
    /// the port). <paramref name="port"/> null picks a free one. A configuration that doesn't name <c>dungeons</c> gets
    /// <c>"dungeons": false</c>, so a scenario's town starts no dungeon process (nor listens on the default link port) unless
    /// the scenario asks. One that doesn't name <c>max_peers_per_address</c> or <c>max_packets_per_window</c> gets
    /// <see cref="ScenarioPeersPerAddress"/> and <see cref="ScenarioPacketsPerWindow"/>. The server stops when <paramref name="parentPid"/> exits (default: this run). Returns null with
    /// <paramref name="error"/> when the process can't be started (a setup error).
    /// </summary>
    public static ServerProcess? StartTown(string configJson, out string? error, int? port = null, int? parentPid = null)
    {
        var chosen = port ?? FreeUdpPort();
        var dir = "user://scenario_servers";
        DirAccess.MakeDirRecursiveAbsolute(dir);
        var configFile = ProjectSettings.GlobalizePath($"{dir}/town_{chosen}_{Time.GetTicksUsec()}.json");
        var json = configJson.Replace("{port}", chosen.ToString());
        var open = json.IndexOf('{');
        if (!json.Contains("\"dungeons\"", StringComparison.Ordinal) && open >= 0) json = json.Insert(open + 1, " \"dungeons\": false,");
        // Every scenario connection comes from localhost, and a scenario's game client runs unpaced (about 3000 packets a second
        // measured against a dungeon, a 60 Hz game sends about 65), so the production limits would cut them; a scenario that tests a limit sets it.
        if (!json.Contains($"\"{ServerConfigReader.MaxPeersPerAddress}\"", StringComparison.Ordinal) && open >= 0)
            json = json.Insert(open + 1, $" \"{ServerConfigReader.MaxPeersPerAddress}\": {ScenarioPeersPerAddress},");
        if (!json.Contains($"\"{ServerConfigReader.MaxPacketsPerWindow}\"", StringComparison.Ordinal) && open >= 0)
            json = json.Insert(open + 1, $" \"{ServerConfigReader.MaxPacketsPerWindow}\": {ScenarioPacketsPerWindow},");
        System.IO.File.WriteAllText(configFile, json);

        var launched = Launch("server", [],
            ["--server", "town", "--config", configFile, "--exit-with-parent", (parentPid ?? OS.GetProcessId()).ToString()], out error);
        if (launched is not { } l)
        {
            System.IO.File.Delete(configFile);
            return null;
        }
        var process = new ServerProcess(l.Pid, chosen, configFile, l.Stdio, l.Stderr);
        ScenarioChildren.Add(process);
        GD.Print($"[scenario] started server pid {process.Pid} on port {chosen}");
        return process;
    }
}

/// <summary>How a bot child ended, as the harness reports it.</summary>
public enum BotOutcome
{
    Running,
    /// <summary>Exited with code 0 after its routine's PASS line.</summary>
    Passed,
    /// <summary>Exited with code 1 after its routine's FAIL line.</summary>
    Failed,
    /// <summary>
    /// Couldn't set up its routine: the routine's ERROR line with exit code 2, or the runner's own refusal before any
    /// routine ran (<c>[bot] FAIL (...)</c>: a bad argument, an unknown routine). Nothing was tested.
    /// </summary>
    SetupError,
    /// <summary>Ended any other way: killed, crashed, or exited without its routine's verdict. Never a pass.</summary>
    Gone,
}

/// <summary>
/// A bot: an extra headless client running a named <see cref="BotRoutine"/>, optionally under
/// <see cref="Ashgate.Online.Testing.NetworkConditions"/>. It reports what it saw as <c>[bot] report &lt;key&gt; &lt;value&gt;</c>
/// lines, read here by key.
/// </summary>
public sealed class BotProcess : ChildProcess
{
    public const string ReportPrefix = "[bot] report ";

    /// <summary>The runner's refusal before any routine runs.</summary>
    private const string AbortPrefix = BotArgs.Tag + " FAIL (";

    /// <summary>
    /// How long a bot that exited without a verdict line read yet counts as still running: its last output can reach
    /// the pipe after the exit is seen. Proving the verdict's absence needs a wait (estimate, unmeasured).
    /// </summary>
    private const ulong SettleMs = 2000;

    private readonly Dictionary<string, string> _reports = new(StringComparer.Ordinal);
    private string? _verdict;
    private BotOutcome? _verdictKind;
    private bool _answeredStop;
    private ulong? _exitSeenMs;

    private BotProcess(int pid, string routine, FileAccess stdio, FileAccess stderr) : base("bot", pid, null, stdio, stderr)
    {
        Routine = routine;
    }

    public string Routine { get; }

    /// <summary>
    /// Set by a scenario that expects this bot to end before the scenario does other than by passing (a bot it kills
    /// on purpose). Otherwise a bot that failed or went away fails the scenario.
    /// </summary>
    public bool MayEndEarly { get; set; }

    /// <summary>Set when the scenario's end asked it to stop and it was still running after the wait (then killed).</summary>
    public bool IgnoredStop { get; set; }

    /// <summary>The routine's PASS or FAIL line once printed, else null.</summary>
    public string? Verdict => _verdict;

    /// <summary>The last value reported for <paramref name="key"/>, or null.</summary>
    public string? Report(string key) => _reports.GetValueOrDefault(key);

    /// <summary>Lets the routine waiting for <paramref name="name"/> go on (<see cref="ScenarioRunner.HasSignal"/>).</summary>
    public void Signal(string name) => Send(BotArgs.SignalPrefix + name);

    /// <summary>
    /// Failed or SetupError as soon as the routine's FAIL or ERROR line (or the runner's refusal) is read, even while
    /// the bot is still shutting down; null otherwise.
    /// </summary>
    public BotOutcome? FailedVerdict => _verdictKind is BotOutcome.Failed or BotOutcome.SetupError ? _verdictKind : null;

    public BotOutcome Outcome
    {
        get
        {
            if (FailedVerdict is { } failed) return failed;
            if (Running) return BotOutcome.Running;
            // Its last lines may still be in the pipe.
            Pump();
            if (FailedVerdict is { } late) return late;
            var code = ExitCode;
            if (code == 0 && _verdictKind == BotOutcome.Passed) return BotOutcome.Passed;
            // A bot this run killed has nothing more to say.
            if (_verdict is null && code != -1)
            {
                _exitSeenMs ??= Time.GetTicksMsec();
                if (Time.GetTicksMsec() - _exitSeenMs.Value < SettleMs) return BotOutcome.Running;
            }
            return BotOutcome.Gone;
        }
    }

    /// <summary>
    /// For a wait on the bot's end: true once it passed, false while it runs; any other end throws a
    /// <see cref="ScenarioFailure"/>. Reads <see cref="Outcome"/> once, so a bot exiting meanwhile can't turn a pass into a failure.
    /// </summary>
    public bool PassedOrFail()
    {
        var outcome = Outcome;
        return outcome == BotOutcome.Passed || (outcome != BotOutcome.Running ? throw new ScenarioFailure(Describe(outcome)) : false);
    }

    /// <summary>
    /// For a wait on a report: true once the bot reported <paramref name="key"/>, false while it runs; a setup error ends
    /// the scenario as an ERROR and any other end fails it, the message ending in <paramref name="before"/>.
    /// </summary>
    public bool ReportedOrFail(string key, string before)
    {
        // Read first: once the bot has exited, this read takes in its last lines, a report printed just before its verdict included.
        var outcome = Outcome;
        if (Report(key) is not null) return true;
        if (outcome == BotOutcome.SetupError) ScenarioContext.SetupError($"{Describe(outcome)}, {before}");
        if (outcome != BotOutcome.Running) throw new ScenarioFailure($"{Describe(outcome)}, {before}");
        return false;
    }

    /// <summary>What happened to the bot, for a failure message.</summary>
    public string Describe() => Describe(Outcome);

    /// <summary>The message for an outcome already read, so it matches what the caller decided on.</summary>
    public string Describe(BotOutcome outcome) => outcome switch
    {
        BotOutcome.Running => $"bot {Pid} ({Routine}) is running",
        BotOutcome.Passed => $"bot {Pid} ({Routine}) passed",
        BotOutcome.Failed => $"bot {Pid} ({Routine}) failed: {_verdict}",
        BotOutcome.SetupError => $"bot {Pid} ({Routine}) couldn't set up its routine: {_verdict}",
        _ => DescribeGone(),
    };

    /// <summary>
    /// Starts a bot running <paramref name="routine"/>, connecting to the server on <paramref name="port"/> (none:
    /// the routine doesn't connect) under <paramref name="conditions"/>. Null with <paramref name="error"/> when the
    /// process can't be started (a setup error).
    /// </summary>
    public static BotProcess? Start(string routine, out string? error, int? port = null, Ashgate.Online.Testing.NetworkConditions? conditions = null,
        int? parentPid = null, IEnumerable<string>? routineArgs = null)
    {
        var args = new List<string> { BotArgs.Bot, routine };
        if (port is { } p) args.AddRange([BotArgs.Connect, $"127.0.0.1:{p}"]);
        if (conditions is { IsNone: false }) args.AddRange(conditions.ToArgs());
        if (routineArgs is not null) args.AddRange(routineArgs);
        args.AddRange([Ashgate.Online.OnlineArgs.ExitWithParent, (parentPid ?? OS.GetProcessId()).ToString()]);
        // Its scenario runner needs one physics tick per frame, like every scenario run; it paces itself to real time.
        var launched = Launch("bot", ["--fixed-fps", "60"], args, out error);
        if (launched is not { } l) return null;
        var process = new BotProcess(l.Pid, routine, l.Stdio, l.Stderr);
        ScenarioChildren.Add(process);
        GD.Print($"[scenario] started bot pid {process.Pid} ({routine}{(conditions is { IsNone: false } ? $", {conditions}" : "")})");
        return process;
    }

    protected override void OnLine(string line)
    {
        if (line.StartsWith(ReportPrefix, StringComparison.Ordinal))
        {
            var rest = line[ReportPrefix.Length..];
            var space = rest.IndexOf(' ');
            if (space < 0) _reports[rest] = "";
            else _reports[rest[..space]] = rest[(space + 1)..];
        }
        else if (_verdict is null && VerdictKind(line) is { } kind)
        {
            _verdict = line;
            _verdictKind = kind;
        }
        else if (line.StartsWith($"{BotArgs.Tag} {Routine}: STOPPED (", StringComparison.Ordinal))
        {
            _answeredStop = true;
        }
    }

    /// <summary>
    /// For <see cref="ScenarioChildren.StopAll"/> once the bot is stopped and its pipes are drained: it ended with no
    /// verdict, so it is gone at once (no settle wait), also when it answered the stop line before its routine ended.
    /// </summary>
    public bool EndedWithoutVerdict => !Running && _verdictKind is null;

    /// <summary>
    /// For <see cref="ScenarioChildren.StopAll"/>: it printed its PASS line but exited on its own with another code than 0
    /// (a bot this run killed has -1 and isn't counted).
    /// </summary>
    public bool PassedThenExitedNonZero => !Running && _verdictKind == BotOutcome.Passed && ExitCode is not (0 or -1);

    public string DescribeGone() => _answeredStop
        ? $"bot {Pid} ({Routine}) was stopped before its routine ended"
        : _verdictKind == BotOutcome.Passed
            ? $"bot {Pid} ({Routine}) printed PASS but exited with code {ExitCode}; last lines: {Tail()}"
            : $"bot {Pid} ({Routine}) is gone (exit code {ExitCode}) without passing; last lines: {Tail()}";

    /// <summary>The verdict a line starts with (the line's detail can quote other verdict words), or null.</summary>
    private BotOutcome? VerdictKind(string line)
    {
        var routine = $"{BotArgs.Tag} {Routine}: ";
        if (line.StartsWith(routine + "PASS (", StringComparison.Ordinal)) return BotOutcome.Passed;
        if (line.StartsWith(routine + "FAIL (", StringComparison.Ordinal)) return BotOutcome.Failed;
        if (line.StartsWith(routine + "ERROR (", StringComparison.Ordinal)) return BotOutcome.SetupError;
        return line.StartsWith(AbortPrefix, StringComparison.Ordinal) ? BotOutcome.SetupError : null;
    }
}

/// <summary>The child processes of the running scenario, stopped by the runner when the scenario ends.</summary>
public static class ScenarioChildren
{
    private static readonly List<ChildProcess> Processes = [];
    private static readonly List<(int Pid, string What)> Others = [];
    private static readonly HashSet<int> Killed = [];

    public static IReadOnlyList<ChildProcess> All => Processes;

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

    public static void Add(ChildProcess process) => Processes.Add(process);

    /// <summary>Another child process (started with <c>OS.CreateProcess</c>) to stop with the scenario.</summary>
    public static void AddOther(int pid, string what) => Others.Add((pid, what));

    private static readonly List<(int Pid, DateTime Started, string What)> Foreign = [];

    /// <summary>
    /// A process this run didn't start itself (a server's own child, such as a dungeon process) to kill with the scenario if it
    /// still runs, so a scenario that hangs one leaves nothing behind even when it fails. Matched by its id and start time (an id
    /// taken over by another process is left alone) and killed through the OS, since Godot only knows its own children. False
    /// when no such process runs.
    /// </summary>
    public static bool AddForeign(int pid, string what)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            Foreign.Add((pid, p.StartTime, what));
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Kills a process given to <see cref="AddForeign"/> now (a scenario's crash); true once it is gone.</summary>
    public static bool KillForeign(int pid)
    {
        foreach (var (id, started, _) in Foreign)
            if (id == pid) return StopForeign(id, started);
        return false;
    }

    private static bool StopForeign(int pid, DateTime started)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (p.StartTime != started) return true;
            if (!p.HasExited) p.Kill();
            return p.WaitForExit(5000);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return true;
        }
    }

    public static void PumpAll()
    {
        foreach (var p in Processes) p.Pump();
    }

    /// <summary>The first engine error a child logged that its scenario didn't expect, as "&lt;kind&gt; &lt;pid&gt;: &lt;line&gt;", or null.</summary>
    public static string? FirstUnexpectedEngineError() =>
        Processes.Select(p => p.FirstEngineError is { } line ? $"{p.Kind} {p.Pid}: {line}" : null)
            .FirstOrDefault(e => e is not null);

    /// <summary>
    /// The first bot that failed, went away or couldn't set up without its scenario allowing it, described, and whether
    /// it was a setup error (the scenario then ends as an ERROR); null when none.
    /// </summary>
    public static (string Description, bool Setup)? FirstEndedBot()
    {
        foreach (var p in Processes)
        {
            if (p is not BotProcess { MayEndEarly: false } bot) continue;
            var outcome = bot.Outcome;
            if (outcome is BotOutcome.Failed or BotOutcome.Gone or BotOutcome.SetupError)
                return (bot.Describe(outcome), outcome == BotOutcome.SetupError);
        }
        return null;
    }

    /// <summary>How long the running bots get to stop on their own before they are killed (estimate, unmeasured).</summary>
    private const ulong BotStopWaitMs = 5000;

    /// <summary>
    /// Asks every running bot to stop and waits until each has exited (at most <see cref="BotStopWaitMs"/>): a bot
    /// failing as its scenario ends finishes printing its verdict instead of being killed mid-line.
    /// </summary>
    private static void StopBots()
    {
        var running = Processes.OfType<BotProcess>().Where(b => b.Running).ToList();
        if (running.Count == 0) return;
        foreach (var bot in running) bot.Send(BotArgs.StopLine);
        var deadline = Time.GetTicksMsec() + BotStopWaitMs;
        while (running.Any(b => b.Running) && Time.GetTicksMsec() < deadline)
        {
            PumpAll();
            OS.DelayUsec(1000);
        }
        foreach (var bot in running.Where(b => b.Running))
        {
            bot.IgnoredStop = true;
            GD.Print($"[scenario] bot {bot.Pid} ({bot.Routine}) didn't stop within {BotStopWaitMs} ms; killing it");
        }
    }

    /// <summary>
    /// Stops every child; returns the ids still running afterwards (each a scenario error), the first engine error a
    /// child logged without expecting it, and the first bot whose routine failed, couldn't set up or ended without a
    /// verdict (stopped mid-routine included) or printed PASS but exited with another code than 0, without its scenario
    /// allowing it (the last output of each is read by the stop).
    /// </summary>
    public static (List<int> Left, string? EngineError, (string Description, bool Setup)? FailedBot) StopAll()
    {
        var left = new List<int>();
        string? engineError = null;
        (string Description, bool Setup)? failedBot = null;
        StopBots();
        foreach (var p in Processes)
        {
            var gone = p.Stop();
            if (p.FirstEngineError is { } line) engineError ??= $"{p.Kind} {p.Pid}: {line}";
            if (p is BotProcess { MayEndEarly: false, FailedVerdict: { } verdict } bot)
                failedBot ??= (bot.Describe(), verdict == BotOutcome.SetupError);
            // Even a bot allowed to end early must answer the stop line: one that doesn't hides a broken stop path.
            else if (p is BotProcess { IgnoredStop: true } deaf)
                failedBot ??= ($"bot {deaf.Pid} ({deaf.Routine}) didn't answer the stop line within {BotStopWaitMs} ms", false);
            else if (p is BotProcess { MayEndEarly: false, EndedWithoutVerdict: true } goneBot)
                failedBot ??= (goneBot.DescribeGone(), false);
            else if (p is BotProcess { MayEndEarly: false, PassedThenExitedNonZero: true } crashedBot)
                failedBot ??= (crashedBot.DescribeGone(), false);
            // The child's output, prefixed so none of its lines reads as this run's own error.
            var lines = p.Lines;
            var shortOutput = lines.Count <= ChildProcess.ShownHead + ChildProcess.ShownTail;
            for (var i = 0; i < lines.Count; i++)
            {
                if (!shortOutput && i == ChildProcess.ShownHead)
                {
                    GD.Print($"[scenario] {p.Kind} {p.Pid} | ... {lines.Count - ChildProcess.ShownHead - ChildProcess.ShownTail} lines not shown ...");
                    i = lines.Count - ChildProcess.ShownTail;
                }
                GD.Print($"[scenario] {p.Kind} {p.Pid} | {lines[i]}");
            }
            if (gone) GD.Print($"[scenario] stopped {p.Kind} pid {p.Pid}");
            else left.Add(p.Pid);
        }
        Processes.Clear();
        foreach (var (pid, what) in Others)
        {
            if (IsRunning(pid)) Kill(pid);
            if (ChildProcess.IsGone(pid)) GD.Print($"[scenario] stopped {what} pid {pid}");
            else left.Add(pid);
        }
        Others.Clear();
        foreach (var (pid, started, what) in Foreign)
        {
            if (StopForeign(pid, started)) GD.Print($"[scenario] {what} pid {pid} is gone");
            else left.Add(pid);
        }
        Foreign.Clear();
        Killed.Clear();
        return (left, engineError, failedBot);
    }
}
