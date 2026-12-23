using System.Net;
using System.Text.Json;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Hosting;

/// <summary>Where a server reads and writes characters.</summary>
public enum StoreKind
{
    /// <summary>Through the backend, with the game-server key.</summary>
    Backend,
    /// <summary>In memory, gone when the process stops (scenarios and CI, which have no backend).</summary>
    Memory,
}

/// <summary>The ports both sides fall back to (estimate: unused by common local services).</summary>
public static class OnlinePorts
{
    public const int DefaultTownPort = 24650;
}

/// <summary>
/// A server's configuration, from the file named by <c>--config</c>. The key itself is not here: only the path of
/// the file holding it (<see cref="ServerKey"/> reads it).
/// </summary>
public sealed record ServerConfig
{
    /// <summary>Listens on this address only: localhost unless the file opens it to other PCs (<c>"*"</c> or an IP).</summary>
    public const string DefaultBindAddress = "127.0.0.1";

    public int Port { get; init; } = OnlinePorts.DefaultTownPort;
    public string BindAddress { get; init; } = DefaultBindAddress;
    public Uri? BackendUrl { get; init; }
    public string? KeyFile { get; init; }
    public StoreKind Store { get; init; } = StoreKind.Memory;
    public OnlineLimits Limits { get; init; } = new();
}

/// <summary>
/// What <see cref="ServerConfigReader.Parse"/> found: a config (with a line for every fallback taken), or the error
/// that stops the start, naming the setting.
/// </summary>
public sealed record ServerConfigResult(ServerConfig? Config, string? Error, IReadOnlyList<string> Notes);

/// <summary>
/// Reads a server configuration file (JSON). Each missing value takes its fallback with a note; a value of the wrong
/// type or outside what it can be is an error naming the setting (the limits are sanitized instead, like every
/// tunable, with a note). No message ever holds a value read from the key file.
/// </summary>
public static class ServerConfigReader
{
    public const string Port = "port";
    public const string BindAddress = "bind_address";
    public const string BackendUrl = "backend_url";
    public const string KeyFile = "key_file";
    public const string Store = "store";
    public const string MaxPeers = "max_peers";
    public const string HandshakeTimeoutTicks = "handshake_timeout_ticks";
    public const string LeavingTimeoutTicks = "leaving_timeout_ticks";

    private static readonly string[] Known = [Port, BindAddress, BackendUrl, KeyFile, Store, MaxPeers, HandshakeTimeoutTicks, LeavingTimeoutTicks];

