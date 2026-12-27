using System.Text.Json;

namespace Ashgate.Online.Hosting;

/// <summary>Where the client connects (<c>user://online.json</c>).</summary>
public sealed record ClientConfig
{
    public const string DefaultAddress = "127.0.0.1";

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

    public string Address { get; init; } = DefaultAddress;
    public int Port { get; init; } = OnlinePorts.DefaultTownPort;
    public int AnswerTimeoutMs { get; init; } = DefaultAnswerTimeoutMs;
    public int JoinTimeoutMs { get; init; } = DefaultJoinTimeoutMs;
    public int EnterWorldBudgetMs { get; init; } = DefaultEnterWorldBudgetMs;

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
    public const string Address = "address";
    public const string Port = "port";
    public const string AnswerTimeoutMs = "answer_timeout_ms";
    public const string JoinTimeoutMs = "join_timeout_ms";
    public const string EnterWorldBudgetMs = "enter_world_budget_ms";
    public const string BackendUrl = "backend_url";

    /// <summary><paramref name="json"/> null means there is no file.</summary>
    public static ClientConfig Parse(string? json, string source, out IReadOnlyList<string> notes)
    {
        var lines = new List<string>();
        notes = lines;
        var fallback = new ClientConfig();
        if (json is null)
        {
            lines.Add($"no {source}; connecting to {fallback.Address}:{fallback.Port}");
            return fallback;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            lines.Add($"{source} is not valid JSON; connecting to {fallback.Address}:{fallback.Port}");
            return fallback;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                lines.Add($"{source} must hold one JSON object; connecting to {fallback.Address}:{fallback.Port}");
                return fallback;
            }
            var root = doc.RootElement;

            var address = fallback.Address;
            if (!root.TryGetProperty(Address, out var a) || a.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {Address}; using {address}");
            else if (a.ValueKind == JsonValueKind.String && a.GetString()?.Trim() is { Length: > 0 and <= ClientConfig.MaxAddressLength } text
                     && !text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
                address = text;
            else
                lines.Add($"{source}: {Address} is not a host name or IP address; using {address}");

            var port = fallback.Port;
            if (!root.TryGetProperty(Port, out var p) || p.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {Port}; using {port}");
            else if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var value) && value is >= 1 and <= 65535)
                port = value;
            else
                lines.Add($"{source}: {Port} is not a port (1 to 65535); using {port}");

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

            Uri? backend = null;
            if (!root.TryGetProperty(BackendUrl, out var b) || b.ValueKind == JsonValueKind.Null)
                lines.Add($"{source}: no {BackendUrl}; using the game's setting");
            else if (b.ValueKind != JsonValueKind.String || !ClientConfig.TryBackendUrl(b.GetString()?.Trim(), out backend))
                // The value isn't quoted: a key pasted in by mistake would land in the log.
                lines.Add($"{source}: {BackendUrl} is not an absolute http or https address without user info, query or fragment; using the game's setting");

            return new ClientConfig { Address = address, Port = port, AnswerTimeoutMs = timeout, JoinTimeoutMs = join, EnterWorldBudgetMs = budget, BackendUrl = backend };
        }
    }
}
