using System.Linq;
using Ashgate.BackendClient;
using Ashgate.Characters;
using Ashgate.Login;
using Ashgate.Testing;
using Godot;
using BackendRarity = Ashgate.BackendClient.Rarity;

namespace Ashgate.Scenarios;

internal static class LoginSteps
{
    public static LoginScreen Screen(ScenarioContext ctx) => ctx.Get<LoginScreen>("LoginScreen");

    /// <summary>
    /// An Enter world budget no scenario reaches. The budget counts frame deltas, and a scenario's frames run much faster
    /// than the network, so the default would end joins that are fine in real time.
    /// </summary>
    public const int NoEnterWorldBudgetMs = int.MaxValue;

    public static void Press(Button button) => button.EmitSignal(BaseButton.SignalName.Pressed);

    public static FakeAccountService Use(FakeAccountService fake)
    {
        AccountHost.Use(fake);
        return fake;
    }

    /// <summary>The name of the one server the scenarios list (<see cref="UseServer"/>).</summary>
    public const string TestServerName = "Test town";

    /// <summary>A join failure's text as the character view shows it for the test server.</summary>
    public static string OnTestServer(string text) => LoginScreen.OnServer(new Online.Hosting.ServerEntry(TestServerName, "", 0), text);

#if DEBUG
    /// <summary>Lists one server, the test town at <paramref name="port"/>, on the server view (before it shows).</summary>
    public static void UseServer(ScenarioContext ctx, int port, string host = "127.0.0.1") =>
        (Online.WorldEntry.Connection(ctx.Tree) ?? throw new ScenarioSetupError("no OnlineConnection autoload")).ServersForTest =
            [new Online.Hosting.ServerEntry(TestServerName, host, port)];
#endif

    /// <summary>Logs in, and once the server view shows (at once with an answering fake), picks the first server.</summary>
    public static void LogIn(ScenarioContext ctx, string name)
    {
        LogInOnly(ctx, name);
        if (Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false }) ChooseServer(ctx);
    }

    public static void LogInOnly(ScenarioContext ctx, string name)
    {
        var screen = Screen(ctx);
        screen.NameField.Text = name;
        Press(screen.LoginButton);
    }

    /// <summary>Selects server row <paramref name="index"/> and presses Choose server.</summary>
    public static void ChooseServer(ScenarioContext ctx, int index = 0)
    {
        var screen = Screen(ctx);
        screen.ServerList.Select(index);
        screen.ServerList.EmitSignal(ItemList.SignalName.ItemSelected, index);
        Press(screen.ChooseServerButton);
    }

    public static void Create(ScenarioContext ctx, string name)
    {
        var screen = Screen(ctx);
        screen.NewNameField.Text = name;
        Press(screen.CreateButton);
    }

    public static void Select(ScenarioContext ctx, int index)
    {
        var list = Screen(ctx).CharacterList;
        list.Select(index);
        list.EmitSignal(ItemList.SignalName.ItemSelected, index);
    }

    public static string[] Names(ScenarioContext ctx) => [.. Screen(ctx).Characters.Select(c => c.Name)];

    /// <summary>The stop after a NotFound whose list read still lists <paramref name="name"/>, after exactly these reads.</summary>
    public static bool ShowsUnreadableItems(ScenarioContext ctx, FakeAccountService fake, string name, int lists, int reads)
    {
        var screen = Screen(ctx);
        return screen.Shown == LoginScreen.View.Select && !screen.Busy
            && fake.Calls(FakeAccountService.List) == lists && fake.Calls(FakeAccountService.Items) == reads
            && Names(ctx).Contains(name) && screen.Selected?.Name == name
            && screen.Summary.Text.StartsWith($"{name}: items can't be read now.", System.StringComparison.Ordinal)
            && screen.SelectMessage.Text == $"{name}'s items can't be read now.";
    }

    public static string[] Stored(FakeAccountService fake, string account) => [.. fake.CharactersOf(account).Select(c => c.Name)];
}

