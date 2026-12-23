using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ashgate.Online;

/// <summary>
/// What can ask a server process to stop, gathered for its main thread: a <c>quit</c> line (or any other command) on
/// standard input, Ctrl+C (SIGINT), SIGTERM (on Windows also the console window closing), and the parent process
/// exiting (<c>--exit-with-parent</c>, so a test run that is killed leaves no server behind). Godot itself turns none
/// of the signals into a close request (checked in its 4.8 source: it only uses Ctrl+C for the script debugger).
/// </summary>
public sealed class ServerConsole : IDisposable
{
    /// <summary>How long a Windows console close waits for the clean stop before Windows ends the process (it allows about 5 s).</summary>
    private const int CloseWaitMs = 4000;

    private readonly ConcurrentQueue<string> _lines = new();
    private readonly PosixSignalRegistration?[] _signals;
    private readonly ManualResetEventSlim _stopped = new(false);
    private readonly Process? _parent;
    private volatile string? _stopReason;

    public ServerConsole(int? parentPid)
    {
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
        _signals =
        [
            Register(PosixSignal.SIGINT, "Ctrl+C (SIGINT)"),
            Register(PosixSignal.SIGTERM, OperatingSystem.IsWindows() ? "console closing" : "SIGTERM"),
        ];
        var reader = new Thread(ReadInput) { IsBackground = true, Name = "server console" };
        reader.Start();
    }

    /// <summary>Why the server should stop, or null. Set by a signal or the parent exiting; read on the main thread.</summary>
    public string? StopReason
    {
        get
        {
            if (_stopReason is null && _parent is { HasExited: true }) _stopReason = $"parent process {_parent.Id} exited";
            return _stopReason;
        }
    }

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
                _stopReason ??= name;
                // SIGTERM can't be cancelled on Windows (the console is closing): hold the process until the main thread stopped cleanly.
                context.Cancel = true;
                if (signal == PosixSignal.SIGTERM && OperatingSystem.IsWindows()) _stopped.Wait(CloseWaitMs);
            });
        }
        catch (Exception e) when (e is PlatformNotSupportedException or System.IO.IOException)
        {
            Godot.GD.PushWarning($"[server] can't watch {name}: {e.GetType().Name}; stop the server with 'quit' instead");
            return null;
        }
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
