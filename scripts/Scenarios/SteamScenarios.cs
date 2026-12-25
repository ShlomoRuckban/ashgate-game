using System.Runtime.InteropServices;
using Ashgate.Login;
using Ashgate.Steam;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>An <see cref="ISteamApi"/> that answers with a fixed start and counts the calls.</summary>
internal sealed class FakeSteamApi(SteamStart answer, bool callbacksThrow = false) : ISteamApi
{
    public int Starts { get; private set; }
    public int Callbacks { get; private set; }
    public int Shutdowns { get; private set; }
    public uint AskedAppId { get; private set; }

    public SteamStart Start(uint appId)
    {
        Starts++;
        AskedAppId = appId;
        return answer;
    }

    public void RunCallbacks()
    {
        Callbacks++;
        if (callbacksThrow) throw new System.InvalidOperationException("the Steam pipe broke");
    }

    public void Shutdown() => Shutdowns++;
}

/// <summary>A scenario run (like CI, which has no Steam) boots without Steam, says so once, and the login screen shows no
/// Steam hint. Also the start rule: never in a test or tool run, a server run or a bot run, and headless only with <c>-- --steam</c>.</summary>
public sealed class SteamNotAvailableScenario : Scenario
{
    public override string Name => "steam_not_available";

    public override void Build(ScenarioScript s) => s
        .Check(0, "Steam isn't running in a scenario run, for the scenario-run reason", _ =>
            SteamHost.Current is { Ok: false, Reason: SteamHost.TestRunReason } && !SteamHost.Running && SteamHost.PersonaName is null)
        .Check(0, "the start rule: never in a test run, a server run or a bot run (even with --steam), headless only with --steam, windowed always", _ =>
            SteamHost.SkipReason(testRun: true, serverRun: false, botRun: false, headless: false, steamArg: true) == SteamHost.TestRunReason
            && SteamHost.SkipReason(testRun: true, serverRun: false, botRun: false, headless: true, steamArg: true) == SteamHost.TestRunReason
            && SteamHost.SkipReason(testRun: false, serverRun: true, botRun: false, headless: false, steamArg: true) == SteamHost.ServerRunReason
            && SteamHost.SkipReason(testRun: false, serverRun: true, botRun: false, headless: true, steamArg: true) == SteamHost.ServerRunReason
            // A bot run is also a test run (ScenarioRunner.IsTestRun); it names its own reason.
            && SteamHost.SkipReason(testRun: true, serverRun: false, botRun: true, headless: false, steamArg: true) == SteamHost.BotRunReason
            && SteamHost.SkipReason(testRun: true, serverRun: false, botRun: true, headless: true, steamArg: true) == SteamHost.BotRunReason
            && SteamHost.SkipReason(testRun: false, serverRun: false, botRun: false, headless: true, steamArg: false) == SteamHost.HeadlessReason
            && SteamHost.SkipReason(testRun: false, serverRun: false, botRun: false, headless: true, steamArg: true) is null
            && SteamHost.SkipReason(testRun: false, serverRun: false, botRun: false, headless: false, steamArg: false) is null)
        .Check(0, "'Steam not available' was logged exactly once", _ => SteamHost.NotAvailableLogs == 1)
        .Check(0, "the login view is up without a Steam hint", ctx =>
            ctx.Get<LoginScreen>("LoginScreen") is { Shown: LoginScreen.View.Login, SteamHint.Visible: false })
        .Check(30, "still logged once, and the login view still shows", ctx =>
            SteamHost.NotAvailableLogs == 1 && ctx.Get<LoginScreen>("LoginScreen").Shown == LoginScreen.View.Login)
        .End(30);
}

/// <summary>With Steam running (faked): the persona name shows on the login screen, callbacks run every frame, and a
/// later failed start shuts the first one down, hides the hint and logs "Steam not available" once more.</summary>
public sealed class SteamPersonaHintScenario : Scenario
{
    private const ulong UserId = 76561190000000001;
    private readonly FakeSteamApi _running = new(SteamStart.Running(SteamHost.DefaultAppId, UserId, "Tester"));
    private readonly FakeSteamApi _failing = new(SteamStart.Unavailable("NoSteamClient: Steam isn't running"));
    private int _callbacksAt;

    public override string Name => "steam_persona_hint";

    public override void Build(ScenarioScript s) => s
        .At(0, _ => SteamHost.Restart(_running), "start the fake Steam")
        .Check(0, "Steam runs as the fake user, asked for app 480", _ =>
            SteamHost.Running && SteamHost.Current?.UserId == UserId && _running is { Starts: 1, AskedAppId: SteamHost.DefaultAppId })
        .Check(0, "the login screen shows the persona name as a hint", ctx =>
            ctx.Get<LoginScreen>("LoginScreen").SteamHint is { Visible: true, Text: "Steam: Tester", TooltipText: "Tester" })
        .Check(0, "no new 'Steam not available' line", _ => SteamHost.NotAvailableLogs == 1)
        .At(1, _ => _callbacksAt = _running.Callbacks, "note the callback count")
        .Check(11, "callbacks ran once a frame", _ => _running.Callbacks - _callbacksAt == 10)
        .At(12, _ => SteamHost.Restart(_failing), "start again with Steam gone")
        .Check(12, "the first start was shut down once and gets no more callbacks", _ =>
            _running.Shutdowns == 1 && !SteamHost.Running && SteamHost.Current?.Reason == "NoSteamClient: Steam isn't running")
        .Check(12, "'Steam not available' was logged once more", _ => SteamHost.NotAvailableLogs == 2)
        .Check(12, "the hint is hidden again", ctx => !ctx.Get<LoginScreen>("LoginScreen").SteamHint.Visible)
        .Check(20, "the failed start gets no callbacks and no shutdown", _ => _failing is { Callbacks: 0, Shutdowns: 0 })
        .End(20);
}

