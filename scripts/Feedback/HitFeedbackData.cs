using System.Collections.Generic;
using Ashgate.Combat.Feedback;
using Godot;

namespace Ashgate.Feedback;

/// <summary>
/// Hit feedback numbers as a text resource (<c>config/hit_feedback.tres</c>).
/// Shake ticks are physics ticks (60 per second). The shake part mirrors
/// <see cref="ShakeTuning"/>, which holds the validation.
/// </summary>
public partial class HitFeedbackData : Resource
{
    private static readonly ShakeTuning Defaults = new();

    /// <summary>Peak camera offset for attacks without an <see cref="AttackShake"/> entry (scripted hits).</summary>
    [ExportGroup("Shake")]
    [Export(PropertyHint.Range, "0,0.5,0.005,suffix:m")] public float ShakeStrength { get; set; } = Defaults.DefaultStrength;
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int ShakeTicks { get; set; } = Defaults.DurationTicks;
    /// <summary>Peak camera offset per attack id, in metres.</summary>
    [Export] public Godot.Collections.Dictionary<string, float> AttackShake { get; set; } = [];
    /// <summary>Multiplies every shake (0 = off, 1 = as authored); the hook for a future accessibility setting.</summary>
    [Export(PropertyHint.Range, "0,1,0.05")] public float ShakeScale { get; set; } = Defaults.Scale;

    [ExportGroup("Spark")]
    [Export(PropertyHint.Range, "0.05,2,0.01,suffix:s")] public float SparkSeconds { get; set; } = 0.3f;

    [ExportGroup("Damage number")]
    [Export(PropertyHint.Range, "0.1,3,0.05,suffix:s")] public float NumberSeconds { get; set; } = 0.8f;
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float NumberRise { get; set; } = 0.7f;
    /// <summary>Where a number starts above the target's hurtbox top; clear of the HP label over the dummy.</summary>
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float NumberHeight { get; set; } = 0.65f;
    /// <summary>Gap above the highest number still showing on the same target, for a new number.</summary>
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float NumberStep { get; set; } = 0.3f;

    public ShakeTuning ToShakeTuning()
    {
        var perAttack = new Dictionary<string, float>();
        foreach (var (id, strength) in AttackShake ?? []) perAttack[id] = strength;
        return new ShakeTuning { DefaultStrength = ShakeStrength, DurationTicks = ShakeTicks, PerAttack = perAttack, Scale = ShakeScale };
    }
}
