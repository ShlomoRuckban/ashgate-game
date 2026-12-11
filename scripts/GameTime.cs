using Godot;

namespace Ashgate;

/// <summary>The game's physics clock as configured, independent of slow motion.</summary>
public static class GameTime
{
    public const string TicksPerSecondSetting = "physics/common/physics_ticks_per_second";
    public const int DefaultTicksPerSecond = 60;

    /// <summary>
    /// Physics ticks per second of game time, from the project settings. The
    /// dev console's slow motion changes <see cref="Engine.PhysicsTicksPerSecond"/>,
    /// so convert seconds to ticks with this instead.
    /// </summary>
    public static int BaseTicksPerSecond
    {
        get
        {
            var value = ProjectSettings.GetSetting(TicksPerSecondSetting, DefaultTicksPerSecond);
            return value.VariantType == Variant.Type.Int && value.AsInt32() > 0 ? value.AsInt32() : DefaultTicksPerSecond;
        }
    }
}