/// <summary>With the fake backend: log in, create a character and see it listed, a taken name and the character limit
/// change nothing, and a delete happens only after its confirm.</summary>
public sealed class LoginCreateDeleteScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_create_delete";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService { MaxCharacters = 2 });
            _fake.Seed("other", "Taken");
        }, "use the fake backend: limit 2, another account holds 'Taken'")
        .Check(0, "the login view is shown", ctx => LoginSteps.Screen(ctx).Shown == LoginScreen.View.Login)
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in as tester")
        .Check(3, "the character select view shows the account with no characters", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Characters.Count: 0 } screen
            && screen.AccountLabel.Text == "Account: tester"
            && _fake.Calls(FakeAccountService.Login) == 1 && _fake.Calls(FakeAccountService.List) == 1)
        .At(4, ctx => LoginSteps.Create(ctx, "Hero"), "create Hero")
        .Check(6, "Hero is created, listed and selected", ctx =>
            LoginSteps.Names(ctx).SequenceEqual(["Hero"]) && LoginSteps.Screen(ctx).Selected?.Name == "Hero"
            && LoginSteps.Screen(ctx).SelectMessage.Text == "Hero was created."
            && LoginSteps.Screen(ctx).CharacterList.GetItemText(0) == "Hero · Warrior · level 1 · no branch"
            && LoginSteps.Stored(_fake, "tester").SequenceEqual(["Hero"]))
        .At(7, ctx => LoginSteps.Create(ctx, "taken"), "create 'taken' (another account's name in another case)")
        .Check(9, "a taken name shows its message and changes nothing", ctx =>
            LoginSteps.Screen(ctx).SelectMessage.Text == "That name is taken."
            && LoginSteps.Names(ctx).SequenceEqual(["Hero"])
            && LoginSteps.Stored(_fake, "tester").SequenceEqual(["Hero"]) && LoginSteps.Stored(_fake, "other").SequenceEqual(["Taken"])
            && _fake.Calls(FakeAccountService.Create) == 2 && _fake.Calls(FakeAccountService.List) == 3)
        .At(10, ctx => LoginSteps.Create(ctx, "Second"), "create Second")
        .Check(12, "Second is listed after Hero", ctx => LoginSteps.Names(ctx).SequenceEqual(["Hero", "Second"]))
        .At(13, ctx => LoginSteps.Create(ctx, "Third"), "create Third past the limit")
        .Check(15, "the limit shows its message and changes nothing", ctx =>
            LoginSteps.Screen(ctx).SelectMessage.Text == "This account has reached its character limit."
            && LoginSteps.Names(ctx).SequenceEqual(["Hero", "Second"])
            && LoginSteps.Stored(_fake, "tester").SequenceEqual(["Hero", "Second"])
            && _fake.Calls(FakeAccountService.List) == 4)
        .At(16, ctx =>
        {
            LoginSteps.Select(ctx, 0);
            LoginSteps.Press(LoginSteps.Screen(ctx).DeleteButton);
        }, "select Hero and press Delete")
        .Check(18, "Delete only asks: the confirm row names Hero and nothing is deleted", ctx =>
            LoginSteps.Screen(ctx) is { ConfirmingDelete: true } screen && screen.ConfirmLabel.Text.Contains("Delete Hero?")
            && _fake.Calls(FakeAccountService.Delete) == 0 && LoginSteps.Names(ctx).SequenceEqual(["Hero", "Second"]))
        .Screenshot(18, "delete_confirm")
        .At(19, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).CancelDeleteButton), "press Keep it")
        .Check(21, "keeping it sends no delete", ctx =>
            !LoginSteps.Screen(ctx).ConfirmingDelete && _fake.Calls(FakeAccountService.Delete) == 0
            && LoginSteps.Stored(_fake, "tester").SequenceEqual(["Hero", "Second"]))
        .At(22, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).DeleteButton), "press Delete again")
        .At(23, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).ConfirmDeleteButton), "confirm the delete")
        .Check(25, "Hero is deleted and the list shows only Second", ctx =>
            _fake.Calls(FakeAccountService.Delete) == 1 && LoginSteps.Names(ctx).SequenceEqual(["Second"])
            && LoginSteps.Stored(_fake, "tester").SequenceEqual(["Second"])
            && LoginSteps.Screen(ctx).SelectMessage.Text == "Hero was deleted.")
        .End(26);
}

/// <summary>An Unauthorized answer (to the character list after login, to a list read after a create, to an item read)
/// returns to the login view; logout returns there even on 401.</summary>
public sealed class LoginUnauthorizedScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_unauthorized";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            _fake.FailNext(FakeAccountService.List, BackendFailure.Unauthorized);
        }, "use the fake backend; the next list answers Unauthorized")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in")
        .Check(3, "the list's Unauthorized keeps the login view with 'log in again'", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login, Busy: false } screen
            && screen.LoginMessage.Text == LoginScreen.LogInAgainText && _fake.Calls(FakeAccountService.List) == 1)
        .At(4, ctx => LoginSteps.LogIn(ctx, "tester"), "log in again")
        .Check(6, "now the select view lists Hero", ctx =>
            LoginSteps.Screen(ctx).Shown == LoginScreen.View.Select && LoginSteps.Names(ctx).SequenceEqual(["Hero"]))
        .At(7, ctx =>
        {
            _fake.FailNext(FakeAccountService.List, BackendFailure.Unauthorized);
            LoginSteps.Create(ctx, "Second");
        }, "create Second; the list read after it answers Unauthorized")
        .Check(9, "back on the login view with 'log in again'", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login, Characters.Count: 0 } screen
            && screen.LoginMessage.Text == LoginScreen.LogInAgainText)
        .At(10, ctx => LoginSteps.LogIn(ctx, "tester"), "log in again")
        .Check(12, "the select view lists both", ctx =>
            LoginSteps.Screen(ctx).Shown == LoginScreen.View.Select && LoginSteps.Names(ctx).SequenceEqual(["Hero", "Second"]))
        .At(13, ctx =>
        {
            _fake.FailNext(FakeAccountService.Logout, BackendFailure.Unauthorized);
            LoginSteps.Press(LoginSteps.Screen(ctx).LogoutButton);
        }, "log out; the logout answers 401")
        .Check(15, "logout returned to the login view and the fake is logged out", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login } screen && screen.LoginMessage.Text == "Logged out."
            && _fake.Calls(FakeAccountService.Logout) == 1 && _fake.Account is null)
        .At(16, ctx =>
        {
            _fake.FailNext(FakeAccountService.Items, BackendFailure.Unauthorized);
            LoginSteps.LogIn(ctx, "tester");
        }, "log in; the first item read answers Unauthorized")
        .Check(18, "the item read's Unauthorized returned to the login view", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login } screen && screen.LoginMessage.Text == LoginScreen.LogInAgainText
            && _fake.Calls(FakeAccountService.Items) == 3)
        .End(19);
}

/// <summary>A second login press (and Enter in the name field) while a login is out sends no second call, and a second
/// Choose server press (or a row activation) while the list read is out sends no second list read.</summary>
public sealed class LoginSingleCallScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_single_call";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Hold(FakeAccountService.Login);
        }, "use the fake backend and hold logins")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "press Log in")
        .At(2, ctx =>
        {
            var screen = LoginSteps.Screen(ctx);
            LoginSteps.Press(screen.LoginButton);
            screen.NameField.EmitSignal(LineEdit.SignalName.TextSubmitted, screen.NameField.Text);
        }, "press Log in again and Enter in the name field while the first is out")
        .Check(4, "one login call is out, the button is disabled, still on the login view", ctx =>
            _fake.Calls(FakeAccountService.Login) == 1 && _fake.Waiting(FakeAccountService.Login) == 1
            && LoginSteps.Screen(ctx) is { Busy: true, Shown: LoginScreen.View.Login, LoginButton.Disabled: true })
        .At(5, _ => _fake.Release(FakeAccountService.Login), "let the login answer")
        .Check(8, "the one login landed on the server view, with no list read yet", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false }
            && _fake.Calls(FakeAccountService.Login) == 1 && _fake.Calls(FakeAccountService.List) == 0)
        .At(9, _ => _fake.Hold(FakeAccountService.List), "hold list reads")
        .At(9, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
        .At(10, ctx =>
        {
            var screen = LoginSteps.Screen(ctx);
            LoginSteps.Press(screen.ChooseServerButton);
            screen.ServerList.EmitSignal(ItemList.SignalName.ItemActivated, 0);
        }, "press Choose server again and activate the row while the list read is out")
        .Check(12, "one list read is out, Choose server is disabled, still on the server view", ctx =>
            _fake.Calls(FakeAccountService.List) == 1 && _fake.Waiting(FakeAccountService.List) == 1
            && LoginSteps.Screen(ctx) is { Busy: true, Shown: LoginScreen.View.Servers, ChooseServerButton.Disabled: true })
        .At(13, _ => _fake.Release(FakeAccountService.List), "let the list answer")
        .Check(16, "the one list read landed on the character view", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false } && _fake.Calls(FakeAccountService.List) == 1)
        .End(17);
}

