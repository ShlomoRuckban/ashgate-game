using System;
using Ashgate.Characters;
using Ashgate.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Skills;
using Ashgate.UI;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The client's way into the town once the join went through, and back to the login screen. Entering puts the server's
/// state of the player into the local session holders (<see cref="LootSession"/>, <see cref="SkillSession"/>) under the
/// server's player id and loads <see cref="TownScene"/> with its player set to that id before it enters the tree.
/// </summary>
public static class WorldEntry
{
    public const string TownScene = "res://scenes/town/Town.tscn";
    public const string MainScene = "res://scenes/Main.tscn";
    public const string ConnectionPath = "/root/OnlineConnection";
    private const string Tag = "[world]";

    /// <summary>The server's id for the player this client plays in town; 0 outside it.</summary>
    public static long PlayerId { get; private set; }

    public static bool InTown => PlayerId > 0;

    /// <summary>The character played in town; null outside it.</summary>
    public static Guid? CharacterId { get; private set; }

    /// <summary>The server the town is on; null outside it.</summary>
    public static Hosting.ServerEntry? Server { get; private set; }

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
    public static bool Enter(SceneTree tree, Hosting.ServerEntry server, JoinResultMessage joined, ItemStateMessage items, SkillStateMessage skills, out string? problem)
    {
        var playerId = joined.PlayerId;
        void Log(string line) => GD.Print($"{Tag} {line}");
        if (LootSession.UseServerItems(playerId, OwnState.ToStored(items), OwnState.NextIdAbove(items), Log, out problem) is null)
        {
            problem = $"the server's items can't be shown: {problem}";
            LootSession.Reset();
            return false;
        }
        foreach (var line in SkillSession.UseServerState(playerId, skills)) GD.PushWarning($"{Tag} {line}");
        if (SceneCache.Load(TownScene)?.Instantiate() is not Node town)
        {
            problem = $"{TownScene} can't be loaded";
            Reset();
            return false;
        }
        if (town.GetNodeOrNull<PlayerController>("Player") is not { } player)
        {
            town.Free();
            problem = $"{TownScene} has no Player";
            Reset();
            return false;
        }
        player.PlayerId = playerId;
        if (town.GetNodeOrNull<Node3D>("SpawnPoint") is { } spawn) player.Transform = spawn.Transform;
        PlayerId = playerId;
        CharacterId = joined.CharacterId;
        Server = server;
        if (Connection(tree) is { } connection) OwnRequests.Begin(connection, items, skills);
        else GD.PushWarning($"{Tag} no connection at {ConnectionPath}: the windows' requests can't reach the town");
        SystemMenu.CloseIn(tree);
        ChatWindow.ClearIn(tree);
        TradeWindow.ClearIn(tree);
        var old = tree.CurrentScene;
        tree.Root.AddChild(town);
        tree.CurrentScene = town;
        old?.QueueFree();
        GD.Print($"{Tag} entered the town as {joined.CharacterName} (player {playerId}, level {skills.Level}, {items.Bag.Count} bag items)");
        return true;
    }

    /// <summary>
    /// Leaves the town for the login screen, which then shows <paramref name="message"/> (logging out first when
    /// <paramref name="logout"/>): the connection says goodbye, and the session holders are emptied.
    /// </summary>
    public static void Leave(SceneTree tree, string message, bool logout)
    {
        GD.Print($"{Tag} leaving the town{(logout ? " (log out)" : "")}: {message}");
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
        OwnRequests.End();
        PlayerId = 0;
        CharacterId = null;
        Server = null;
        LootSession.Reset();
        SkillSession.Reset();
    }
}
