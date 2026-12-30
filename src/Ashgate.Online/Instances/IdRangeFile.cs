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

/// <summary>
/// A dungeon process as a later town can find it again: its process id and its start time (Unix milliseconds), so a process that
/// took the id after the dungeon exited isn't mistaken for it.
/// </summary>
public readonly record struct ProcessIdentity(int Pid, long StartedUnixMs)
{
    public bool Valid => Pid > 0 && StartedUnixMs > 0;
}

/// <summary>A held character and the account it belongs to (a same-account join is routed by it after a restart).</summary>
public readonly record struct HeldAccount(Guid Character, Guid Account);

/// <summary>
/// One live dungeon instance as the town's id range file records it: its id ranges, the characters it holds, and what a restarted
/// town needs to take it over (<see cref="InstanceManager.Adopt"/>): its secret's hash, its process, and its characters' accounts.
/// </summary>
public sealed record LiveInstanceRanges(long InstanceId, long PartyId, int Port, IReadOnlyList<IdSpan> Ranges, IReadOnlyList<Guid> Held)
{
    public IReadOnlyList<IdSpan> Ranges { get; init; } = ValueList<IdSpan>.Of(Ranges);
    public IReadOnlyList<Guid> Held { get; init; } = ValueList<Guid>.Of(Held);

    /// <summary>The instance secret's <see cref="Secrets.Hash"/>; null when unknown (a file from before relinking existed).</summary>
    public string? SecretHash { get; init; }

    /// <summary>The instance's process, when the town knew it.</summary>
    public ProcessIdentity? Process { get; init; }

    /// <summary>The held characters' accounts, as far as the town knew them.</summary>
    public IReadOnlyList<HeldAccount> Accounts { get; init; } = ValueList<HeldAccount>.Empty;
}

/// <summary>
/// The town's local file of live dungeon instances and the item id ranges each was handed (plan Decisions, "Item ids"), so a
/// restarted town starts its ids above every range a dungeon may still issue from (<see cref="Above"/>). An instance's entry is
/// written before a range is handed to it and removed once its process is gone. Entries read at start belong to the town that
/// ran before (<see cref="Inherited"/>); a restarted town adopts each into its own (<see cref="Adopt"/>) and drops it like its own
/// once that dungeon is gone. An entry no adopt took is written back unchanged, since its dungeon may still run. Each write replaces
/// the whole file through a temporary file, so a crash mid-write leaves the old one. A removal whose write failed is still gone
/// from this town's entries, so the next write that succeeds leaves it out. Without a path nothing is read or written (the memory
/// store: every id a dungeon saved ends with the town). Cost: one small file write per range handed out, character let go and
/// instance gone (estimate, unmeasured).
/// </summary>
public sealed class IdRangeFile
{
    /// <summary>Version 2 adds each entry's secret hash, process and accounts; version 1 files (without them) are still read.</summary>
    private const int FormatVersion = 2;
    private const int FirstFormatVersion = 1;
    private readonly Dictionary<long, LiveInstanceRanges> _live = [];
    private readonly List<LiveInstanceRanges> _inherited = [];

    /// <param name="path">The file's path (already resolved to the file system); null keeps nothing.</param>
    public IdRangeFile(string? path)
    {
        Path = string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public string? Path { get; }

    /// <summary>This town's live instances with a range (adopted ones included).</summary>
    public IReadOnlyCollection<LiveInstanceRanges> Live => _live.Values;

    /// <summary>The instances the file held when this town started that no <see cref="Adopt"/> took yet.</summary>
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

    /// <summary>
    /// <paramref name="inherited"/> (one of <see cref="Inherited"/>) is this town's now, as <paramref name="entry"/> (its instance id may
    /// differ), and the file is written. False, with nothing changed, when the write failed.
    /// </summary>
    public bool TryAdopt(LiveInstanceRanges inherited, LiveInstanceRanges entry, out string? error)
    {
        ArgumentNullException.ThrowIfNull(inherited);
        ArgumentNullException.ThrowIfNull(entry);
        var at = _inherited.IndexOf(inherited);
        if (at < 0 || _live.ContainsKey(entry.InstanceId)) throw new InvalidOperationException($"entry {inherited.InstanceId} isn't an inherited one, or {entry.InstanceId} is live");
        _inherited.RemoveAt(at);
        _live[entry.InstanceId] = entry;
        if (TryWrite(out error)) return true;
        _live.Remove(entry.InstanceId);
        _inherited.Insert(at, inherited);
        return false;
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

    /// <summary>
    /// Drops the instance's entry (its process is gone) and writes the file. False when the write failed: the entry is gone from this
    /// town's anyway, so the next write that succeeds leaves it out. True when it had none.
    /// </summary>
    public bool TryRemove(long instanceId, out string? error)
    {
        error = null;
        if (!_live.Remove(instanceId)) return true;
        return TryWrite(out error);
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
                if (e.SecretHash is { } hash) w.WriteString("secret_hash", hash);
                if (e.Process is { Valid: true } process)
                {
                    w.WriteNumber("pid", process.Pid);
                    w.WriteNumber("started_ms", process.StartedUnixMs);
                }
                w.WriteStartArray("accounts");
                foreach (var a in e.Accounts)
                {
                    w.WriteStartArray();
                    w.WriteStringValue(a.Character);
                    w.WriteStringValue(a.Account);
                    w.WriteEndArray();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The file's entries, or null for anything but this format (or version 1) with valid ranges.</summary>
    internal static List<LiveInstanceRanges>? Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var v) || !v.TryGetInt32(out var version)
                || version is not (FormatVersion or FirstFormatVersion)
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
                var entry = new LiveInstanceRanges(instance, party, port, ranges, held);
                if (version == FormatVersion)
                {
                    if (ReadExtras(e, entry) is not { } full) return null;
                    entry = full;
                }
                entries.Add(entry);
            }
            return entries;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Version 2's optional parts: each one present must be well formed.
    private static LiveInstanceRanges? ReadExtras(JsonElement e, LiveInstanceRanges entry)
    {
        string? hash = null;
        if (e.TryGetProperty("secret_hash", out var s))
        {
            if (s.ValueKind != JsonValueKind.String || s.GetString() is not { Length: Secrets.TextLength } text || !text.All(Uri.IsHexDigit)) return null;
            hash = text;
        }
        ProcessIdentity? process = null;
        var hasPid = e.TryGetProperty("pid", out var pid);
        var hasStart = e.TryGetProperty("started_ms", out var started);
        if (hasPid != hasStart) return null;
        if (hasPid)
        {
            if (!pid.TryGetInt32(out var p) || !started.TryGetInt64(out var at)) return null;
            process = new ProcessIdentity(p, at);
            if (!process.Value.Valid) return null;
        }
        var accounts = new List<HeldAccount>();
        if (e.TryGetProperty("accounts", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array) return null;
            foreach (var a in list.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() != 2 || a[0].ValueKind != JsonValueKind.String || a[1].ValueKind != JsonValueKind.String
                    || !Guid.TryParse(a[0].GetString(), out var character) || !Guid.TryParse(a[1].GetString(), out var account)) return null;
                accounts.Add(new HeldAccount(character, account));
            }
        }
        return entry with { SecretHash = hash, Process = process, Accounts = ValueList<HeldAccount>.Of(accounts) };
    }
}
