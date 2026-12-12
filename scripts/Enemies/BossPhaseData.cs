using System.Linq;
using Ashgate.Combat.Bosses;
using Godot;

namespace Ashgate.Enemies;

/// <summary>One boss phase as a text sub-resource. Mirrors <see cref="BossPhase"/>, which holds the rules.</summary>
public partial class BossPhaseData : Resource
{
    /// <summary>The phase starts at or below this fraction of max HP (ignored for the first phase).</summary>
    [Export(PropertyHint.Range, "0,1,0.01")] public float HpThreshold { get; set; } = 1f;

    /// <summary>Played in order, then from the top again.</summary>
    [Export] public BossStepData[] Steps { get; set; } = [];

    public BossPhase ToPhase() => new()
    {
        HpThreshold = HpThreshold,
        Pattern = (Steps ?? []).Select(s => s?.ToStep()!).ToList(),
    };
}
