#if DEBUG
using Ashgate.Dev;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Stand-in player for the dev console scenario, until the real character controller exists.</summary>
public partial class DevCheatTestPlayer : Node3D, IDevCheatTarget
{
    public bool GodMode { get; set; }

    public int Teleports { get; private set; }

    public void TeleportTo(Vector3 position)
    {
        GlobalPosition = position;
        Teleports++;
    }
}
#endif
