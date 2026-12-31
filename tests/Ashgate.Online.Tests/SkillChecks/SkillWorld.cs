using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Requests;
using Ashgate.Online.SkillChecks;

namespace Ashgate.Online.Tests.SkillChecks;

/// <summary>
/// A small dungeon skill world for the server skill tests (test data, not shipped data): one item session with two level-10
/// players, a skill tree each with a plain skill, a perfect-guard skill, a passive and an ultimate per branch, gear with skill
/// percents and a rune that adds a hit at Rare.
/// </summary>
internal sealed class SkillWorld
{
    public const long Me = 1;
    public const long Other = 2;
    public const string Strike = "test.strike";
    public const string Ward = "test.ward";
    public const string Focus = "test.focus";
    public const string UltA = "test.ult_a";
    public const string UltB = "test.ult_b";
    public const ulong RunSeed = 777;

    public static readonly MpTuning Mp = new() { MaxMp = 100, RegenPerSecond = 6 };
    public static readonly WrathTuning Wrath = new() { Max = 1000, DealtPerHp = 1, TakenPerHp = 1, PerfectGuardRollMin = 50, PerfectGuardRollMax = 100 };
    public static readonly GuardTuning Guard = new() { FreshPressTicks = 20, ArcDegrees = 120 };

    public static readonly ItemData Helm = new()
    {
        Id = "gear.helm", Name = "Helm", Kind = ItemKind.Gear, Slot = "head",
        Stats = [new ItemStats { MaxMp = 10, SkillDamagePercent = 10, SkillMpCostCutPercent = 20 }],
    };

    public static readonly ItemData StrikeRune = new()
    {
        Id = "rune.strike", Name = "Strike Rune", Kind = ItemKind.Rune,
        Rune = new RuneData
        {
            SkillId = Strike, SetId = "set.test",
            Stats = [null, null, new ItemStats { SkillCooldownCutPercent = 10 }],
            Changes = [null, null, new SkillModifier { Id = "rune", ExtraHits = [Hit(14, 15, 7)] }],
        },
    };

    public SkillWorld(ServerSkillTuning? tuning = null, ulong runSeed = RunSeed)
    {
        var catalog = new ItemCatalog([Helm, StrikeRune], new ItemTuning { InventorySlots = 10, RuneBoardSlots = 3 }, new EnhancementTuning());
        Assert.Empty(catalog.Problems);
        var sets = new RuneSetCatalog([new RuneSetData { Id = "set.test", Name = "Test Set", Bonuses = [null, null, null, null] }]);
        Session = new ItemSession(catalog, () => 7, sets);
        Session.SetSeed(42);
        Runes = new RuneSkills(catalog, sets, SkillList);
        Player = NewPlayer(Me);
        OtherPlayer = NewPlayer(Other);
        Skills = new ServerSkills(Player, Runes, Mp, Wrath, Guard, tuning ?? new ServerSkillTuning(), runSeed);
        OtherSkills = new ServerSkills(OtherPlayer, Runes, Mp, Wrath, Guard, tuning ?? new ServerSkillTuning(), runSeed);
    }

    public ItemSession Session { get; }

    public RuneSkills Runes { get; }

    public ServerPlayer Player { get; }

    public ServerPlayer OtherPlayer { get; }

    public ServerSkills Skills { get; }

    public ServerSkills OtherSkills { get; }

    private ServerPlayer NewPlayer(long id)
    {
        var tree = new SkillTree(TreeData, SkillList);
        Assert.Empty(tree.Problems);
        var player = new ServerPlayer(Session.For(id), new LevelProgress(new LevelTuning()), tree, new Skillbar(tree), Session.EnhancementOf(id));
        Assert.True(player.SetLevel(10, 0));
        return player;
    }

    /// <summary>Learns <paramref name="skillId"/> on <paramref name="player"/> (default: this world's) up to <paramref name="rank"/>.</summary>
    public void Learn(string skillId, int rank = 1, ServerPlayer? player = null)
    {
        var p = player ?? Player;
        Assert.Equal(SkillTreeResult.Done, p.Tree.Unlock(skillId, p.Level.Level, p.Level.SkillPointsEarned));
        for (var r = 2; r <= rank; r++) Assert.Equal(SkillTreeResult.Done, p.Tree.RankUp(skillId, p.Level.Level, p.Level.SkillPointsEarned));
    }

