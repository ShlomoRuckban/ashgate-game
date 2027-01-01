using System;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Dungeon;
using Ashgate.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Skills;
using Ashgate.UI;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The client's way into the online world once a join went through, between the town and a networked dungeon
/// (<see cref="WorldTravel"/>), and back to the login screen. Entering puts the server's state of the player into the local
/// session holders (<see cref="LootSession"/>, <see cref="SkillSession"/>) under the server's player id and loads
/// <see cref="TownScene"/> (or the dungeon, <see cref="DungeonRun.DungeonScene"/>, quiet: <see cref="DungeonRun.Online"/>, reporting the
/// player's pose and showing the others through a <see cref="TownPresenceClient"/>) with its player set to that id before it enters the tree. The server picked at login (<see cref="Server"/>) stays across the hops.
/// </summary>
public static class WorldEntry
{
    public const string TownScene = "res://scenes/town/Town.tscn";
    public const string MainScene = "res://scenes/Main.tscn";
    public const string ConnectionPath = "/root/OnlineConnection";
    private const string Tag = "[world]";

    /// <summary>The id the server the player is on (the town or a dungeon) gave it; 0 outside the online world.</summary>
    public static long PlayerId { get; private set; }

    /// <summary>In the online world: the town or a networked dungeon (also while travelling between them).</summary>
    public static bool Online => PlayerId > 0;

    /// <summary>In the online dungeon's scene, joined to a dungeon process.</summary>
    public static bool InDungeon { get; private set; }

    public static bool InTown => Online && !InDungeon;

    /// <summary>The character played; null outside the online world.</summary>
    public static Guid? CharacterId { get; private set; }

    /// <summary>The server picked at login, whose town the player joins (also on the way back from a dungeon); null outside the online world.</summary>
    public static Hosting.ServerEntry? Server { get; private set; }

    /// <summary>The travels' legs between the town and a dungeon, counted across travels (<see cref="WorldTravel.MaxLegs"/>).</summary>
    public static Sessions.TravelLegs Legs { get; } = new(WorldTravel.MaxLegs);

    /// <summary>
    /// What the login screen shows when it next opens after the town (null: nothing), whether it logs out first, the
    /// character just played, which the select view selects again, and the server it was played on, whose character
    /// select view the screen opens on.
    /// </summary>
    public static (string Message, bool Logout, Guid? CharacterId, Hosting.ServerEntry? Server)? Return { get; private set; }

    /// <summary>Takes <see cref="Return"/>, so it is shown once.</summary>
    public static (string Message, bool Logout, Guid? CharacterId, Hosting.ServerEntry? Server)? TakeReturn()
    {
        var r = Return;
        Return = null;
        return r;
    }

    public static ClientConnection? Connection(SceneTree tree) => tree.Root.GetNodeOrNull<ClientConnection>(ConnectionPath);

    /// <summary>
    /// Loads the town for the joined player: the server's item and skill state into the session holders, then the town scene in
    /// place of the current one, on <paramref name="server"/>. False, with the reason, if the state can't be shown or the town
    /// can't be loaded.
    /// </summary>
    public static bool Enter(SceneTree tree, Hosting.ServerEntry server, JoinResultMessage joined, ItemStateMessage items, SkillStateMessage skills, out string? problem) =>
        EnterScene(tree, TownScene, server, joined, items, skills, start: null, out problem);

    /// <summary>
    /// Enter world's join was answered with a dungeon's handoff (a relogin routed back to the dungeon holding the character): the server
    /// picked at login and the character are kept for the travel there (<see cref="WorldTravel.FromLogin"/>), before any scene is entered.
    /// </summary>
    public static void BeginRouted(Hosting.ServerEntry server, Guid characterId)
    {
        Server = server;
        CharacterId = characterId;
    }

