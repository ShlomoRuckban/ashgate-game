using Godot;

namespace Ashgate.Rooms;

/// <summary>One enemy of a wave: its kind (<see cref="Ashgate.Enemies.EnemyCatalog"/>) and the name of its spawn point under the room's "SpawnPoints".</summary>
public partial class RoomSpawnResource : Resource
{
    [Export] public string Kind { get; set; } = "grunt";

    [Export] public string SpawnPoint { get; set; } = "";
}
