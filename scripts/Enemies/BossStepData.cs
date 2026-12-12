using Ashgate.Combat.Bosses;
using Godot;

namespace Ashgate.Enemies;

/// <summary>One step of a boss pattern as a text sub-resource. Mirrors <see cref="BossPatternStep"/>.</summary>
public partial class BossStepData : Resource
{
    /// <summary>The id of one of the boss's attacks.</summary>
    [Export] public string AttackId { get; set; } = "";

    /// <summary>Own ticks after the attack's recovery before the next step may start.</summary>
    [Export(PropertyHint.Range, "0,3600,1,suffix:ticks")] public int WaitTicks { get; set; }

    public BossPatternStep ToStep() => new(AttackId ?? "", WaitTicks);
}
