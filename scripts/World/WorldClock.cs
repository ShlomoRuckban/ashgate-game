using Godot;

namespace Ashgate.World;

/// <summary>
/// The one world tick gameplay reads: claims, throws, ground drops' landed ticks, enemy and run ticks, hit-stop. In solo it
/// is the physics tick count; the dungeon server's tick replaces it in M8. Nothing else reads
/// <see cref="Engine.GetPhysicsFrames"/> for gameplay (scenario steps may).
/// </summary>
public static class WorldClock
{
    /// <summary>The current world tick; the same for every reader during one physics tick.</summary>
    public static long Tick => (long)Engine.GetPhysicsFrames();
}
