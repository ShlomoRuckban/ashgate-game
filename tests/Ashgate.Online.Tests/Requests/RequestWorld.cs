using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Tests.Requests;

/// <summary>
/// A small server world for the request tests (test data, not shipped data): one item session with two players, a skill
/// tree each, and a floor. Two worlds built alike start in the same state, so one can run the M6 rule straight and the other
/// the request, and their states compare.
/// </summary>
public sealed class RequestWorld
{
    public const long Me = 1;
    public const long Other = 2;

    public static readonly ItemData Ore = new() { Id = "material.ore", Name = "Ore", Kind = ItemKind.Material, Rarity = Rarity.Uncommon, MaxStack = 20 };
    public static readonly ItemData Gem = new() { Id = "material.gem", Name = "Gem", Kind = ItemKind.Material, Rarity = Rarity.Rare, MaxStack = 20 };
    public static readonly ItemData Helm = new() { Id = "gear.helm", Name = "Helm", Kind = ItemKind.Gear, Slot = "head", Stats = [new ItemStats { MaxMp = 5 }], StatsPerLevel = new ItemStats { MaxMp = 1 } };
    public static readonly ItemData Cap = new() { Id = "gear.cap", Name = "Cap", Kind = ItemKind.Gear, Slot = "head", Stats = [new ItemStats { MaxMp = 2 }] };
    public static readonly ItemData HighHelm = new() { Id = "gear.high_helm", Name = "High Helm", Kind = ItemKind.Gear, Slot = "head", RequiredLevel = 5, Stats = [new ItemStats { MaxMp = 9 }] };
    public static readonly ItemData LungeRune = new()
    {
        Id = "rune.lunge", Name = "Lunge Rune", Kind = ItemKind.Rune,
        Rune = new RuneData { SkillId = "warrior.lunge", SetId = "set.test", Stats = [new ItemStats { SkillCooldownCutPercent = 5 }] },
    };
    public static readonly ItemData HighRune = new()
    {
        Id = "rune.high", Name = "High Rune", Kind = ItemKind.Rune, RequiredLevel = 5,
        Rune = new RuneData { SkillId = "warrior.stomp", SetId = "set.test", Stats = [new ItemStats { SkillCooldownCutPercent = 5 }] },
    };

    public static readonly GroundBounds Room = new(-10, -10, 10, 10);

    public static readonly ItemData Dust = new() { Id = "material.dust", Name = "Dust", Kind = ItemKind.Material, Rarity = Rarity.Common, MaxStack = 20 };

    /// <summary>The first id a world with stored items issues; stored items use ids below it.</summary>
    public const long FirstIssuedId = 100;

    /// <param name="stored">When set, this world's player is loaded from it by the load rule (the other player from nothing).</param>
    public RequestWorld(int inventorySlots = 10, int enhanceChance = 50, StoredItems? stored = null)
    {
        var catalog = new ItemCatalog([Ore, Gem, Dust, Helm, Cap, HighHelm, LungeRune, HighRune],
            new ItemTuning { InventorySlots = inventorySlots, RuneBoardSlots = 3 },
            new EnhancementTuning { MaterialId = Ore.Id, ChancePercent = [.. Enumerable.Repeat(enhanceChance, 10)] });
        Assert.Empty(catalog.Problems);
        var sets = new RuneSetCatalog([new RuneSetData { Id = "set.test", Name = "Test Set", Bonuses = [new ItemStats { MaxMp = 1 }, null, null, null] }]);
        Session = new ItemSession(catalog, () => 7, sets);
        Session.SetSeed(42);
        Floor = new GroundLoot(catalog, Session.Ids);
        if (stored is not null)
        {
            Session.StartIds(FirstIssuedId);
            Assert.True(Session.TryLoad(Me, stored, null, out _, out var problem), problem);
            Assert.True(Session.TryLoad(Other, new StoredItems([], [], [], [], null), null, out _, out problem), problem);
        }
        Player = NewPlayer(Me);
        OtherPlayer = NewPlayer(Other);
    }

    private ServerPlayer NewPlayer(long id)
    {
        var tree = new SkillTree(TreeData, Skills);
        Assert.Empty(tree.Problems);
        return new ServerPlayer(Session.For(id), new LevelProgress(new LevelTuning()), tree, new Skillbar(tree), Session.EnhancementOf(id));
    }

    public ItemSession Session { get; }

    public GroundLoot Floor { get; }

    public ServerPlayer Player { get; }

    public ServerPlayer OtherPlayer { get; }

    public PlayerItems Items => Player.Items;

    public Inventory Bag => Player.Items.Inventory;

    public RequestHandler Handler { get; } = new();

    private long _tick = 1000;

    /// <summary>A context one second after the last, so the rate limit never refuses a test's requests.</summary>
    public RequestContext Context(bool runActive = false, bool inTown = false, bool floorClosing = false, bool noFloor = false, bool inDungeon = false) =>
        new(_tick += RequestLimits.WindowTicks)
        {
            RunActive = runActive, InTown = inTown, FloorClosing = floorClosing, InDungeon = inDungeon,
            Drop = noFloor ? null : new DropSpot(Floor, Vector3.Zero, Room),
        };

