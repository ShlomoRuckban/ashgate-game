#if DEBUG
using System;
using System.Linq;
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
    /// <paramref name="bar"/> are the stored skills and skillbar, as <see cref="TownJoinScenario.Seed"/> takes them.
    /// </summary>
    protected void SetUpAndLogIn(ScenarioScript s, string account, string name, int level, int items, Func<Guid>? listedId = null,
        string? serverToken = null, string? listedFirst = null, string skills = "-", string bar = "-")
    {
        StartTown(s, 0);
        Seed(s, 1, account, serverToken ?? FakeAccountService.TokenOf(account), name, level, items, id => Hero = id, skills, bar);
        s.At(2, ctx =>
            {
                Fake = LoginSteps.Use(new FakeAccountService());
                if (listedFirst is not null) Fake.Seed(account, listedFirst, 1);
                Fake.Seed(account, name, level, id: listedId?.Invoke() ?? Hero);
                Connection(ctx).ConfiguredTargetForTest = ("127.0.0.1", Server!.Port);
            }, $"the fake account lists {name}, and Enter world goes to the server")
            .At(3, ctx => LoginSteps.LogIn(ctx, account), $"log in as {account}")
            .WaitUntil(3, "the select view shows the character with its item read done", ctx =>
                LoginSteps.Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Selected: not null }
                && Fake.Calls(FakeAccountService.Items) == 1 && !LoginSteps.Screen(ctx).Summary.Text.Contains("reading"), NetSeconds, setup: true);
    }

    /// <summary>Presses Enter world and waits until the town is the current scene with its player ready.</summary>
    protected static void EnterTown(ScenarioScript s, int frame) => s
        .At(frame, ctx => LoginSteps.Press(LoginSteps.Screen(ctx).EnterWorldButton), "press Enter world")
        .WaitUntil(frame, "the town is loaded with the player", InTown, NetSeconds);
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
/// not the first, so a habitual Enter joins as the same character again.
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
                && screen.SelectMessage.Text == ConnectionText.JoinNoAnswer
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
