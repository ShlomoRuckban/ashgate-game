#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Ashgate.BackendClient;
using Ashgate.Characters;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Ashgate.Testing;
using Ashgate.UI;

namespace Ashgate.Scenarios;

/// <summary>
/// Enter world from the game's own login screen (the fake backend) into a town server child with the in-memory store: the
/// server is seeded with the character and the fake login's session, and the fake account lists the same character.
/// </summary>
public abstract class EnterWorldScenario : TownJoinScenario
{
    public override string ScenePath => "res://scenes/Main.tscn";

    protected FakeAccountService Fake = new();
    protected Guid Hero;

    protected static ClientConnection Connection(ScenarioContext ctx) =>
        WorldEntry.Connection(ctx.Tree) ?? throw new ScenarioSetupError("no OnlineConnection autoload");

    protected static bool InTown(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene?.SceneFilePath == WorldEntry.TownScene && PlayerController.Local is { } p && p.IsNodeReady();

    /// <summary>
    /// Starts the town, seeds <paramref name="name"/> on it for <paramref name="account"/>, lists it in the fake account
    /// (<paramref name="listedId"/>, or the seeded id) after <paramref name="listedFirst"/> (a character only the fake lists),
    /// points Enter world at the server, logs in and waits for the select view. <paramref name="skills"/> and
    /// <paramref name="bar"/>, <paramref name="extra"/> and <paramref name="chests"/> are stored as <see cref="TownJoinScenario.Seed"/> takes them;
    /// <paramref name="config"/> is the town's configuration file, and <paramref name="port"/> its game port (null picks a free one).
    /// </summary>
    protected void SetUpAndLogIn(ScenarioScript s, string account, string name, int level, int items, Func<Guid>? listedId = null,
        string? serverToken = null, string? listedFirst = null, string skills = "-", string bar = "-", string extra = "-", string chests = "-",
        string config = MemoryConfig, int? port = null)
    {
        StartTown(s, 0, config, port);
        Seed(s, 1, account, serverToken ?? FakeAccountService.TokenOf(account), name, level, items, id => Hero = id, skills, bar, extra, chests);
        s.At(2, ctx =>
            {
                Fake = LoginSteps.Use(new FakeAccountService());
                if (listedFirst is not null) Fake.Seed(account, listedFirst, 1);
                Fake.Seed(account, name, level, id: listedId?.Invoke() ?? Hero);
                LoginSteps.UseServer(ctx, Server!.Port);
                Connection(ctx).EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
            }, $"the fake account lists {name}, and the server view lists the server")
            .At(3, ctx => LoginSteps.LogIn(ctx, account), $"log in as {account} and choose the server")
            .WaitUntil(3, "the select view shows the character with its item read done", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Selected: not null }
                && Fake.Calls(FakeAccountService.Items) == 1 && !LoginSteps.Screen(ctx).Summary.Text.Contains("reading"), NetSeconds, setup: true);
    }

    /// <summary>Presses Enter world and waits until the town is the current scene with its player ready.</summary>
    protected static void EnterTown(ScenarioScript s, int frame) => s
        .At(frame, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
        .WaitUntil(frame, "the town is loaded with the player", InTown, NetSeconds);

    /// <summary>The test server's name at a port no server listens on.</summary>
    protected static Online.Hosting.ServerEntry DeadServer() => new(LoginSteps.TestServerName, "127.0.0.1", ServerProcess.FreeUdpPort());

    /// <summary>The login screen of the current scene (the one the game came back to), or null.</summary>
    protected static LoginScreen? CurrentScreen(ScenarioContext ctx) => ctx.Tree.CurrentScene?.GetNodeOrNull<LoginScreen>("LoginScreen");

    /// <summary>True while the login screen isn't up; its coming back fails the scenario (a trip refused by the leg limit's text, or failed).</summary>
    protected static bool NotAtLogin(ScenarioContext ctx) => CurrentScreen(ctx) is not { } screen ? true
        : throw new ScenarioFailure($"the login screen came back: '{screen.LoginMessage.Text}' '{screen.ServersMessage.Text}' '{screen.SelectMessage.Text}'"
            + (screen.SelectMessage.Text.Contains(WorldTravel.LegsText, StringComparison.Ordinal) || screen.LoginMessage.Text.Contains(WorldTravel.LegsText, StringComparison.Ordinal)
                ? " (the leg limit)" : ""));

    /// <summary>Starts a <see cref="LoginJoinBot"/>: a second game logging in as <paramref name="account"/> and entering the world as <paramref name="character"/>.</summary>
    protected static void StartLoginBot(ScenarioScript s, int frame, Func<ServerProcess> server, string account, string name, int level, Func<Guid> character,
        Action<BotProcess> keep) =>
        s.At(frame, _ =>
        {
            var bot = BotProcess.Start("login_join", out var error, server().Port, routineArgs:
                ["--account", account, "--character", character().ToString(), "--name", name, "--level", level.ToString(CultureInfo.InvariantCulture)]);
            if (bot is null) ScenarioContext.SetupError(error ?? "the bot did not start");
            keep(bot);
        }, $"start a second game of {account} entering the world as {name}");

    /// <summary>Waits until the bot reports <paramref name="key"/>; a bot that ends first fails the wait with what happened to it.</summary>
    protected static ScenarioScript WaitForBot(ScenarioScript s, int frame, Func<BotProcess> bot, string key, double seconds = BootSeconds) =>
        s.WaitUntil(frame, $"the bot reported {key}", _ => bot().ReportedOrFail(key, $"before it reported {key}"), seconds);

    /// <summary>The game is back on the select view with the replaced goodbye's text, and no join is out or waiting.</summary>
    protected static bool SentBackReplaced(ScenarioContext ctx) =>
        CurrentScreen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Joining: null } screen
        && screen.SelectMessage.Text == ConnectionText.Goodbye(new Disconnect(DisconnectReason.ReplacedByNewerJoin, ""))
        && !WorldEntry.InTown && PlayerController.Local is null;
}

