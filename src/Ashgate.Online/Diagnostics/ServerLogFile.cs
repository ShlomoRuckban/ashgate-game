using System.Globalization;
using System.Text;

namespace Ashgate.Online.Diagnostics;

/// <summary>
/// The town's log of chat and commands for Moderators (design.md, Roles: logs): each line is stamped with the UTC time and the
/// server tick, kept in memory (the last <see cref="KeptLines"/>, what the <c>logs</c> command shows) and appended to a file on the
/// server's PC when one is named. Before a line would take the file past <see cref="MaxBytes"/>, the file is moved to
/// <c>&lt;path&gt;.1</c> (replacing the older one) and a new one is started, so the two take at most twice that. A file that can't be
/// opened or written is given up with one report; the lines are still kept in memory. Driven from the server's main thread. Cost
/// per line: one small write the stream buffers and flushes (estimate: a few microseconds, unmeasured).
/// </summary>
public sealed class ServerLogFile : IDisposable
{
    /// <summary>10 MB (plan estimate).</summary>
    public const long DefaultMaxBytes = 10_000_000;
    public const long MinMaxBytes = 10_000;
    public const long MaxMaxBytes = 1_000_000_000;

    /// <summary>The lines kept in memory for the <c>logs</c> command.</summary>
    public const int KeptLines = 200;

    private readonly Queue<string> _kept = new();
    private readonly Func<DateTime> _clock;
    private readonly Action<string>? _error;
    private StreamWriter? _writer;
    private long _length;
    private bool _failed;

    /// <param name="path">The file, or null to keep the lines in memory only.</param>
    /// <param name="maxBytes">The size a file is moved aside at; kept to <see cref="MinMaxBytes"/> to <see cref="MaxMaxBytes"/>.</param>
    /// <param name="error">Where a file problem is reported (once).</param>
    /// <param name="clock">The UTC time lines are stamped with; null: the system clock.</param>
    public ServerLogFile(string? path, long maxBytes = DefaultMaxBytes, Action<string>? error = null, Func<DateTime>? clock = null)
    {
        Path = path;
        MaxBytes = Math.Clamp(maxBytes, MinMaxBytes, MaxMaxBytes);
        _error = error;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public string? Path { get; }

    public long MaxBytes { get; }

    /// <summary>The file was given up after a problem (or none is named): lines are kept in memory only.</summary>
    public bool FileOff => Path is null || _failed;

    /// <summary>How many times the file was moved aside.</summary>
    public int Rotations { get; private set; }

    /// <summary>Stamps and keeps <paramref name="line"/> (made one line), and appends it to the file.</summary>
    public void Write(string line, long tick)
    {
        ArgumentNullException.ThrowIfNull(line);
        var stamped = string.Create(CultureInfo.InvariantCulture, $"{_clock():yyyy-MM-ddTHH:mm:ssZ} tick {tick}: {LogText.Clean(line, 600)}");
        _kept.Enqueue(stamped);
        while (_kept.Count > KeptLines) _kept.Dequeue();
        if (FileOff) return;
        try
        {
            var bytes = Encoding.UTF8.GetByteCount(stamped) + Environment.NewLine.Length;
            if (_writer is null) Open();
            if (_length > 0 && _length + bytes > MaxBytes) Rotate();
            _writer!.WriteLine(stamped);
            _writer.Flush();
            _length += bytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _failed = true;
            Close();
            _error?.Invoke($"the log file {Path} can't be written ({e.GetType().Name}: {LogText.Clean(e.Message, 200)}); lines are kept in memory only");
        }
    }

    /// <summary>The last <paramref name="count"/> lines written since the server started, oldest first.</summary>
    public IReadOnlyList<string> Last(int count) => count <= 0 ? [] : [.. _kept.Skip(Math.Max(0, _kept.Count - count))];

    public void Dispose() => Close();

    private void Open()
    {
        if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path!)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        // Shared for reading and deleting, so the file can be watched, or cleared away, while the server runs.
        var stream = new FileStream(Path!, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
        _length = stream.Length;
        _writer = new StreamWriter(stream, new UTF8Encoding(false));
    }

    private void Rotate()
    {
        Close();
        File.Move(Path!, Path + ".1", overwrite: true);
        Rotations++;
        Open();
    }

    private void Close()
    {
        _writer?.Dispose();
        _writer = null;
    }
}
