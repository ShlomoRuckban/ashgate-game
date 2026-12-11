using Godot;

namespace Ashgate.Dev;

/// <summary>
/// What the dev console needs from the player character. The console finds
/// the player as the first node in <see cref="PlayerGroup"/>. A player that
/// doesn't implement this can still be teleported (its position is set
/// directly) but has no god mode.
/// </summary>
public interface IDevCheatTarget
{
    /// <summary>Node group the player character joins.</summary>
    public const string PlayerGroup = "player";

    /// <summary>While true the character takes no damage. Nothing outside the dev console sets it.</summary>
    bool GodMode { get; set; }

    /// <summary>Moves the character to a world position and drops its momentum.</summary>
    void TeleportTo(Vector3 position);
}