/// <summary>
/// A second game of the account enters the world as the same character while the first is in town: the first game is told
/// why (the replaced goodbye) and comes back to the select view without joining again, the second plays on the same lease
/// with no new character read, and the town holds one player for it.
/// </summary>
public sealed class TownJoinReplacedScenario : EnterWorldScenario
{
    private BotProcess? _bot;
    private string _botPlayer = "";

    public override string Name => "town_join_replaced";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "rex", "Twin", 3, 1);
        EnterTown(s, 4);
        WaitRoutine(s, 5, () => $"reads {Hero}", r => r == "ok 3", "the character was read once (its three parts)");
        StartLoginBot(s, 5, () => Server!, "rex", "Twin", 3, () => Hero, b => _bot = b);
        WaitForBot(s, 5, () => _bot!, "joined");
        s.WaitUntil(6, "the first game is back on the select view with the replaced text", SentBackReplaced, NetSeconds)
            .Check(7, "it heard the replaced goodbye", ctx => Connection(ctx).Goodbye?.Reason == DisconnectReason.ReplacedByNewerJoin)
            .At(7, _ => _botPlayer = _bot!.Report("joined")!, "note the second game's player id")
            .Check(127, "two seconds later it still hasn't joined again", ctx =>
                SentBackReplaced(ctx) && Connection(ctx).Status is not (ConnectionStatus.Connecting or ConnectionStatus.Connected)
                && !CurrentScreen(ctx)!.JoinRetryWaiting);
        WaitRoutine(s, 127, () => $"reads {Hero}", r => r == "ok 3", "the second game took the lease without a new read");
        WaitRoutine(s, 127, () => "players", r => r == $"ok 1 {_botPlayer}:{Hero}", "the town holds one player, the second game's");
        WaitLeases(s, 127, "1 0 0 0 0", "one online lease");
        s.At(128, _ => _bot!.Signal(LoginJoinBot.Leave), "let the second game leave");
        WaitForBot(s, 128, () => _bot!, "left", NetSeconds);
        s.WaitUntil(129, "the second game passed", _ => _bot!.PassedOrFail(), NetSeconds);
        WaitLeases(s, 130, "0 0 0 0 0", "the character was saved and let go");
        s.End(130);
    }
}

/// <summary>
/// A second game of the account enters the world as another character while the first is in town with an unsaved change, and
/// the save is held: the first game is sent back, its character leaves with the save pending and isn't read again. The first
/// game then enters as its character again while that save is still pending: it takes the leaving lease back with no read,
/// and the second game is sent back with the replaced goodbye and doesn't join again.
/// </summary>
public sealed class TownJoinReplacedOtherCharacterScenario : EnterWorldScenario
{
    private const string Account = "sol";
    private BotProcess? _bot;
    private Guid _alt;

    public override string Name => "town_join_replaced_other_character";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, Account, "Alpha", 3, 1);
        var mark = -1;
        s.At(4, _ => mark = AskRoutine(Server!, $"seed_alt {FakeAccountService.TokenOf(Account)} Beta 2 0"), "seed Beta on the same account")
            .WaitUntil(4, "Beta is seeded", _ =>
            {
                if (RoutineReply(Server!, mark, "seed_alt") is not { } reply) return false;
                var parts = reply.Split(' ');
                if (parts.Length != 3 || parts[0] != "ok" || !Guid.TryParse(parts[2], out _alt)) throw new ScenarioSetupError($"seed_alt answered '{reply}'");
                return true;
            }, NetSeconds, setup: true);
        EnterTown(s, 5);
        WaitRoutine(s, 6, () => "hold_writes", r => r == "ok holding", "the character writes wait");
        WaitRoutine(s, 6, () => $"add_exp {Hero} 5", r => r.StartsWith("ok ", StringComparison.Ordinal), "Alpha has a change the next save must write");
        StartLoginBot(s, 6, () => Server!, Account, "Beta", 2, () => _alt, b => _bot = b);
        WaitForBot(s, 6, () => _bot!, "joined");
        s.WaitUntil(7, "the first game is back on the select view with the replaced text", SentBackReplaced, NetSeconds);
        WaitLeases(s, 7, "1 1 0 0 0", "Beta is online and Alpha leaves with its save pending");
        WaitRoutine(s, 7, () => $"store {Hero}", r => r.Split(' ') is ["ok", _, _, "0", _], "Alpha's save hasn't landed (the store still holds 0 EXP)");
        s.Check(8, "the select view still selects Alpha", ctx => CurrentScreen(ctx)!.Selected?.Id == Hero)
            .At(8, ctx => LoginSteps.Press(CurrentScreen(ctx)!.EnterWorldButton), "enter the world as Alpha again")
            .WaitUntil(8, "the town is loaded with Alpha", InTown, NetSeconds)
            .Check(9, "joined as Alpha", ctx => Connection(ctx).JoinResult is { Joined: true } r && r.CharacterId == Hero);
        WaitRoutine(s, 9, () => $"reads {Hero}", r => r == "ok 3", "Alpha took its leaving lease back without a read while its save was pending");
        WaitForBot(s, 9, () => _bot!, "goodbye", NetSeconds);
        s.Check(10, "the second game heard the replaced goodbye", _ => _bot!.Report("goodbye") == nameof(DisconnectReason.ReplacedByNewerJoin));
        WaitForBot(s, 10, () => _bot!, "after", NetSeconds);
        s.Check(11, "two seconds later the second game hasn't joined again", _ => _bot!.Report("after") == "joining=False connecting=False");
        WaitRoutine(s, 11, () => "release_writes", r => r == "ok released", "let the writes through");
        WaitLeases(s, 11, "1 0 0 0 0", "Beta was saved and let go; Alpha is online");
        WaitRoutine(s, 12, () => $"reads {Hero}", r => r == "ok 3", "Alpha still wasn't read again");
        s.WaitUntil(12, "the second game passed", _ => _bot!.PassedOrFail(), NetSeconds)
            .End(13);
    }
}