    public void ChooseBranch(SkillSection branch, ServerPlayer? player = null)
    {
        var p = player ?? Player;
        Assert.Equal(SkillTreeResult.Done, p.Tree.ChooseBranch(branch, p.Level.Level));
    }

    /// <summary>Adds <paramref name="definition"/> at <paramref name="rarity"/> to the bag and equips or places it.</summary>
    public ItemInstance Wear(ItemData definition, Rarity rarity = Rarity.Common, ServerPlayer? player = null)
    {
        var p = player ?? Player;
        var item = Session.Ids.Issue(definition, rarity, 1);
        Assert.True(p.Items.Inventory.TryAdd(item).Done);
        var slot = p.Items.Inventory.Slots.ToList().FindIndex(s => s?.Id == item.Id);
        if (definition.Kind == ItemKind.Rune) Assert.Equal(ItemRefusal.None, p.Items.RuneBoard.TryPlace(slot, false, out _));
        else Assert.Equal(ItemRefusal.None, p.Items.Equipment.TryEquip(slot));
        return item;
    }

    public static SkillTreeData TreeData => new()
    {
        Entries =
        [
            new() { SkillId = Strike },
            new() { SkillId = Ward },
            new() { SkillId = Focus },
            new() { SkillId = UltA, RequiredLevel = 10 },
            new() { SkillId = UltB, RequiredLevel = 10 },
        ],
    };

    public static IReadOnlyList<SkillData> SkillList =>
    [
        Clean(StrikeData), Clean(WardData), Clean(FocusData), Clean(Ultimate(UltA, SkillSection.BranchA)), Clean(Ultimate(UltB, SkillSection.BranchB)),
    ];

    private static SkillData Clean(SkillData skill)
    {
        var clean = skill.Sanitized(out var problems);
        Assert.True(problems.Count == 0, string.Join(" | ", problems));
        return clean;
    }

    public static SkillHit Hit(int start, int end, int damage) => new()
    {
        Window = new(start, end), Damage = damage, Kind = AttackKind.Basic, HitStopTicks = 4, KnockbackDistance = 0.3f, KnockbackTicks = 6,
    };

    private static AttackData Frames(int startup, int active, int recovery) => new()
    {
        StartupTicks = startup, ActiveTicks = active, RecoveryTicks = recovery, ChainWindow = TickWindow.None,
        CancelWindow = new(startup + active, startup + active + recovery - 1), CancelledBy = AttackCancels.Dodge, LungeDistance = 0f, Damage = 0,
    };

    /// <summary>20 MP, a 300-tick cooldown, 30 ticks long; rank 2 hits harder.</summary>
    private static SkillData StrikeData => new()
    {
        Id = Strike, MpCost = 20, CooldownTicks = 300, Frames = Frames(6, 6, 18), Hits = [Hit(6, 9, 10)],
        Ranks = [new() { HitDamage = [12] }],
    };

    /// <summary>A guard window on ticks 2 to 20 with a 6-tick perfect-guard window from the start; 10 MP, 120-tick cooldown.</summary>
    private static SkillData WardData => new()
    {
        Id = Ward, MpCost = 10, CooldownTicks = 120, Frames = Frames(4, 18, 10), Hits = [Hit(20, 21, 5)],
        GuardWindow = new(2, 20), PerfectGuardTicks = 6,
    };

    /// <summary>A passive adding 15 max MP.</summary>
    private static SkillData FocusData => new()
    {
        Id = Focus, Role = SkillRole.Passive, MpCost = 0, CooldownTicks = 0,
        Passive = [.. Enumerable.Repeat(new PassiveEffects { MaxMp = 15 }, 5)],
    };

    /// <summary>First active tick 8, 30 ticks long, a 120-tick buff of 20% damage.</summary>
    private static SkillData Ultimate(string id, SkillSection section) => new()
    {
        Id = id, Role = SkillRole.Ultimate, Section = section, MpCost = 0, CooldownTicks = 0, Frames = Frames(8, 4, 18), Hits = [Hit(8, 11, 50)],
        Buff = new UltimateBuff { DamagePercent = 20, DurationTicks = 120 },
    };
}
