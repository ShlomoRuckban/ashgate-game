using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Ashgate.Online.Hosting;

namespace Ashgate.Online;

/// <summary>
/// What can ask a server process to stop, gathered for its main thread: a <c>quit</c> line (or any other command) on
/// standard input, a signal, and the parent process exiting (<c>--exit-with-parent</c>, so a test run that is killed
/// leaves no server behind; a dungeon only hears of it, and ends once its relink window passed with no town). Godot itself turns no signal into a close request (checked in its 4.8 source: it only
/// uses Ctrl+C for the script debugger). On Windows .NET maps the console events to signals (its 10.0 source,
/// <c>PosixSignalRegistration.Windows.cs</c>): Ctrl+C is SIGINT, Ctrl+Break SIGQUIT, the console window closing
/// SIGHUP and a system shutdown SIGTERM.
/// </summary>
public sealed class ServerConsole : IDisposable
{
    private readonly int _closeWaitMs;
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly PosixSignalRegistration?[] _signals;
    private readonly ManualResetEventSlim _stopped = new(false);
    private readonly Process? _parent;
    private volatile string? _stopReason;
    private volatile string? _lastSignal;
    private volatile string? _forceReason;
    private int _signalCount;

    private readonly bool _stopWithParent;

    /// <param name="closeWaitMs">How long a Windows console close or shutdown holds the process for the clean stop.</param>
    /// <param name="stopWithParent">
    /// False: the parent exiting is only reported (<see cref="ParentExited"/>), not a stop (a dungeon outlives its town to relink).
    /// A parent already gone at the start stops the process either way.
    /// </param>
    public ServerConsole(int? parentPid, int closeWaitMs, bool stopWithParent = true)
    {
        _closeWaitMs = closeWaitMs;
        _stopWithParent = stopWithParent;
        if (parentPid is { } pid)
        {
            try
            {
                // Holding the process object keeps its id from being reused while we watch it.
                _parent = Process.GetProcessById(pid);
            }
            catch (ArgumentException)
            {
                _stopReason = $"parent process {pid} is not running";
            }
        }
        var windows = OperatingSystem.IsWindows();
        _signals =
        [
            Register(PosixSignal.SIGINT, "Ctrl+C (SIGINT)"),
            Register(PosixSignal.SIGQUIT, windows ? "Ctrl+Break (SIGQUIT)" : "SIGQUIT"),
            Register(PosixSignal.SIGHUP, windows ? "console closing (SIGHUP)" : "SIGHUP"),
            Register(PosixSignal.SIGTERM, windows ? "system shutdown (SIGTERM)" : "SIGTERM"),
        ];
        var reader = new Thread(ReadInput) { IsBackground = true, Name = "server console" };
        reader.Start();
    }

    /// <summary>Why the server should stop, or null. Set by a signal or the parent exiting; read on the main thread.</summary>
    public string? StopReason
    {
        get
        {
            if (_stopReason is null && _stopWithParent && ParentExited) _stopReason = $"parent process {_parent!.Id} exited";
            return _stopReason;
        }
    }

    /// <summary>The parent process (<c>--exit-with-parent</c>) has exited.</summary>
    public bool ParentExited => _parent is { HasExited: true };

    /// <summary>Signals received so far; one after the stop began asks to force it (a hung save can't keep the process up).</summary>
    public int SignalCount => Volatile.Read(ref _signalCount);

    /// <summary>The name of the last signal received, or null.</summary>
    public string? LastSignal => _lastSignal;

    /// <summary>Set when a Windows close or shutdown is about to end the process with the stop not done: force it now.</summary>
    public string? ForceReason => _forceReason;

    /// <summary>The next line typed on standard input, if any.</summary>
    public bool TryReadLine(out string line) => _lines.TryDequeue(out line!);

    /// <summary>The main thread calls this when the clean stop is done, so a waiting Windows close handler returns.</summary>
    public void MarkStopped() => _stopped.Set();

    public void Dispose()
    {
        foreach (var s in _signals) s?.Dispose();
        _parent?.Dispose();
    }

    private PosixSignalRegistration? Register(PosixSignal signal, string name)
    {
        try
        {
            return PosixSignalRegistration.Create(signal, context =>
            {
                // Counted before the stop reason is set, so the stop that reason starts counts this signal as its own, not a second one.
                Interlocked.Increment(ref _signalCount);
                _lastSignal = name;
                _stopReason ??= name;
                context.Cancel = true;
                // Windows ends the process once a close or shutdown handler returns, cancelled or not: hold it for the clean stop.
                if (OperatingSystem.IsWindows() && signal is PosixSignal.SIGHUP or PosixSignal.SIGTERM) HoldForStop(name);
            });
        }
        catch (Exception e) when (e is PlatformNotSupportedException or System.IO.IOException)
        {
            Godot.GD.PushWarning($"[server] can't watch {name}: {e.GetType().Name}; stop the server with 'quit' instead");
            return null;
        }
    }

    // A stop still waiting for saves when the hold runs out is forced shortly before, so the characters it couldn't save are named.
    private void HoldForStop(string name)
    {
        var lead = Math.Min(ServerConfig.CloseForceLeadMs, _closeWaitMs / 2);
        if (_stopped.Wait(_closeWaitMs - lead)) return;
        _forceReason ??= $"{name}: the close wait of {_closeWaitMs} ms ends";
        _stopped.Wait(lead);
    }

    private void ReadInput()
    {
        try
        {
            while (Console.In.ReadLine() is { } line) _lines.Enqueue(line.Trim());
        }
        catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException or InvalidOperationException)
        {
            // No usable standard input (started without a console or pipe): the other stop paths remain.
        }
    }
}
