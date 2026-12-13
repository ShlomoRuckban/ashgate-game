using System.Collections.Generic;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>One modifier a milestone offers, as a text resource. Mirrors <see cref="SkillModifier"/>.</summary>
public partial class SkillModifierData : Resource
{
    private static readonly SkillModifier Defaults = new();

    [Export] public string Id { get; set; } = Defaults.Id;

    [Export(PropertyHint.Range, "-100,1000,1,suffix:%")] public int DamagePercent { get; set; }

    [Export] public SkillHitData[] ExtraHits { get; set; } = [];

    /// <summary>Added to the launch height factor of launcher hits.</summary>
    [Export(PropertyHint.Range, "-1.3,1.3,0.05")] public float LaunchHeightFactorAdd { get; set; }

    /// <summary>Every hit pulls targets in (with the two numbers below).</summary>
    [Export] public bool PullIn { get; set; }

    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float PullStopDistance { get; set; }

    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float PullDistance { get; set; }

    [Export(PropertyHint.Range, "-36000,36000,1,suffix:ticks")] public int CooldownTicks { get; set; }

    [Export(PropertyHint.Range, "-10000,10000,1")] public int MpCost { get; set; }

    [Export(PropertyHint.Range, "0.25,4,0.05")] public float HitboxScale { get; set; } = Defaults.HitboxScale;

    [Export(PropertyHint.Range, "-5,5,0.05,suffix:m")] public float LungeDistance { get; set; }

    public SkillModifier ToModifier(List<string> problems, string name) => new()
    {
        Id = Id,
        DamagePercent = DamagePercent,
        ExtraHits = SkillFile.ReadHits(ExtraHits, problems, $"{name} extra hit"),
        LaunchHeightFactorAdd = LaunchHeightFactorAdd,
        PullIn = PullIn ? new PullInChange(PullStopDistance, PullDistance) : null,
        CooldownTicks = CooldownTicks,
        MpCost = MpCost,
        HitboxScale = HitboxScale,
        LungeDistance = LungeDistance,
    };
}