/// <summary>
/// The live check against a running backend (skipped unless <c>ASHGATE_BACKEND_URL</c> and <c>ASHGATE_BACKEND_SERVER_KEY</c>
/// are set; the backend needs dev login on and the key in its <c>GameServers:Keys</c>): a new account logs in on the game's
/// login screen, creates a character and enters the world on a town server using the backend store. A join with that
/// account's session for another account's character is refused, the player gains EXP and logs out, the town saves, and
/// the backend then lists the character with the EXP. Both characters are deleted at the end; the two accounts stay.
/// </summary>
public sealed class TownJoinLiveScenario : EnterWorldScenario
{
    private const string UrlVariable = "ASHGATE_BACKEND_URL";
    private const string KeyVariable = "ASHGATE_BACKEND_SERVER_KEY";
    private const long Exp = 25;
    private string _keyFile = "";
    private PlayerBackendClient? _other;
    private PlayerBackendClient? _reader;
    private Task<BackendResult<CharacterResponse>>? _otherCreate;
    private Task<BackendResult<IReadOnlyList<CharacterResponse>>>? _read;
    private Task<BackendResult[]>? _deletes;
    private Guid _otherCharacter;
    private ClientConnection? _intruder;

    public override string Name => "town_join_live";

    public override void Build(ScenarioScript s)
    {
        var url = System.Environment.GetEnvironmentVariable(UrlVariable);
        var key = System.Environment.GetEnvironmentVariable(KeyVariable);
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(key) || !Online.Hosting.ClientConfig.TryBackendUrl(url, out var backend))
        {
            s.At(0, ctx => ctx.Log($"skipped: {UrlVariable} (an http address) and {KeyVariable} are not both set"), "skip without a backend").End(0);
            return;
        }
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var account = "lv" + suffix;
        var name = "lc" + suffix;
        _keyFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ashgate_live_key_{suffix}.txt").Replace('\\', '/');
        s.At(0, _ => System.IO.File.WriteAllText(_keyFile, key), "write the server key to a temp file");
        StartServer(s, 0, p => Server = p, $$"""{ "port": {port}, "store": "backend", "backend_url": "{{backend}}", "key_file": "{{_keyFile}}" }""");
        // The server reads the key before its ready line. A server that never gets ready leaves the file in the temp folder.
        s.At(0, _ => System.IO.File.Delete(_keyFile), "delete the key file")
            .WaitUntil(0, "the town takes joins", RoutineBecomes(() => Server!, "joins_ready", "ok yes"), NetSeconds, setup: true)
            .At(1, ctx =>
            {
                AccountHost.Use(new BackendAccountService(new PlayerBackendClient(new BackendClientOptions { BaseUrl = backend })));
                LoginSteps.UseServer(ctx, Server!.Port);
                Connection(ctx).EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
                LoginSteps.LogInOnly(ctx, account);
            }, $"use the real backend client and log in as {account}")
            .WaitUntil(1, "the server view is shown", ctx => LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false }, NetSeconds, setup: true)
            .At(1, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
            .WaitUntil(1, "the select view is shown", ctx => LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false }, NetSeconds, setup: true)
            .At(2, ctx => LoginSteps.Create(ctx, name), $"create {name}")
            .WaitUntil(2, "the character is created and selected with its item read done", ctx =>
                LoginSteps.Screen(ctx) is { Busy: false, Selected: { } c } screen && c.Name == name && !screen.Summary.Text.Contains("reading")
                && (Hero = c.Id) != Guid.Empty, NetSeconds, setup: true)
            .At(3, _ =>
            {
                _other = new PlayerBackendClient(new BackendClientOptions { BaseUrl = backend });
                _otherCreate = _other.DevLoginAsync("lw" + suffix).ContinueWith(t => t.Result.IsOk
                    ? _other.CreateCharacterAsync("lo" + suffix, CharacterClass.Warrior) : Task.FromResult(BackendResult<CharacterResponse>.From(t.Result))).Unwrap();
            }, "another account creates its own character")
            .WaitUntil(3, "the other account's character exists", _ =>
            {
                if (_otherCreate is not { IsCompleted: true } t) return false;
                if (t.Result is not { IsOk: true, Value: { } c }) throw new ScenarioSetupError($"the other account's character: {t.Result}");
                _otherCharacter = c.Id;
                return true;
            }, NetSeconds, setup: true);
        EnterTown(s, 4);
        s.Check(5, "joined the town as the new character", ctx => Connection(ctx).JoinResult is { Joined: true } r && r.CharacterId == Hero);
        // Under the town: the scene the scenario started in was freed when the town loaded.
        s.At(5, ctx =>
            {
                _intruder = new ClientConnection { Name = "Intruder" };
                ctx.Tree.CurrentScene!.AddChild(_intruder);
                _intruder.ConnectTo("127.0.0.1", Server!.Port);
            }, "connect another client")
            .WaitUntil(5, "it is welcomed", _ => _intruder!.Status == ConnectionStatus.Connected
                || (_intruder.Status != ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_intruder.Status}: {_intruder.StatusText}") : false), NetSeconds);
        s.Check(5, "a join with this account's session for the other account's character is sent", _ =>
                _intruder!.SendJoin(AccountHost.Service.SessionToken ?? "", _otherCharacter))
            .WaitUntil(5, "the town answered it", _ => _intruder!.JoinResult is not null, NetSeconds)
            .Check(6, "a join with this session for the other account's character is refused", _ =>
                _intruder!.JoinResult is { Joined: false, Refusal: JoinRefusal.NotYourCharacter })
            .Check(6, "the player is still in town", ctx => InTown(ctx) && Connection(ctx).Status == ConnectionStatus.Connected);
        WaitRoutine(s, 6, () => $"add_exp {Hero} {Exp}", r => r.StartsWith("ok ", StringComparison.Ordinal), $"the player gains {Exp} EXP");
        s.At(7, ctx =>
            {
                var menu = (SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group);
                menu.Open();
                LoginSteps.Press(menu.LogoutButton);
            }, "log out from the system menu")
            .WaitUntil(7, "the login view is back, logged out", ctx =>
                CurrentScreen(ctx) is { Shown: LoginScreen.View.Login, Busy: false } screen && screen.LoginMessage.Text == "Logged out.", NetSeconds)
            .WaitUntil(7, "the town saved the character and let it go", _ => Server!.Lines.Any(l =>
                l.Contains($"character {Hero} (player ", StringComparison.Ordinal) && l.EndsWith(") saved and let go", StringComparison.Ordinal)), NetSeconds)
            .At(8, _ =>
            {
                _reader = new PlayerBackendClient(new BackendClientOptions { BaseUrl = backend });
                _read = _reader.DevLoginAsync(account).ContinueWith(t => t.Result.IsOk
                    ? _reader.ListCharactersAsync() : Task.FromResult(BackendResult<IReadOnlyList<CharacterResponse>>.From(t.Result))).Unwrap();
            }, "read the account's characters from the backend")
            .WaitUntil(8, "the backend answered", _ => _read is { IsCompleted: true }, NetSeconds)
            .Check(9, $"the backend holds the character with the {Exp} EXP and a newer version", ctx =>
            {
                if (_read!.Result is not { IsOk: true, Value: { } list } || list.FirstOrDefault(c => c.Id == Hero) is not { } c)
                    return false;
                ctx.Measured($"backend lists {c.Name} at level {c.Level}, xp {c.Xp}, version {c.Version} (created at level 1, xp 0, version 1)");
                return (c.Xp > 0 || c.Level > 1) && c.Version > 1;
            })
            .At(9, _ => _deletes = Task.WhenAll(_reader!.DeleteCharacterAsync(Hero), _other!.DeleteCharacterAsync(_otherCharacter)), "delete both characters")
            .WaitUntil(9, "both deletes answered", _ => _deletes is { IsCompleted: true }, NetSeconds)
            .Check(10, "both characters were deleted", _ => _deletes!.Result.All(r => r.IsOk))
            .At(10, _ => Server!.Send("quit"), "stop the server")
            .WaitUntil(10, "the server stopped", _ => !Server!.Running, NetSeconds)
            .End(10);
    }
}

