using Godot;

namespace Ashgate.Online;

/// <summary>
/// Autoload. Does nothing in a normal run. With <c>-- --server town</c> (or <c>dungeon</c>) it replaces the booted main scene with a
/// <see cref="TownServer"/> (or <see cref="DungeonServer"/>) once <c>Main</c> is ready (like the scenario runner's scene switch), so the server
/// loads the same data and autoloads as the game.
/// </summary>
public partial class ServerBoot : Node
{
    public override void _Ready()
    {
        var kind = OnlineArgs.ServerKind(OnlineArgs.UserArgs());
        if (kind is null) return;
        if (kind is not ("town" or "dungeon"))
        {
            GD.PrintErr($"[server] cannot start: unknown server kind '{kind}' (known: town, dungeon)");
            GetTree().Quit(1);
            return;
        }
        CallDeferred(kind == "town" ? MethodName.StartTown : MethodName.StartDungeon);
    }

    private void StartTown() => Replace(new TownServer { Name = "TownServer" });

    private void StartDungeon() => Replace(new DungeonServer { Name = "DungeonServer" });

    private void Replace(Node server)
    {
        var tree = GetTree();
        tree.CurrentScene?.QueueFree();
        tree.Root.AddChild(server);
        tree.CurrentScene = server;
    }
}
