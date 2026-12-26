using System;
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

    /// <summary>The backend's address from <see cref="BaseUrlSetting"/>, or <see cref="DefaultBaseUrl"/> with a warning.</summary>
    public static Uri BaseUrl()
    {
        var value = ProjectSettings.GetSetting(BaseUrlSetting, DefaultBaseUrl);
        if (value.VariantType == Variant.Type.String && IsUsable(value.AsString(), out var url)) return url;
        // The value isn't printed: a key pasted into the setting by mistake would land in the log.
        GD.PushWarning($"[login] {BaseUrlSetting} is not an absolute http or https address without user info, query or fragment; using {DefaultBaseUrl}");
        return new Uri(DefaultBaseUrl);
    }

    private static bool IsUsable(string text, out Uri url)
    {
        url = null!;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0) return false;
        url = parsed;
        return true;
    }
}