/// <summary>
/// The town's account check fails once (the backend unreachable): Enter world says so and tries again by itself, and the
/// second attempt enters the town. The server refused the first one as a check it couldn't make.
/// </summary>
public sealed class TownJoinRetryScenario : EnterWorldScenario
{
    public override string Name => "town_join_retry";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ray", "Again", 2, 0);
        WaitRoutine(s, 4, () => "fail_checks 1", r => r == "ok failing 1", "the next join check fails");
        s.At(4, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
            .WaitUntil(4, "the first attempt is refused and waits to try again", ctx =>
                LoginSteps.Screen(ctx) is { JoinRetryWaiting: true, JoinAttempt: 2, Busy: true } screen
                && screen.SelectMessage.Text == LoginSteps.OnTestServer($"{ConnectionText.JoinRefused(JoinRefusal.CheckUnavailable)} Trying again (2 of {JoinRetry.MaxAttempts})..."), NetSeconds)
            .WaitUntil(4, "the second attempt enters the town", InTown, NetSeconds)
            .Check(5, "joined as Again", ctx => Connection(ctx).JoinResult is { Joined: true } r && r.CharacterId == Hero)
            .Check(5, "the server refused the first attempt as a check it couldn't make", _ =>
                Server!.LineWith("join refused (CheckUnavailable)") is not null);
        WaitLeases(s, 5, "1 0 0 0 0", "one online lease");
        s.End(6);
    }
}

/// <summary>
/// Enter world's time budget covers the waits between retries: the first attempt is refused (a check the town couldn't
/// make) and waits to try again, the budget runs out half a second into that wait, and the press gives up there: no second
/// attempt, the list unlocked, and the refusal's text shown with the budget. The scenario sets when the budget runs out once the wait has
/// started, because its frames run faster than the network.
/// </summary>
public sealed class TownJoinRetryBudgetScenario : EnterWorldScenario
{
    private const int PressBudgetMs = 600_000;
    private const double LeftSeconds = 0.5;
    private double _setAt;
    private double _lastJoinSeconds;
    private bool _waitedToTheEnd;
    private double _budgetSeconds;

