using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// One skill as a text resource in <c>config/skills/</c> (the launch skill is <c>warrior_launcher.tres</c>). Mirrors
/// <see cref="SkillData"/>, which holds the rules; <see cref="SkillData.Sanitized"/> fixes bad values. Of
/// <see cref="Frames"/> only the timing, the windows, the cancels, the lunge and the move and turn factors count; the
/// hits carry damage, hitboxes and reactions. A window whose end is below its start is empty.
/// </summary>
public partial class SkillFile : Resource
{
    private static readonly SkillData Defaults = new();

    /// <summary>Dot-separated lower case segments, for example <c>warrior.launcher</c>.</summary>
    [Export] public string Id { get; set; } = Defaults.Id;

    /// <summary>The name the skill window shows (placeholder text); empty: made from the id's last segment.</summary>
    [Export] public string DisplayName { get; set; } = "";

    /// <summary>The skill window's description line (placeholder text); empty: none.</summary>
    [Export(PropertyHint.MultilineText)] public string Description { get; set; } = "";

    [Export] public string ClassId { get; set; } = Defaults.ClassId;

    [Export] public SkillSection Section { get; set; } = Defaults.Section;

    [Export] public SkillRole Role { get; set; } = Defaults.Role;

    /// <summary>The input sequence (basic set only), for example <c>S+L</c>; empty for none.</summary>
    [Export] public string Sequence { get; set; } = "";

    /// <summary>The sequence's last step is a long press.</summary>
    [Export] public bool LongPress { get; set; }

    [Export] public SkillStart StartsOn { get; set; } = Defaults.StartsOn;

    /// <summary>MP cost at rank 1.</summary>
    [Export(PropertyHint.Range, "0,10000,1")] public int MpCost { get; set; } = Defaults.MpCost;

    /// <summary>Gameplay ticks from one start until the next may start, at rank 1.</summary>
    [Export(PropertyHint.Range, "0,36000,1,suffix:ticks")] public int CooldownTicks { get; set; } = Defaults.CooldownTicks;

    /// <summary>Frame data (startup, active, recovery, chain and cancel windows, cancels, lunge, move and turn factors).</summary>
    [Export] public AttackFrameData? Frames { get; set; }

    [Export] public SkillHitData[] Hits { get; set; } = [];

    /// <summary>Skills this one may cancel into inside its cancel window.</summary>
    [Export] public string[] CancelInto { get; set; } = [];

    /// <summary>The basic attacks (L1, R1) that may cut the skill short inside its frames' chain window; none: it finishes.</summary>
    [Export(PropertyHint.Flags, "Left,Right")] public int CancelledByAttacks { get; set; } = (int)Defaults.CancelledByAttacks;

    /// <summary>Lowest damage share of the plain LMB chain the feel check allows this skill; negative: the feel tuning's.</summary>
    [Export(PropertyHint.Range, "-1,10,0.05")] public double MinDamageShare { get; set; } = Defaults.MinDamageShare;

    /// <summary>In the air, the skill holds the user's height over its active ticks.</summary>
    [Export] public bool HoversInAir { get; set; } = Defaults.HoversInAir;

    /// <summary>Whether the skill may sit in a skillbar slot (not the side swing).</summary>
    [Export] public bool Slottable { get; set; } = Defaults.Slottable;

    /// <summary>Movement along the facing over stretches of the skill's ticks (below 0: backward), on top of the frames' lunge.</summary>
    [Export] public SkillMoveData[] Moves { get; set; } = [];

    /// <summary>
    /// A movement skill's run: held past its last active tick, it goes on at that tick's move speed and fires this hit every
    /// <see cref="RunBlastIntervalTicks"/> (its window counts from each blast's start). Empty: no run.
    /// </summary>
    [Export] public SkillHitData? RunBlast { get; set; }

    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int RunBlastIntervalTicks { get; set; } = Defaults.RunBlastIntervalTicks;

    /// <summary>The run ends after this many ticks in a row covering under <see cref="RunStallShare"/> of its speed (a wall).</summary>
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int RunStallTicks { get; set; } = Defaults.RunStallTicks;

    [Export(PropertyHint.Range, "0.01,1,0.01")] public float RunStallShare { get; set; } = Defaults.RunStallShare;

    /// <summary>Ticks after the run's keys are released in which its exits still start at once.</summary>
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int RunReleaseGraceTicks { get; set; } = Defaults.RunReleaseGraceTicks;

    /// <summary>For a run from a long dodge: ticks after the Shift release in which a dodge press starts the dodge at once.</summary>
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int RunDodgeRepressTicks { get; set; } = Defaults.RunDodgeRepressTicks;

    [ExportGroup("Self effects")]
    [Export(PropertyHint.Range, "0,600,1,suffix:tick")] public int GuardWindowStart { get; set; }
    [Export(PropertyHint.Range, "-1,600,1,suffix:tick")] public int GuardWindowEnd { get; set; } = -1;

    /// <summary>Ticks from the skill's start in which a guarded frontal hit is a perfect guard; 0 = none.</summary>
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int PerfectGuardTicks { get; set; } = Defaults.PerfectGuardTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:tick")] public int SuperArmorWindowStart { get; set; }
    [Export(PropertyHint.Range, "-1,600,1,suffix:tick")] public int SuperArmorWindowEnd { get; set; } = -1;

