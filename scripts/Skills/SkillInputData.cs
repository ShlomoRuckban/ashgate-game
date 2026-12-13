using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>Skill input timing as a text resource (<c>config/skill_input.tres</c>). Mirrors <see cref="SkillInputTuning"/>, which holds the rules.</summary>
public partial class SkillInputData : Resource
{
    private static readonly SkillInputTuning Defaults = new();

    /// <summary>A sequence's last click and a skillbar key press count for a skill while at most this many ticks old.</summary>
    [Export(PropertyHint.Range, "1,120,1,suffix:ticks")] public int BufferTicks { get; set; } = Defaults.BufferTicks;

    /// <summary>A long press: the button held on this many ticks of the action it cuts short.</summary>
    [Export(PropertyHint.Range, "2,120,1,suffix:ticks")] public int LongPressTicks { get; set; } = Defaults.LongPressTicks;

    public SkillInputTuning ToTuning() => new() { BufferTicks = BufferTicks, LongPressTicks = LongPressTicks };
}