    public override string Name => "town_join_retry_budget";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "kim", "Patient", 2, 0);
        WaitRoutine(s, 4, () => "fail_checks 1", r => r == "ok failing 1", "the next join check fails");
        s.At(4, ctx =>
            {
                Connection(ctx).EnterWorldBudgetMs = PressBudgetMs;
                LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton);
            }, "press Enter world with a 600 s budget")
            .WaitUntil(4, "the first attempt is refused and waits to try again", ctx =>
                LoginSteps.Screen(ctx) is { JoinRetryWaiting: true, JoinAttempt: 2, Busy: true }, NetSeconds)
            .Check(5, "the press took the connection's budget", ctx => LoginSteps.Screen(ctx).JoinBudgetSeconds == PressBudgetMs / 1000.0)
            .At(5, ctx =>
            {
                var screen = LoginSteps.Screen(ctx);
                if (!screen.JoinRetryWaiting) ScenarioContext.SetupError("the retry wait ended before the budget was set");
                _setAt = screen.JoinSeconds;
                screen.SetJoinBudgetLeftForTest(LeftSeconds);
            }, "the budget runs out half a second from now, inside the 1 s wait")
            .WaitUntil(5, "Enter world gives up", ctx =>
            {
                // The town scene replaces the login screen, so look for it before the screen.
                if (InTown(ctx) || ctx.Tree.CurrentScene != ctx.Scene) ScenarioContext.Fail("a later attempt entered the town");
                if (LoginSteps.Screen(ctx) is not { Joining: not null } screen) return true;
                _lastJoinSeconds = screen.JoinSeconds;
                _budgetSeconds = screen.JoinBudgetSeconds;
                _waitedToTheEnd = screen is { JoinRetryWaiting: true, JoinAttempt: 2 };
                return false;
            }, NetSeconds)
            .Check(6, "it says why the first attempt failed and that it gave up, and the list is unlocked", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Joining: null } screen
                && screen.SelectMessage.Text == LoginSteps.OnTestServer(ConnectionText.GaveUp(ConnectionText.JoinRefused(JoinRefusal.CheckUnavailable), _budgetSeconds))
                && screen.CharacterList.MouseFilter == Godot.Control.MouseFilterEnum.Stop && screen.CharacterList.FocusMode == Godot.Control.FocusModeEnum.All)
            .Check(6, "it gave up when the budget ran out", _ => _lastJoinSeconds - _setAt is > LeftSeconds - 3.0 / 60 and < LeftSeconds)
            .Check(6, "it was still waiting to try again, so no second attempt started", _ => _waitedToTheEnd)
            .Check(6, "the connection is no longer up or connecting", ctx => Connection(ctx).Status is not (ConnectionStatus.Connecting or ConnectionStatus.Connected))
            .Check(6, "the game never entered the town", ctx => ctx.Tree.CurrentScene == ctx.Scene && !WorldEntry.InTown && PlayerController.Local is null);
        WaitLeases(s, 6, "0 0 0 0 0", "no lease and no pending join");
        s.Check(7, "the town heard one join, the refused one", _ =>
                Server!.Lines.Count(l => l.Contains("join refused (CheckUnavailable)", StringComparison.Ordinal)) == 1
                && Server.LineWith("joined the town as player") is null)
            .End(7);
    }
}

/// <summary>
/// No town listens at the configured port: the first hello goes unanswered, Enter world waits to try again, and when the
/// budget runs out the select view still says the server couldn't be reached, with the budget added. The scenario sets
/// when the budget runs out once the second attempt is due, because its frames run faster than the network.
/// </summary>
public sealed class TownJoinBudgetKeepsReasonScenario : EnterWorldScenario
{
    private double _budgetSeconds;

    public override string Name => "town_join_budget_keeps_reason";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "lou", "Lost", 2, 0);
        s.At(4, ctx =>
            {
                LoginSteps.Screen(ctx).UseServerForTest(DeadServer());
                Connection(ctx).AnswerTimeoutMs = 1000;
                LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton);
            }, "point Enter world at a port with no server and a 1 s hello timeout, and press it")
            .WaitUntil(4, "the first attempt couldn't connect and the second is due", ctx => LoginSteps.Screen(ctx).JoinAttempt == 2, NetSeconds)
            .At(5, ctx =>
            {
                var screen = LoginSteps.Screen(ctx);
                if (screen.Joining is null) ScenarioContext.SetupError("the join ended before the budget was set");
                screen.SetJoinBudgetLeftForTest(0.5);
                _budgetSeconds = screen.JoinBudgetSeconds;
            }, "the budget runs out half a second from now")
            .WaitUntil(5, "Enter world gives up", ctx => LoginSteps.Screen(ctx).Joining is null, NetSeconds)
            .Check(6, "the text still says the server couldn't be reached, and that it gave up", ctx =>
                LoginSteps.Screen(ctx) is { Busy: false } screen
                && screen.SelectMessage.Text.Contains(ConnectionText.CouldNotConnect, StringComparison.Ordinal)
                && screen.SelectMessage.Text == LoginSteps.OnTestServer(ConnectionText.GaveUp(ConnectionText.CouldNotConnect, _budgetSeconds)))
            .Check(6, "the list is unlocked", ctx => LoginSteps.Screen(ctx).CharacterList.MouseFilter == Godot.Control.MouseFilterEnum.Stop)
            .End(6);
    }
}

/// <summary>
/// The give-up text names the current attempt's trouble, not an earlier one's: attempt 1 goes to a port with no server and
/// fails to connect, attempt 2 goes to the town, which holds its join check, and when the budget runs out with that join
/// out the text says the town didn't answer, not that the server couldn't be reached. The scenario points the second
/// attempt at the town during the retry wait, and sets when the budget runs out once the join is sent.
/// </summary>
public sealed class TownJoinBudgetReasonIsCurrentScenario : EnterWorldScenario
{
    private double _budgetSeconds;

