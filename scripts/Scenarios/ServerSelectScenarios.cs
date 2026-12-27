#if DEBUG
using System.Linq;
using Ashgate.BackendClient;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Hosting;
using Ashgate.Online.Sessions;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>
/// The connection flow (design.md): log in with the fake, the server view lists the one server by name (no address) with
/// no character read yet, picking it opens the character view with the list read then, and Enter world joins that server's
/// town through the town join path.
/// </summary>
public sealed class ServerSelectScenario : EnterWorldScenario
{
    public override string Name => "server_select";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        Seed(s, 1, "una", FakeAccountService.TokenOf("una"), "Hero", 2, 0, id => Hero = id);
        s.At(2, ctx =>
            {
                Fake = LoginSteps.Use(new FakeAccountService());
                Fake.Seed("una", "Hero", 2, id: Hero);
                LoginSteps.UseServer(ctx, Server!.Port);
                Connection(ctx).EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
            }, "the fake account lists Hero, and the server view lists the town")
            .At(3, ctx => LoginSteps.LogInOnly(ctx, "una"), "log in as una")
            .Check(4, "the server view lists one server by name, selected, and no character was read", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false, Servers.Count: 1, Server: null } screen
                && screen.ServerList.ItemCount == 1 && screen.ServerList.GetItemText(0) == LoginSteps.TestServerName
                && screen.SelectedServer?.Name == LoginSteps.TestServerName && !screen.ChooseServerButton.Disabled
                && screen.ServersAccountLabel.Text == "Account: una"
                && Fake.Calls(FakeAccountService.Login) == 1 && Fake.Calls(FakeAccountService.List) == 0)
            .Check(4, "no row shows the server's address", ctx =>
                !LoginSteps.Screen(ctx).ServerList.GetItemText(0).Contains("127.0.0.1", System.StringComparison.Ordinal))
            .Screenshot(4, "server_select")
            .At(5, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
            .WaitUntil(5, "the character view shows Hero on the picked server, with the list read once", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Selected.Name: "Hero" } screen
                && screen.Server?.Name == LoginSteps.TestServerName && screen.ServerLabel.Text == $"Server: {LoginSteps.TestServerName}"
                && Fake.Calls(FakeAccountService.List) == 1 && !screen.Summary.Text.Contains("reading"), NetSeconds, setup: true)
            .Screenshot(6, "character_select");
        EnterTown(s, 7);
        s.Check(8, "joined the picked server's town as Hero", ctx =>
                Connection(ctx).JoinResult is { Joined: true } r && r.CharacterId == Hero && WorldEntry.Server?.Port == Server!.Port)
            .WaitUntil(8, "the town logged the join", _ => Server!.LineWith("joined the town as player") is not null, NetSeconds);
        WaitLeases(s, 8, "1 0 0 0 0", "one online lease");
        s.End(9);
    }
}

/// <summary>
/// The pick is what Enter world uses: with two servers listed, a dead port first and the live town second, picking row 1
/// ends on a "can't reach" message that names that server, and after Back to servers, picking row 2 joins the town.
/// </summary>
public sealed class ServerSelectUsesPickScenario : EnterWorldScenario
{
    private const string DeadName = "Dead world";
    private const string LiveName = "Live world";

    public override string Name => "server_select_uses_pick";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        Seed(s, 1, "pia", FakeAccountService.TokenOf("pia"), "Hero", 2, 0, id => Hero = id);
        s.At(2, ctx =>
            {
                Fake = LoginSteps.Use(new FakeAccountService());
                Fake.Seed("pia", "Hero", 2, id: Hero);
                Connection(ctx).ServersForTest =
                [
                    new ServerEntry(DeadName, "127.0.0.1", ServerProcess.FreeUdpPort()),
                    new ServerEntry(LiveName, "127.0.0.1", Server!.Port),
                ];
                Connection(ctx).AnswerTimeoutMs = 500;
                Connection(ctx).EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
            }, "the fake account lists Hero; the server view lists a dead port, then the town")
            .At(3, ctx => LoginSteps.LogInOnly(ctx, "pia"), "log in as pia")
            .Check(4, "the server view lists both, by name, the first selected", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Servers.Count: 2 } screen
                && screen.ServerList.GetItemText(0) == DeadName && screen.ServerList.GetItemText(1) == LiveName
                && screen.SelectedServer?.Name == DeadName)
            .At(4, ctx => LoginSteps.ChooseServer(ctx, 0), "choose row 1, the dead port")
            .Check(5, "the character view is on the dead server", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Selected.Name: "Hero" } screen && screen.Server?.Name == DeadName)
            .At(6, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
            .WaitUntil(6, "the join ended on a can't-reach message naming the dead server", ctx =>
                LoginSteps.Screen(ctx) is { Busy: false, Joining: null } screen
                && screen.SelectMessage.Text == $"{DeadName}: {ConnectionText.CouldNotConnect}", NetSeconds)
            .Check(7, "the town heard no join", _ => Server!.LineWith("joined the town as player") is null)
            .At(7, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).BackToServersButton), "back to the servers")
            .Check(8, "the server view keeps the last pick selected", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false } screen && screen.SelectedServer?.Name == DeadName)
            .At(8, ctx => LoginSteps.ChooseServer(ctx, 1), "choose row 2, the town")
            .Check(9, "the character view is on the town's server, the list read again", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select } screen && screen.Server?.Name == LiveName
                && Fake.Calls(FakeAccountService.List) == 2);
        // On the first attempt: a retry that reached the town after a failed first attempt would hide an ignored pick.
        s.At(10, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
            .WaitUntil(10, "the town is loaded with the player, from the first attempt", ctx =>
            {
                if (CurrentScreen(ctx) is { JoinAttempt: > 1 } screen) ScenarioContext.Fail($"the join went to attempt {screen.JoinAttempt}: '{screen.SelectMessage.Text}'");
                return InTown(ctx);
            }, NetSeconds);
        s.Check(11, "joined the town as Hero, on the server picked", ctx =>
            Connection(ctx).JoinResult is { Joined: true } r && r.CharacterId == Hero && WorldEntry.Server?.Name == LiveName);
        WaitLeases(s, 11, "1 0 0 0 0", "one online lease");
        s.End(12);
    }
}

