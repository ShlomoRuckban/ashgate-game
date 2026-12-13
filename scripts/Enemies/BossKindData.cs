using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// A boss kind as a text resource (the mid-boss's is <c>config/enemies/midboss.tres</c>): an enemy kind (movement,
/// attacks, flinch numbers) plus its break gauge and phases, which <see cref="BossTuning"/> mirrors. The inherited
/// <see cref="EnemyKindData.StaggerTicks"/> is the boss stagger length. <see cref="Enemy"/> builds a <see cref="Boss"/>
/// from it instead of a plain enemy life, and <see cref="EnemyAI"/> drives that boss.
/// </summary>
public partial class BossKindData : EnemyKindData
{
    private static readonly BossTuning BossDefaults = new();

    public BossKindData()
    {
        StaggerTicks = BossDefaults.StaggerTicks;
        Launch = LaunchRule.WhileGaugeBroken;
        SlotClass = SlotClass.None;
        MinAttackCycleTicks = 0;
    }

    /// <summary>The name on the boss bar (placeholder text, PROVENANCE.md).</summary>
    [ExportGroup("Boss")]
    [Export] public string DisplayName { get; set; } = "Boss";

    /// <summary>The body's radius (its collision capsule's), which the avoidability check keeps the player out of.</summary>
    [Export(PropertyHint.Range, "0.05,5,0.01,suffix:m")] public float BodyRadius { get; set; } = 0.35f;

    [Export(PropertyHint.Range, "1,100000,1")] public int BreakGauge { get; set; } = BossDefaults.BreakGauge;

    /// <summary>Own ticks it stays broken once the gauge empties.</summary>
    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int BrokenTicks { get; set; } = BossDefaults.BrokenTicks;

    /// <summary>What a perfect guard takes off the gauge, besides staggering it.</summary>
    [Export(PropertyHint.Range, "0,100000,1")] public int PerfectGuardBreak { get; set; } = BossDefaults.PerfectGuardBreak;

    /// <summary>First to last, with HP thresholds going down.</summary>
    [Export] public BossPhaseData[] Phases { get; set; } = [];

    private readonly Dictionary<(EnemyTuning Body, BossAvoidabilityRules Rules), CheckedBossTuning> _checked = [];

    /// <summary>Milliseconds the latest check that wasn't cached took (-1: none ran yet).</summary>
    public double LastCheckMilliseconds { get; private set; } = -1;

    /// <summary>How many times the check ran (not served from the kept results).</summary>
    public int ChecksRun { get; private set; }

    /// <summary>
    /// The boss tuning for <paramref name="body"/> (the enemy scene's life numbers with this kind's), sanitized and run
    /// through the avoidability check against <paramref name="rules"/>. The check can take a few hundred ms, so the result
    /// is kept per body and rules: rooms ask for it when they load, and the boss spawned later gets the kept one.
    /// </summary>
    public CheckedBossTuning Checked(EnemyTuning body, BossAvoidabilityRules rules, out bool ran)
    {
        ran = !_checked.TryGetValue((body, rules), out var known);
        if (known is not null) return known;
        var watch = Stopwatch.StartNew();
        var result = new CheckedBossTuning(ToBossTuning(body), rules);
        LastCheckMilliseconds = watch.Elapsed.TotalMilliseconds;
        ChecksRun++;
        return _checked[(body, rules)] = result;
    }

    /// <summary>The boss numbers as engine-free data (the boss sanitizes them).</summary>
    public BossTuning ToBossTuning(EnemyTuning body) => new()
    {
        Body = body,
        Brain = ToBrainTuning(),
        BreakGauge = BreakGauge,
        BrokenTicks = BrokenTicks,
        StaggerTicks = StaggerTicks,
        PerfectGuardBreak = PerfectGuardBreak,
        Phases = (Phases ?? []).Select(p => p?.ToPhase()!).ToList(),
    };
}