    public override string Name => "town_join_budget_reason_is_current";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "max", "Slow", 2, 0);
        WaitRoutine(s, 4, () => "hold_checks", r => r == "ok holding", "the town's join checks wait");
        s.At(4, ctx =>
            {
                LoginSteps.Screen(ctx).UseServerForTest(DeadServer());
                Connection(ctx).AnswerTimeoutMs = 1000;
                LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton);
            }, "point Enter world at a port with no server and a 1 s hello timeout, and press it")
            .WaitUntil(4, "the first attempt couldn't connect and waits to try again", ctx =>
                LoginSteps.Screen(ctx) is { JoinRetryWaiting: true, JoinAttempt: 2 }, NetSeconds)
            .At(5, ctx =>
            {
                if (!LoginSteps.Screen(ctx).JoinRetryWaiting) ScenarioContext.SetupError("the retry wait ended before the town was set");
                LoginSteps.Screen(ctx).UseServerForTest(new Online.Hosting.ServerEntry(LoginSteps.TestServerName, "127.0.0.1", Server!.Port));
            }, "the second attempt goes to the town")
            .WaitUntil(5, "the second attempt sent its join", ctx => LoginSteps.Screen(ctx) is { JoinSent: true, JoinAttempt: 2 }, NetSeconds)
            .At(6, ctx =>
            {
                var screen = LoginSteps.Screen(ctx);
                if (!screen.JoinSent || Connection(ctx).JoinResult is not null) ScenarioContext.SetupError("the join isn't out any more");
                screen.SetJoinBudgetLeftForTest(0.5);
                _budgetSeconds = screen.JoinBudgetSeconds;
            }, "the budget runs out half a second from now, with the join held by the town")
            .WaitUntil(6, "Enter world gives up", ctx => LoginSteps.Screen(ctx).Joining is null, NetSeconds)
            .Check(7, "the text says the town didn't answer, not that the server couldn't be reached", ctx =>
                LoginSteps.Screen(ctx) is { Busy: false } screen
                && !screen.SelectMessage.Text.Contains(ConnectionText.CouldNotConnect, StringComparison.Ordinal)
                && screen.SelectMessage.Text == LoginSteps.OnTestServer(ConnectionText.GaveUp(ConnectionText.JoinNoAnswer, _budgetSeconds)))
            .Check(7, "the list is unlocked", ctx => LoginSteps.Screen(ctx).CharacterList.MouseFilter == Godot.Control.MouseFilterEnum.Stop);
        WaitRoutine(s, 7, () => "release_checks", r => r == "ok released", "the held check answers");
        WaitLeases(s, 7, "0 0 0 0 0", "no lease and no pending join");
        s.End(8);
    }
}

/// <summary>
/// The online join from the game: log in with the fake, Enter world as a level 7 character holding two items, and the town
/// loads with the player under the server's player id. The HUD shows level 7 and the player's HP, the inventory window lists
/// the two items, the server holds one player node with that id, and no item read reaches the backend while in town.
/// </summary>
public sealed class TownJoinEnterWorldScenario : EnterWorldScenario
{
    private int _itemReads;
    private long _playerId;
    private Guid _other;
    private ClientConnection? _bot;

    public override string Name => "town_join";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ann", "Hero", 7, 2);
        // Another player joins and leaves first, so the hero's server id isn't the offline player's 1.
        Seed(s, 4, "zed", "token_town_join_zed", "Other", 1, 0, id => _other = id);
        Connect(s, 4, "Other", c => _bot = c);
        Join(s, 4, () => _bot!, "token_town_join_zed", () => _other);
        s.Check(4, "the other player took player id 1", _ => _bot!.JoinResult is { Joined: true, PlayerId: 1 })
            .At(4, _ => _bot!.Quit(), "the other player leaves");
        WaitLeases(s, 4, "0 0 0 0 0", "the other player's lease ended");
        s.At(4, _ => _itemReads = Fake.Calls(FakeAccountService.Items), "count the item reads before Enter world");
        EnterTown(s, 4);
        s.Check(5, "joined as Hero under a server player id", ctx =>
                Connection(ctx).JoinResult is { Joined: true, PlayerId: 2, CharacterName: "Hero" } r && r.CharacterId == Hero && (_playerId = r.PlayerId) > 0)
            .Check(5, "the local player plays under the server's player id", _ => PlayerController.Local!.PlayerId == _playerId)
            .Check(5, "the player's record is the server's: level 7", _ => PlayerController.Local!.SkillProgress?.Level.Level == 7)
            .WaitUntil(5, "the level HUD shows level 7", ctx => ctx.Tree.Root.GetNode<LevelHud>("LevelHud").Shown?.Level == 7, NetSeconds)
            .WaitUntil(5, "the HP HUD shows the player's level 7 HP", ctx =>
                ctx.Tree.Root.GetNode<HpHud>("HpHud").Shown is { Max: var max } && max == PlayerController.Local!.Life.MaxHp
                && PlayerController.Local.Life.MaxHpBonus == PlayerController.Local.SkillProgress!.Level.MaxHpBonus, NetSeconds)
            .At(6, ctx => InventoryBench.Window(ctx).Open(), "open the inventory window")
            .WaitUntil(6, "the inventory window lists the two items", ctx =>
                InventoryBench.Window(ctx).Shown is { } shown && shown.Slots.Count(r => r.Item is not null) == 2, NetSeconds)
            .At(7, ctx => InventoryBench.Window(ctx).Close(), "close it");
        WaitRoutine(s, 7, () => "players", r => r == $"ok 1 {_playerId}:{Hero}", "the server holds one player node with the character's player id");
        s.Check(68, "still in town, and no item read reached the backend since Enter world", ctx =>
                InTown(ctx) && Fake.Calls(FakeAccountService.Items) == _itemReads)
            .Check(68, "the connection is still joined", ctx => Connection(ctx).Status == ConnectionStatus.Connected)
            .Screenshot(68, "town")
            .End(68);
    }
}