/// <summary>The debug build's offline button opens the test room. It does nothing while a login is out; a call out
/// when the screen closes (an item read) is cancelled without an error, and nothing is called from the test room.</summary>
public sealed class LoginOfflineRoomScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_offline_room";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            _fake.Hold(FakeAccountService.Login);
        }, "use the fake backend and hold logins")
#if DEBUG
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "press Log in")
        .At(3, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).OfflineButton!), "press Offline test room while the login is out")
        .Check(5, "while the login is out the offline button is disabled and does nothing", ctx =>
            _fake.Waiting(FakeAccountService.Login) == 1 && ctx.Tree.CurrentScene == ctx.Scene
            && LoginSteps.Screen(ctx).OfflineButton is { Visible: true, Disabled: true })
        .At(6, _ =>
        {
            _fake.Hold(FakeAccountService.Items);
            _fake.Release(FakeAccountService.Login);
        }, "hold item reads and let the login answer")
        .Check(8, "on the server view, with the offline button there and enabled", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false, OfflineButton: { Visible: true, Disabled: false } })
        .At(8, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
        .Check(9, "on the select view with Hero's item read out", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, OfflineButton.Disabled: false }
            && _fake.Waiting(FakeAccountService.Items) == 1)
        .At(10, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).OfflineButton!), "press Offline test room")
        .Check(16, "the test room is the current scene, with one player", ctx =>
            ctx.Tree.CurrentScene?.SceneFilePath == LoginScreen.TestRoomScene
            && ctx.Tree.GetNodesInGroup(PlayerController.Group).Count == 1)
        .Check(16, "closing the screen cancelled the item read", _ =>
            _fake.Cancelled(FakeAccountService.Items) == 1 && _fake.Waiting(FakeAccountService.Items) == 0)
        .Check(16, "Offline from the select view logged the session out first", _ =>
            _fake.Calls(FakeAccountService.Logout) == 1 && _fake.Account is null)
        .At(17, _ => _fake.Release(FakeAccountService.Items), "release item reads (none waits)")
        .Check(46, "still in the test room; no further call happened", ctx =>
            ctx.Tree.CurrentScene?.SceneFilePath == LoginScreen.TestRoomScene
            && _fake.Calls(FakeAccountService.Login) == 1 && _fake.Calls(FakeAccountService.List) == 1
            && _fake.Calls(FakeAccountService.Items) == 1)
        .End(46);
#else
        .Check(1, "a release build has no offline button", ctx => LoginSteps.Screen(ctx).OfflineButton is null)
        .End(1);
#endif
}

/// <summary>
/// The Enter that submits the login, held: its key repeats reach the server list once it has focus, and none of them picks
/// the server (Godot's ItemList activates on repeats too), well past the activation grace, so no list read starts. A fresh
/// Enter picks it; that Enter held, its repeats reach the character list, and none of them enters the world.
/// </summary>
public sealed class LoginHeldEnterNoJoinScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_held_enter_no_join";

    private static void Enter(bool pressed, bool echo) =>
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, PhysicalKeycode = Key.Enter, Pressed = pressed, Echo = echo });

    private static Online.ClientConnection Connection(ScenarioContext ctx) =>
        Online.WorldEntry.Connection(ctx.Tree) ?? throw new ScenarioSetupError("no OnlineConnection autoload");

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _fake = LoginSteps.Use(new FakeAccountService());
                _fake.Seed("tester", "Hero");
#if DEBUG
                // No town listens there, so a join ends as a failed connect.
                LoginSteps.UseServer(ctx, ServerProcess.FreeUdpPort());
                Connection(ctx).AnswerTimeoutMs = 500;
                Connection(ctx).EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
