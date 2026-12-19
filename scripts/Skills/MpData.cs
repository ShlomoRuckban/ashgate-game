using Ashgate.Combat.Players;
using Godot;

namespace Ashgate.Skills;

/// <summary>The player's MP as a text resource (<c>config/player_mp.tres</c>). Mirrors <see cref="MpTuning"/>, which holds the rules.</summary>
public partial class MpData : Resource
{
    private static readonly MpTuning Defaults = new();

    [Export(PropertyHint.Range, "1,10000,1")] public int MaxMp { get; set; } = Defaults.MaxMp;

    /// <summary>MP regained per second, in and out of combat; finer than hundredths is rounded to hundredths.</summary>
    [Export(PropertyHint.Range, "0,1000,0.01")] public double RegenPerSecond { get; set; } = Defaults.RegenPerSecond;

    [Export] public bool RefillOnRevive { get; set; } = Defaults.RefillOnRevive;

    /// <summary>Entering a boss room refills a living player's MP.</summary>
    [Export] public bool RefillOnBossRoom { get; set; } = Defaults.RefillOnBossRoom;

    /// <summary>A dungeon run's start refills the MP of every player in the run.</summary>
    [Export] public bool RefillOnRunStart { get; set; } = Defaults.RefillOnRunStart;

    public MpTuning ToTuning() => new()
    {
        MaxMp = MaxMp,
        RegenPerSecond = RegenPerSecond,
        RefillOnRevive = RefillOnRevive,
        RefillOnBossRoom = RefillOnBossRoom,
        RefillOnRunStart = RefillOnRunStart,
    };
}