/// <summary>Callbacks that throw: one "Steam callbacks failed" line, Steam is treated as gone (the hint hides), the fake
/// gets no more callbacks, and stopping still shuts it down exactly once.</summary>
public sealed class SteamCallbacksFailScenario : Scenario
{
    private readonly FakeSteamApi _throwing = new(SteamStart.Running(SteamHost.DefaultAppId, 76561190000000002, "Tester"), callbacksThrow: true);

    public override string Name => "steam_callbacks_fail";

    public override void Build(ScenarioScript s) => s
        .At(0, _ => SteamHost.Restart(_throwing), "start the fake Steam whose callbacks throw")
        .Check(0, "Steam runs and the hint shows before the first callback", ctx =>
            SteamHost.Running && _throwing.Callbacks == 0 && ctx.Get<LoginScreen>("LoginScreen").SteamHint.Visible)
        .Check(5, "the first callback threw: Steam is gone, logged once, the hint is hidden", ctx =>
            !SteamHost.Running && SteamHost.CallbackFailureLogs == 1
            && SteamHost.Current?.Reason == "InvalidOperationException: the Steam pipe broke"
            && !ctx.Get<LoginScreen>("LoginScreen").SteamHint.Visible)
        .Check(30, "no further callbacks, no shutdown yet, still one line", _ =>
            _throwing is { Callbacks: 1, Shutdowns: 0 } && SteamHost.CallbackFailureLogs == 1)
        .At(31, _ => SteamHost.Restart(null), "stop Steam (a start with no Steam)")
        .Check(31, "the failed start was shut down exactly once", _ => _throwing is { Callbacks: 1, Shutdowns: 1 })
        .Check(40, "and never again", _ => _throwing is { Callbacks: 1, Shutdowns: 1 })
        .End(40);
}

/// <summary>The app id environment: a missing, empty, zero or non-numeric <c>SteamAppId</c> (a non-Steam shortcut may set
/// 0) gets both variables set to the app id; a real positive id set by Steam leaves both alone.</summary>
public sealed class SteamAppIdEnvironmentScenario : Scenario
{
    private string? _savedAppId;
    private string? _savedGameId;

    public override string Name => "steam_app_id_environment";

    private static bool AppliedAs(string? appId, string? gameId, string? wantAppId, string? wantGameId)
    {
        System.Environment.SetEnvironmentVariable("SteamAppId", appId);
        System.Environment.SetEnvironmentVariable("SteamGameId", gameId);
        SteamworksApi.ApplyAppId(480);
        return System.Environment.GetEnvironmentVariable("SteamAppId") == wantAppId
            && System.Environment.GetEnvironmentVariable("SteamGameId") == wantGameId;
    }

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _savedAppId = System.Environment.GetEnvironmentVariable("SteamAppId");
            _savedGameId = System.Environment.GetEnvironmentVariable("SteamGameId");
        }, "save the environment")
        .Check(0, "missing: both set", _ => AppliedAs(null, null, "480", "480"))
        .Check(0, "empty: both set", _ => AppliedAs("", "", "480", "480"))
        .Check(0, "zero from a non-Steam shortcut: both set, the game id too", _ => AppliedAs("0", "1234", "480", "480"))
        .Check(0, "not a number: both set", _ => AppliedAs("abc", null, "480", "480"))
        .Check(0, "a real id from Steam: both left alone", _ => AppliedAs("570", "570", "570", "570"))
        .Check(0, "a real app id with no game id: both left alone", _ => AppliedAs("570", null, "570", null))
        .At(0, _ =>
        {
            System.Environment.SetEnvironmentVariable("SteamAppId", _savedAppId);
            System.Environment.SetEnvironmentVariable("SteamGameId", _savedGameId);
        }, "restore the environment")
        .End(1);
}

/// <summary>
/// The real binding without its native library (CI's Linux runner has no <c>steam_api64</c>): starting answers
/// "not available" instead of throwing, and logs no error. Where the library loads (a Windows PC with the build), this
/// scenario doesn't start the real Steam client and checks only that the library sits beside the game assembly.
/// </summary>
public sealed class SteamMissingLibraryScenario : Scenario
{
    private bool _libraryLoads;
    private SteamStart? _start;

    public override string Name => "steam_missing_library";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _libraryLoads = SteamworksApi.TryLoadNative(out var handle);
            if (_libraryLoads) NativeLibrary.Free(handle);
            else _start = new SteamworksApi().Start(SteamHost.DefaultAppId);
            GD.Print($"[scenario] steam_api64 loads here: {(_libraryLoads ? "yes, the real start isn't tried" : "no, the real start was tried")}");
        }, "try the native library")
        .Check(0, "without the library the real start answers 'not available' with the load failure", _ =>
            _libraryLoads || _start is { Ok: false, Reason.Length: > 0 })
        .Check(30, "the game is still up", ctx => GodotObject.IsInstanceValid(ctx.Scene) && ctx.Scene == ctx.Tree.CurrentScene)
        .End(30);
}
