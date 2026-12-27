namespace Ashgate.Online.Diagnostics;

/// <summary>
/// Which data version refusals get a warning line: one per distinct version, at most <see cref="MaxPerWindow"/> per window and
/// <see cref="MaxPerSource"/> of them from one source (a peer address on the server; the server on a client), so one client
/// sending made-up versions can't keep a real mismatched player from being named. The first warning of each window carries
/// the file digests. Memory: at most <see cref="MaxPerWindow"/> versions and sources, cleared each window.
/// </summary>
public sealed class DataRefusalWarnings(long windowTicks, int maxPerWindow = DataRefusalWarnings.DefaultMaxPerWindow, int maxPerSource = DataRefusalWarnings.DefaultMaxPerSource)
{
    public const int DefaultMaxPerWindow = 8;
    public const int DefaultMaxPerSource = 2;

    private readonly HashSet<string> _versions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _bySource = new(StringComparer.Ordinal);
    private long _windowStart = long.MinValue;

    public long WindowTicks { get; set; } = Math.Max(1, windowTicks);

    public int MaxPerWindow { get; } = Math.Max(1, maxPerWindow);

    public int MaxPerSource { get; } = Math.Max(1, maxPerSource);

    /// <summary>
    /// Whether the refusal of <paramref name="version"/> from <paramref name="source"/> at <paramref name="tick"/> gets a line;
    /// <paramref name="withDigests"/> is true for the window's first.
    /// </summary>
    public bool ShouldWarn(string source, string version, long tick, out bool withDigests)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(version);
        withDigests = false;
        if (_windowStart == long.MinValue || tick - _windowStart >= WindowTicks)
        {
            _versions.Clear();
            _bySource.Clear();
            _windowStart = tick;
        }
        if (_versions.Count >= MaxPerWindow || _versions.Contains(version)) return false;
        var fromSource = _bySource.GetValueOrDefault(source);
        if (fromSource >= MaxPerSource) return false;
        _versions.Add(version);
        _bySource[source] = fromSource + 1;
        withDigests = _versions.Count == 1;
        return true;
    }
}
