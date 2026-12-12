using Godot;

namespace Ashgate.Scenarios;

/// <summary>Where the test room's walls and fixtures are (<c>scenes/TestRoom.tscn</c>), for scenarios that use them.</summary>
internal static class TestRoomLayout
{
    /// <summary>The north wall's inner face (the floor spans -15 to 15 m on both axes).</summary>
    public const float NorthWallFace = -15f;

    /// <summary>The south wall's inner face.</summary>
    public const float SouthWallFace = 15f;

    /// <summary>The east wall's inner face.</summary>
    public const float EastWallFace = 15f;

    /// <summary>The ledge's top; it stands against the west wall, x -15 to -13, z -1 to 1.</summary>
    public const float LedgeTop = 0.75f;

    /// <summary>The ledge's open (east) edge.</summary>
    public const float LedgeEdgeX = -13f;

    /// <summary>The practice strip's centre line along the east wall (2 m wide, z -4.5 to 3.5).</summary>
    public const float StripX = 13.75f;

    /// <summary>Where the sparring post stands, in the north-west part of the room, facing east.</summary>
    public static readonly Vector3 PostHome = new(-10f, 0f, -10f);
}