    /// <summary>Percent of a landed hit's damage the super armor window takes away.</summary>
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int SuperArmorResistance { get; set; } = Defaults.SuperArmorResistance;

    /// <summary>A use halted inside its super armor window keeps the super armor until it ends.</summary>
    [Export] public bool KeepsSuperArmorWhenHalted { get; set; } = Defaults.KeepsSuperArmorWhenHalted;
    [Export(PropertyHint.Range, "0,600,1,suffix:tick")] public int InvulnerableWindowStart { get; set; }
    [Export(PropertyHint.Range, "-1,600,1,suffix:tick")] public int InvulnerableWindowEnd { get; set; } = -1;

    [ExportGroup("Ranks")]
    [Export(PropertyHint.Range, "1,10,1")] public int MaxRank { get; set; } = Defaults.MaxRank;

    /// <summary>Entry i is rank i + 2's base data; a rank without an entry has the rank below's numbers.</summary>
    [Export] public SkillRankData[] Ranks { get; set; } = [];

    [Export] public SkillMilestoneData[] Milestones { get; set; } = [];

    /// <summary>A passive skill's effects: entry i is rank i + 1's; a rank without an entry has the rank below's.</summary>
    [Export] public SkillPassiveData[] Passive { get; set; } = [];

    /// <summary>The skill as engine-free data, not sanitized yet. A missing entry or a bad sequence gets a line in <paramref name="problems"/>.</summary>
    public SkillData ToData(List<string> problems)
    {
        InputSequence? sequence = null;
        if (!string.IsNullOrWhiteSpace(Sequence))
        {
            try
            {
                sequence = InputSequence.Parse(Sequence);
            }
            catch (FormatException e)
            {
                problems.Add($"{Id}: {nameof(Sequence)} '{Sequence}' can't be read ({e.Message}); no sequence");
            }
        }
        // A passive never starts, so it has no frames.
        if (Frames is null && Role != SkillRole.Passive) problems.Add($"{Id}: no {nameof(Frames)} entry; using the default frames");
        return new SkillData
        {
            Id = Id,
            ClassId = ClassId,
            Section = Section,
            Role = Role,
            Sequence = sequence,
            LongPress = LongPress,
            StartsOn = StartsOn,
            MpCost = MpCost,
            CooldownTicks = CooldownTicks,
            Frames = Frames?.ToData() ?? Defaults.Frames,
            Hits = ReadHits(Hits, problems, $"{Id}: hit"),
            CancelInto = (CancelInto ?? []).ToArray(),
            CancelledByAttacks = (SkillAttackCancels)CancelledByAttacks,
            MinDamageShare = MinDamageShare,
            HoversInAir = HoversInAir,
            GuardWindow = new TickWindow(GuardWindowStart, GuardWindowEnd),
            PerfectGuardTicks = PerfectGuardTicks,
            SuperArmorWindow = new TickWindow(SuperArmorWindowStart, SuperArmorWindowEnd),
            SuperArmorResistance = SuperArmorResistance,
            KeepsSuperArmorWhenHalted = KeepsSuperArmorWhenHalted,
            InvulnerableWindow = new TickWindow(InvulnerableWindowStart, InvulnerableWindowEnd),
            Slottable = Slottable,
            Moves = (Moves ?? []).Select((move, i) =>
            {
                if (move is not null) return move.ToMove();
                problems.Add($"{Id}: move {i + 1} is missing; dropped");
                return null;
            }).OfType<SkillMove>().ToArray(),
            RunBlast = RunBlast?.ToHit(),
            RunBlastIntervalTicks = RunBlastIntervalTicks,
            RunStallTicks = RunStallTicks,
            RunStallShare = RunStallShare,
            RunReleaseGraceTicks = RunReleaseGraceTicks,
            RunDodgeRepressTicks = RunDodgeRepressTicks,
            MaxRank = MaxRank,
            Ranks = (Ranks ?? []).Select((rank, i) =>
            {
                if (rank is not null) return rank.ToRank(problems, $"{Id}: rank {i + 2}");
                problems.Add($"{Id}: rank {i + 2} is missing; using the rank below's numbers");
                return new SkillRank();
            }).ToArray(),
            Milestones = (Milestones ?? []).Select((milestone, i) =>
            {
                if (milestone is not null) return milestone.ToMilestone(problems, $"{Id}: milestone {i + 1}");
                problems.Add($"{Id}: milestone {i + 1} is missing; dropped");
                return null;
            }).OfType<SkillMilestone>().ToArray(),
            // A missing entry stays null: sanitizing gives it the rank below's effects, with a line.
            Passive = (Passive ?? []).Select(p => p?.ToEffects()!).ToArray(),
        };
    }

    /// <summary>The hits of a list; a missing entry is dropped with a line.</summary>
    internal static SkillHit[] ReadHits(SkillHitData?[]? hits, List<string> problems, string name) =>
        (hits ?? []).Select((hit, i) =>
        {
            if (hit is not null) return hit.ToHit();
            problems.Add($"{name} {i + 1} is missing; dropped");
            return null;
        }).OfType<SkillHit>().ToArray();
}
