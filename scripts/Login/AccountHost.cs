using System;
using System.Linq;
using Ashgate.BackendClient;
using Godot;

namespace Ashgate.Login;

/// <summary>
/// Autoload. Holds the process's one <see cref="IAccountService"/>, made on first use and disposed when the game exits.
/// A normal run talks to the backend at <see cref="BaseUrlSetting"/>; a scenario run gets a
/// <see cref="FakeAccountService"/> instead, so no scenario reaches the network.
/// </summary>
public partial class AccountHost : Node
{
    /// <summary>Project setting with the backend's address; <c>override.cfg</c> next to the game can change it.</summary>
    public const string BaseUrlSetting = "ashgate/backend/base_url";

    /// <summary>Used when <see cref="BaseUrlSetting"/> is missing or not an http(s) address: the backend's local default.</summary>
    public const string DefaultBaseUrl = "http://127.0.0.1:5277/";

    private static IAccountService? _service;

    public static IAccountService Service => _service ??= CreateDefault();

    /// <summary>Puts <paramref name="service"/> in place of the current one (scenarios), disposing the old one.</summary>
    public static void Use(IAccountService service)
    {
        var old = _service;
        _service = service;
        if (old != service) old?.Dispose();
    }

    public override void _ExitTree()
    {
        _service?.Dispose();
        _service = null;
    }

    private static IAccountService CreateDefault()
    {
        // A server never acts as a player: it reads characters with its own key, and checks joins with the joining player's session.
        if (Online.OnlineArgs.IsServerRun(Online.OnlineArgs.UserArgs()))
            throw new InvalidOperationException("a server process never builds a player backend client (AccountHost.Service)");
        if (Testing.ScenarioRunner.IsTestRun) return new FakeAccountService();
        return new BackendAccountService(new PlayerBackendClient(new BackendClientOptions { BaseUrl = BaseUrl() }));
    }

    /// <summary>
    /// The backend's address: <c>backend_url</c> in the client's <c>user://online.json</c> (so a player can be pointed at
    /// another backend without a new build), else <see cref="BaseUrlSetting"/>, else <see cref="DefaultBaseUrl"/> with a warning.
    /// </summary>
    public static Uri BaseUrl()
    {
        string? json = null;
        if (FileAccess.FileExists(Online.ClientConnection.ConfigPath)) json = FileAccess.GetFileAsString(Online.ClientConnection.ConfigPath);
        var file = Online.Hosting.ClientConfigReader.Parse(json, Online.ClientConnection.ConfigPath, out var notes);
        foreach (var note in notes.Where(n => n.Contains(Online.Hosting.ClientConfigReader.BackendUrl, StringComparison.Ordinal))) GD.Print($"[login] {note}");
        if (file.BackendUrl is { } fromFile) return fromFile;
        var value = ProjectSettings.GetSetting(BaseUrlSetting, DefaultBaseUrl);
        if (value.VariantType == Variant.Type.String && Online.Hosting.ClientConfig.TryBackendUrl(value.AsString(), out var url)) return url;
        // The value isn't printed: a key pasted into the setting by mistake would land in the log.
        GD.PushWarning($"[login] {BaseUrlSetting} is not an absolute http or https address without user info, query or fragment; using {DefaultBaseUrl}");
        return new Uri(DefaultBaseUrl);
    }
}
