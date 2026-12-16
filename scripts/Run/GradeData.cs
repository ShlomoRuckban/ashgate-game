using Ashgate.Combat.Run;
using Godot;

namespace Ashgate.Run;

/// <summary>
/// A dungeon's grade limits and rewards, as a text resource (<c>config/dungeon_grades.tres</c>), editable in the inspector.
/// Mirrors <see cref="GradeTuning"/>, which holds the rules and the sanitizing. Each category's limits go S, A, B, C; anything
/// worse than C is D. Clear time is in world ticks (60 per second), damage taken in full HP bars.
/// </summary>
public partial class GradeData : Resource
{
    private static readonly GradeTuning Defaults = new();

    [ExportGroup("Clear time (ticks, lower is better)")]
    [Export] public double ClearTimeS { get; set; } = Defaults.ClearTimeTicks.S;
    [Export] public double ClearTimeA { get; set; } = Defaults.ClearTimeTicks.A;
    [Export] public double ClearTimeB { get; set; } = Defaults.ClearTimeTicks.B;
    [Export] public double ClearTimeC { get; set; } = Defaults.ClearTimeTicks.C;

    [ExportGroup("Max combo (higher is better)")]
    [Export] public double MaxComboS { get; set; } = Defaults.MaxCombo.S;
    [Export] public double MaxComboA { get; set; } = Defaults.MaxCombo.A;
    [Export] public double MaxComboB { get; set; } = Defaults.MaxCombo.B;
    [Export] public double MaxComboC { get; set; } = Defaults.MaxCombo.C;

    [ExportGroup("Damage taken (HP bars, lower is better)")]
    [Export] public double DamageTakenS { get; set; } = Defaults.DamageTaken.S;
    [Export] public double DamageTakenA { get; set; } = Defaults.DamageTaken.A;
    [Export] public double DamageTakenB { get; set; } = Defaults.DamageTaken.B;
    [Export] public double DamageTakenC { get; set; } = Defaults.DamageTaken.C;

    [ExportGroup("Revives used (lower is better)")]
    [Export] public double RevivesUsedS { get; set; } = Defaults.RevivesUsed.S;
    [Export] public double RevivesUsedA { get; set; } = Defaults.RevivesUsed.A;
    [Export] public double RevivesUsedB { get; set; } = Defaults.RevivesUsed.B;
    [Export] public double RevivesUsedC { get; set; } = Defaults.RevivesUsed.C;

    [ExportGroup("Rewards per overall grade")]
    [Export] public double ExpMultiplierS { get; set; } = Defaults.RewardS.ExpMultiplier;
    [Export] public int ChestsS { get; set; } = Defaults.RewardS.Chests;
    [Export] public double ExpMultiplierA { get; set; } = Defaults.RewardA.ExpMultiplier;
    [Export] public int ChestsA { get; set; } = Defaults.RewardA.Chests;
    [Export] public double ExpMultiplierB { get; set; } = Defaults.RewardB.ExpMultiplier;
    [Export] public int ChestsB { get; set; } = Defaults.RewardB.Chests;
    [Export] public double ExpMultiplierC { get; set; } = Defaults.RewardC.ExpMultiplier;
    [Export] public int ChestsC { get; set; } = Defaults.RewardC.Chests;
    [Export] public double ExpMultiplierD { get; set; } = Defaults.RewardD.ExpMultiplier;
    [Export] public int ChestsD { get; set; } = Defaults.RewardD.Chests;

    /// <summary>The best overall grade a player with a D in any category can get.</summary>
    [ExportGroup("")]
    [Export] public Grade AnyDCap { get; set; } = Defaults.AnyDCap;

    /// <summary>The dungeon's EXP for a cleared run, before the overall grade's multiplier.</summary>
    [Export(PropertyHint.Range, "0,1000000,1")] public int BaseExp { get; set; } = Defaults.BaseExp;

    /// <summary>The values as they are in the file, not sanitized yet.</summary>
    public GradeTuning ToTuning() => new()
    {
        ClearTimeTicks = new GradeLimits(ClearTimeS, ClearTimeA, ClearTimeB, ClearTimeC),
        MaxCombo = new GradeLimits(MaxComboS, MaxComboA, MaxComboB, MaxComboC),
        DamageTaken = new GradeLimits(DamageTakenS, DamageTakenA, DamageTakenB, DamageTakenC),
        RevivesUsed = new GradeLimits(RevivesUsedS, RevivesUsedA, RevivesUsedB, RevivesUsedC),
        RewardS = new GradeReward(ExpMultiplierS, ChestsS),
        RewardA = new GradeReward(ExpMultiplierA, ChestsA),
        RewardB = new GradeReward(ExpMultiplierB, ChestsB),
        RewardC = new GradeReward(ExpMultiplierC, ChestsC),
        RewardD = new GradeReward(ExpMultiplierD, ChestsD),
        AnyDCap = AnyDCap,
        BaseExp = BaseExp,
    };
}
