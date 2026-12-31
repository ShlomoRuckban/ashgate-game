using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using static Ashgate.Online.Tests.Requests.RequestWorld;

namespace Ashgate.Online.Tests.Requests;

/// <summary>
/// What the windows need from the requests once they no longer call the rules: the stored rows a request changed, read from
/// the skill state before and after it; refusals mapped back to the rule's reason; and the server's state kept whole.
/// </summary>
public class WindowRequestTests
{
    private static RequestWorld Loaded(int level, params LearnedSkill[] stored)
    {
        var w = new RequestWorld();
        Assert.True(w.Player.SetLevel(level, 0));
        w.Player.Tree.Restore(null, stored, level);
        return w;
    }

    private static (RequestResult Result, IReadOnlyList<KeptRowChange> Changes) SendAndRead(RequestWorld w, PlayerRequest request)
    {
        var before = PlayerStateMessages.Skills(w.Player);
        var result = w.Send(request);
        return (result, OwnState.KeptRowChanges(before, PlayerStateMessages.Skills(w.Player), request));
    }

    [Fact]
    public void A_prerequisites_rank_up_that_takes_a_kept_rows_points_reads_as_let_go_with_the_points_freed()
    {
        // Level 6 earns 5, all held by Lunge 5; Rise's rank 2 costs 1 of them, so 4 are free again.
        var w = Loaded(6, new("warrior.rise", 1), new("warrior.lunge", 5));
        var (result, changes) = SendAndRead(w, new RankUpRequest("warrior.rise"));

        Assert.True(result.Done);
        Assert.Equal([new KeptRowChange("warrior.lunge", KeptRowChangeKind.LetGo, 5, 4, 0)], changes);
    }

    [Fact]
    public void A_prerequisites_rank_up_that_lets_a_kept_row_fit_reads_as_restored_at_its_rank()
    {
        var w = Loaded(11, new("warrior.rise", 1), new("warrior.lunge", 3));
        var (result, changes) = SendAndRead(w, new RankUpRequest("warrior.rise"));

        Assert.True(result.Done);
        Assert.Equal([new KeptRowChange("warrior.lunge", KeptRowChangeKind.Restored, 3, 0, 3)], changes);
    }

    [Fact]
    public void Learning_the_kept_skill_itself_reads_as_replaced_and_a_change_to_nothing_kept_reads_as_none()
    {
        var w = new RequestWorld();
        var before = PlayerStateMessages.Skills(w.Player) with { Held = [new HeldPoints("warrior.stomp", 2)] };
        var after = PlayerStateMessages.Skills(w.Player) with { Learned = [new LearnedSkillView("warrior.stomp", 1, [])] };

        Assert.Equal([new KeptRowChange("warrior.stomp", KeptRowChangeKind.Replaced, 2, 0, 1)],
            OwnState.KeptRowChanges(before, after, new UnlockRequest("warrior.stomp")));
        Assert.Equal([new KeptRowChange("warrior.stomp", KeptRowChangeKind.Restored, 2, 0, 1)],
            OwnState.KeptRowChanges(before, after, new UnlockRequest("warrior.rise")));
        Assert.Empty(OwnState.KeptRowChanges(before, before, new ResetTreeRequest()));
    }

    [Fact]
    public void A_reset_that_frees_the_points_a_kept_row_lacked_learns_it_as_stored()
    {
        // Level 4 earns 3, all spent on Rise 4 (rank 1 is free); Stomp 2 needs level 5. At level 5 (4 earned) Stomp still lacks a point.
        var w = Loaded(4, new("warrior.rise", 4), new("warrior.stomp", 2));
        Assert.True(w.Player.SetLevel(5, 0));
        Assert.False(w.Player.Tree.IsLearned("warrior.stomp"));
        Assert.Equal(2, w.Player.Tree.Reserved.GetValueOrDefault("warrior.stomp"));

        var (result, changes) = SendAndRead(w, new ResetTreeRequest());

        Assert.True(result.Done);
        Assert.Equal(2, w.Player.Tree.Find("warrior.stomp")?.Rank);
        Assert.Equal(0, w.Player.Tree.ReservedPoints);
        Assert.Equal([new KeptRowChange("warrior.stomp", KeptRowChangeKind.Restored, 2, 0, 2)], changes);
    }

    [Fact]
    public void A_level_whose_gear_level_other_glue_already_set_still_learns_the_kept_row_before_the_request()
    {
        // Stomp needs level 5: kept at level 4. The level and the gear's level then change outside the server player.
        var w = Loaded(4, new LearnedSkill("warrior.stomp", 2));
        Assert.False(w.Player.Tree.IsLearned("warrior.stomp"));
        w.Player.Level.SetLevel(5, 0);
        w.Items.Equipment.SetLevel(5);
        w.Items.RuneBoard.SetLevel(5);

        var result = w.Send(new UnlockRequest("warrior.stomp"));

        Assert.Equal(RequestRefusal.AlreadyLearned, result.Refusal);
        Assert.Equal(2, w.Player.Tree.Find("warrior.stomp")?.Rank);
        Assert.True(result.Changed);
    }

