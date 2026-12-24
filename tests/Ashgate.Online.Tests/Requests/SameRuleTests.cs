using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Skills;
using Ashgate.Online.Requests;
using static Ashgate.Online.Tests.Requests.RequestWorld;

namespace Ashgate.Online.Tests.Requests;

/// <summary>
/// Each request applies the same rule the M6 button handler called (the inventory window, the results panel, the skill
/// window and its rune board tab): two worlds start alike, one runs the rule straight as the button did, the other sends
/// the request, and the outcome and the whole state must match.
/// </summary>
public class SameRuleTests
{
    /// <param name="Rule">What the M6 button did, straight on the rules; returns the rule's refusal.</param>
    /// <param name="Stored">When set, both worlds' player is loaded from it before <paramref name="Setup"/>.</param>
    public sealed record Case(string Name, RequestRefusal Expected, Action<RequestWorld> Setup, Func<RequestWorld, RequestRefusal> Rule, Func<RequestWorld, PlayerRequest> Request,
        StoredItems? Stored = null)
    {
        public override string ToString() => Name;
    }

    private const long GoneId = 1, OverfullId = 2, WornOreId = 3, BoardHelmId = 4;

    /// <summary>
    /// Stored items the current data can't use, each kept in its slot as stored: an unknown definition in bag slot 0, an ore
    /// stack over its max stack in bag slot 1, ore worn on the head, and a helm on the rune board.
    /// </summary>
    private static StoredItems Unusable => new(
        [new StoredSlot(0, new ItemInstance(GoneId, "gear.gone", Rarity.Rare)), new StoredSlot(1, new ItemInstance(OverfullId, Ore.Id, Ore.Rarity) { Count = 25 })],
        [new StoredWorn("head", new ItemInstance(WornOreId, Ore.Id, Ore.Rarity))],
        [new StoredSlot(0, new ItemInstance(BoardHelmId, Helm.Id, Rarity.Rare))],
        [],
        null);

    /// <summary>A chest of more stacks than the bag has slots: it can't open even into an emptied bag.</summary>
    private static void AddUnopenableChest(RequestWorld w) => w.AddChest([.. Enumerable.Range(0, 11).Select(_ => new LootDrop(Helm.Id, Rarity.Common, 1))]);

    private static long Id(RequestWorld w, string definitionId) => w.Bag.Slots.First(s => s?.DefinitionId == definitionId)!.Id;

    private static int Slot(RequestWorld w, string definitionId) => w.SlotOf(Id(w, definitionId));

    private static long WornId(RequestWorld w) => w.Items.Equipment.In("head")!.Id;

    private static long BoardId(RequestWorld w) => w.Items.RuneBoard.Slots.First(s => s is not null)!.Id;

    private static void FillBag(RequestWorld w)
    {
        while (w.Bag.FreeSlots > 0) w.Give(Gem, 20);
    }

    private static int FirstOpenable(PlayerItems items)
    {
        for (var i = 0; i < items.PendingChests.Chests.Count; i++)
            if (items.PendingChests.CanOpen(i, items.Inventory) == ItemRefusal.None) return i;
        return 0;
    }

    private static RequestRefusal Enhance(RequestWorld w, long id)
    {
        var slot = w.SlotOf(id);
        var rng = w.Session.EnhancementOf(Me);
        return RefusalMap.From(slot >= 0
            ? Enhancement.TryEnhance(w.Bag, slot, rng, runActive: false).Refusal
            : Enhancement.TryEnhanceWorn(w.Items.Equipment, "head", rng, runActive: false).Refusal);
    }

