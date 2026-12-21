using System.Linq;
using Ashgate.Combat.Loot;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// Ground drops as a text resource (<c>config/ground_loot.tres</c>): the pick-up and scatter numbers (<see cref="GroundLootTuning"/>)
/// and how drops look (<see cref="DropLook"/>), which hold the rules and the sanitizing. Placeholder values (PROVENANCE.md).
/// </summary>
public partial class GroundLootData : Resource
{
    private static readonly GroundLootTuning Tuning = new();
    private static readonly DropLook Look = new();

    [ExportGroup("Pick up and scatter")]
    [Export(PropertyHint.Range, "0,20,0.05,suffix:m")] public float PickupRange { get; set; } = Tuning.PickupRange;

    [Export(PropertyHint.Range, "0,20,0.05,suffix:m")] public float PickupHeight { get; set; } = Tuning.PickupHeight;

    [Export(PropertyHint.Range, "0,20,0.05,suffix:m")] public float ScatterRadius { get; set; } = Tuning.ScatterRadius;

    [Export(PropertyHint.Range, "0.01,1,0.01,suffix:m")] public float ScatterStep { get; set; } = Tuning.ScatterStep;

    /// <summary>Least gap between a new drop and every drop of the same death or already lying in its room (0: off).</summary>
    [Export(PropertyHint.Range, "0,20,0.05,suffix:m")] public float MinDropGap { get; set; } = Tuning.MinDropGap;

    [Export(PropertyHint.Range, "1,1000,1")] public int MaxThrownDropsPerPlayer { get; set; } = Tuning.MaxThrownDropsPerPlayer;

    /// <summary>Half a drop's width; also the margin its scatter area keeps from walls and pillars.</summary>
    [ExportGroup("Look")]
    [Export(PropertyHint.Range, "0.05,1,0.01,suffix:m")] public float DropRadius { get; set; } = Look.DropRadius;

    /// <summary>Beam height per rarity, Common first.</summary>
    [Export] public float[] BeamHeights { get; set; } = [.. Look.BeamHeights];

    /// <summary>Beam colour per rarity, Common first (alpha is ignored).</summary>
    [Export] public Color[] BeamColors { get; set; } = [.. Look.BeamColors.Select(c => new Color(c.R, c.G, c.B))];

    /// <summary>Beam radius (the beam is twice as wide).</summary>
    [Export(PropertyHint.Range, "0.005,0.5,0.005,suffix:m")] public float BeamRadius { get; set; } = Look.BeamRadius;

    /// <summary>Beam opacity, 0 to 1.</summary>
    [Export(PropertyHint.Range, "0,1,0.01")] public float BeamAlpha { get; set; } = Look.BeamAlpha;

    /// <summary>Glow of the drop's box in its rarity's colour (emission energy; 0: none).</summary>
    [Export(PropertyHint.Range, "0,16,0.05")] public float ItemGlow { get; set; } = Look.ItemGlow;

    /// <summary>Physics ticks the pick-up line or "Inventory full" stays on the HUD.</summary>
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int CueTicks { get; set; } = Look.CueTicks;

    /// <summary>Physics ticks the results panel waits after the final room's last drop is gone.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int ResultsDelayTicks { get; set; } = Look.ResultsDelayTicks;

    /// <summary>The pick-up and scatter values as they are in the file, not sanitized yet.</summary>
    public GroundLootTuning ToTuning() => new()
    {
        PickupRange = PickupRange,
        PickupHeight = PickupHeight,
        ScatterRadius = ScatterRadius,
        ScatterStep = ScatterStep,
        MinDropGap = MinDropGap,
        MaxThrownDropsPerPlayer = MaxThrownDropsPerPlayer,
    };

    /// <summary>The look as it is in the file, not sanitized yet.</summary>
    public DropLook ToLook() => new()
    {
        DropRadius = DropRadius,
        BeamRadius = BeamRadius,
        BeamAlpha = BeamAlpha,
        ItemGlow = ItemGlow,
        BeamHeights = [.. BeamHeights ?? []],
        BeamColors = [.. (BeamColors ?? []).Select(c => new RgbColor(c.R, c.G, c.B))],
        CueTicks = CueTicks,
        ResultsDelayTicks = ResultsDelayTicks,
    };
}