    [Fact]
    public void Opening_the_oldest_chest_skips_one_that_would_touch_a_frozen_stack()
    {
        var w = new RequestWorld();
        var ore = w.Give(Ore, 3);
        w.Player.FreezeItem(ore.Id, FreezeReason.Trade);
        w.AddChest(new LootDrop(Ore.Id, Ore.Rarity, 2));
        w.AddChest(new LootDrop(Gem.Id, Gem.Rarity, 1));

        var opened = w.Send(new OpenChestRequest(null));

        Assert.True(opened.Done);
        Assert.Equal([Gem.Id], opened.Opened.Select(i => i.DefinitionId));
        Assert.Equal(Ore.Id, Assert.Single(w.Items.PendingChests.Chests).Contents[0].DefinitionId);
        Assert.Equal(3, w.Bag.CountOf(Ore.Id));

        // With only the frozen one left, its own frozen refusal is the answer.
        var refused = w.Send(new OpenChestRequest(null));
        Assert.Equal(RequestRefusal.ItemFrozen, refused.Refusal);
        Assert.Equal(FreezeReason.Trade, refused.Freeze);
        Assert.Single(w.Items.PendingChests.Chests);
    }

    [Fact]
    public void A_chest_opens_into_a_free_slot_past_a_thrown_items_reserved_stack_of_its_kind()
    {
        var w = new RequestWorld();
        var ore = w.Give(Ore, 5);
        w.Player.FreezeItem(ore.Id, FreezeReason.ThrownDrop);
        w.AddChest(new LootDrop(Ore.Id, Ore.Rarity, 2));

        var opened = w.Send(new OpenChestRequest(null));

        Assert.True(opened.Done);
        Assert.Empty(w.Items.PendingChests.Chests);
        Assert.Equal(ore, w.Bag.Slots[w.SlotOf(ore.Id)]);
        Assert.Equal(7, w.Bag.CountOf(Ore.Id));
    }

    [Fact]
    public void Every_rule_refusal_maps_back_to_its_rule_value_and_the_servers_own_reasons_to_none()
    {
        foreach (var value in Enum.GetValues<ItemRefusal>().Where(v => v != ItemRefusal.None))
            Assert.Equal(value, RefusalMap.ToItem(RefusalMap.From(value)));
        foreach (var value in Enum.GetValues<EnhanceRefusal>().Where(v => v != EnhanceRefusal.None))
            Assert.Equal(value, RefusalMap.ToEnhance(RefusalMap.From(value)));
        foreach (var value in Enum.GetValues<SkillTreeResult>().Where(v => v != SkillTreeResult.Done))
            Assert.Equal(value, RefusalMap.ToTree(RefusalMap.From(value)));
        foreach (var value in Enum.GetValues<SkillbarResult>().Where(v => v != SkillbarResult.Done))
            Assert.Equal(value, RefusalMap.ToSkillbar(RefusalMap.From(value)));
        foreach (var own in new[] { RequestRefusal.RateLimited, RequestRefusal.PlayerFrozen, RequestRefusal.ItemFrozen, RequestRefusal.DropInTown, RequestRefusal.Unmapped })
        {
            Assert.Null(RefusalMap.ToItem(own));
            Assert.Null(RefusalMap.ToTree(own));
        }
    }

    [Fact]
    public void A_state_with_a_slot_emptied_clears_it_in_holders_that_showed_the_earlier_state()
    {
        var w = new RequestWorld();
        Assert.True(w.Send(new SetSkillbarSlotRequest(1, "warrior.rise")).Done);
        var tree = new SkillTree(TreeData, Skills);
        var level = new LevelProgress(new LevelTuning());
        var bar = new Skillbar(tree);
        Assert.Empty(OwnState.ApplySkills(PlayerStateMessages.Skills(w.Player), level, tree, bar));
        Assert.Equal("warrior.rise", bar.SkillAt(1));

        Assert.True(w.Send(new ClearSkillbarSlotRequest(1)).Done);
        Assert.Empty(OwnState.ApplySkills(PlayerStateMessages.Skills(w.Player), level, tree, bar));

        Assert.Null(bar.SkillAt(1));
    }

    [Fact]
    public void Items_kept_aside_past_the_slots_are_sent_as_a_count()
    {
        var kept = new ItemInstance(6, Ore.Id, Ore.Rarity);
        var keptRune = new ItemInstance(7, LungeRune.Id, LungeRune.Rarity);
        var w = new RequestWorld(stored: new StoredItems([new StoredSlot(40, kept)], [], [new StoredSlot(30, keptRune)], [], null));

        var state = PlayerStateMessages.Items(w.Player);

        Assert.Empty(state.Bag);
        Assert.Empty(state.Runes);
        Assert.Equal(2, state.KeptAside);
        Assert.True(MessageCodec.TryEncode(state, out var packet, out var refusal), $"encode refused: {refusal}");
        Assert.Equal(state, MessageCodec.Decode(packet).Message);
    }

    [Fact]
    public void An_item_the_wire_cant_carry_is_sent_in_a_form_it_can()
    {
        var item = new ItemInstance(5, new string('x', ItemWire.MaxIdBytes + 1), (Rarity)99) with { Level = EnhancementTuning.MaxMaxLevel + 5, Count = 0 };

        var safe = PlayerStateMessages.WireSafe(item);

        Assert.Equal(PlayerStateMessages.UnsendableDefinitionId, safe.DefinitionId);
        Assert.Equal(Rarity.Common, safe.Rarity);
        Assert.Equal(EnhancementTuning.MaxMaxLevel, safe.Level);
        Assert.Equal(1, safe.Count);
        Assert.Equal(item.Id, safe.Id);
        var state = new ItemStateMessage(1, [new SlotItem(0, safe)], [], [], 0);
        Assert.True(MessageCodec.TryEncode(state, out _, out var refusal), $"encode refused: {refusal}");
        var ore = new ItemInstance(6, Ore.Id, Ore.Rarity) with { Count = 4 };
        Assert.Same(ore, PlayerStateMessages.WireSafe(ore));
    }
}
