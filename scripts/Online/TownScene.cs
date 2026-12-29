using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The town's root (<c>scenes/town/Town.tscn</c>), on the client. While the player is in town through
/// <see cref="WorldEntry"/>, a connection that ends (the server stopped, kicked the player, or the link dropped) returns to
/// the login screen with the reason, a <see cref="TownPresenceClient"/> reports the player and shows the others, and the town's
/// dungeon handoff starts the hop there (<see cref="WorldTravel"/>), which owns the connection from then on. Opened any other
/// way (the editor), it is just the square.
/// </summary>
public partial class TownScene : Node3D
{
    private ClientConnection? _connection;

    public override void _Ready()
    {
        if (!WorldEntry.InTown)
        {
            GD.Print("[world] the town opened without a join: offline, nothing is saved");
            return;
        }
        AddChild(new TownPresenceClient { Name = TownPresenceClient.NodeName });
        _connection = WorldEntry.Connection(GetTree());
        if (_connection is not null) _connection.MessageReceived += OnMessage;
    }

    public override void _ExitTree()
    {
        if (_connection is not null) _connection.MessageReceived -= OnMessage;
        _connection = null;
    }

    public override void _Process(double delta)
    {
        if (!WorldEntry.InTown || WorldTravel.Active(GetTree()) || WorldEntry.Connection(GetTree()) is not { } connection) return;
        if (connection.Status == ConnectionStatus.Connected) return;
        var text = connection.StatusText.Length > 0 ? connection.StatusText : ConnectionText.Lost;
        WorldEntry.Leave(GetTree(), text, logout: false);
    }

    // Read while the connection hands its packets on; the hop itself starts on the travel's next frame.
    private void OnMessage(IMessage message)
    {
        if (message is DungeonHandoffMessage handoff && IsInsideTree()) WorldTravel.ToDungeon(GetTree(), handoff.Address, handoff.Port, handoff.Token);
    }
}
