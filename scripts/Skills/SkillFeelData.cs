using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// Thresholds of the skill feel checks as a text resource (<c>config/skill_feel.tres</c>). Mirrors
/// <see cref="SkillFeelTuning"/>. The data tests read the file; the game doesn't run the checks.
/// </summary>
public partial class SkillFeelData : Resource
{
    private static readonly SkillFeelTuning Defaults = new();

    [Export(PropertyHint.Range, "1,600,0.5,suffix:s")] public double RotationEmptySeconds { get; set; } = Defaults.RotationEmptySeconds;

    [Export(PropertyHint.Range, "0,1,0.05")] public double RotationTolerance { get; set; } = Defaults.RotationTolerance;

    [Export(PropertyHint.Range, "1,3600,0.5,suffix:s")] public double MaxSustainedSecondsAtCap { get; set; } = Defaults.MaxSustainedSecondsAtCap;

    /// <summary>Skills the rotation plays besides the basic set and the movement skill (the skillbar's slots).</summary>
    [Export(PropertyHint.Range, "0,100,1")] public int RotationSlots { get; set; } = Defaults.RotationSlots;

    [Export(PropertyHint.Range, "0,10,0.05")] public double MinDamageShare { get; set; } = Defaults.MinDamageShare;

    [Export(PropertyHint.Range, "0,10,0.05")] public double MaxDamageShare { get; set; } = Defaults.MaxDamageShare;

    /// <summary>Highest damage share of the plain LMB chain a movement skill's run may deal with its blasts.</summary>
    [Export(PropertyHint.Range, "0,10,0.05")] public double MaxRunDamageShare { get; set; } = Defaults.MaxRunDamageShare;

    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int MaxProtectedTicks { get; set; } = Defaults.MaxProtectedTicks;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int MaxCountedRecoveryTicks { get; set; } = Defaults.MaxCountedRecoveryTicks;

    [Export(PropertyHint.Range, "1,2000000,1")] public int MaxSearchStates { get; set; } = Defaults.MaxSearchStates;

    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int MaxUltimateProtectedTicks { get; set; } = Defaults.MaxUltimateProtectedTicks;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int MaxUltimateStartupTicks { get; set; } = Defaults.MaxUltimateStartupTicks;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int MaxUltimateRecoveryTicks { get; set; } = Defaults.MaxUltimateRecoveryTicks;

    public SkillFeelTuning ToTuning() => new()
    {
        RotationEmptySeconds = RotationEmptySeconds,
        RotationTolerance = RotationTolerance,
        MaxSustainedSecondsAtCap = MaxSustainedSecondsAtCap,
        RotationSlots = RotationSlots,
        MinDamageShare = MinDamageShare,
        MaxDamageShare = MaxDamageShare,
        MaxRunDamageShare = MaxRunDamageShare,
        MaxProtectedTicks = MaxProtectedTicks,
        MaxCountedRecoveryTicks = MaxCountedRecoveryTicks,
        MaxSearchStates = MaxSearchStates,
        MaxUltimateProtectedTicks = MaxUltimateProtectedTicks,
        MaxUltimateStartupTicks = MaxUltimateStartupTicks,
        MaxUltimateRecoveryTicks = MaxUltimateRecoveryTicks,
    };
}