#endif
            }, "use the fake backend, answering at once; list one server at a closed port")
            .At(1, ctx =>
            {
                var screen = LoginSteps.Screen(ctx);
                screen.NameField.Text = "tester";
                screen.NameField.GrabFocus();
            }, "type the account name")
            .At(2, _ => Enter(true, false), "press Enter in the name box")
            .WaitUntil(2, "the server view shows with the server list focused", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false, Servers.Count: 1 } screen
                && ctx.Tree.Root.GetViewport().GuiGetFocusOwner() == screen.ServerList, 5, setup: true);
        for (var i = 0; i < 30; i++) s.At(4 + 2 * i, _ => Enter(true, true), "a key repeat of the held Enter");
        s.At(64, _ => Enter(false, false), "release Enter")
            .Check(66, "no pick: still on the server view, not busy, and no list read started", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, Busy: false, Server: null } && _fake.Calls(FakeAccountService.List) == 0)
            .Check(66, "the login ran once", _ => _fake.Calls(FakeAccountService.Login) == 1)
            .At(67, _ => Enter(true, false), "a fresh Enter press, held")
            .Check(68, "the fresh press picked the server: the character view shows Hero", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Selected.Name: "Hero", Server.Name: LoginSteps.TestServerName }
                && _fake.Calls(FakeAccountService.List) == 1)
            .WaitUntil(68, "the character list has focus", ctx =>
                ctx.Tree.Root.GetViewport().GuiGetFocusOwner() == LoginSteps.Screen(ctx).CharacterList, 5, setup: true)
            .Check(69, "the connection is idle before the repeats", ctx => Connection(ctx).Status == Online.ConnectionStatus.Idle);
        for (var i = 0; i < 30; i++) s.At(70 + 2 * i, _ => Enter(true, true), "a key repeat of the held Enter");
        s.At(130, _ => Enter(false, false), "release Enter")
            .Check(132, "no join: not joining, not busy, still on the select view", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Joining: null })
            .Check(132, "no connect was attempted", ctx => Connection(ctx).Status == Online.ConnectionStatus.Idle)
            .At(134, _ => Enter(true, false), "a fresh Enter press")
            .At(135, _ => Enter(false, false), "release it")
            .Check(135, "the fresh press enters the world as Hero", ctx => LoginSteps.Screen(ctx).Joining?.Name == "Hero")
            .WaitUntil(136, "that join failed to connect and the list is unlocked", ctx => JoinFailed(ctx), 20)
            .At(137, ctx => DoubleClickRow0(ctx, false), "click Hero's row")
            .At(138, ctx => DoubleClickRow0(ctx, true), "double-click Hero's row")
            .Check(139, "the double-click enters the world as Hero", ctx => LoginSteps.Screen(ctx).Joining?.Name == "Hero")
            .WaitUntil(140, "that join failed to connect too", ctx => JoinFailed(ctx), 20)
            .End(141);
    }

    private static bool JoinFailed(ScenarioContext ctx) =>
        LoginSteps.Screen(ctx) is { Busy: false, Joining: null } screen
        && screen.SelectMessage.Text == LoginSteps.OnTestServer(Online.Sessions.ConnectionText.CouldNotConnect)
        && screen.CharacterList.MouseFilter == Control.MouseFilterEnum.Stop;

    // A press and release at the middle of row 0; the second press of a double-click carries DoubleClick.
    public static void DoubleClickRow0(ScenarioContext ctx, bool doubleClick) => DoubleClickRow0(LoginSteps.Screen(ctx).CharacterList, doubleClick);

    public static void DoubleClickRow0(ItemList list, bool doubleClick)
    {
        var at = list.GetGlobalTransformWithCanvas() * list.GetItemRect(0).GetCenter();
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, DoubleClick = doubleClick, Position = at, GlobalPosition = at });
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = at, GlobalPosition = at });
    }
}

/// <summary>
/// The second click of a double-click whose first click came before the select view showed (mashing the mouse while sent
/// back from the town): it lands on Hero's row flagged as a double-click, well past the grace, and enters nothing.
/// </summary>
public sealed class SelectIgnoresCarriedDoubleClickScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "select_ignores_carried_double_click";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
        }, "use the fake backend, answering at once")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in")
        .WaitUntil(1, "the select view shows Hero, not busy", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Selected.Name: "Hero" }, 5, setup: true)
        .At(21, ctx => LoginHeldEnterNoJoinScenario.DoubleClickRow0(ctx, true), "only the double-click press on Hero's row, and its release")
        .Check(23, "no join", ctx => LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Joining: null })
        .Check(23, "no connect was attempted", ctx =>
            (Online.WorldEntry.Connection(ctx.Tree) ?? throw new ScenarioSetupError("no OnlineConnection autoload")).Status == Online.ConnectionStatus.Idle)
        .End(23);
}

/// <summary>Item reads happen only on the select screen: one per selection, and Enter world cancels the one out and
/// reads nothing more (in the world, item state comes from the game server). With no town to reach, the join fails and
/// says so.</summary>
public sealed class LoginItemReadsScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_item_reads";

    private static ItemState Item(long id, string definition, int level) => new(id, definition, BackendRarity.Rare, level, 1);

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero", level: 7, advancedClass: "BranchA", items: new ItemStateResponse(
                [], [new EquipmentSlotState("weapon", Item(1, "gear.worn_sword", 3)), new EquipmentSlotState("off_hand", Item(2, "gear.worn_shield", 0))],
                [], [new ChestState([]), new ChestState([])], null, 3));
            _fake.Seed("tester", "Alt");
#if DEBUG
            // No town listens there, so the join ends as a failed connect.
            LoginSteps.UseServer(ctx, ServerProcess.FreeUdpPort());
#endif
        }, "use the fake backend: Hero (level 7, branch A, two worn items, two chests) and Alt; list one server at a closed port")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in")
        .Check(3, "Hero's line and item summary come from one item read", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select } screen
            && screen.CharacterList.GetItemText(0) == "Hero · Warrior · level 7 · Branch A"
            && screen.Summary.Text == "Hero: wearing Worn Sword +3, Worn Shield · reward chests waiting: 2"
            && _fake.Calls(FakeAccountService.Items) == 1)
        .Screenshot(3, "select_items")
        .At(4, ctx =>
        {
            _fake.Hold(FakeAccountService.Items);
            LoginSteps.Select(ctx, 1);
        }, "hold item reads and select Alt")
        .Check(16, "once the pick settled, Alt's item read is out", ctx =>
            _fake.Calls(FakeAccountService.Items) == 2 && _fake.Waiting(FakeAccountService.Items) == 1
            && LoginSteps.Screen(ctx).Summary.Text == "Alt: reading items...")
        .At(17, ctx =>
        {
#if DEBUG
            var connection = Online.WorldEntry.Connection(ctx.Tree)!;
            connection.AnswerTimeoutMs = 500;
            connection.EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
#endif
            LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton);
        }, "press Enter world")
        .Check(18, "Enter world is joining as Alt with the list locked, and cancelled the item read", ctx =>
            LoginSteps.Screen(ctx) is { Busy: true, Joining.Name: "Alt" } screen
            && screen.SelectMessage.Text == $"{LoginScreen.EnteringPrefix}Alt..."
            && screen.CharacterList.MouseFilter == Control.MouseFilterEnum.Ignore
            && _fake.Cancelled(FakeAccountService.Items) == 1 && _fake.Waiting(FakeAccountService.Items) == 0)
        .At(19, _ => _fake.Release(FakeAccountService.Items), "release item reads")
        .WaitUntil(19, "the join ended: the town couldn't be reached", ctx =>
            LoginSteps.Screen(ctx) is { Busy: false, Joining: null } screen
            && screen.SelectMessage.Text == LoginSteps.OnTestServer(Online.Sessions.ConnectionText.CouldNotConnect), 20)
        .Check(80, "no item read after Enter world, the cancelled one says it wasn't read, and the list is unlocked", ctx =>
            _fake.Calls(FakeAccountService.Items) == 2 && LoginSteps.Screen(ctx).Summary.Text == "Alt: items not read."
            && LoginSteps.Screen(ctx).CharacterList.MouseFilter == Control.MouseFilterEnum.Stop)
        .End(80);
}

