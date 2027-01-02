using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The game's hop between the town and a networked dungeon (M8.5b2b1), under the tree's root while it runs so it outlives the
/// scene change: the town's handoff (<see cref="TownScene"/>), or its answer to Enter world's join for a character a dungeon holds
/// (<see cref="FromLogin"/>), starts one to the dungeon, the dungeon's
/// <see cref="DisconnectReason.ReturnedToTown"/> goodbye or a lost dungeon connection (<see cref="OnlineDungeon"/>) one back to the
/// town, and a town that routes that join to the dungeon still holding the character one there again (at most <see cref="MaxLegs"/>
/// legs the game takes on its own, across travels, until the player stays in one scene for a while or chooses a trip). It drives the
/// engine-free <see cref="Travel"/> on the <c>OnlineConnection</c> autoload: the town is left with a goodbye, the dungeon joined
/// with the handoff's token, or the town joined again with the login's session token, on the server picked at login
/// (<see cref="WorldEntry.Server"/>). The current scene stays up (the player was frozen by the start) until the next one is
/// entered; requests wait meanwhile (<see cref="OwnRequests.Pause"/>). A hop that fails for good leaves for the login screen
/// with the reason. Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class WorldTravel : CanvasLayer
{
    public const string NodeName = "WorldTravel";
    public const string ToDungeonText = "Entering the dungeon...";
    public const string ToTownText = "Returning to town...";
    private const string Tag = "[world]";

    /// <summary>
    /// Legs the game may take on its own (after a lost connection, a routed join or a dungeon's refusal) before the player stays in
    /// one scene for the settle time or takes a trip of their own (<see cref="WorldEntry.Legs"/>,
    /// <see cref="Hosting.ClientConfig.TravelSettleMs"/>), before they give up (estimate: there, back, there again, back again).
    /// </summary>
    public const int MaxLegs = 4;
    public const string LegsText = "The town and the dungeon kept sending the character back and forth. Enter the world again.";

    private Travel _travel = new(TravelLeg.ToTown, 0);
    private string _address = "";
    private int _port;
    private string _token = "";

#if DEBUG
    /// <summary>Test only: false keeps the game in town when the town hands it a dungeon (a scenario joins the dungeon itself).</summary>
    public static bool FollowHandoffs { get; set; } = true;
#endif

    public Label Message { get; } = new() { Name = "Message", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    public TravelLeg Leg => _travel.Leg;

#if DEBUG
    /// <summary>Test only: the leg's current attempt sent its join.</summary>
    public bool JoinSent => _travel.JoinSent;
#endif

    /// <summary>The travel under way, or null.</summary>
    public static WorldTravel? In(SceneTree tree) => tree.Root.GetNodeOrNull<WorldTravel>(NodeName);

    public static bool Active(SceneTree tree) => In(tree) is not null;

    /// <summary>
    /// The town handed the player a dungeon at <paramref name="address"/> (empty: the login server's address) and
    /// <paramref name="port"/>: travel there with <paramref name="token"/>. Nothing happens outside the town or while a travel runs.
    /// </summary>
    public static void ToDungeon(SceneTree tree, string address, int port, string token)
    {
#if DEBUG
        if (!FollowHandoffs)
        {
            GD.Print($"{Tag} the town handed over a dungeon; not followed (test)");
            return;
        }
#endif
        if (!WorldEntry.InTown || WorldEntry.Server is not { } server || Active(tree)) return;
        Start(tree, TravelLeg.ToDungeon, address.Length > 0 ? address : server.Address, port, token, chosen: true);
    }

    /// <summary>
    /// Enter world's join for <paramref name="characterId"/> on <paramref name="server"/> was answered with the dungeon holding the
    /// character (a relogin): travel there with the handoff's fresh token, as from the town. The login screen stays until the
    /// dungeon is entered; a failed travel leaves for it with the reason.
    /// </summary>
    public static void FromLogin(SceneTree tree, Hosting.ServerEntry server, System.Guid characterId, DungeonHandoffMessage handoff)
    {
        if (WorldEntry.Online || Active(tree)) return;
        WorldEntry.BeginRouted(server, characterId);
        Start(tree, TravelLeg.ToDungeon, handoff.Address.Length > 0 ? handoff.Address : server.Address, handoff.Port, handoff.Token, chosen: false);
    }

    /// <summary>
    /// The dungeon gave the player back: travel to the login server's town and join it again. <paramref name="chosen"/>: the
    /// dungeon said goodbye (Leave run, the run's end), so the count of legs starts afresh; false for a connection lost without one.
    /// </summary>
    public static void ToTown(SceneTree tree, bool chosen)
    {
        if (!WorldEntry.Online || WorldEntry.Server is not { } server || Active(tree)) return;
        Start(tree, TravelLeg.ToTown, server.Address, server.Port, "", chosen);
    }

    /// <summary>Ends the travel under way, if any (the world is left).</summary>
    public static void StopIn(SceneTree tree)
    {
        if (In(tree) is not { } travel) return;
        tree.Root.RemoveChild(travel);
        travel.QueueFree();
    }

    // Only the trips the game takes on its own count as legs; one the player or a server chose starts the count afresh.
    private static void Start(SceneTree tree, TravelLeg leg, string address, int port, string token, bool chosen)
    {
        if (chosen) WorldEntry.Legs.Reset();
        else if (!TakeLeg(tree))
        {
            GD.Print($"{Tag} travel {(leg == TravelLeg.ToDungeon ? "to the dungeon" : "back to town")} not started: {LegsText}");
            WorldEntry.Leave(tree, LegsText, logout: false);
            return;
        }
        var budget = WorldEntry.Connection(tree)?.EnterWorldBudgetMs ?? Hosting.ClientConfig.DefaultEnterWorldBudgetMs;
        var node = new WorldTravel { Name = NodeName, Layer = 20 };
        node.Begin(leg, address, port, token, budget);
        tree.Root.AddChild(node);
    }

    private void Begin(TravelLeg leg, string address, int port, string token, int budgetMs)
    {
        _travel = new Travel(leg, budgetMs, address, port);
        _address = address;
        _port = port;
        _token = token;
        Message.Text = leg == TravelLeg.ToDungeon ? ToDungeonText : ToTownText;
        GD.Print($"{Tag} travelling {(leg == TravelLeg.ToDungeon ? "to the dungeon" : "back to town")} at {address}:{port}");
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        var panel = new PanelContainer { Name = "Panel", AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0.8f, AnchorBottom = 0.8f };
        panel.CustomMinimumSize = new Vector2(360, 0);
        panel.Position = new Vector2(-180, 0);
        panel.AddChild(Message);
        AddChild(panel);
    }

    public override void _Process(double delta)
    {
        var tree = GetTree();
        if (WorldEntry.Connection(tree) is not { } connection)
        {
            Finish(tree, ConnectionText.Lost);
            return;
        }
        var action = _travel.Step(delta, View(connection, _travel.Leg));
        switch (action.Kind)
        {
            case TravelActionKind.Connect:
                if (_travel.Leg == TravelLeg.ToDungeon && _travel.Attempt == 1)
                {
                    // The town's late answers and the dungeon's first state must not reach the town's player.
                    OwnRequests.Pause();
                    connection.Hop(_address, _port);
                }
                else connection.HopTo(_address, _port);
                return;
            case TravelActionKind.SendJoin:
                if (!SendJoin(connection)) Finish(tree, "The join couldn't be sent. Enter the world again.");
                return;
            case TravelActionKind.Retry:
                GD.Print($"{Tag} travel attempt {_travel.Attempt - 1} failed ({action.Text}); trying again");
                connection.Quit();
                Message.Text = $"{action.Text} Trying again ({_travel.Attempt} of {JoinRetry.MaxAttempts})...";
                return;
            case TravelActionKind.Enter:
                Enter(tree, connection);
                return;
            case TravelActionKind.BackToTown:
                GD.Print($"{Tag} the dungeon gave the character back or was lost on the way in ({action.Text}); returning to town");
                if (WorldEntry.Server is not { } server)
                {
                    Finish(tree, action.Text);
                    return;
                }
                if (!NextLeg(tree)) return;
                Begin(TravelLeg.ToTown, server.Address, server.Port, "", connection.EnterWorldBudgetMs);
                return;
            case TravelActionKind.ToDungeon when action.Handoff is { } handoff && WorldEntry.Server is { } home:
                GD.Print($"{Tag} the town routed the character back to its dungeon (port {handoff.Port}); travelling there");
                if (!NextLeg(tree)) return;
                Begin(TravelLeg.ToDungeon, handoff.Address.Length > 0 ? handoff.Address : home.Address, handoff.Port, handoff.Token, connection.EnterWorldBudgetMs);
                return;
            case TravelActionKind.ToDungeon:
                Finish(tree, ConnectionText.Lost);
                return;
            case TravelActionKind.Fail:
                Finish(tree, action.Text);
                return;
        }
    }

    // A town and a dungeon handing the player back and forth (each leg answering with the other) ends at the login screen.
    private bool NextLeg(SceneTree tree)
    {
        if (TakeLeg(tree)) return true;
        Finish(tree, LegsText);
        return false;
    }

    private static bool TakeLeg(SceneTree tree)
    {
        var settleMs = WorldEntry.Connection(tree)?.TravelSettleMs ?? Hosting.ClientConfig.DefaultTravelSettleMs;
        return WorldEntry.Legs.TryLeg(Ashgate.World.WorldClock.Tick, (long)settleMs * Engine.PhysicsTicksPerSecond / 1000);
    }

    private bool SendJoin(ClientConnection connection)
    {
        if (WorldEntry.CharacterId is not { } character) return false;
        if (_travel.Leg == TravelLeg.ToDungeon) return connection.SendJoinDungeon(character, _token);
        return Login.AccountHost.Service.SessionToken is { } session && connection.SendJoin(session, character);
    }

    private void Enter(SceneTree tree, ClientConnection connection)
    {
        StopIn(tree);
        var joined = connection.JoinResult!;
        var entered = _travel.Leg == TravelLeg.ToDungeon
            ? WorldEntry.EnterDungeon(tree, joined, connection.OwnItems!, connection.OwnSkills!, connection.StartPose!, out var problem)
            : WorldEntry.Enter(tree, WorldEntry.Server!, joined, connection.OwnItems!, connection.OwnSkills!, out problem);
        if (entered) return;
        GD.PushError($"{Tag} the {(_travel.Leg == TravelLeg.ToDungeon ? "dungeon" : "town")} can't be shown: {problem}");
        WorldEntry.Leave(tree, "The world can't be shown. Enter the world again.", logout: false);
    }

    private void Finish(SceneTree tree, string text)
    {
        GD.Print($"{Tag} travel {(_travel.Leg == TravelLeg.ToDungeon ? "to the dungeon" : "back to town")} failed: {text}");
        WorldEntry.Leave(tree, text, logout: false);
    }

    // A dungeon's state includes where it put the player (its start pose).
    private static TravelView View(ClientConnection c, TravelLeg leg)
    {
        var stateIn = c.OwnItems is not null && c.OwnSkills is not null && (leg != TravelLeg.ToDungeon || c.StartPose is not null);
        var link = c.Status switch
        {
            ConnectionStatus.Connecting => TravelLink.Connecting,
            ConnectionStatus.Connected => TravelLink.Connected,
            _ => TravelLink.Ended,
        };
        var end = c switch
        {
            { Goodbye: not null } => JoinEnd.Goodbye,
            { Refusal: not null } => JoinEnd.HelloRefused,
            { Status: ConnectionStatus.Failed, StatusText: ConnectionText.JoinNoAnswer } => JoinEnd.JoinTimedOut,
            { Status: ConnectionStatus.Failed } => JoinEnd.CouldNotConnect,
            _ => JoinEnd.Lost,
        };
        return new TravelView(link, c.JoinResult, stateIn, end, c.Goodbye?.Reason ?? DisconnectReason.Unknown, c.StatusText, c.Handoff);
    }
}