/// <summary>
/// Log out from the system menu in town: the login screen comes back on the login view saying "Logged out.", the backend
/// session is logged out, the local player is gone, and the server saves and lets the character go.
/// </summary>
public sealed class TownLogoutScenario : EnterWorldScenario
{
    public override string Name => "town_logout";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "bea", "Leaver", 4, 1);
        s.At(4, ctx => ((SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group)).Open(), "open the system menu on the select view")
            .Check(4, "the system menu is open, without Log out", ctx => SystemMenu.IsOpenIn(ctx.Tree)
                && !((SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group)).LogoutButton.Visible);
        EnterTown(s, 4);
        s.Check(5, "the menu opened before the join closed with the scene change", ctx => !SystemMenu.IsOpenIn(ctx.Tree))
            .At(5, ctx =>
            {
                var menu = (SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group);
                menu.Open();
                if (!menu.LogoutButton.Visible) ScenarioContext.Fail("the system menu shows no Log out in town");
                LoginSteps.Press(menu.LogoutButton);
            }, "open the system menu and press Log out")
            .WaitUntil(5, "the login screen is back on the login view, logged out", ctx =>
                ctx.Tree.CurrentScene?.SceneFilePath == WorldEntry.MainScene
                && ctx.Tree.CurrentScene.GetNodeOrNull<LoginScreen>("LoginScreen") is { Shown: LoginScreen.View.Login, Busy: false } screen
                && screen.LoginMessage.Text == "Logged out.", NetSeconds)
            .Check(6, "the backend session was logged out once", _ => Fake.Calls(FakeAccountService.Logout) == 1 && Fake.Account is null)
            .Check(6, "no local player is left, and the game is out of the town", _ => PlayerController.Local is null && !WorldEntry.InTown)
            .Check(6, "the connection said goodbye", ctx => Connection(ctx).Status == ConnectionStatus.Closed)
            .Check(6, "the system menu closed with the town", ctx => !SystemMenu.IsOpenIn(ctx.Tree))
            .At(6, ctx => ((SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group)).Open(), "open the system menu on the login screen")
            .Check(6, "it is open and hides Log out", ctx =>
                ((SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group)) is { IsOpen: true } menu && !menu.LogoutButton.Visible)
            .At(6, ctx => ((SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group)).Close(), "close it");
        WaitLeases(s, 7, "0 0 0 0 0", "the player left and its lease ended");
        WaitRoutine(s, 8, () => "players", r => r == "ok 0", "the server holds no player node");
        s.WaitUntil(9, "the server saved the character", _ => Server!.LineWith("saved and let go") is not null, NetSeconds)
            .End(9);
    }
}

/// <summary>
/// The server stops while the player is in town: the shutdown goodbye returns the game to the select view (still logged in,
/// the list read again) with the goodbye's text, and no player is left.
/// </summary>
public sealed class TownServerStopReturnsScenario : EnterWorldScenario
{
    public override string Name => "town_server_stop_returns";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "cid", "Stayer", 3, 0);
        EnterTown(s, 4);
        s.At(5, ctx => ((SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group)).Open(), "open the system menu")
            .Check(5, "the system menu is open in town, with Log out", ctx => SystemMenu.IsOpenIn(ctx.Tree)
                && ((SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group)).LogoutButton.Visible)
            .At(5, _ => Server!.Send("quit"), "stop the server with the menu open")
            .WaitUntil(5, "the select view is back with the shutdown text", ctx =>
                ctx.Tree.CurrentScene?.GetNodeOrNull<LoginScreen>("LoginScreen") is { Shown: LoginScreen.View.Select, Busy: false } screen
                && screen.SelectMessage.Text == ConnectionText.Goodbye(new Disconnect(DisconnectReason.ServerShutdown, "")), NetSeconds)
            .Check(6, "still logged in: the list was read again, no logout", _ => Fake.Calls(FakeAccountService.List) == 2 && Fake.Calls(FakeAccountService.Logout) == 0)
            .Check(6, "no local player is left", _ => PlayerController.Local is null && !WorldEntry.InTown)
            .Check(6, "the system menu closed with the town", ctx => !SystemMenu.IsOpenIn(ctx.Tree))
            .WaitUntil(6, "the server stopped", _ => !Server!.Running, NetSeconds)
            .End(6);
    }
}