/// <summary>After a login (by Enter in the name field) the server view has keyboard focus on the server list, its one
/// server selected; after the pick the character view has it: the character list when there are characters, else the new
/// name field. Back to servers keeps the login; Log out on either view returns to the login view.</summary>
public sealed class LoginSelectFocusScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_select_focus";

    private static void Enter(ScenarioContext ctx, string name)
    {
        var field = LoginSteps.Screen(ctx).NameField;
        field.Text = name;
        field.EmitSignal(LineEdit.SignalName.TextSubmitted, name);
    }

    private static Control? Focus(ScenarioContext ctx) => ctx.Tree.Root.GuiGetFocusOwner();

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
        }, "use the fake backend: tester has Hero, empty has none")
        .Check(2, "the name field has focus on the login view", ctx => Focus(ctx) == LoginSteps.Screen(ctx).NameField)
        .At(3, ctx => Enter(ctx, "tester"), "log in as tester with Enter")
        .Check(5, "the server list has focus, with its one server selected", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers, SelectedServer: not null, ChooseServerButton.Disabled: false } screen
            && Focus(ctx) == screen.ServerList)
        .At(5, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
        .Check(7, "the character list has focus", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select } screen && Focus(ctx) == screen.CharacterList)
        .At(8, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).BackToServersButton), "back to the servers")
        .Check(10, "the server list has focus again, still logged in", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Servers } screen && Focus(ctx) == screen.ServerList
            && _fake.Calls(FakeAccountService.Logout) == 0 && _fake.Account is not null)
        .At(11, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).ServersLogoutButton), "log out from the server view")
        .Check(13, "back on the login view, logged out, the name field has focus", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login } screen && Focus(ctx) == screen.NameField
            && screen.LoginMessage.Text == "Logged out." && _fake.Calls(FakeAccountService.Logout) == 1 && _fake.Account is null)
        .At(14, ctx => Enter(ctx, "empty"), "log in as empty (no characters) with Enter")
        .At(16, ctx => LoginSteps.ChooseServer(ctx), "choose the server")
        .Check(18, "the new name field has focus", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Characters.Count: 0 } screen && Focus(ctx) == screen.NewNameField)
        .At(19, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).LogoutButton), "log out from the character view")
        .Check(21, "back on the login view, the name field has focus", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login } screen && Focus(ctx) == screen.NameField)
        .End(22);
}

/// <summary>A create whose answer was lost, with the list re-read failing too: creating the same name again answers
/// Conflict, and the list read after it shows the character as the player's own.</summary>
public sealed class LoginLostCreateScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_lost_create";

    public override void Build(ScenarioScript s) => s
        .At(0, _ => _fake = LoginSteps.Use(new FakeAccountService()), "use the fake backend")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in")
        .At(3, ctx =>
        {
            _fake.StoreThenFail(FakeAccountService.Create, BackendFailure.Unreachable);
            _fake.FailNext(FakeAccountService.List, BackendFailure.Unreachable);
            LoginSteps.Create(ctx, "Hero");
        }, "create Hero: stored, but the answer and the list read after it are lost")
        .Check(5, "Hero is stored but not listed", ctx =>
            LoginSteps.Stored(_fake, "tester").SequenceEqual(["Hero"]) && LoginSteps.Names(ctx).Length == 0)
        .At(6, ctx => LoginSteps.Create(ctx, "Hero"), "create Hero again")
        .Check(8, "the Conflict read the list: Hero is listed and named as the player's own", ctx =>
            LoginSteps.Names(ctx).SequenceEqual(["Hero"])
            && LoginSteps.Screen(ctx).SelectMessage.Text == "Hero is already on this account."
            && LoginSteps.Stored(_fake, "tester").SequenceEqual(["Hero"]))
        .End(9);
}

/// <summary>A real Enter in a name box that the backend refuses leaves the box in edit mode, so typing goes on at once:
/// the login box after a name that's too short, the create box after a taken name.</summary>
public sealed class LoginRetypeAfterFailureScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_retype_after_failure";

    // Through Input like a real key, so the box's own submit handling runs (a bare TextSubmitted signal skips it).
    internal static void Focus(LineEdit field, string text)
    {
        field.Text = text;
        field.GrabFocus();
        field.Edit();
    }

    internal static void Enter(bool pressed) =>
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, PhysicalKeycode = Key.Enter, Pressed = pressed });

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("other", "Taken");
        }, "use the fake backend; another account holds 'Taken'")
        .At(2, ctx => Focus(LoginSteps.Screen(ctx).NameField, "ab"), "edit the login box with a 2-letter name")
        .Check(3, "the login box is in edit mode", ctx => LoginSteps.Screen(ctx).NameField.IsEditing())
        .At(3, _ => Enter(true), "press Enter")
        .At(4, _ => Enter(false), "release Enter")
        .Check(6, "the name was refused and the login box is still in edit mode", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Login } screen && _fake.Calls(FakeAccountService.Login) == 1
            && screen.LoginMessage.Text.StartsWith("That name isn't allowed") && screen.NameField.IsEditing())
        .At(7, ctx => LoginSteps.LogIn(ctx, "tester"), "log in as tester")
        .At(10, ctx => Focus(LoginSteps.Screen(ctx).NewNameField, "Taken"), "edit the create box with a taken name")
        .Check(11, "the create box is in edit mode", ctx => LoginSteps.Screen(ctx).NewNameField.IsEditing())
        .At(11, _ => Enter(true), "press Enter")
        .At(12, _ => Enter(false), "release Enter")
        .Check(14, "the create was refused and the create box is still in edit mode", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select } screen && _fake.Calls(FakeAccountService.Create) == 1
            && screen.SelectMessage.Text == "That name is taken." && screen.NewNameField.IsEditing())
        .End(15);
}