    /// <summary>
    /// Loads the dungeon a dungeon process let the player into, as <see cref="Enter"/> loads the town, on the login's server
    /// (<see cref="Server"/>). The scene is quiet: no run, no enemies, nothing decided on this client. The player starts where the
    /// dungeon put it (<paramref name="start"/>: its entry, or the pose it held for a reconnect), dead when the dungeon holds it dead.
    /// </summary>
    public static bool EnterDungeon(SceneTree tree, JoinResultMessage joined, ItemStateMessage items, SkillStateMessage skills, StartPoseMessage start,
        out string? problem)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (Server is not { } server)
        {
            problem = "no server: the world was left";
            return false;
        }
        return EnterScene(tree, DungeonRun.DungeonScene, server, joined, items, skills, start, out problem);
    }

    private static bool EnterScene(SceneTree tree, string path, Hosting.ServerEntry server, JoinResultMessage joined, ItemStateMessage items,
        SkillStateMessage skills, StartPoseMessage? start, out string? problem)
    {
        var dungeon = start is not null;
        var playerId = joined.PlayerId;
        void Log(string line) => GD.Print($"{Tag} {line}");
        if (LootSession.UseServerItems(playerId, OwnState.ToStored(items), OwnState.NextIdAbove(items), Log, out problem) is null)
        {
            problem = $"the server's items can't be shown: {problem}";
            LootSession.Reset();
            return false;
        }
        foreach (var line in SkillSession.UseServerState(playerId, skills)) GD.PushWarning($"{Tag} {line}");
        if (SceneCache.Load(path)?.Instantiate() is not Node scene)
        {
            problem = $"{path} can't be loaded";
            Reset();
            return false;
        }
        if (scene.GetNodeOrNull<PlayerController>("Player") is not { } player || (dungeon && scene is not DungeonRun))
        {
            scene.Free();
            problem = dungeon ? $"{path} is no dungeon with a Player" : $"{path} has no Player";
            Reset();
            return false;
        }
        player.PlayerId = playerId;
        if (scene.GetNodeOrNull<Node3D>("SpawnPoint") is { } spawn) player.Transform = spawn.Transform;
        if (start is { Pose: var pose })
        {
            // Set before it enters the tree, so the body, its motor's facing and the camera start there.
            player.Transform = new Transform3D(Basis.FromEuler(new Vector3(0, pose.Yaw, 0)), new Vector3(pose.X, pose.Y, pose.Z));
            player.StartsDead = start.Down;
            Log(FormattableString.Invariant($"the dungeon puts the player at ({pose.X:0.###}, {pose.Y:0.###}, {pose.Z:0.###}), ")
                + $"{start.Life.ToString().ToLowerInvariant()}{(start.RevivesLeft is { } left ? $", {left} revives left" : "")}");
        }
        if (scene is DungeonRun run)
        {
            // Set before it enters the tree: the run and its rooms stay quiet from their first tick. The server decides hits and
            // loot (ADR 0004, "Online"), so here no activation opens and no drop is rolled or claimed while the scene is in.
            run.Online = true;
            Ashgate.Hits.HitPipeline.Instance?.HoldQuiet(run);
            foreach (var drops in run.GetChildren().OfType<GroundDrops>()) drops.Quiet = true;
            run.AddChild(new OnlineDungeon { Name = OnlineDungeon.NodeName });
            run.AddChild(new TownPresenceClient { Name = TownPresenceClient.NodeName });
        }
        PlayerId = playerId;
        CharacterId = joined.CharacterId;
        Server = server;
        InDungeon = dungeon;
        if (Connection(tree) is { } connection) OwnRequests.Begin(connection, items, skills);
        else GD.PushWarning($"{Tag} no connection at {ConnectionPath}: the windows' requests can't reach the server");
        SystemMenu.CloseIn(tree);
        TradeWindow.ClearIn(tree);
#if DEBUG
        // Offline cheats would otherwise carry into the server's world, where the console can't turn them off.
        Ashgate.Dev.DevConsole.EndLocalCheatsIn(tree);
#endif
        var old = tree.CurrentScene;
        tree.Root.AddChild(scene);
        tree.CurrentScene = scene;
        old?.QueueFree();
        Legs.Entered(Ashgate.World.WorldClock.Tick);
        GD.Print($"{Tag} entered the {(dungeon ? "dungeon" : "town")} as {joined.CharacterName} (player {playerId}, level {skills.Level}, {items.Bag.Count} bag items)");
        return true;
    }

    /// <summary>
    /// Leaves the online world for the login screen, which then shows <paramref name="message"/> (logging out first when
    /// <paramref name="logout"/>): a travel under way stops, the connection says goodbye, and the session holders are emptied.
    /// </summary>
    public static void Leave(SceneTree tree, string message, bool logout)
    {
        GD.Print($"{Tag} leaving the {(InDungeon ? "dungeon" : "town")}{(logout ? " (log out)" : "")}: {message}");
        WorldTravel.StopIn(tree);
        Connection(tree)?.Quit();
        var played = CharacterId;
        var server = Server;
        Reset();
        SystemMenu.CloseIn(tree);
        ChatWindow.ClearIn(tree);
        TradeWindow.ClearIn(tree);
        Return = (message, logout, played, server);
        var err = SceneCache.ChangeTo(tree, MainScene);
        if (err != Error.Ok) GD.PushError($"{Tag} could not open {MainScene}: {err}");
    }

    private static void Reset()
    {
        Legs.Reset();
        OwnRequests.End();
        PlayerId = 0;
        InDungeon = false;
        CharacterId = null;
        Server = null;
        LootSession.Reset();
        SkillSession.Reset();
    }
}
