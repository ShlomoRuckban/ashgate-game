using System;
using System.Linq;
using Godot;

namespace Ashgate.Steam;

/// <summary>
/// Autoload. Starts Steam once at boot under <see cref="AppIdSetting"/> (Valve's free test app 480 by default) and
/// logs the result once: the Steam user's id, or "Steam not available" with the reason, after which the game goes on
/// without Steam (dev login). Only the user id and persona name are read: no achievements, stats, overlay or store
/// features. A scenario run never touches the real Steam client; scenarios pass a fake to <see cref="Restart"/>.
/// </summary>
public partial class SteamHost : Node
{
    /// <summary>Project setting with the Steam app id; <c>override.cfg</c> next to the game can change it.</summary>
    public const string AppIdSetting = "ashgate/steam/app_id";

    /// <summary>Used when <see cref="AppIdSetting"/> is missing or not a positive whole number: Valve's test app.</summary>
    public const uint DefaultAppId = 480;

    public const string NotAvailableText = "Steam not available";

    public const string ScenarioRunReason = "scenario run";

    /// <summary>The last start's result; null before the first.</summary>
    public static SteamStart? Current { get; private set; }

    public static bool Running => Current is { Ok: true };

    /// <summary>The persona name while Steam runs, else null.</summary>
    public static string? PersonaName => Current is { Ok: true, PersonaName.Length: > 0 } c ? c.PersonaName : null;

    /// <summary>"Steam not available" lines logged by this process (one per failed start).</summary>
    public static int NotAvailableLogs { get; private set; }

    /// <summary>Raised after every start (the boot one included), so a screen already up can show the new state.</summary>
    public static event Action? Changed;

    private static ISteamApi? _api;

    public override void _Ready()
    {
        // Callbacks keep flowing while the tree is paused (the system menu).
        ProcessMode = ProcessModeEnum.Always;
        Restart(OS.GetCmdlineUserArgs().Contains("--scenario") ? null : new SteamworksApi());
    }

    public override void _Process(double delta)
    {
        if (Running) _api?.RunCallbacks();
    }

    public override void _ExitTree() => Stop();

    /// <summary>Shuts down the current start, if any, and starts <paramref name="api"/>; null means "no Steam in this run".</summary>
    public static void Restart(ISteamApi? api)
    {
        Stop();
        var appId = AppId();
        var start = api?.Start(appId) ?? SteamStart.Unavailable(ScenarioRunReason);
        _api = start.Ok ? api : null;
        Current = start;
        if (start.Ok)
        {
            GD.Print($"[steam] Steam running: app {start.AppId}, user {start.UserId}");
        }
        else
        {
            NotAvailableLogs++;
            GD.Print($"[steam] {NotAvailableText} ({start.Reason}); going on without Steam");
        }
        Changed?.Invoke();
    }

    private static void Stop()
    {
        if (Running) _api?.Shutdown();
        _api = null;
        Current = null;
    }

    /// <summary>The app id from <see cref="AppIdSetting"/>, or <see cref="DefaultAppId"/> with a warning.</summary>
    public static uint AppId()
    {
        var value = ProjectSettings.GetSetting(AppIdSetting, (long)DefaultAppId);
        if (value.VariantType == Variant.Type.Int && value.AsInt64() is > 0 and <= uint.MaxValue) return (uint)value.AsInt64();
        GD.PushWarning($"[steam] {AppIdSetting} is {value.VariantType} {value}, not a positive whole number; using {DefaultAppId}");
        return DefaultAppId;
    }
}