/// <summary>Going back to a character whose items were read shows its summary without another item read, until the
/// list is read again.</summary>
public sealed class LoginItemCacheScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_item_cache";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            _fake.Seed("tester", "Alt");
        }, "use the fake backend: Hero and Alt")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in (Hero is selected and read)")
        .At(3, ctx => LoginSteps.Select(ctx, 1), "select Alt")
        .At(20, ctx => LoginSteps.Select(ctx, 0), "select Hero")
        .At(37, ctx => LoginSteps.Select(ctx, 1), "select Alt")
        .At(54, ctx => LoginSteps.Select(ctx, 0), "select Hero")
        .Check(56, "two item reads for four settled selections, and Hero's summary shows", ctx =>
            _fake.Calls(FakeAccountService.Items) == 2 && LoginSteps.Screen(ctx).Summary.Text == "Hero: wearing nothing · reward chests waiting: 0")
        .At(57, ctx => LoginSteps.Create(ctx, "Third"), "create Third (the list is read again)")
        .At(59, ctx => LoginSteps.Select(ctx, 0), "select Hero")
        .Check(75, "after the list read, Third and then Hero are read again", ctx => _fake.Calls(FakeAccountService.Items) == 4)
        .End(76);
}

/// <summary>A second real Enter in the create box after a create (the box was cleared) sends nothing and keeps the
/// success message; an Enter in an empty login box sends nothing either.</summary>
public sealed class LoginDoubleEnterCreateScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_double_enter_create";

    public override void Build(ScenarioScript s) => s
        .At(0, _ => _fake = LoginSteps.Use(new FakeAccountService()), "use the fake backend")
        .At(2, ctx => LoginRetypeAfterFailureScenario.Focus(LoginSteps.Screen(ctx).NameField, ""), "edit the empty login box")
        .At(3, _ => LoginRetypeAfterFailureScenario.Enter(true), "press Enter")
        .At(4, _ => LoginRetypeAfterFailureScenario.Enter(false), "release Enter")
        .Check(6, "an empty login box sends no login", ctx =>
            _fake.Calls(FakeAccountService.Login) == 0 && LoginSteps.Screen(ctx).Shown == LoginScreen.View.Login)
        .At(7, ctx => LoginSteps.LogIn(ctx, "tester"), "log in")
        .At(10, ctx => LoginRetypeAfterFailureScenario.Focus(LoginSteps.Screen(ctx).NewNameField, "Hero"), "type Hero in the create box")
        .At(11, _ => LoginRetypeAfterFailureScenario.Enter(true), "press Enter")
        .At(12, _ => LoginRetypeAfterFailureScenario.Enter(false), "release Enter")
        .Check(13, "Hero was created", ctx => LoginSteps.Screen(ctx).SelectMessage.Text == "Hero was created.")
        .At(15, _ => LoginRetypeAfterFailureScenario.Enter(true), "press Enter again, 4 frames later")
        .At(16, _ => LoginRetypeAfterFailureScenario.Enter(false), "release Enter")
        .Check(18, "the second Enter sent no create and kept the success message", ctx =>
            _fake.Calls(FakeAccountService.Create) == 1 && LoginSteps.Screen(ctx).SelectMessage.Text == "Hero was created."
            && LoginSteps.Names(ctx).SequenceEqual(["Hero"]))
        .End(19);
}

/// <summary>Stepping through the list with a slow backend reads items only once the selection settles.</summary>
public sealed class LoginItemReadDebounceScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_item_read_debounce";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            _fake.Seed("tester", "Alt");
        }, "use the fake backend: Hero and Alt")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in (Hero is selected and read)")
        .At(2, _ => _fake.Hold(FakeAccountService.Items), "hold item reads (a slow backend)")
        .At(3, ctx => LoginSteps.Select(ctx, 1), "select Alt")
        .At(4, ctx => LoginSteps.Select(ctx, 0), "select Hero")
        .At(5, ctx => LoginSteps.Select(ctx, 1), "select Alt")
        .At(6, ctx => LoginSteps.Select(ctx, 0), "select Hero")
        .At(7, _ => _fake.Release(FakeAccountService.Items), "release item reads")
        .Check(30, "at most 2 item reads, and the summary shows Hero", ctx =>
            _fake.Calls(FakeAccountService.Items) <= 2 && LoginSteps.Screen(ctx).Selected?.Name == "Hero"
            && LoginSteps.Screen(ctx).Summary.Text == "Hero: wearing nothing · reward chests waiting: 0")
        .End(31);
}

/// <summary>A character deleted elsewhere (the same account on another PC) answers its item read with NotFound: the
/// screen says it is gone and reads the list again, so it is no longer listed or enterable.</summary>
public sealed class LoginItemsGoneScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_items_gone";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            _fake.Seed("tester", "Bob");
        }, "use the fake backend: Hero and Bob")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in")
        .Check(3, "both are listed, one list read", ctx =>
            LoginSteps.Names(ctx).SequenceEqual(["Hero", "Bob"]) && _fake.Calls(FakeAccountService.List) == 1)
        .At(4, ctx =>
        {
            _fake.RemoveStored("tester", "Bob");
            LoginSteps.Select(ctx, 1);
        }, "Bob is deleted elsewhere; select Bob")
        .Check(17, "the NotFound read the list again: Bob is gone and the screen says so", ctx =>
            _fake.Calls(FakeAccountService.List) == 2 && LoginSteps.Names(ctx).SequenceEqual(["Hero"])
            && LoginSteps.Screen(ctx).SelectMessage.Text == "Bob is no longer on this account."
            && !LoginSteps.Screen(ctx).Summary.Text.Contains("Try again") && !LoginSteps.Screen(ctx).Busy)
        .End(18);
}

