using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// Added to the dungeon's scene when it is a networked dungeon's (<see cref="WorldEntry.EnterDungeon"/>). When the dungeon
/// process ends the connection: a <see cref="DisconnectReason.ReturnedToTown"/> goodbye (sent back, saved) starts the hop back
/// to the town (<see cref="WorldTravel"/>); any other end returns to the login screen with the reason, as the town does.
/// </summary>
public partial class OnlineDungeon : Node
{
    public const string NodeName = "OnlineDungeon";

    public override void _Process(double delta)
    {
        var tree = GetTree();
        if (!WorldEntry.InDungeon || WorldTravel.Active(tree) || WorldEntry.Connection(tree) is not { } connection) return;
        if (connection.Status == ConnectionStatus.Connected) return;
        if (connection.Goodbye is { Reason: DisconnectReason.ReturnedToTown })
        {
            GD.Print("[world] the dungeon sent the player back to town");
            WorldTravel.ToTown(tree);
            return;
        }
        WorldEntry.Leave(tree, connection.StatusText.Length > 0 ? connection.StatusText : ConnectionText.Lost, logout: false);
    }
}
