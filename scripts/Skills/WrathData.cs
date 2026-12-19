using Ashgate.Combat.Players;
using Godot;

namespace Ashgate.Skills;

/// <summary>The Wrath gauge's numbers as a text resource (<c>config/wrath.tres</c>). Mirrors <see cref="WrathTuning"/>, which holds the rules.</summary>
public partial class WrathData : Resource
{
    private static readonly WrathTuning Defaults = new();

    /// <summary>Points in a full gauge.</summary>
    [Export(PropertyHint.Range, "1,1000000,1")] public int Max { get; set; } = Defaults.Max;

    /// <summary>Points per HP the player's hits remove.</summary>
    [Export(PropertyHint.Range, "0,10000,1")] public int DealtPerHp { get; set; } = Defaults.DealtPerHp;

    /// <summary>Points per HP the player loses.</summary>
    [Export(PropertyHint.Range, "0,10000,1")] public int TakenPerHp { get; set; } = Defaults.TakenPerHp;

    /// <summary>Lowest and highest roll for one enemy hit a perfect guard catches, before passives change the range.</summary>
    [Export(PropertyHint.Range, "0,1000000,1")] public int PerfectGuardRollMin { get; set; } = Defaults.PerfectGuardRollMin;

    [Export(PropertyHint.Range, "0,1000000,1")] public int PerfectGuardRollMax { get; set; } = Defaults.PerfectGuardRollMax;

    [ExportGroup("Feel check (data test only)")]
    [Export(PropertyHint.Range, "0.5,20,0.1")] public double RoomsPerFill { get; set; } = Defaults.RoomsPerFill;

    [Export(PropertyHint.Range, "0,1000,0.1")] public double FeelPerfectGuardsPerKiloHp { get; set; } = Defaults.FeelPerfectGuardsPerKiloHp;

    [Export(PropertyHint.Range, "0,1000,0.1")] public double FeelHpLostPerKiloHp { get; set; } = Defaults.FeelHpLostPerKiloHp;

    [Export(PropertyHint.Range, "0.5,20,0.1")] public double DamageOnlyMinRoomsPerFill { get; set; } = Defaults.DamageOnlyMinRoomsPerFill;

    [Export(PropertyHint.Range, "0,1,0.01")] public double FeelMaxDamageShare { get; set; } = Defaults.FeelMaxDamageShare;

    public WrathTuning ToTuning() => new()
    {
        Max = Max,
        DealtPerHp = DealtPerHp,
        TakenPerHp = TakenPerHp,
        PerfectGuardRollMin = PerfectGuardRollMin,
        PerfectGuardRollMax = PerfectGuardRollMax,
        RoomsPerFill = RoomsPerFill,
        FeelPerfectGuardsPerKiloHp = FeelPerfectGuardsPerKiloHp,
        FeelHpLostPerKiloHp = FeelHpLostPerKiloHp,
        DamageOnlyMinRoomsPerFill = DamageOnlyMinRoomsPerFill,
        FeelMaxDamageShare = FeelMaxDamageShare,
    };
}
