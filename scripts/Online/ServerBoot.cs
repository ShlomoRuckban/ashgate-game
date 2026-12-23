using Godot;

namespace Ashgate.Online;

/// <summary>
/// Autoload. Does nothing in a normal run. With <c>-- --server town</c> it replaces the booted main scene with a
/// <see cref="TownServer"/> once <c>Main</c> is ready (like the scenario runner's scene switch), so the server
/// loads the same data and autoloads as the game.
/// </summary>
public partial class ServerBoot : Node
{
    public override void _Ready()
    {
        var kind = OnlineArgs.ServerKind(OnlineArgs.UserArgs());
        if (kind is null) return;
        if (kind != "town")
        {
            GD.PrintErr($"[server] cannot start: unknown server kind '{kind}' (known: town)");
            GetTree().Quit(1);
            return;
        }
        CallDeferred(MethodName.StartTown);
    }

    private void StartTown()
    {
        var tree = GetTree();
        tree.CurrentScene?.QueueFree();
        var server = new TownServer { Name = "TownServer" };
        tree.Root.AddChild(server);
        tree.CurrentScene = server;
    }
}
