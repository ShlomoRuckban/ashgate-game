using Godot;

namespace Ashgate.Rooms;

/// <summary>One wave of a <see cref="RoomResource"/>.</summary>
public partial class RoomWaveResource : Resource
{
    [Export] public RoomSpawnResource[] Spawns { get; set; } = [];

    /// <summary>World ticks between the seal (first wave) or the last death of the wave before, and this wave.</summary>
    [Export(PropertyHint.Range, "0,300,1,suffix:ticks")] public int DelayTicks { get; set; }
}
