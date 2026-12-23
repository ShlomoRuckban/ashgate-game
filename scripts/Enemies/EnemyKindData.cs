using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// One enemy kind as a text resource (the grunt's is <c>config/enemies/grunt.tres</c>): its life numbers, which
/// <see cref="Enemy"/> reads, and how it moves, thinks and attacks, which <see cref="EnemyAI"/> reads. The brain
/// numbers mirror <see cref="EnemyBrainTuning"/>, which holds the rules and sanitizing. Ticks are the enemy's own ticks.
/// </summary>
public partial class EnemyKindData : Resource
{
    private static readonly EnemyBrainTuning BrainDefaults = new();
    private static readonly PoiseTuning PoiseDefaults = new();

    [ExportGroup("Life")]
    [Export(PropertyHint.Range, "1,100000,1")] public int MaxHp { get; set; } = new EnemyTuning().MaxHp;

    /// <summary>0: never armored, so every landed hit flinches it.</summary>
    [Export(PropertyHint.Range, "0,10000,1")] public int MaxPoise { get; set; }

    /// <summary>Own ticks without a landed hit after which partial poise damage refills to max.</summary>
    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int PoiseRecoverDelayTicks { get; set; } = PoiseDefaults.RecoverDelayTicks;

    /// <summary>Own ticks its poise stays Broken (hits flinch it and launchers launch it).</summary>
    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int PoiseBrokenTicks { get; set; } = PoiseDefaults.BrokenTicks;

    /// <summary>Own ticks its poise takes to climb back to max after Broken.</summary>
    [Export(PropertyHint.Range, "0,3600,1,suffix:ticks")] public int PoiseRefillTicks { get; set; } = PoiseDefaults.RefillTicks;

    /// <summary>When a launcher launches it.</summary>
    [Export] public LaunchRule Launch { get; set; } = LaunchRule.Always;

    /// <summary>How long a landed hit flinches it (below 0: the default, with a warning).</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int FlinchTicks { get; set; } = new TargetTuning().FlinchTicks;

    /// <summary>How long a perfect guard staggers it (below 0: the default, with a warning).</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int StaggerTicks { get; set; } = new TargetTuning().StaggerTicks;

    /// <summary>EXP every player in the run gets when one dies during a run (0: none).</summary>
    [Export(PropertyHint.Range, "0,1000000,1")] public int KillExp { get; set; }

    [ExportGroup("Movement")]
    [Export(PropertyHint.Range, "0,20,0.1,suffix:m/s")] public float MoveSpeed { get; set; } = 3.5f;

    /// <summary>How fast it turns toward the way it wants to face while it isn't attacking.</summary>
    [Export(PropertyHint.Range, "0,3600,1,suffix:°/s")] public float TurnSpeedDegrees { get; set; } = 540f;

    /// <summary>Closer than this to where the brain sends it, it stands still.</summary>
    [Export(PropertyHint.Range, "0,2,0.01,suffix:m")] public float StopDistance { get; set; } = 0.15f;

    [ExportGroup("Brain")]
    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int RetargetTicks { get; set; } = BrainDefaults.RetargetTicks;

    [Export(PropertyHint.Range, "0,30,0.05,suffix:m")] public float RetargetMargin { get; set; } = BrainDefaults.RetargetMargin;

    /// <summary>The last ticks of every windup, which hits don't flinch.</summary>
    [Export(PropertyHint.Range, "0,3600,1,suffix:ticks")] public int UninterruptibleTailTicks { get; set; } = BrainDefaults.UninterruptibleTailTicks;

    [Export] public SlotClass SlotClass { get; set; } = BrainDefaults.SlotClass;

    /// <summary>How far from its target it waits without an attack slot. Melee tactics only: a kind with <see cref="Ranged"/> distances ignores it.</summary>
    [Export(PropertyHint.Range, "0,30,0.05,suffix:m")] public float HoldDistance { get; set; } = BrainDefaults.HoldDistance;

    [Export(PropertyHint.Range, "0,30,0.05,suffix:m")] public float SlotSwitchDistance { get; set; } = BrainDefaults.SlotSwitchDistance;

    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int SlotTimeoutTicks { get; set; } = BrainDefaults.SlotTimeoutTicks;

    [Export(PropertyHint.Range, "0,3600,1,suffix:ticks")] public int MinAttackCycleTicks { get; set; } = BrainDefaults.MinAttackCycleTicks;

    /// <summary>Tried in this order.</summary>
    [Export] public EnemyAttackData[] Attacks { get; set; } = [];

    /// <summary>Set: it keeps these distances from its target (<see cref="RangedTactics"/>); unset: it closes in (<see cref="MeleeTactics"/>).</summary>
    [ExportGroup("Tactics")]
    [Export] public RangedTacticsData? Ranged { get; set; }

    /// <summary>What one of this kind drops when it dies (checked against the items by <c>ItemLibrary</c>); none: nothing.</summary>
    [ExportGroup("Loot")]
    [Export] public Items.DropTableData? Drops { get; set; }

    /// <summary>A new tactics instance for one enemy's brain (ranged tactics remember whether they are walking in or backing off).</summary>
    public IEnemyTactics CreateTactics(out IReadOnlyList<string> problems)
    {
        problems = [];
        if (Ranged is null) return MeleeTactics.Instance;
        var tactics = new RangedTactics(Ranged.ToTuning());
        problems = tactics.Problems;
        return tactics;
    }

    /// <summary>The poise numbers as engine-free data (sanitized with the enemy's tuning).</summary>
    public PoiseTuning ToPoiseTuning() => new()
    {
        MaxPoise = MaxPoise,
        RecoverDelayTicks = PoiseRecoverDelayTicks,
        BrokenTicks = PoiseBrokenTicks,
        RefillTicks = PoiseRefillTicks,
    };

    /// <summary>The brain numbers as engine-free data (the brain sanitizes them).</summary>
    public EnemyBrainTuning ToBrainTuning() => new()
    {
        RetargetTicks = RetargetTicks,
        RetargetMargin = RetargetMargin,
        UninterruptibleTailTicks = UninterruptibleTailTicks,
        SlotClass = SlotClass,
        HoldDistance = HoldDistance,
        SlotSwitchDistance = SlotSwitchDistance,
        SlotTimeoutTicks = SlotTimeoutTicks,
        MinAttackCycleTicks = MinAttackCycleTicks,
        Attacks = (Attacks ?? []).Select(a => a?.ToAttack()!).ToList(),
    };
}
