using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using static Ashgate.Online.Tests.Requests.RequestWorld;

namespace Ashgate.Online.Tests.Requests;

/// <summary>The client puts its own state, as the server sent it, into fresh session holders.</summary>
public class OwnStateTests
{
    private static ItemSession ClientSession() =>
        new(new ItemCatalog([Ore, Gem, Dust, Helm, Cap, HighHelm, LungeRune, HighRune],
            new ItemTuning { InventorySlots = 10, RuneBoardSlots = 3 },
            new EnhancementTuning { MaterialId = Ore.Id, ChancePercent = [.. Enumerable.Repeat(50, 10)] }),
            () => 9,
            new RuneSetCatalog([new RuneSetData { Id = "set.test", Name = "Test Set", Bonuses = [new ItemStats { MaxMp = 1 }, null, null, null] }]));

    [Fact]
    public void The_sent_items_load_into_a_client_session_with_their_slots_and_ids_and_no_chests()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm, level: 2);
        var ore = w.Give(Ore, 13);
        var rune = w.Give(LungeRune);
        var cap = w.Give(Cap);
        w.Wear(cap);
        w.Place(rune);
        w.AddChest(new LootDrop(HighHelm.Id, Rarity.Mythic, 1));
        var sent = PlayerStateMessages.Items(w.Player);

        var client = ClientSession();
        client.StartIds(OwnState.NextIdAbove(sent));
        Assert.True(client.TryLoad(7, OwnState.ToStored(sent), null, out var items, out var problem), problem);

        Assert.Equal([helm, ore], items.Inventory.Slots.Where(s => s is not null));
        Assert.Equal(cap, items.Equipment.In("head"));
        Assert.Equal(rune, items.RuneBoard.Slots[0]);
        Assert.Empty(items.PendingChests.Chests);
        Assert.Equal(1, sent.ChestCount);
    }

    [Fact]
    public void The_client_ids_start_above_the_highest_sent_item()
    {
        var item = new ItemInstance(41, Helm.Id, Rarity.Common);
        var worn = new ItemInstance(90, Cap.Id, Rarity.Common);
        Assert.Equal(91, OwnState.NextIdAbove(new ItemStateMessage(0, [new SlotItem(0, item)], [new WornItem("head", worn)], [], 0)));
        Assert.Equal(1, OwnState.NextIdAbove(new ItemStateMessage(0, [], [], [], 3)));
    }

    [Fact]
    public void The_sent_level_branch_skills_and_skillbar_fill_fresh_holders()
    {
        var w = new RequestWorld();
        w.Player.SetLevel(10, 25);
        Assert.True(w.Send(new ChooseBranchRequest(SkillSection.BranchA)).Done);
        Assert.True(w.Send(new UnlockRequest("warrior.stomp")).Done);
        Assert.True(w.Send(new RankUpRequest("warrior.rise")).Done);
        Assert.True(w.Send(new SetSkillbarSlotRequest(4, "warrior.stomp")).Done);
        var sent = PlayerStateMessages.Skills(w.Player);

        var level = new LevelProgress(new LevelTuning());
        var tree = new SkillTree(TreeData, Skills);
        var bar = new Skillbar(tree);
        Assert.Empty(OwnState.ApplySkills(sent, level, tree, bar));

        Assert.Equal((10, 25L), (level.Level, level.Exp));
        Assert.Equal(SkillSection.BranchA, tree.Branch);
        Assert.Equal(2, tree.Find("warrior.rise")?.Rank);
        Assert.Equal(1, tree.Find("warrior.stomp")?.Rank);
        Assert.Equal(sent.PointsSpent, tree.PointsSpent);
        Assert.Equal("warrior.stomp", bar.SkillAt(4));
    }

    [Fact]
    public void A_sent_skill_the_client_data_cant_take_is_named_and_the_rest_is_applied()
    {
        var sent = new SkillStateMessage(1, 5, 0, 0, null,
            [new LearnedSkillView("warrior.bulwark", 1, []), new LearnedSkillView("warrior.rise", 1, []), new LearnedSkillView("warrior.gone", 1, [])],
            ["warrior.gone", null, null, null, null, null, null, null, null]);
        var level = new LevelProgress(new LevelTuning());
        var tree = new SkillTree(TreeData, Skills);

        var lines = OwnState.ApplySkills(sent, level, tree, new Skillbar(tree));

        Assert.Equal(5, level.Level);
        Assert.Contains(lines, l => l.StartsWith("skill warrior.gone rank 1 not shown", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("skillbar slot 1 ('warrior.gone') not shown", StringComparison.Ordinal));
        Assert.Equal(1, tree.Find("warrior.rise")?.Rank);
    }
}