/// <summary>A backend that answers NotFound to every item read for a character it still lists (one without the item
/// route, for example): the screen reads the list again once, then stops, instead of looping. Item answers are held
/// and released a frame later, so each arrives after the screen's busy action ended, as with a real backend.</summary>
public sealed class LoginItemsNotFoundListedScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_items_not_found_listed";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.ItemsAlwaysNotFound(_fake.Seed("tester", "Hero").Id);
            _fake.Hold(FakeAccountService.Items);
        }, "use the fake backend: Hero, whose item reads always answer NotFound, held");
        s.At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in");
        for (var f = 2; f < 60; f++)
            s.At(f, _ =>
            {
                if (_fake.Waiting(FakeAccountService.Items) == 0) return;
                _fake.Release(FakeAccountService.Items);
                _fake.Hold(FakeAccountService.Items);
            }, "answer the held item read");
        s.Check(60, "one list read again, then stopped: Hero listed and selected, and the screen says its items can't be read", ctx =>
                LoginSteps.ShowsUnreadableItems(ctx, _fake, "Hero", lists: 2, reads: 2))
            .End(60);
    }
}

/// <summary>The list read after an item read's NotFound fails (Unreachable): picking the character again reads the
/// list again, since the failed read didn't settle whether the character is still there.</summary>
public sealed class LoginItemsGoneListFailedScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_items_gone_list_failed";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.ItemsAlwaysNotFound(_fake.Seed("tester", "Hero").Id);
            _fake.Hold(FakeAccountService.Items);
        }, "use the fake backend: Hero, whose item reads always answer NotFound, held");
        s.At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in");
        s.Check(3, "on Select, one list read, Hero's item read out", ctx =>
            LoginSteps.Screen(ctx).Shown == LoginScreen.View.Select && _fake.Calls(FakeAccountService.List) == 1
            && _fake.Waiting(FakeAccountService.Items) == 1);
        s.At(3, _ =>
        {
            _fake.FailNext(FakeAccountService.List, BackendFailure.Unreachable);
            _fake.Release(FakeAccountService.Items);
            _fake.Hold(FakeAccountService.Items);
        }, "the next list read fails; answer the item read (NotFound)");
        s.Check(8, "the list was read again and failed: Hero still listed, the screen says both", ctx =>
            _fake.Calls(FakeAccountService.List) == 2 && _fake.Calls(FakeAccountService.Items) == 1
            && LoginSteps.Names(ctx).SequenceEqual(["Hero"]) && !LoginSteps.Screen(ctx).Busy
            && LoginSteps.Screen(ctx).SelectMessage.Text
                == "Hero is no longer on this account. The list couldn't be read again. Can't reach the server. Try again.");
        s.Check(8, "the summary no longer says the items are being read", ctx =>
            LoginSteps.Screen(ctx).Summary.Text == "Hero: items can't be read now.");
        s.At(9, ctx => LoginSteps.Select(ctx, 0), "pick Hero again");
        for (var f = 10; f < 60; f++)
            s.At(f, _ =>
            {
                if (_fake.Waiting(FakeAccountService.Items) == 0) return;
                _fake.Release(FakeAccountService.Items);
                _fake.Hold(FakeAccountService.Items);
            }, "answer the held item read");
        s.Check(60, "the new NotFound read the list again, then stopped", ctx =>
                LoginSteps.ShowsUnreadableItems(ctx, _fake, "Hero", lists: 3, reads: 3))
            .End(60);
    }
}

/// <summary>With one character whose item read failed, a real mouse click on its (already selected) row reads its
/// items again after the pick delay. The click goes through <c>Input</c>, so the list's own reselect rule applies.</summary>
public sealed class LoginReselectRetriesItemsScenario : Scenario
{
    private FakeAccountService _fake = new();
    private int _clicks;

    public override string Name => "login_reselect_retries_items";

    // Window coordinates of the row's centre: the event is moved into the viewport by the inverse of its final transform.
    private static Vector2 RowCentre(ItemList list, int index) =>
        list.GetViewport().GetFinalTransform() * (list.GetGlobalTransformWithCanvas() * list.GetItemRect(index).GetCenter());

    private static void Click(ItemList list, int index, bool pressed)
    {
        var at = RowCentre(list, index);
        Input.ParseInputEvent(new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, ButtonMask = pressed ? MouseButtonMask.Left : default, Pressed = pressed,
            Position = at, GlobalPosition = at,
        });
    }

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.Seed("tester", "Hero");
            _fake.FailNext(FakeAccountService.Items, BackendFailure.Unreachable);
        }, "use the fake backend: Hero; the next item read fails")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in (Hero is selected and read)")
        .Check(5, "Hero is selected and its items can't be read, after one item read", ctx =>
            LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select } screen && screen.Selected?.Name == "Hero"
            && screen.Summary.Text.StartsWith("Hero: items can't be read now.", System.StringComparison.Ordinal)
            && _fake.Calls(FakeAccountService.Items) == 1)
        .At(5, ctx =>
        {
            var list = LoginSteps.Screen(ctx).CharacterList;
            var local = list.GetItemRect(0).GetCenter();
            if (list.GetItemAtPosition(local, true) != 0) ScenarioContext.Fail($"row 0 isn't under {local}");
            list.ItemClicked += (_, _, _) => _clicks++;
        }, "row 0's centre is on row 0; count clicks the list receives")
        .At(6, ctx => Click(LoginSteps.Screen(ctx).CharacterList, 0, true), "press the left button on Hero's row")
        .At(7, ctx => Click(LoginSteps.Screen(ctx).CharacterList, 0, false), "release it")
        .Check(8, "the list received the click and Hero is still selected", ctx =>
            _clicks == 1 && LoginSteps.Screen(ctx).Selected?.Name == "Hero")
        .At(20, _ =>
        {
            if (_fake.Calls(FakeAccountService.Items) is var reads and not 2)
                ScenarioContext.Fail($"{reads} item reads after the click, want 2");
        }, "after the pick delay, Hero's items were read again")
        .Check(20, "the summary shows Hero's items", ctx =>
            LoginSteps.Screen(ctx).Summary.Text == "Hero: wearing nothing · reward chests waiting: 0")
        .End(21);
}

