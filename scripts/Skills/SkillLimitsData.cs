using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>Limits skill data sanitizing keeps every skill inside, as a text resource (<c>config/skill_limits.tres</c>). Mirrors <see cref="SkillLimits"/>.</summary>
public partial class SkillLimitsData : Resource
{
    private static readonly SkillLimits Defaults = new();

    [Export(PropertyHint.Range, "0.1,50,0.1,suffix:m")] public float MaxHitboxSize { get; set; } = Defaults.MaxHitboxSize;

    [Export(PropertyHint.Range, "0.1,50,0.1,suffix:m")] public float MaxHitboxReach { get; set; } = Defaults.MaxHitboxReach;

    [Export(PropertyHint.Range, "1,4,1")] public int MaxMilestones { get; set; } = Defaults.MaxMilestones;

    [Export(PropertyHint.Range, "1,64,1")] public int MaxHits { get; set; } = Defaults.MaxHits;

    public SkillLimits ToLimits() => new()
    {
        MaxHitboxSize = MaxHitboxSize,
        MaxHitboxReach = MaxHitboxReach,
        MaxMilestones = MaxMilestones,
        MaxHits = MaxHits,
    };
}
