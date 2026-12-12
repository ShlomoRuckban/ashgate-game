using Ashgate.Combat.Enemies;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// A ranged enemy's distances, as a text sub-resource of <see cref="EnemyKindData"/>: setting it gives the kind
/// <see cref="RangedTactics"/> instead of the melee default. Mirrors <see cref="RangedTuning"/>, which holds the rules and sanitizing.
/// </summary>
public partial class RangedTacticsData : Resource
{
    private static readonly RangedTuning Defaults = new();

    /// <summary>Where it stops when it walks in or backs off.</summary>
    [Export(PropertyHint.Range, "0,30,0.05,suffix:m")] public float KeepDistance { get; set; } = Defaults.KeepDistance;

    /// <summary>Closer than this, it backs off.</summary>
    [Export(PropertyHint.Range, "0,30,0.05,suffix:m")] public float BackOffDistance { get; set; } = Defaults.BackOffDistance;

    /// <summary>Farther than this, it walks in.</summary>
    [Export(PropertyHint.Range, "0,30,0.05,suffix:m")] public float ApproachDistance { get; set; } = Defaults.ApproachDistance;

    public RangedTuning ToTuning() => new()
    {
        KeepDistance = KeepDistance,
        BackOffDistance = BackOffDistance,
        ApproachDistance = ApproachDistance,
    };
}