/// <summary>A pick made while the list is read again after a NotFound is kept when the list arrives.</summary>
public sealed class LoginPickDuringGoneRefreshScenario : Scenario
{
    private FakeAccountService _fake = new();

    public override string Name => "login_pick_during_gone_refresh";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _fake = LoginSteps.Use(new FakeAccountService());
            _fake.ItemsAlwaysNotFound(_fake.Seed("tester", "Hero").Id);
            _fake.Seed("tester", "Alt");
            _fake.Hold(FakeAccountService.Items);
        }, "use the fake backend: Hero (item reads always NotFound) and Alt; hold item reads")
        .At(1, ctx => LoginSteps.LogIn(ctx, "tester"), "log in (Hero is selected and read)")
        .At(2, _ =>
        {
            _fake.Hold(FakeAccountService.List);
            _fake.Release(FakeAccountService.Items);
            _fake.Hold(FakeAccountService.Items);
        }, "hold list reads; answer Hero's item read (NotFound)")
        .Check(4, "Hero's NotFound started a list read, which is held", ctx =>
            _fake.Calls(FakeAccountService.List) == 2 && _fake.Waiting(FakeAccountService.List) == 1
            && LoginSteps.Screen(ctx).Busy && LoginSteps.Screen(ctx).Selected?.Name == "Hero")
        .At(4, ctx => LoginSteps.Select(ctx, 1), "pick Alt")
        .At(5, _ => _fake.Release(FakeAccountService.List), "answer the list read")
        .Check(8, "the list was read and Alt stays picked", ctx =>
            _fake.Calls(FakeAccountService.List) == 2 && !LoginSteps.Screen(ctx).Busy
            && LoginSteps.Names(ctx).SequenceEqual(["Hero", "Alt"]) && LoginSteps.Screen(ctx).Selected?.Name == "Alt")
        .End(9);
}

/// <summary>
/// Live check against a running backend (CLAUDE.md, "Backend client"): with <c>ASHGATE_BACKEND_URL</c> set, the screens
/// log in through the real client, create a character, see it listed, delete it after the confirm and log out. Without
/// it the scenario only logs that it was skipped, like <c>LiveBackendTests</c>. Leaves one <c>lv…</c> account behind.
/// </summary>
public sealed class LoginLiveBackendScenario : Scenario
{
    private const string UrlVariable = "ASHGATE_BACKEND_URL";
    // A wall-clock budget, not game time: each frame sleeps 10 ms while a call is out, so about 60 s for the whole check.
    private const int Frames = 6000;

    private enum Phase { LogIn, Server, Create, Delete, Confirm, LogOut, Done }

    private Phase _phase;
    private string _character = "";
    private bool _sent;

    public override string Name => "login_live_backend";

    public override void Build(ScenarioScript s)
    {
        var url = System.Environment.GetEnvironmentVariable(UrlVariable);
        if (string.IsNullOrEmpty(url))
        {
            s.At(0, ctx => ctx.Log($"skipped: {UrlVariable} is not set"), "skip without a backend").End(0);
            return;
        }
        var suffix = System.Guid.NewGuid().ToString("N")[..8];
        var account = "lv" + suffix;
        _character = "lc" + suffix;
        s.At(0, _ => AccountHost.Use(new BackendAccountService(new PlayerBackendClient(new BackendClientOptions { BaseUrl = new System.Uri(url) }))),
            "use the real backend client");
        for (var f = 1; f < Frames; f++) s.At(f, ctx => Step(ctx, account), "drive the live check");
        s.Check(Frames, "the live check went through login, create, list, delete and logout", _ => _phase == Phase.Done).End(Frames);
    }

    // One action per phase, then its observed result; sleeps while a call is out so the frames don't run out first.
    private void Step(ScenarioContext ctx, string account)
    {
        if (_phase == Phase.Done) return;
        var screen = LoginSteps.Screen(ctx);
        if (screen.Busy)
        {
            OS.DelayMsec(10);
            return;
        }
        if (!_sent)
        {
            _sent = true;
            ctx.Log($"live check: {_phase}");
            switch (_phase)
            {
                case Phase.LogIn: LoginSteps.LogInOnly(ctx, account); break;
                case Phase.Server: LoginSteps.ChooseServer(ctx); break;
                case Phase.Create: LoginSteps.Create(ctx, _character); break;
                case Phase.Delete:
                    LoginSteps.Select(ctx, System.Array.IndexOf(LoginSteps.Names(ctx), _character));
                    LoginSteps.Press(screen.DeleteButton);
                    break;
                case Phase.Confirm: LoginSteps.Press(screen.ConfirmDeleteButton); break;
                case Phase.LogOut: LoginSteps.Press(screen.LogoutButton); break;
            }
            return;
        }
        var reached = _phase switch
        {
            Phase.LogIn => screen.Shown == LoginScreen.View.Servers,
            Phase.Server => screen.Shown == LoginScreen.View.Select,
            Phase.Create => LoginSteps.Names(ctx).Contains(_character) && screen.SelectMessage.Text == $"{_character} was created.",
            Phase.Delete => screen.ConfirmingDelete,
            Phase.Confirm => !LoginSteps.Names(ctx).Contains(_character) && screen.SelectMessage.Text == $"{_character} was deleted.",
            Phase.LogOut => screen.Shown == LoginScreen.View.Login && screen.LoginMessage.Text == "Logged out.",
            _ => true,
        };
        if (!reached)
            ScenarioContext.Fail($"live check: {_phase} ended without its result (login: '{screen.LoginMessage.Text}', servers: '{screen.ServersMessage.Text}', select: '{screen.SelectMessage.Text}')");
        ctx.Log($"live check: {_phase} done");
        _phase++;
        _sent = false;
    }
}
