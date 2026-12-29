using System.Text.Json;
using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Instances;

/// <summary>Item ids <see cref="First"/> to <see cref="End"/> − 1, handed to one dungeon.</summary>
public readonly record struct IdSpan(long First, long Count)
{
    public long End => First + Count;

    public bool Valid => First >= 1 && First <= ItemIdAuthority.MaxItemId && Count >= 1 && Count <= ItemIdAuthority.MaxNext - First;
}

/// <summary>One live dungeon instance as the town's id range file records it: its id ranges and the characters it holds.</summary>
public sealed record LiveInstanceRanges(long InstanceId, long PartyId, int Port, IReadOnlyList<IdSpan> Ranges, IReadOnlyList<Guid> Held)
{
    public IReadOnlyList<IdSpan> Ranges { get; init; } = ValueList<IdSpan>.Of(Ranges);
    public IReadOnlyList<Guid> Held { get; init; } = ValueList<Guid>.Of(Held);
}

/// <summary>
/// The town's local file of live dungeon instances and the item id ranges each was handed (plan Decisions, "Item ids"), so a
/// restarted town starts its ids above every range a dungeon may still issue from (<see cref="Above"/>). An instance's entry is
/// written before a range is handed to it and removed once its process is gone. Entries read at start belong to the town that
/// ran before (<see cref="Inherited"/>) and are written back unchanged, since their dungeons may still run. Each write replaces
/// the whole file through a temporary file, so a crash mid-write leaves the old one. Without a path nothing is read or written
/// (the memory store: every id a dungeon saved ends with the town). Cost: one small file write per range handed out, character
/// let go and instance gone (estimate, unmeasured).
/// </summary>
public sealed class IdRangeFile
{
    private const int FormatVersion = 1;
    private readonly Dictionary<long, LiveInstanceRanges> _live = [];
    private readonly List<LiveInstanceRanges> _inherited = [];

    /// <param name="path">The file's path (already resolved to the file system); null keeps nothing.</param>
    public IdRangeFile(string? path)
    {
        Path = string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public string? Path { get; }

    /// <summary>This town's live instances with a range.</summary>
    public IReadOnlyCollection<LiveInstanceRanges> Live => _live.Values;

    /// <summary>The instances the file held when this town started.</summary>
    public IReadOnlyList<LiveInstanceRanges> Inherited => _inherited;

    /// <summary>The lowest id above every recorded range, this town's and inherited ones; 1 when there is none.</summary>
    public long Above => _live.Values.Concat(_inherited).SelectMany(e => e.Ranges).Select(r => r.End).DefaultIfEmpty(1).Max();

    public LiveInstanceRanges? Find(long instanceId) => _live.GetValueOrDefault(instanceId);

    /// <summary>
    /// Reads the file once, before any entry is put: a missing file holds no instance. False, with the reason, for a file that
    /// can't be read or isn't one this town wrote; the town then can't know which ids dungeons still hold and must not start.
    /// </summary>
    public bool TryLoad(out string? error)
    {
        error = null;
        if (Path is null || !File.Exists(Path)) return true;
        string text;
        try
        {
            text = File.ReadAllText(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = $"the id range file {Path} can't be read ({e.GetType().Name})";
            return false;
        }
        if (Parse(text) is not { } entries)
        {
            error = $"the id range file {Path} isn't one the town wrote; move it away only once no dungeon process of the last town runs";
            return false;
        }
        _inherited.Clear();
        _inherited.AddRange(entries);
        return true;
    }

    /// <summary>Records <paramref name="entry"/> (replacing the instance's last one) and writes the file. False, with nothing changed, when the write failed.</summary>
    public bool TryPut(LiveInstanceRanges entry, out string? error)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var old = _live.GetValueOrDefault(entry.InstanceId);
        _live[entry.InstanceId] = entry;
        if (TryWrite(out error)) return true;
        if (old is null) _live.Remove(entry.InstanceId);
        else _live[entry.InstanceId] = old;
        return false;
    }

    /// <summary>Drops the instance's entry and writes the file. False, with the entry kept, when the write failed; true when it had none.</summary>
    public bool TryRemove(long instanceId, out string? error)
    {
        error = null;
        if (!_live.Remove(instanceId, out var old)) return true;
        if (TryWrite(out error)) return true;
        _live[instanceId] = old;
        return false;
    }

    private bool TryWrite(out string? error)
    {
        error = null;
        if (Path is null) return true;
        var temp = Path + ".tmp";
        try
        {
            if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllText(temp, Format(_inherited.Concat(_live.Values.OrderBy(e => e.InstanceId))));
            File.Move(temp, Path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            error = $"the id range file {Path} can't be written ({e.GetType().Name}: {e.Message})";
            return false;
        }
    }

    private static string Format(IEnumerable<LiveInstanceRanges> entries)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", FormatVersion);
            w.WriteStartArray("instances");
            foreach (var e in entries)
            {
                w.WriteStartObject();
                w.WriteNumber("instance", e.InstanceId);
                w.WriteNumber("party", e.PartyId);
                w.WriteNumber("port", e.Port);
                w.WriteStartArray("ranges");
                foreach (var r in e.Ranges)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(r.First);
                    w.WriteNumberValue(r.Count);
                    w.WriteEndArray();
                }
                w.WriteEndArray();
                w.WriteStartArray("held");
                foreach (var c in e.Held) w.WriteStringValue(c);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The file's entries, or null for anything but this format with valid ranges.</summary>
    internal static List<LiveInstanceRanges>? Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var v) || !v.TryGetInt32(out var version) || version != FormatVersion
                || !root.TryGetProperty("instances", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var entries = new List<LiveInstanceRanges>();
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("instance", out var id) || !id.TryGetInt64(out var instance)
                    || !e.TryGetProperty("party", out var p) || !p.TryGetInt64(out var party) || !e.TryGetProperty("port", out var po) || !po.TryGetInt32(out var port)
                    || !e.TryGetProperty("ranges", out var rs) || rs.ValueKind != JsonValueKind.Array
                    || !e.TryGetProperty("held", out var hs) || hs.ValueKind != JsonValueKind.Array) return null;
                var ranges = new List<IdSpan>();
                foreach (var r in rs.EnumerateArray())
                {
                    if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() != 2 || !r[0].TryGetInt64(out var first) || !r[1].TryGetInt64(out var count)) return null;
                    var span = new IdSpan(first, count);
                    if (!span.Valid) return null;
                    ranges.Add(span);
                }
                var held = new List<Guid>();
                foreach (var h in hs.EnumerateArray())
                {
                    if (h.ValueKind != JsonValueKind.String || !Guid.TryParse(h.GetString(), out var c)) return null;
                    held.Add(c);
                }
                entries.Add(new LiveInstanceRanges(instance, party, port, ranges, held));
            }
            return entries;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
