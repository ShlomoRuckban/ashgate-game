using Ashgate.Combat.Enemies;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// The shot an enemy attack fires, as a text sub-resource of <see cref="EnemyAttackData"/>. Mirrors
/// <see cref="ProjectileSpec"/>, which holds the rules and sanitizing; the attack's zone becomes the shot's line of fire.
/// </summary>
public partial class EnemyProjectileData : Resource
{
    private static readonly ProjectileSpec Defaults = new();

    [Export(PropertyHint.Range, "0.5,100,0.5,suffix:m/s")] public float Speed { get; set; } = Defaults.Speed;

    /// <summary>How far it flies from the caster; the red line zone is this long.</summary>
    [Export(PropertyHint.Range, "0.5,50,0.5,suffix:m")] public float Range { get; set; } = Defaults.Range;

    /// <summary>Half its hit width; the red line zone is twice this wide.</summary>
    [Export(PropertyHint.Range, "0.05,2,0.01,suffix:m")] public float Radius { get; set; } = Defaults.Radius;

    /// <summary>A target whose feet are higher than this above the caster's floor is out of reach (at least 2 m, so a jump doesn't escape it).</summary>
    [Export(PropertyHint.Range, "2,20,0.1,suffix:m")] public float Height { get; set; } = Defaults.Height;

    /// <summary>The height it flies at above the caster's floor (drawn there, and stopped by walls there).</summary>
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float MuzzleHeight { get; set; } = Defaults.MuzzleHeight;

    public ProjectileSpec ToSpec() => new()
    {
        Speed = Speed,
        Range = Range,
        Radius = Radius,
        Height = Height,
        MuzzleHeight = MuzzleHeight,
    };
}
