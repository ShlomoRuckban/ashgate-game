namespace Ashgate.Combat.Bosses;

/// <summary>The boss rooms' floor shape, which the avoidability check doesn't know (<c>scenes/dungeon/BossRoomShell.tscn</c>).</summary>
public static class BossRoom
{
    /// <summary>
    /// Distance from the room's middle to the inner face of each wall, in metres. The final boss's escape attacks are
    /// tested inside it; the scenario <c>boss_data_checked</c> measures the built room against it.
    /// </summary>
    public const float HalfSize = 14f;
}