/// <summary>
/// Sent back from the town with two characters listed: the select view selects the character just played (the second one),
/// not the first, so a habitual Enter joins as the same character again, and it is on the server just played on.
/// </summary>
public sealed class TownReturnKeepsSelectionScenario : EnterWorldScenario
{
    public override string Name => "town_return_keeps_selection";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "gil", "Hero", 3, 0, listedFirst: "Alpha");
        s.Check(4, "Alpha is listed first and selected", ctx =>
                LoginSteps.Names(ctx) is ["Alpha", "Hero"] && LoginSteps.Screen(ctx).Selected?.Name == "Alpha")
            .At(4, ctx => LoginSteps.Select(ctx, 1), "select Hero")
            .WaitUntil(4, "Hero is selected with its item read done", ctx =>
                LoginSteps.Screen(ctx) is { Busy: false } screen && screen.Selected?.Id == Hero
                && Fake.Calls(FakeAccountService.Items) == 2 && !screen.Summary.Text.Contains("reading"), NetSeconds, setup: true);
        EnterTown(s, 5);
        s.Check(6, "joined as Hero", ctx => Connection(ctx).JoinResult is { Joined: true } r && r.CharacterId == Hero)
            .At(6, _ => Server!.Send("quit"), "stop the server")
            .WaitUntil(6, "the select view is back with the shutdown text and the list read again", ctx =>
                ctx.Tree.CurrentScene?.GetNodeOrNull<LoginScreen>("LoginScreen") is { Shown: LoginScreen.View.Select, Busy: false } screen
                && screen.SelectMessage.Text == ConnectionText.Goodbye(new Disconnect(DisconnectReason.ServerShutdown, ""))
                && Fake.Calls(FakeAccountService.List) == 2, NetSeconds)
            .Check(7, "the character just played, Hero, is selected", ctx =>
                ctx.Tree.CurrentScene?.GetNodeOrNull<LoginScreen>("LoginScreen") is { } screen && screen.Selected?.Id == Hero
                && screen.CharacterList.GetSelectedItems() is [1] && screen.Characters.Select(c => c.Name).SequenceEqual(["Alpha", "Hero"]))
            .Check(7, "the character view is on the server played on", ctx =>
                ctx.Tree.CurrentScene?.GetNodeOrNull<LoginScreen>("LoginScreen") is { } screen && screen.Server?.Port == Server!.Port
                && screen.ServerLabel.Text == $"Server: {LoginSteps.TestServerName}")
            .WaitUntil(7, "the server stopped", _ => !Server!.Running, NetSeconds)
            .End(7);
    }
}

/// <summary>
/// The town doesn't know the game's session (it expired on the backend): the join is refused as a bad session, the login
/// view asks to log in again, and the session is logged out, so nothing on the login view runs with it.
/// </summary>
public sealed class TownJoinBadSessionScenario : EnterWorldScenario
{
    public override string Name => "town_join_bad_session";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "fay", "Stale", 2, 0, serverToken: "token_town_bad_session_other");
        s.At(4, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
            .WaitUntil(4, "the login view asks to log in again", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login, Joining: null } screen
                && screen.LoginMessage.Text == LoginScreen.LogInAgainText, NetSeconds)
            .Check(5, "the town refused it as a bad session", ctx => Connection(ctx).JoinResult is { Joined: false, Refusal: JoinRefusal.BadSession })
            .WaitUntil(5, "the session was logged out and the screen isn't busy", ctx =>
                Fake.Calls(FakeAccountService.Logout) == 1 && Fake.Account is null && !LoginSteps.Screen(ctx).Busy, NetSeconds);
        WaitLeases(s, 6, "0 0 0 0 0", "no lease and no pending join");
        s.End(6);
    }
}

/// <summary>
/// The town answers the join but the player's item state never comes: the join times out like an unanswered one, the select
/// view is unlocked with the no-answer text, and the client's goodbye makes the town save and let the character go.
/// </summary>
public sealed class TownJoinStateMissingScenario : EnterWorldScenario
{
    public override string Name => "town_join_state_missing";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "eve", "Waiter", 2, 1);
        WaitRoutine(s, 4, () => "drop_item_state", r => r == "ok dropping", "the next join answer goes without its item state");
        s.At(4, ctx =>
            {
                Connection(ctx).JoinTimeoutMs = 1500;
                LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton);
            }, "press Enter world with a 1.5 s join timeout")
            .WaitUntil(4, "the town answered the join without the item state", ctx =>
                Connection(ctx).JoinResult is { Joined: true } && Connection(ctx).OwnItems is null, NetSeconds)
            .WaitUntil(4, "the server dropped the item state", _ => Server!.LineWith("item state dropped (test)") is not null, NetSeconds)
            .WaitUntil(5, "the join ended with the no-answer text and the list unlocked", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Joining: null } screen
                && screen.SelectMessage.Text == LoginSteps.OnTestServer(ConnectionText.JoinNoAnswer)
                && screen.CharacterList.MouseFilter == Godot.Control.MouseFilterEnum.Stop, NetSeconds)
            .Check(6, "the game never entered the town", ctx => ctx.Tree.CurrentScene == ctx.Scene && !WorldEntry.InTown && PlayerController.Local is null);
        WaitLeases(s, 6, "0 0 0 0 0", "the town let the character go");
        s.WaitUntil(7, "the server saved the character", _ => Server!.LineWith("saved and let go") is not null, NetSeconds)
            .End(7);
    }
}

/// <summary>
/// A join for a character the town's check doesn't give the account (deleted elsewhere): the town refuses it, the select view
/// says the character is gone and reads the list again, and the screen is unlocked; the game never leaves the select view.
/// </summary>
public sealed class TownJoinGoneScenario : EnterWorldScenario
{
    private readonly Guid _stale = Guid.NewGuid();

    public override string Name => "town_join_gone";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "dee", "Ghost", 5, 0, () => _stale);
        s.At(4, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
            .WaitUntil(4, "the join ended with the gone message and the list read again", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Joining: null } screen
                && screen.SelectMessage.Text == "Ghost is no longer on this account." && Fake.Calls(FakeAccountService.List) == 2, NetSeconds)
            .Check(5, "the town refused it as not the account's character", ctx => Connection(ctx).JoinResult is { Joined: false, Refusal: JoinRefusal.NotYourCharacter })
            .Check(5, "the game stayed on the login screen", ctx => ctx.Tree.CurrentScene == ctx.Scene && !WorldEntry.InTown && PlayerController.Local is null)
            .Check(5, "the connection is closed, not lost", ctx => Connection(ctx).Status is ConnectionStatus.Closed or ConnectionStatus.Refused);
        WaitLeases(s, 6, "0 0 0 0 0", "no lease and no pending join");
        s.End(6);
    }
}
#endif
