using System;
using System.Linq;
using Ashgate.Online;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Steam;

/// <summary>
/// Autoload. Starts Steam once at boot under <see cref="AppIdSetting"/> (Valve's free test app 480 by default) and
/// logs the result once: the Steam user's id, or "Steam not available" with the reason, after which the game goes on
/// without Steam (dev login). Only the user id and persona name are read: no achievements, stats, overlay or store
/// features. Steam starts only in a windowed run or with <c>-- --steam</c>, never in a test or tool run
/// (<see cref="ScenarioRunner.IsTestRun"/>), a bot run (<c>-- --bot</c>) or a server run (<c>-- --server</c>); scenarios pass a
/// fake to <see cref="Restart"/>.
/// </summary>
public partial class SteamHost : Node
{
    /// <summary>Project setting with the Steam app id; <c>override.cfg</c> next to the game can change it.</summary>
    public const string AppIdSetting = "ashgate/steam/app_id";

    /// <summary>Used when <see cref="AppIdSetting"/> is missing or not a positive whole number: Valve's test app.</summary>
    public const uint DefaultAppId = 480;

    /// <summary>User argument that starts Steam in a headless run.</summary>
    public const string SteamArg = "--steam";

    public const string NotAvailableText = "Steam not available";

    public const string TestRunReason = "test run";

    public const string ServerRunReason = "server run";

    public const string BotRunReason = "bot run";

    public const string HeadlessReason = "headless run without -- --steam";

    /// <summary>The last start's result; null before the first.</summary>
    public static SteamStart? Current { get; private set; }

    public static bool Running => Current is { Ok: true };

    /// <summary>The persona name while Steam runs, else null.</summary>
    public static string? PersonaName => Current is { Ok: true, PersonaName.Length: > 0 } c ? c.PersonaName : null;

    /// <summary>"Steam not available" lines logged by this process (one per failed start).</summary>
    public static int NotAvailableLogs { get; private set; }

    /// <summary>"Steam callbacks failed" lines logged by this process (one per start whose callbacks threw).</summary>
    public static int CallbackFailureLogs { get; private set; }

    /// <summary>Raised after every start (the boot one included) and when callbacks fail, so a screen already up can
    /// show the new state.</summary>
    public static event Action? Changed;

    private static ISteamApi? _api;

    /// <summary>Why this run doesn't start Steam, or null if it does.</summary>
    public static string? SkipReason(bool testRun, bool serverRun, bool botRun, bool headless, bool steamArg) =>
        botRun ? BotRunReason : testRun ? TestRunReason : serverRun ? ServerRunReason : headless && !steamArg ? HeadlessReason : null;

    public override void _Ready()
    {
        // Callbacks keep flowing while the tree is paused (the system menu).
        ProcessMode = ProcessModeEnum.Always;
        var args = OS.GetCmdlineUserArgs();
        var skip = SkipReason(ScenarioRunner.IsTestRun, OnlineArgs.ServerKind(args) is not null, ScenarioRunner.IsBotRun,
            DisplayServer.GetName() == "headless", args.Contains(SteamArg));
        Restart(skip is null ? new SteamworksApi() : null, skip);
    }

    public override void _Process(double delta)
    {
        if (!Running || _api is null) return;
        try
        {
            _api.RunCallbacks();
            return;
        }
        catch (Exception e)
        {
            // Steam is treated as gone: no more callbacks. The instance stays, so Stop still shuts it down once.
            var reason = $"{e.GetType().Name}: {e.Message}";
            Current = SteamStart.Unavailable(reason);
            CallbackFailureLogs++;
            GD.Print($"[steam] Steam callbacks failed ({reason}); going on without Steam");
        }
        Changed?.Invoke();
    }

    public override void _ExitTree() => Stop();

    /// <summary>
    /// Shuts down the current start, if any, and starts <paramref name="api"/>; null means "no Steam in this run", for
    /// <paramref name="skipReason"/> (a test run by default).
    /// </summary>
    public static void Restart(ISteamApi? api, string? skipReason = null)
    {
        Stop();
        var appId = AppId();
        var start = api?.Start(appId) ?? SteamStart.Unavailable(skipReason ?? TestRunReason);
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

    // _api is set only by a start that returned Ok, so each such start is shut down exactly once.
    private static void Stop()
    {
        _api?.Shutdown();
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