    /// <summary>
    /// <paramref name="json"/> null means no file was named: every value takes its fallback. <paramref name="source"/>
    /// names the file in the messages.
    /// </summary>
    public static ServerConfigResult Parse(string? json, string source)
    {
        var notes = new List<string>();
        if (json is null)
        {
            notes.Add($"no configuration file given; using the defaults (port {OnlinePorts.DefaultTownPort}, bind {ServerConfig.DefaultBindAddress}, store memory)");
            return new ServerConfigResult(new ServerConfig(), null, notes);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            return Fail($"{source} is not valid JSON ({e.Message})");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Fail($"{source} must hold one JSON object");
            var root = doc.RootElement;
            foreach (var p in root.EnumerateObject())
                if (!Known.Contains(p.Name, StringComparer.Ordinal)) notes.Add($"{source}: unknown setting '{p.Name}' ignored");

            if (!ReadInt(root, Port, source, notes, out var port, OnlinePorts.DefaultTownPort, out var error)) return Fail(error);
            if (port is < 1 or > 65535) return Fail($"{source}: {Port} {port} is not a port (1 to 65535)");

            if (!ReadText(root, BindAddress, source, notes, out var bind, ServerConfig.DefaultBindAddress, out error)) return Fail(error);
            if (bind != "*" && !IPAddress.TryParse(bind, out _)) return Fail($"{source}: {BindAddress} '{bind}' is not an IP address or \"*\"");

            if (!ReadText(root, BackendUrl, source, notes, out var urlText, null, out error)) return Fail(error);
            Uri? url = null;
            if (urlText is not null
                && (!Uri.TryCreate(urlText, UriKind.Absolute, out url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)))
                return Fail($"{source}: {BackendUrl} '{urlText}' is not an http or https address");

            if (!ReadText(root, KeyFile, source, notes, out var keyFile, null, out error)) return Fail(error);

            // With a backend address the fallback is the backend, so a forgotten store setting can't silently drop saves.
            var storeFallback = url is null ? "memory" : "backend";
            if (!ReadText(root, Store, source, notes, out var storeText, storeFallback, out error)) return Fail(error);
            StoreKind store;
            switch (storeText)
            {
                case "memory": store = StoreKind.Memory; break;
                case "backend": store = StoreKind.Backend; break;
                default: return Fail($"{source}: {Store} '{storeText}' is not \"backend\" or \"memory\"");
            }
            if (store == StoreKind.Backend && url is null) return Fail($"{source}: {Store} \"backend\" needs {BackendUrl}");
            if (store == StoreKind.Backend && keyFile is null) return Fail($"{source}: {Store} \"backend\" needs {KeyFile} (the path of the file holding the game-server key)");

            var raw = new OnlineLimits();
            if (!ReadInt(root, MaxPeers, source, notes, out var maxPeers, raw.MaxPeers, out error)) return Fail(error);
            if (!ReadInt(root, HandshakeTimeoutTicks, source, notes, out var handshake, raw.HandshakeTimeoutTicks, out error)) return Fail(error);
            if (!ReadInt(root, LeavingTimeoutTicks, source, notes, out var leaving, raw.LeavingTimeoutTicks, out error)) return Fail(error);
            raw = new OnlineLimits { MaxPeers = maxPeers, HandshakeTimeoutTicks = handshake, LeavingTimeoutTicks = leaving };
            var limits = raw.Sanitized();
            if (limits.MaxPeers != raw.MaxPeers) notes.Add($"{source}: {MaxPeers} {raw.MaxPeers} is out of range; using {limits.MaxPeers}");
            if (limits.HandshakeTimeoutTicks != raw.HandshakeTimeoutTicks) notes.Add($"{source}: {HandshakeTimeoutTicks} {raw.HandshakeTimeoutTicks} is out of range; using {limits.HandshakeTimeoutTicks}");
            if (limits.LeavingTimeoutTicks != raw.LeavingTimeoutTicks) notes.Add($"{source}: {LeavingTimeoutTicks} {raw.LeavingTimeoutTicks} is out of range; using {limits.LeavingTimeoutTicks}");

            return new ServerConfigResult(new ServerConfig
            {
                Port = port,
                BindAddress = bind!,
                BackendUrl = url,
                KeyFile = keyFile,
                Store = store,
                Limits = limits,
            }, null, notes);
        }

        ServerConfigResult Fail(string message) => new(null, message, notes);
    }

    private static bool ReadInt(JsonElement root, string name, string source, List<string> notes, out int value, int fallback, out string error)
    {
        error = "";
        value = fallback;
        if (!root.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null)
        {
            notes.Add($"{source}: no {name}; using {fallback}");
            return true;
        }
        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value)) return true;
        error = $"{source}: {name} must be a whole number";
        return false;
    }

    private static bool ReadText(JsonElement root, string name, string source, List<string> notes, out string? value, string? fallback, out string error)
    {
        error = "";
        value = fallback;
        if (!root.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null)
        {
            notes.Add(fallback is null ? $"{source}: no {name}" : $"{source}: no {name}; using \"{fallback}\"");
            return true;
        }
        if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } text)
        {
            value = text.Trim();
            if (value.Length > 0) return true;
        }
        error = $"{source}: {name} must be a non-empty text";
        return false;
    }
}