/// <summary>
/// Back to servers stays usable while a join waits on a server that doesn't answer: it ends the join at once (the
/// connection closes, the list unlocks) and shows the server view, still logged in, without waiting for the timeout.
/// </summary>
public sealed class ServerSelectBackEndsJoinScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "server_select_back_ends_join";

    private static ClientConnection Connection(ScenarioContext ctx) =>
        WorldEntry.Connection(ctx.Tree) ?? throw new ScenarioSetupError("no OnlineConnection autoload");

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            LoginSteps.UseServer(ctx, ServerProcess.FreeUdpPort());
            Connection(ctx).AnswerTimeoutMs = 60_000;
            Connection(ctx).EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
        }, "use the fake backend; list one server at a closed port, with a 60 s hello timeout")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in and choose the server")
        .At(2, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
        .Check(4, "the join is out, the list is locked, and Back to servers is enabled while Log out isn't", ctx =>
            LoginSteps.Screen(ctx) is { Busy: true, Joining.Name: "Hero", BackToServersButton.Disabled: false, LogoutButton.Disabled: true })
        .At(5, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).BackToServersButton), "press Back to servers")
        .Check(6, "the join ended: the server view shows, not busy, and the connection is down", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false, Joining: null }
            && Connection(ctx).Status is not (ConnectionStatus.Connecting or ConnectionStatus.Connected))
        .Check(6, "still logged in", _ => _fake.Calls(FakeAccountService.Logout) == 0 && _fake.Account is not null)
        .At(7, ctx => LoginSteps.ChooseServer(ctx), "choose the server again")
        .Check(8, "the character list is unlocked", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false } screen
            && screen.CharacterList.MouseFilter == Godot.Control.MouseFilterEnum.Stop && screen.CharacterList.FocusMode == Godot.Control.FocusModeEnum.All)
        .Check(68, "a second later no join came back", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Joining: null }
            && Connection(ctx).Status is not (ConnectionStatus.Connecting or ConnectionStatus.Connected))
        .End(68);
}

/// <summary>
/// The character list is read when the character view opens: a failed read keeps the server view with its reason and a
/// second pick reads again; an Unauthorized read (an expired session) returns to the login view.
/// </summary>
public sealed class ServerSelectListFailuresScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "server_select_list_failures";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            _fake.FailNext(FakeAccountService.List, BackendFailure.Unreachable);
        }, "use the fake backend; the next list read fails")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in and choose the server")
        .Check(2, "still on the server view, saying the characters couldn't be read", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false, Server: null } screen
            && screen.ServersMessage.Text == $"The characters couldn't be read. {LoginScreen.FailureText(BackendFailure.Unreachable)}"
            && _fake.Calls(FakeAccountService.List) == 1)
        .At(3, ctx => LoginSteps.ChooseServer(ctx), "choose it again")
        .Check(4, "the character view lists Hero", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select } && LoginSteps.Names(ctx).SequenceEqual(["Hero"])
            && _fake.Calls(FakeAccountService.List) == 2)
        .At(5, ctx =>
        {
            _fake.RemoveStored("tester", "Hero");
            LoginSteps.Press(LoginSteps.Screen(ctx).BackToServersButton);
        }, "Hero is deleted elsewhere; back to the servers")
        .At(6, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
        .Check(7, "the list was read again: Hero is gone", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Characters.Count: 0 } && _fake.Calls(FakeAccountService.List) == 3)
        .At(8, ctx =>
        {
            _fake.FailNext(FakeAccountService.List, BackendFailure.Unauthorized);
            LoginSteps.Press(LoginSteps.Screen(ctx).BackToServersButton);
        }, "the next list read answers Unauthorized; back to the servers")
        .At(9, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
        .Check(10, "back on the login view asking to log in again", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login, Busy: false } screen && screen.LoginMessage.Text == LoginScreen.LogInAgainText)
        .End(11);
}

/// <summary>
/// The second click of a double-click whose first click came before the server view showed: it lands on the server row
/// flagged as a double-click, well past the grace, and picks nothing. A real click and double-click on the row picks it.
/// </summary>
public sealed class ServerSelectIgnoresCarriedDoubleClickScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "server_select_ignores_carried_double_click";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
        }, "use the fake backend, answering at once")
        .At(1, ctx => LoginSteps.LogInOnly(ctx, "tester"), "log in")
        .WaitUntil(1, "the server view shows, not busy", ctx => LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false }, 5, setup: true)
        .At(21, ctx => LoginHeldEnterNoJoinScenario.DoubleClickRow0(LoginSteps.Screen(ctx).ServerList, true), "only the double-click press on the server row, and its release")
        .Check(23, "no pick and no list read", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false, Server: null } && _fake.Calls(FakeAccountService.List) == 0)
        .At(24, ctx => LoginHeldEnterNoJoinScenario.DoubleClickRow0(LoginSteps.Screen(ctx).ServerList, false), "click the server row")
        .At(25, ctx => LoginHeldEnterNoJoinScenario.DoubleClickRow0(LoginSteps.Screen(ctx).ServerList, true), "double-click it")
        .Check(26, "the double-click picked the server", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select } && _fake.Calls(FakeAccountService.List) == 1)
        .End(27);
}
#endif