    private static readonly Case[] Cases =
    [
        // Inventory window: equip.
        new("equip", RequestRefusal.None, w => w.Give(Helm), w => RefusalMap.From(w.Items.Equipment.TryEquip(Slot(w, Helm.Id))), w => new EquipRequest(Id(w, Helm.Id))),
        new("equip swaps the worn item", RequestRefusal.None, w => { w.Wear(w.Give(Cap)); w.Give(Helm); },
            w => RefusalMap.From(w.Items.Equipment.TryEquip(Slot(w, Helm.Id))), w => new EquipRequest(Id(w, Helm.Id))),
        new("equip below the level", RequestRefusal.LevelTooLow, w => w.Give(HighHelm),
            w => RefusalMap.From(w.Items.Equipment.TryEquip(Slot(w, HighHelm.Id))), w => new EquipRequest(Id(w, HighHelm.Id))),
        new("equip a material", RequestRefusal.NotGear, w => w.Give(Ore, 3),
            w => RefusalMap.From(w.Items.Equipment.TryEquip(Slot(w, Ore.Id))), w => new EquipRequest(Id(w, Ore.Id))),
        // Unequip.
        new("unequip", RequestRefusal.None, w => w.Wear(w.Give(Helm)), w => RefusalMap.From(w.Items.Equipment.TryUnequip("head")), w => new UnequipRequest(WornId(w))),
        new("unequip into a full bag", RequestRefusal.InventoryFull, w => { w.Wear(w.Give(Helm)); FillBag(w); },
            w => RefusalMap.From(w.Items.Equipment.TryUnequip("head")), w => new UnequipRequest(WornId(w))),
        // Split.
        new("split", RequestRefusal.None, w => w.Give(Ore, 20), w => RefusalMap.From(w.Bag.TrySplit(Slot(w, Ore.Id), 5, out _)), w => new SplitRequest(Id(w, Ore.Id), 5)),
        new("split the whole stack", RequestRefusal.BadCount, w => w.Give(Ore, 20), w => RefusalMap.From(w.Bag.TrySplit(Slot(w, Ore.Id), 20, out _)), w => new SplitRequest(Id(w, Ore.Id), 20)),
        new("split into a full bag", RequestRefusal.InventoryFull, w => { w.Give(Ore, 20); FillBag(w); },
            w => RefusalMap.From(w.Bag.TrySplit(Slot(w, Ore.Id), 5, out _)), w => new SplitRequest(Id(w, Ore.Id), 5)),
        // Drop (GroundDrops.Throw: the floor rule at the player's feet in their area).
        new("drop", RequestRefusal.None, w => w.Give(Helm),
            w => RefusalMap.From(w.Floor.DropFromInventory(Me, w.Bag, Slot(w, Helm.Id), 1, Vector3.Zero, Room, 5, out _)), w => new DropRequest(Id(w, Helm.Id), 1)),
        new("drop part of a stack", RequestRefusal.None, w => w.Give(Ore, 20),
            w => RefusalMap.From(w.Floor.DropFromInventory(Me, w.Bag, Slot(w, Ore.Id), 7, Vector3.Zero, Room, 5, out _)), w => new DropRequest(Id(w, Ore.Id), 7)),
        new("drop a count of 0", RequestRefusal.BadCount, w => w.Give(Ore, 20),
            w => RefusalMap.From(w.Floor.DropFromInventory(Me, w.Bag, Slot(w, Ore.Id), 0, Vector3.Zero, Room, 5, out _)), w => new DropRequest(Id(w, Ore.Id), 0)),
        // Enhance, in the bag and worn.
        new("enhance in the bag", RequestRefusal.None, w => { w.Give(Helm); w.Give(Ore, 20); }, w => Enhance(w, Id(w, Helm.Id)), w => new EnhanceRequest(Id(w, Helm.Id))),
        new("enhance worn gear", RequestRefusal.None, w => { w.Wear(w.Give(Helm)); w.Give(Ore, 20); }, w => Enhance(w, WornId(w)), w => new EnhanceRequest(WornId(w))),
        new("enhance without materials", RequestRefusal.NotEnoughMaterials, w => w.Give(Helm), w => Enhance(w, Id(w, Helm.Id)), w => new EnhanceRequest(Id(w, Helm.Id))),
        new("enhance a material", RequestRefusal.NotGear, w => w.Give(Ore, 20), w => Enhance(w, Id(w, Ore.Id)), w => new EnhanceRequest(Id(w, Ore.Id))),
        new("enhance at the max level", RequestRefusal.MaxLevel, w => { w.Give(Helm, level: 10); w.Give(Ore, 20); }, w => Enhance(w, Id(w, Helm.Id)), w => new EnhanceRequest(Id(w, Helm.Id))),
        // Chests: the inventory window's oldest that fits, and the results panel's named one.
        new("open the oldest chest", RequestRefusal.None, w => { w.AddChest(new LootDrop(Helm.Id, Rarity.Rare, 1)); w.AddChest(new LootDrop(Ore.Id, Ore.Rarity, 4)); },
            w => RefusalMap.From(w.Items.PendingChests.TryOpen(FirstOpenable(w.Items), w.Bag, out _)), w => new OpenChestRequest(null)),
        new("open the oldest chest that fits", RequestRefusal.None,
            w => { w.Give(Gem, 20); w.Give(Gem, 20); w.AddChest([.. Enumerable.Range(0, 9).Select(_ => new LootDrop(Helm.Id, Rarity.Common, 1))]); w.AddChest(new LootDrop(Cap.Id, Rarity.Common, 1)); },
            w => RefusalMap.From(w.Items.PendingChests.TryOpen(FirstOpenable(w.Items), w.Bag, out _)), w => new OpenChestRequest(null)),
        new("open a chest when none waits", RequestRefusal.NoSuchChest, _ => { },
            w => RefusalMap.From(w.Items.PendingChests.TryOpen(FirstOpenable(w.Items), w.Bag, out _)), w => new OpenChestRequest(null)),
        new("open the oldest chest into a full bag", RequestRefusal.InventoryFull, w => { FillBag(w); w.AddChest(new LootDrop(Helm.Id, Rarity.Rare, 1)); },
            w => RefusalMap.From(w.Items.PendingChests.TryOpen(FirstOpenable(w.Items), w.Bag, out _)), w => new OpenChestRequest(null)),
        new("open a named chest", RequestRefusal.None, w => { w.AddChest(new LootDrop(Helm.Id, Rarity.Rare, 1)); w.AddChest(new LootDrop(Cap.Id, Rarity.Epic, 1)); },
            w => RefusalMap.From(w.Items.PendingChests.TryOpen(1, w.Bag, out _)), w => new OpenChestRequest(1)),
        new("open a named chest already open", RequestRefusal.NoSuchChest, w => w.AddChest(new LootDrop(Helm.Id, Rarity.Rare, 1)),
            w => RefusalMap.From(w.Items.PendingChests.TryOpen(3, w.Bag, out _)), w => new OpenChestRequest(3)),
        // Rune board.
        new("place a rune", RequestRefusal.None, w => w.Give(LungeRune), w => RefusalMap.From(w.Items.RuneBoard.TryPlace(Slot(w, LungeRune.Id), false, out _)), w => new PlaceRuneRequest(Id(w, LungeRune.Id))),
        new("place a rune below its level", RequestRefusal.LevelTooLow, w => w.Give(HighRune),
            w => RefusalMap.From(w.Items.RuneBoard.TryPlace(Slot(w, HighRune.Id), false, out _)), w => new PlaceRuneRequest(Id(w, HighRune.Id))),
        new("place gear", RequestRefusal.NotRune, w => w.Give(Helm), w => RefusalMap.From(w.Items.RuneBoard.TryPlace(Slot(w, Helm.Id), false, out _)), w => new PlaceRuneRequest(Id(w, Helm.Id))),
        new("place a second rune for one skill", RequestRefusal.SkillOnBoard, w => { w.Place(w.Give(LungeRune)); w.Give(LungeRune); },
            w => RefusalMap.From(w.Items.RuneBoard.TryPlace(Slot(w, LungeRune.Id), false, out _)), w => new PlaceRuneRequest(Id(w, LungeRune.Id))),
        new("remove a rune", RequestRefusal.None, w => w.Place(w.Give(LungeRune)), w => RefusalMap.From(w.Items.RuneBoard.TryRemove(0, false)), w => new RemoveRuneRequest(BoardId(w))),
        new("remove a rune into a full bag", RequestRefusal.InventoryFull, w => { w.Place(w.Give(LungeRune)); FillBag(w); },
            w => RefusalMap.From(w.Items.RuneBoard.TryRemove(0, false)), w => new RemoveRuneRequest(BoardId(w))),
        // Loaded items and chests the current data can't use (M8.2b's load rule): the rule's own Unusable comes back.
        new("equip an unusable item", RequestRefusal.Unusable, _ => { },
            w => RefusalMap.From(w.Items.Equipment.TryEquip(w.SlotOf(GoneId))), _ => new EquipRequest(GoneId), Unusable),
        new("unequip an unusable worn item", RequestRefusal.Unusable, _ => { },
            w => RefusalMap.From(w.Items.Equipment.TryUnequip("head")), _ => new UnequipRequest(WornOreId), Unusable),
        new("split an unusable stack", RequestRefusal.Unusable, _ => { },
            w => RefusalMap.From(w.Bag.TrySplit(w.SlotOf(OverfullId), 5, out _)), _ => new SplitRequest(OverfullId, 5), Unusable),
        new("enhance an unusable item", RequestRefusal.Unusable, w => w.Give(Ore, 20), w => Enhance(w, GoneId), _ => new EnhanceRequest(GoneId), Unusable),
        new("remove an unusable rune", RequestRefusal.Unusable, _ => { },
            w => RefusalMap.From(w.Items.RuneBoard.TryRemove(0, false)), _ => new RemoveRuneRequest(BoardHelmId), Unusable),
        new("open a named chest that can't open", RequestRefusal.Unusable, AddUnopenableChest,
            w => RefusalMap.From(w.Items.PendingChests.TryOpen(0, w.Bag, out _)), _ => new OpenChestRequest(0)),
        // Skill window: the tree, with the server's level and earned points.
        new("unlock", RequestRefusal.None, w => w.Player.SetLevel(5, 0),
            w => RefusalMap.From(w.Player.Tree.Unlock("warrior.stomp", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new UnlockRequest("warrior.stomp")),
        new("unlock below the level", RequestRefusal.LevelTooLow, _ => { },
            w => RefusalMap.From(w.Player.Tree.Unlock("warrior.stomp", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new UnlockRequest("warrior.stomp")),
        new("unlock without the prerequisite", RequestRefusal.PrerequisiteMissing, w => w.Player.SetLevel(5, 0),
            w => RefusalMap.From(w.Player.Tree.Unlock("warrior.lunge", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new UnlockRequest("warrior.lunge")),
        new("unlock a skill the class lacks", RequestRefusal.UnknownSkill, _ => { },
            w => RefusalMap.From(w.Player.Tree.Unlock("nobody.skill", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new UnlockRequest("nobody.skill")),
        new("unlock a skill of a branch not chosen", RequestRefusal.BranchLocked, w => w.Player.SetLevel(10, 0),
            w => RefusalMap.From(w.Player.Tree.Unlock("warrior.wall", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new UnlockRequest("warrior.wall")),
        new("unlock a learned skill", RequestRefusal.AlreadyLearned, _ => { },
            w => RefusalMap.From(w.Player.Tree.Unlock("warrior.rise", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new UnlockRequest("warrior.rise")),
        new("rank up", RequestRefusal.None, w => w.Player.SetLevel(3, 0),
            w => RefusalMap.From(w.Player.Tree.RankUp("warrior.rise", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new RankUpRequest("warrior.rise")),
        new("rank up without points", RequestRefusal.NotEnoughPoints, _ => { },
            w => RefusalMap.From(w.Player.Tree.RankUp("warrior.rise", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new RankUpRequest("warrior.rise")),
        new("rank up a skill not learned", RequestRefusal.NotLearned, w => w.Player.SetLevel(5, 0),
            w => RefusalMap.From(w.Player.Tree.RankUp("warrior.stomp", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new RankUpRequest("warrior.stomp")),
        new("rank up past a milestone without a pick", RequestRefusal.PickNeeded, LungeAtRank3,
            w => RefusalMap.From(w.Player.Tree.RankUp("warrior.lunge", w.Player.Level.Level, w.Player.Level.SkillPointsEarned)), _ => new RankUpRequest("warrior.lunge")),
        new("pick a modifier", RequestRefusal.None, LungeAtRank3, w => RefusalMap.From(w.Player.Tree.Pick("warrior.lunge", "pull")), _ => new PickModifierRequest("warrior.lunge", "pull")),
        new("pick a modifier not reached", RequestRefusal.MilestoneNotReached, LungeAtRank3,
            w => RefusalMap.From(w.Player.Tree.Pick("warrior.lunge", "fast")), _ => new PickModifierRequest("warrior.lunge", "fast")),
        new("pick an unknown modifier", RequestRefusal.UnknownModifier, LungeAtRank3,
            w => RefusalMap.From(w.Player.Tree.Pick("warrior.lunge", "nothing")), _ => new PickModifierRequest("warrior.lunge", "nothing")),
        new("pick twice at one milestone", RequestRefusal.AlreadyPicked, w => { LungeAtRank3(w); w.Player.Tree.Pick("warrior.lunge", "pull"); },
            w => RefusalMap.From(w.Player.Tree.Pick("warrior.lunge", "wide")), _ => new PickModifierRequest("warrior.lunge", "wide")),
        new("choose a branch", RequestRefusal.None, w => w.Player.SetLevel(10, 0),
            w => RefusalMap.From(w.Player.Tree.ChooseBranch(SkillSection.BranchA, w.Player.Level.Level)), _ => new ChooseBranchRequest(SkillSection.BranchA)),
        new("choose the base section", RequestRefusal.NotABranch, w => w.Player.SetLevel(10, 0),
            w => RefusalMap.From(w.Player.Tree.ChooseBranch(SkillSection.Base, w.Player.Level.Level)), _ => new ChooseBranchRequest(SkillSection.Base)),
        new("reset the tree", RequestRefusal.None, w => { w.Player.SetLevel(5, 0); w.Player.Tree.Unlock("warrior.stomp", 5, w.Player.Level.SkillPointsEarned); w.Player.Bar.Assign(1, "warrior.stomp"); },
            w => RefusalMap.From(w.Player.Tree.Reset(false, out _)), _ => new ResetTreeRequest()),
        // Skillbar.
        new("set a skillbar slot", RequestRefusal.None, _ => { }, w => RefusalMap.From(w.Player.Bar.Assign(3, "warrior.rise")), _ => new SetSkillbarSlotRequest(3, "warrior.rise")),
        new("set a skill not learned", RequestRefusal.NotLearned, _ => { }, w => RefusalMap.From(w.Player.Bar.Assign(3, "warrior.stomp")), _ => new SetSkillbarSlotRequest(3, "warrior.stomp")),
        new("set slot 10", RequestRefusal.BadSlot, _ => { }, w => RefusalMap.From(w.Player.Bar.Assign(10, "warrior.rise")), _ => new SetSkillbarSlotRequest(10, "warrior.rise")),
        new("clear a skillbar slot", RequestRefusal.None, w => w.Player.Bar.Assign(2, "warrior.rise"),
            w => w.Player.Bar.Clear(2) ? RequestRefusal.None : RequestRefusal.SlotAlreadyEmpty, _ => new ClearSkillbarSlotRequest(2)),
        new("clear an empty skillbar slot", RequestRefusal.SlotAlreadyEmpty, _ => { },
            w => w.Player.Bar.Clear(2) ? RequestRefusal.None : RequestRefusal.SlotAlreadyEmpty, _ => new ClearSkillbarSlotRequest(2)),
    ];

    /// <summary>Level 10, Rise at rank 2, Lunge learned and ranked to 3 (its first milestone, no pick yet).</summary>
    private static void LungeAtRank3(RequestWorld w)
    {
        w.Player.SetLevel(10, 0);
        var tree = w.Player.Tree;
        var points = w.Player.Level.SkillPointsEarned;
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, points));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.lunge", 10, points));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 10, points));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 10, points));
    }

    public static TheoryData<Case> EveryCase() => new(Cases);

    [Theory]
    [MemberData(nameof(EveryCase))]
    public void A_request_has_the_same_outcome_and_state_as_the_rule_the_button_called(Case c)
    {
        var byRule = new RequestWorld(stored: c.Stored);
        var byRequest = new RequestWorld(stored: c.Stored);
        c.Setup(byRule);
        c.Setup(byRequest);
        Assert.Equal(byRule.State, byRequest.State);
        var before = byRequest.State;
        var revision = byRequest.Player.Revision;

        var ruleRefusal = c.Rule(byRule);
        var request = c.Request(byRequest);
        var result = byRequest.Send(request);

        Assert.Equal(c.Expected, ruleRefusal);
        Assert.Equal(ruleRefusal, result.Refusal);
        Assert.Equal(request.Kind, result.Kind);
        Assert.Equal(byRule.State, byRequest.State);
        var changed = !before.Equals(byRequest.State);
        Assert.Equal(changed, result.Changed);
        Assert.Equal(revision + (changed ? 1 : 0), result.Revision);
        Assert.Equal(result.Revision, byRequest.Player.Revision);
        if (!result.Done) Assert.False(changed);
    }

    [Fact]
    public void The_cases_cover_every_request_kind_done_and_refused()
    {
        var kinds = Cases.Select(c => (c.Request(Prepared(c)).Kind, c.Expected == RequestRefusal.None)).ToHashSet();
        foreach (var kind in Enum.GetValues<RequestKind>())
        {
            Assert.Contains((kind, true), kinds);
            if (kind is not RequestKind.ResetTree) Assert.Contains((kind, false), kinds);
        }
    }

    private static RequestWorld Prepared(Case c)
    {
        var w = new RequestWorld(stored: c.Stored);
        c.Setup(w);
        return w;
    }

    [Fact]
    public void A_done_request_reports_what_the_client_shows()
    {
        var w = new RequestWorld(enhanceChance: 100);
        var ore = w.Give(Ore, 20);
        var split = w.Send(new SplitRequest(ore.Id, 5));
        Assert.Equal(w.Bag.Slots.ToList().FindIndex(s => s?.Count == 5), split.Slot);

        var helm = w.Give(Helm);
        var enhanced = w.Send(new EnhanceRequest(helm.Id));
        Assert.Equal(new EnhanceOutcome(true, 0, 1, w.Session.Catalog.Enhancement.MaterialsFrom(0)), enhanced.Enhance);

        w.AddChest(new LootDrop(Cap.Id, Rarity.Epic, 1));
        var opened = w.Send(new OpenChestRequest(0));
        var cap = Assert.Single(opened.Opened);
        Assert.Equal((Cap.Id, Rarity.Epic), (cap.DefinitionId, cap.Rarity));
        Assert.True(w.Bag.Holds(cap.Id));

        var rune = w.Give(LungeRune);
        Assert.Equal(0, w.Send(new PlaceRuneRequest(rune.Id)).Slot);

        var dropped = w.Send(new DropRequest(helm.Id, 1));
        Assert.Equal(helm.Id, dropped.Dropped!.Item.Id);
        Assert.Equal(Me, dropped.Dropped.ThrownBy);

        w.Player.SetLevel(5, 0);
        w.Player.Tree.Unlock("warrior.stomp", 5, w.Player.Level.SkillPointsEarned);
        Assert.Equal(["warrior.stomp"], w.Send(new ResetTreeRequest()).Unlearned);
    }
}
