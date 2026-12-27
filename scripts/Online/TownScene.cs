using Ashgate.Online.Sessions;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The town's root (<c>scenes/town/Town.tscn</c>), on the client. While the player is in town through
/// <see cref="WorldEntry"/>, a connection that ends (the server stopped, kicked the player, or the link dropped) returns to
/// the login screen with the reason, and a <see cref="TownPresenceClient"/> reports the player and shows the others. Opened
/// any other way (the editor), it is just the square.
/// </summary>
public partial class TownScene : Node3D
{
    public override void _Ready()
    {
        if (!WorldEntry.InTown)
        {
            GD.Print("[world] the town opened without a join: offline, nothing is saved");
            return;
        }
        AddChild(new TownPresenceClient { Name = TownPresenceClient.NodeName });
    }

    public override void _Process(double delta)
    {
        if (!WorldEntry.InTown || WorldEntry.Connection(GetTree()) is not { } connection) return;
        if (connection.Status == ConnectionStatus.Connected) return;
        var text = connection.StatusText.Length > 0 ? connection.StatusText : ConnectionText.Lost;
        WorldEntry.Leave(GetTree(), text, logout: false);
    }
}
