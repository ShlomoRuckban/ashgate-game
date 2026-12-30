using System.Text.Json;

namespace Ashgate.Online.Hosting;

/// <summary>A game world the client can connect to, as the server select screen lists it: the screen shows only the name.</summary>
public sealed record ServerEntry(string Name, string Address, int Port);

/// <summary>Where the client connects (<c>user://online.json</c>).</summary>
public sealed record ClientConfig
{
    public const string DefaultAddress = "127.0.0.1";

    /// <summary>The name of the one server read from the old <c>address</c>/<c>port</c> keys, or of the fallback server.</summary>
    public const string DefaultServerName = "Local server";

    /// <summary>Server names are user data shown on screen: longer ones are cut.</summary>
    public const int MaxServerNameLength = 32;

    /// <summary>Servers past this many are left out of the list.</summary>
    public const int MaxServers = 16;

    public static readonly ServerEntry DefaultServer = new(DefaultServerName, DefaultAddress, OnlinePorts.DefaultTownPort);

    /// <summary>The longest host name DNS allows.</summary>
    public const int MaxAddressLength = 253;

    /// <summary>
    /// How long the hello waits for its answer, in real time (estimate): the handshake runs at the network's pace, not
    /// the game's, which scenarios run faster than real time.
    /// </summary>
    public const int DefaultAnswerTimeoutMs = 10_000;
    public const int MinAnswerTimeoutMs = 1_000;
    public const int MaxAnswerTimeoutMs = 120_000;

    /// <summary>
    /// How long a join waits for the town's answer, in real time (estimate): the town checks the session with the backend
    /// (two calls of up to 10 s each) and reads the character before it answers.
    /// </summary>
    public const int DefaultJoinTimeoutMs = 30_000;

    /// <summary>
    /// How long one Enter world press may take, its retries and their waits included (estimate), counted from frame
    /// deltas. Long enough for a slow healthy join (the town's two backend calls of up to 10 s and a read) and for three
    /// unanswered hellos with their waits (33 s), so with defaults those end with their own reason.
    /// </summary>
    public const int DefaultEnterWorldBudgetMs = 35_000;
    public const int MinEnterWorldBudgetMs = 1_000;
    public const int MaxEnterWorldBudgetMs = 120_000;

    /// <summary>
    /// How long the player stays in the town or a dungeon before the next travel counts its legs afresh (estimate), counted in
    /// game ticks: longer than a dungeon that keeps dropping the player stays up, so a town and dungeon that keep sending the
    /// character back and forth stop at <c>WorldTravel.MaxLegs</c>.
    /// </summary>
    public const int DefaultTravelSettleMs = 60_000;
    public const int MinTravelSettleMs = 1_000;
    public const int MaxTravelSettleMs = 600_000;

    /// <summary>The servers the server select screen lists, in file order; never empty.</summary>
    public IReadOnlyList<ServerEntry> Servers { get; init; } = [DefaultServer];
    public int AnswerTimeoutMs { get; init; } = DefaultAnswerTimeoutMs;
    public int JoinTimeoutMs { get; init; } = DefaultJoinTimeoutMs;
    public int EnterWorldBudgetMs { get; init; } = DefaultEnterWorldBudgetMs;
    public int TravelSettleMs { get; init; } = DefaultTravelSettleMs;

    /// <summary>The backend's address for the login, or null: the game's project setting is used then.</summary>
    public Uri? BackendUrl { get; init; }

    /// <summary>An absolute http or https address without user info, query or fragment (a key pasted in by mistake has none of those shapes).</summary>
    public static bool TryBackendUrl(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? url)
    {
        url = null;
        if (text is null || !Uri.TryCreate(text, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0) return false;
        url = parsed;
        return true;
    }
}

/// <summary>
/// Reads the client's connection file. The client always starts: a missing file, a missing value or a bad one takes
/// its fallback, each with a note.
/// </summary>
public static class ClientConfigReader
{
    public const string Servers = "servers";
    public const string Name = "name";
    public const string Address = "address";
    public const string Port = "port";
    public const string AnswerTimeoutMs = "answer_timeout_ms";
    public const string JoinTimeoutMs = "join_timeout_ms";
    public const string EnterWorldBudgetMs = "enter_world_budget_ms";
    public const string TravelSettleMs = "travel_settle_ms";
    public const string BackendUrl = "backend_url";