    public RequestResult Send(PlayerRequest request, RequestContext? context = null) => Handler.Handle(Player, request, context ?? Context());

    /// <summary>Adds a new item to <paramref name="player"/>'s bag (default: this world's player) and returns it.</summary>
    public ItemInstance Give(ItemData definition, int count = 1, int level = 0, ServerPlayer? player = null)
    {
        var bag = (player ?? Player).Items.Inventory;
        var item = Session.Ids.Issue(definition, definition.Rarity, count) with { Level = level };
        Assert.True(bag.TryAdd(item).Done);
        return item;
    }

    public int SlotOf(long id) => Bag.Slots.ToList().FindIndex(s => s?.Id == id);

    public void Wear(ItemInstance item) => Assert.Equal(ItemRefusal.None, Items.Equipment.TryEquip(SlotOf(item.Id)));

    public void Place(ItemInstance rune) => Assert.Equal(ItemRefusal.None, Items.RuneBoard.TryPlace(SlotOf(rune.Id), false, out _));

    public void AddChest(params LootDrop[] contents) => Items.PendingChests.Add([new RewardChest(contents)]);

    /// <summary>Everything a client could be sent of the player, with the revision left out.</summary>
    public Snapshot State => new(
        PlayerStateMessages.Items(Player) with { Revision = 0 },
        PlayerStateMessages.Skills(Player) with { Revision = 0 },
        string.Join(";", Items.PendingChests.Chests.Select(c => string.Join(",", c.Contents))),
        string.Join(";", Floor.Drops.Select(d => $"{d.Item} {d.Place} {d.ThrownBy}")),
        Session.Ids.Next);

    public sealed record Snapshot(Online.Protocol.ItemStateMessage Items, Online.Protocol.SkillStateMessage Skills, string Chests, string Floor, long NextId);

    // Skills: Rise and Bulwark (basic set), Lunge (level 3, needs Rise rank 2; milestones at ranks 3 and 5), Stomp (level 5),
    // Wall (branch A, level 10), Flurry (branch B, level 10).
    public static SkillTreeData TreeData => new()
    {
        Entries =
        [
            new() { SkillId = "warrior.rise" },
            new() { SkillId = "warrior.bulwark" },
            new() { SkillId = "warrior.lunge", RequiredLevel = 3, Prerequisite = new("warrior.rise", 2) },
            new() { SkillId = "warrior.stomp", RequiredLevel = 5 },
            new() { SkillId = "warrior.wall", RequiredLevel = 10 },
            new() { SkillId = "warrior.flurry", RequiredLevel = 10 },
        ],
    };

    public static IReadOnlyList<SkillData> Skills =>
    [
        Clean(Lunge), Clean(Rise), Clean(Bulwark), Clean(Plain("warrior.stomp")),
        Clean(Plain("warrior.wall") with { Section = SkillSection.BranchA }), Clean(Plain("warrior.flurry") with { Section = SkillSection.BranchB }),
    ];

    private static SkillData Clean(SkillData skill)
    {
        var clean = skill.Sanitized(out var problems);
        Assert.Empty(problems);
        return clean;
    }

    private static SkillHit Hit(int start, int end, int damage, AttackKind kind = AttackKind.Basic) => new()
    {
        Window = new(start, end), Damage = damage, Kind = kind, HitStopTicks = 4, KnockbackDistance = 0.3f, KnockbackTicks = 6,
    };

    private static SkillData Plain(string id) => new()
    {
        Id = id, MpCost = 20, CooldownTicks = 300, Hits = [Hit(6, 9, 10)],
        Frames = new AttackData
        {
            StartupTicks = 6, ActiveTicks = 4, RecoveryTicks = 20, ChainWindow = TickWindow.None,
            CancelWindow = new(10, 29), CancelledBy = AttackCancels.Dodge, LungeDistance = 0f, Damage = 0,
        },
    };

    private static SkillData Lunge => new()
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
        Ranks = [new() { HitDamage = [22, 17] }, new() { CooldownTicks = 270 }, new() { ExtraHits = [Hit(13, 13, 10)] }, new() { HitDamage = [24, 18, 12] }],
        Milestones =
        [
            new() { Rank = 3, Options = [new() { Id = "pull", PullIn = new PullInChange(1.5f, 3f) }, new() { Id = "wide", HitboxScale = 1.5f }] },
            new() { Rank = 5, Options = [new() { Id = "fast", CooldownTicks = -60 }, new() { Id = "cheap", MpCost = -5 }] },
        ],
    };

    private static SkillData Rise => new()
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
    };

    private static SkillData Bulwark => new()
    {
        Id = "warrior.bulwark", Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("S+R"), MpCost = 15, CooldownTicks = 360,
        Frames = new AttackData { StartupTicks = 4, ActiveTicks = 20, RecoveryTicks = 16, CancelWindow = new(24, 39), CancelledBy = AttackCancels.Dodge, ChainWindow = TickWindow.None },
        Hits = [Hit(20, 23, 18)],
        GuardWindow = new(4, 23),
        SuperArmorWindow = new(4, 23),
    };
}
