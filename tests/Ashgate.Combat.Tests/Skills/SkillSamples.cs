using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>Sample skill data for the tests; not shipped data.</summary>
internal static class SkillSamples
{
    public static SkillHit Hit(int start, int end, int damage, AttackKind kind = AttackKind.Basic) => new()
    {
        Window = new(start, end), Damage = damage, Kind = kind, HitStopTicks = 4, KnockbackDistance = 0.3f, KnockbackTicks = 6,
    };

    /// <summary>
    /// A two-hit lunge: 34 ticks; rank 2 raises the damage, rank 3 lowers the cooldown, rank 4 adds a hit, rank 5 raises
    /// the damage again; milestones at 3 and 5.
    /// </summary>
    public static SkillData Lunge => new()
    {
        Id = "warrior.lunge", MpCost = 20, CooldownTicks = 300,
        Frames = new AttackData
        {
            StartupTicks = 8, ActiveTicks = 6, RecoveryTicks = 20, ChainWindow = new(30, 33), CancelWindow = new(30, 33),
            CancelledBy = AttackCancels.Dodge | AttackCancels.Guard, LungeDistance = 1.5f, Damage = 0,
        },
        Hits = [Hit(8, 10, 20), Hit(12, 13, 15)],
        CancelInto = ["warrior.rise"],
        CancelledByAttacks = SkillAttackCancels.Known,
        Ranks =
        [
            new() { HitDamage = [22, 17] },
            new() { CooldownTicks = 270 },
            new() { ExtraHits = [Hit(13, 13, 10)] },
            new() { HitDamage = [24, 18, 12] },
        ],
        Milestones =
        [
            new() { Rank = 3, Options = [new() { Id = "pull", PullIn = new PullInChange(1.5f, 3f) }, new() { Id = "wide", HitboxScale = 1.5f }] },
            new() { Rank = 5, Options = [new() { Id = "fast", CooldownTicks = -60 }, new() { Id = "cheap", MpCost = -5 }] },
        ],
    };

    /// <summary>A basic-set launcher on <c>S+L</c>: one launcher hit, 34 ticks, cooldown 240.</summary>
    public static SkillData Rise => new()
    {
        Id = "warrior.rise", Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("S+L"), MpCost = 15, CooldownTicks = 240,
        Frames = new AttackData
        {
            StartupTicks = 8, ActiveTicks = 4, RecoveryTicks = 22, ChainWindow = new(14, 33), CancelWindow = new(14, 33),
            CancelledBy = AttackCancels.Dodge, LungeDistance = 0.2f, Damage = 0,
        },
        Hits = [Hit(8, 11, 22, AttackKind.Launcher) with { HitboxOffset = new Vector3(0f, 1.1f, -0.8f), KnockbackDistance = 0f }],
        CancelInto = ["warrior.lunge"],
        CancelledByAttacks = SkillAttackCancels.Known,
        Milestones =
        [
            new() { Rank = 3, Options = [new() { Id = "high", LaunchHeightFactorAdd = 0.3f }, new() { Id = "pull", PullIn = new PullInChange(1.2f, 2f) }] },
        ],
    };

    /// <summary>A defensive skill: a guard window, super armor and a small bash.</summary>
    public static SkillData Bulwark => new()
    {
        Id = "warrior.bulwark", Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("S+R"), MpCost = 15, CooldownTicks = 360,
        Frames = new AttackData { StartupTicks = 4, ActiveTicks = 20, RecoveryTicks = 16, CancelWindow = new(24, 39), CancelledBy = AttackCancels.Dodge, ChainWindow = TickWindow.None },
        Hits = [Hit(20, 23, 18)],
        GuardWindow = new(4, 23),
        SuperArmorWindow = new(4, 23),
    };

    public static IReadOnlyList<SkillData> Set => [Lunge, Rise, Bulwark];

    /// <summary>A stat passive: max HP +10 per rank (10, 20, 30, 40, 50).</summary>
    public static SkillData Toughness => Passive("warrior.toughness", Enumerable.Range(1, 5).Select(r => new PassiveEffects { MaxHp = 10 * r }).ToArray());

    /// <summary>A passive of both kinds: damage resistance +2% per rank and the Wrath roll's high end +50 per rank.</summary>
    public static SkillData Resolve => Passive("warrior.resolve",
        Enumerable.Range(1, 5).Select(r => new PassiveEffects { DamageResistancePercent = 2 * r, WrathRollMaxAdd = 50 * r }).ToArray());

    /// <summary>A damage passive: +10% damage per rank.</summary>
    public static SkillData Might => Passive("warrior.might", Enumerable.Range(1, 5).Select(r => new PassiveEffects { DamagePercent = 10 * r }).ToArray());

    public static SkillData Passive(string id, params PassiveEffects[] ranks) => new()
    {
        Id = id, Role = SkillRole.Passive, MpCost = 0, CooldownTicks = 0, Passive = ranks,
    };

    /// <summary>A bare skill: dodge-cancellable for its whole recovery, no chain window, no ranks.</summary>
    public static SkillData Plain(string id, int startup, int active, int recovery, int cooldown, int mp, params SkillHit[] hits) => new()
    {
        Id = id, MpCost = mp, CooldownTicks = cooldown, Hits = hits,
        Frames = new AttackData
        {
            StartupTicks = startup, ActiveTicks = active, RecoveryTicks = recovery, ChainWindow = TickWindow.None,
            CancelWindow = new(startup + active, startup + active + recovery - 1), CancelledBy = AttackCancels.Dodge, LungeDistance = 0f, Damage = 0,
        },
    };
}