    /// <summary><paramref name="json"/> null means there is no file.</summary>
    public static ClientConfig Parse(string? json, string source, out IReadOnlyList<string> notes)
    {
        var lines = new List<string>();
        notes = lines;
        var fallback = new ClientConfig();
        var only = ClientConfig.DefaultServer;
        if (json is null)
        {
            lines.Add($"no {source}; connecting to {only.Address}:{only.Port}");
            return fallback;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            lines.Add($"{source} is not valid JSON; connecting to {only.Address}:{only.Port}");
            return fallback;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                lines.Add($"{source} must hold one JSON object; connecting to {only.Address}:{only.Port}");
                return fallback;
            }
            var root = doc.RootElement;

            var servers = root.TryGetProperty(Servers, out var list) && list.ValueKind != JsonValueKind.Null
                ? ReadServers(list, root, source, lines)
                : [ReadOldServer(root, source, lines)];

            var timeout = fallback.AnswerTimeoutMs;
            if (!root.TryGetProperty(AnswerTimeoutMs, out var t) || t.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {AnswerTimeoutMs}; using {timeout}");
            else if (t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var ms) && ms is >= ClientConfig.MinAnswerTimeoutMs and <= ClientConfig.MaxAnswerTimeoutMs)
                timeout = ms;
            else
                lines.Add($"{source}: {AnswerTimeoutMs} is not {ClientConfig.MinAnswerTimeoutMs} to {ClientConfig.MaxAnswerTimeoutMs} ms; using {timeout}");

            var join = fallback.JoinTimeoutMs;
            if (!root.TryGetProperty(JoinTimeoutMs, out var j) || j.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {JoinTimeoutMs}; using {join}");
            else if (j.ValueKind == JsonValueKind.Number && j.TryGetInt32(out var jms) && jms is >= ClientConfig.MinAnswerTimeoutMs and <= ClientConfig.MaxAnswerTimeoutMs)
                join = jms;
            else
                lines.Add($"{source}: {JoinTimeoutMs} is not {ClientConfig.MinAnswerTimeoutMs} to {ClientConfig.MaxAnswerTimeoutMs} ms; using {join}");

            var budget = fallback.EnterWorldBudgetMs;
            if (!root.TryGetProperty(EnterWorldBudgetMs, out var e) || e.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {EnterWorldBudgetMs}; using {budget}");
            else if (e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var ems) && double.IsFinite(ems))
            {
                budget = (int)Math.Round(Math.Clamp(ems, ClientConfig.MinEnterWorldBudgetMs, ClientConfig.MaxEnterWorldBudgetMs));
                if (budget != ems) lines.Add($"{source}: {EnterWorldBudgetMs} {ems} is not a whole {ClientConfig.MinEnterWorldBudgetMs} to {ClientConfig.MaxEnterWorldBudgetMs} ms; using {budget}");
            }
            else
                lines.Add($"{source}: {EnterWorldBudgetMs} is not a number of ms; using {budget}");

            var settle = fallback.TravelSettleMs;
            if (!root.TryGetProperty(TravelSettleMs, out var s) || s.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {TravelSettleMs}; using {settle}");
            else if (s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var sms) && sms is >= ClientConfig.MinTravelSettleMs and <= ClientConfig.MaxTravelSettleMs)
                settle = sms;
            else
                lines.Add($"{source}: {TravelSettleMs} is not {ClientConfig.MinTravelSettleMs} to {ClientConfig.MaxTravelSettleMs} ms; using {settle}");

            Uri? backend = null;
            if (!root.TryGetProperty(BackendUrl, out var b) || b.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {BackendUrl}; using the game's setting");
            else if (b.ValueKind != JsonValueKind.String || !ClientConfig.TryBackendUrl(b.GetString()?.Trim(), out backend))
                // The value isn't quoted: a key pasted in by mistake would land in the log.
                lines.Add($"{source}: {BackendUrl} is not an absolute http or https address without user info, query or fragment; using the game's setting");

            return new ClientConfig { Servers = servers, AnswerTimeoutMs = timeout, JoinTimeoutMs = join, EnterWorldBudgetMs = budget, TravelSettleMs = settle,
                BackendUrl = backend };
        }
    }

    // A file from before the server list: its address and port are the one server, each falling back on its own.
    private static ServerEntry ReadOldServer(JsonElement root, string source, List<string> lines)
    {
        var fallback = ClientConfig.DefaultServer;
        var address = fallback.Address;
        if (!root.TryGetProperty(Address, out var a) || a.ValueKind == JsonValueKind.Null)
            lines.Add($"{source}: no {Address}; using {address}");
        else if (TryAddress(a, out var text))
            address = text;
        else
            lines.Add($"{source}: {Address} is not a host name or IP address; using {address}");

        var port = fallback.Port;
        if (!root.TryGetProperty(Port, out var p) || p.ValueKind == JsonValueKind.Null)
            lines.Add($"{source}: no {Port}; using {port}");
        else if (TryPort(p, out var value))
            port = value;
        else
            lines.Add($"{source}: {Port} is not a port (1 to 65535); using {port}");
        return fallback with { Address = address, Port = port };
    }

    // A bad entry is left out; a list with no usable entry is the one default server, so the select screen never shows empty.
    private static IReadOnlyList<ServerEntry> ReadServers(JsonElement list, JsonElement root, string source, List<string> lines)
    {
        var fallback = ClientConfig.DefaultServer;
        if (root.TryGetProperty(Address, out _) || root.TryGetProperty(Port, out _))
            lines.Add($"{source}: {Address} and {Port} are ignored, {Servers} is set");
        if (list.ValueKind != JsonValueKind.Array)
        {
            lines.Add($"{source}: {Servers} is not a list; using {fallback.Address}:{fallback.Port}");
            return [fallback];
        }
        var servers = new List<ServerEntry>();
        var index = 0;
        foreach (var item in list.EnumerateArray())
        {
            index++;
            var at = $"{source}: {Servers} entry {index}";
            if (servers.Count == ClientConfig.MaxServers)
            {
                lines.Add($"{source}: {Servers} holds more than {ClientConfig.MaxServers} entries; the rest are left out");
                break;
            }
            if (item.ValueKind != JsonValueKind.Object)
            {
                lines.Add($"{at} is not an object; left out");
                continue;
            }
            if (!item.TryGetProperty(Address, out var a) || !TryAddress(a, out var address))
            {
                lines.Add($"{at}: {Address} is missing or not a host name or IP address; left out");
                continue;
            }
            var port = fallback.Port;
            if (!item.TryGetProperty(Port, out var p) || p.ValueKind == JsonValueKind.Null)
                lines.Add($"{at}: no {Port}; using {port}");
            else if (TryPort(p, out var value))
                port = value;
            else
            {
                lines.Add($"{at}: {Port} is not a port (1 to 65535); left out");
                continue;
            }
            var name = item.TryGetProperty(Name, out var n) && n.ValueKind == JsonValueKind.String ? CleanName(n.GetString()) : "";
            if (name.Length == 0)
            {
                name = $"Server {index}";
                lines.Add($"{at}: no usable {Name}; using {name}");
            }
            servers.Add(new ServerEntry(name, address, port));
        }
        if (servers.Count > 0) return servers;
        lines.Add($"{source}: {Servers} has no usable entry; using {fallback.Address}:{fallback.Port}");
        return [fallback];
    }

    /// <summary>
    /// A server name fit to show: control and format characters (line breaks, direction marks) removed, trimmed, and cut to
    /// <see cref="ClientConfig.MaxServerNameLength"/> characters without splitting a character pair. Empty if nothing is left.
    /// </summary>
    public static string CleanName(string? text)
    {
        if (text is null) return "";
        var kept = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
            if (!char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format) kept.Append(c);
        var name = kept.ToString().Trim();
        if (name.Length <= ClientConfig.MaxServerNameLength) return name;
        var cut = char.IsHighSurrogate(name[ClientConfig.MaxServerNameLength - 1]) ? ClientConfig.MaxServerNameLength - 1 : ClientConfig.MaxServerNameLength;
        return name[..cut].TrimEnd();
    }

    private static bool TryAddress(JsonElement value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? address)
    {
        address = value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: > 0 and <= ClientConfig.MaxAddressLength } text
                  && !text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ? text : null;
        return address is not null;
    }

    private static bool TryPort(JsonElement value, out int port)
    {
        port = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out port) && port is >= 1 and <= 65535;
    }
}
