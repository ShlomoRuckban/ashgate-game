using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Attacks;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// A character's basic chains as a text resource (the Warrior's is
/// <c>config/warrior_attacks.tres</c>): the LMB chain, the RMB chain, the
/// attack buffer, the down attack, the aerial chain and the air slam. The launcher is a skill (<c>config/skills/</c>). Mirrors <see cref="AttackChainTuning"/>, which holds the
/// rules; <see cref="AttackChainTuning.Sanitized"/> fixes bad values.
/// </summary>
public partial class AttackChainData : Resource
{
    /// <summary>Ticks a click waits for the next chain step (<c>AttackBufferTicks</c>).</summary>
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int BufferTicks { get; set; } = new AttackChainTuning().BufferTicks;

    /// <summary>LMB chain, step 1 first; the last one is the finisher.</summary>
    [Export] public AttackFrameData[] Left { get; set; } = [];

    /// <summary>RMB chain, step 1 first; the last one is the finisher.</summary>
    [Export] public AttackFrameData[] Right { get; set; } = [];

    /// <summary>The down attack (F on the ground), which hits only downed targets.</summary>
    [Export] public AttackFrameData? DownAttack { get; set; }

    /// <summary>Aerial chain (LMB in the air), step 1 first; it runs once per airtime.</summary>
    [ExportGroup("Air")]
    [Export] public AttackFrameData[] Air { get; set; } = [];

    /// <summary>Share of gravity while falling during an aerial attack.</summary>
    [Export(PropertyHint.Range, "0,1,0.05")] public float AirAttackGravityFactor { get; set; } = new AttackChainTuning().AirAttackGravityFactor;

    [Export(PropertyHint.Range, "0.1,30,0.1,suffix:m/s")] public float AirAttackMaxFallSpeed { get; set; } = new AttackChainTuning().AirAttackMaxFallSpeed;

    /// <summary>The air slam (<c>S+LMB</c> in the air): startup hangs, the active ticks are the longest drop, recovery starts on landing.</summary>
    [Export] public AttackFrameData? Slam { get; set; }

    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float SlamMinHeight { get; set; } = new AttackChainTuning().SlamMinHeight;

    [Export(PropertyHint.Range, "1,60,0.5,suffix:m/s")] public float SlamFallSpeed { get; set; } = new AttackChainTuning().SlamFallSpeed;

    /// <summary>The chains as engine-free data. A missing entry becomes a default attack, with a line in <paramref name="problems"/>.</summary>
    public AttackChainTuning ToTuning(List<string> problems)
    {
        var defaults = new AttackChainTuning();
        if (DownAttack is null) problems.Add("no DownAttack entry; using the default down attack");
        if (Slam is null) problems.Add("no Slam entry; using the default slam");
        if (Air is null || Air.Length == 0) problems.Add("no Air entries; using the default aerial chain");
        return new AttackChainTuning
        {
            BufferTicks = BufferTicks,
            Left = Chain(Left, "L", problems),
            Right = Chain(Right, "R", problems),
            DownAttack = DownAttack?.ToData() ?? defaults.DownAttack,
            Air = Air is { Length: > 0 } air ? Chain(air, "A", problems) : defaults.Air,
            AirAttackGravityFactor = AirAttackGravityFactor,
            AirAttackMaxFallSpeed = AirAttackMaxFallSpeed,
            Slam = Slam?.ToData() ?? defaults.Slam,
            SlamMinHeight = SlamMinHeight,
            SlamFallSpeed = SlamFallSpeed,
        };
    }

    private static AttackData[] Chain(AttackFrameData?[]? chain, string name, List<string> problems) =>
        (chain ?? []).Select((frame, i) =>
        {
            if (frame is not null) return frame.ToData();
            problems.Add($"{name} chain entry {i + 1} is missing; using a default attack");
            return new AttackData { Id = $"{name}{i + 1}" };
        }).ToArray();
}
