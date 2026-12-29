using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using static Ashgate.Online.Tests.Requests.RequestWorld;

namespace Ashgate.Online.Tests.Requests;

/// <summary>What the server decides from its own state: the run, the town, the level, the branch, freezes, ownership, the rate limit.</summary>
public class ServerContextTests
{
    [Fact]
    public void A_rune_place_and_remove_an_enhancement_and_a_tree_reset_are_refused_while_the_servers_run_is_active()
    {
        var w = new RequestWorld();
        var rune = w.Give(LungeRune);
        var placed = w.Give(HighRune);
        w.Player.SetLevel(5, 0);
        w.Place(placed);
        var helm = w.Give(Helm);
        w.Give(Ore, 20);
        var before = w.State;
        var revision = w.Player.Revision;

        Assert.Equal(RequestRefusal.RunActive, w.Send(new PlaceRuneRequest(rune.Id), w.Context(runActive: true)).Refusal);
        Assert.Equal(RequestRefusal.RunActive, w.Send(new RemoveRuneRequest(placed.Id), w.Context(runActive: true)).Refusal);
        Assert.Equal(RequestRefusal.RunActive, w.Send(new EnhanceRequest(helm.Id), w.Context(runActive: true)).Refusal);
        Assert.Equal(RequestRefusal.RunActive, w.Send(new ResetTreeRequest(), w.Context(runActive: true)).Refusal);
        Assert.Equal(before, w.State);
        Assert.Equal(revision, w.Player.Revision);

        // The same requests outside the run go through: the refusal came from the server's run state alone.
        Assert.True(w.Send(new PlaceRuneRequest(rune.Id)).Done);
        Assert.True(w.Send(new RemoveRuneRequest(placed.Id)).Done);
        Assert.True(w.Send(new EnhanceRequest(helm.Id)).Done);
        Assert.True(w.Send(new ResetTreeRequest()).Done);
    }

    [Fact]
    public void Equip_split_drop_and_chests_still_work_during_a_run()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm);
        var ore = w.Give(Ore, 20);
        w.AddChest(new LootDrop(Cap.Id, Rarity.Common, 1));
        Assert.True(w.Send(new EquipRequest(helm.Id), w.Context(runActive: true)).Done);
        Assert.True(w.Send(new SplitRequest(ore.Id, 2), w.Context(runActive: true)).Done);
        Assert.True(w.Send(new DropRequest(ore.Id, 1), w.Context(runActive: true)).Done);
        Assert.True(w.Send(new OpenChestRequest(null), w.Context(runActive: true)).Done);
    }

    [Fact]
    public void In_a_dungeon_a_split_a_chest_opening_and_a_drop_are_refused_and_change_nothing_while_equipping_works()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm);
        var ore = w.Give(Ore, 20);
        w.AddChest(new LootDrop(Cap.Id, Rarity.Common, 1));
        var before = w.State;
        var ids = w.Player.Items.Inventory.Slots.Where(i => i is not null).Select(i => i!.Id).ToHashSet();

        Assert.Equal(RequestRefusal.NewItemInDungeon, w.Send(new SplitRequest(ore.Id, 2), w.Context(inDungeon: true)).Refusal);
        Assert.Equal(RequestRefusal.NewItemInDungeon, w.Send(new OpenChestRequest(null), w.Context(inDungeon: true)).Refusal);
        Assert.Equal(RequestRefusal.NewItemInDungeon, w.Send(new OpenChestRequest(0), w.Context(inDungeon: true)).Refusal);
        Assert.Equal(RequestRefusal.DropInDungeon, w.Send(new DropRequest(ore.Id, 1), w.Context(inDungeon: true)).Refusal);
        Assert.Equal(before, w.State);
        Assert.Equal(ids, w.Player.Items.Inventory.Slots.Where(i => i is not null).Select(i => i!.Id).ToHashSet());
        Assert.Empty(w.Floor.Drops);
        Assert.Single(w.Items.PendingChests.Chests);

        Assert.True(w.Send(new EquipRequest(helm.Id), w.Context(inDungeon: true)).Done);
    }

    [Fact]
    public void A_drop_is_refused_in_town_and_while_the_floor_closes_and_where_there_is_no_floor()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm);
        var before = w.State;
        Assert.Equal(RequestRefusal.DropInTown, w.Send(new DropRequest(helm.Id, 1), w.Context(inTown: true)).Refusal);
        Assert.Equal(RequestRefusal.FloorClosing, w.Send(new DropRequest(helm.Id, 1), w.Context(floorClosing: true)).Refusal);
        Assert.Equal(RequestRefusal.NoGroundHere, w.Send(new DropRequest(helm.Id, 1), w.Context(noFloor: true)).Refusal);
        var offFloor = w.Context() with { Drop = new DropSpot(w.Floor, System.Numerics.Vector3.Zero, null) };
        Assert.Equal(RequestRefusal.NoGroundHere, w.Send(new DropRequest(helm.Id, 1), offFloor).Refusal);
        Assert.Equal(before, w.State);
        Assert.Empty(w.Floor.Drops);

        // In town everything else still works.
        Assert.True(w.Send(new EquipRequest(helm.Id), w.Context(inTown: true)).Done);
    }

    [Fact]
    public void A_level_change_sets_the_equipment_level_at_once_and_the_item_can_then_be_equipped()
    {
        var w = new RequestWorld();
        var high = w.Give(HighHelm);
        Assert.Equal(RequestRefusal.LevelTooLow, w.Send(new EquipRequest(high.Id)).Refusal);

        var levels = w.Player.Level.Tuning;
        var gained = w.Player.AddExp(levels.ExpToReachFromStart(5));
        Assert.Equal(4, gained);
        Assert.Equal(5, w.Items.Equipment.Level);
        Assert.Equal(5, w.Items.RuneBoard.Level);
        var revision = w.Player.Revision;
        Assert.True(revision > 0);

        Assert.True(w.Send(new EquipRequest(high.Id)).Done);
        Assert.Equal(high.Id, w.Items.Equipment.In("head")!.Id);
    }

    [Fact]
    public void A_level_gained_straight_on_the_shared_level_progress_reaches_the_items_at_the_next_request()
    {
        var w = new RequestWorld();
        var helm = w.Give(HighHelm);
        var rune = w.Give(HighRune);
        var levels = w.Player.Level.Tuning;
        w.Player.Level.AddExp(levels.ExpToReachFromStart(5));
        Assert.Equal(5, w.Player.Level.Level);
        Assert.Equal(0, w.Player.Revision);

        var equip = w.Send(new EquipRequest(helm.Id));
        Assert.True(equip.Done, equip.Refusal.ToString());
        Assert.True(equip.Changed);
        Assert.True(equip.Revision > 0);
        Assert.Equal(5, PlayerStateMessages.Skills(w.Player).Level);
        Assert.True(w.Send(new PlaceRuneRequest(rune.Id)).Done);

        // A level gained between requests also moves the revision of a request that changes nothing else.
        w.Player.Level.AddExp(levels.ExpToReachFromStart(6) - levels.ExpToReachFromStart(5));
        var revision = w.Player.Revision;
        var refused = w.Send(new EquipRequest(helm.Id));
        Assert.False(refused.Done);
        Assert.True(refused.Changed);
        Assert.True(refused.Revision > revision);
        Assert.Equal((6, 6), (w.Items.Equipment.Level, w.Items.RuneBoard.Level));
    }

    [Fact]
    public void Set_level_moves_the_item_levels_both_ways_and_an_unchanged_level_changes_no_revision()
    {
        var w = new RequestWorld();
        w.Player.SetLevel(12, 0);
        Assert.Equal((12, 12, 1L), (w.Items.Equipment.Level, w.Items.RuneBoard.Level, w.Player.Revision));
        w.Player.SetLevel(12, 0);
        Assert.Equal(1, w.Player.Revision);
        w.Player.AddExp(0);
        Assert.Equal(1, w.Player.Revision);
        w.Player.SetLevel(3, 0);
        Assert.Equal((3, 3, 2L), (w.Items.Equipment.Level, w.Items.RuneBoard.Level, w.Player.Revision));
    }

    [Fact]
    public void A_new_server_player_takes_its_stored_level_onto_its_items()
    {
        var w = new RequestWorld();
        var level = new Ashgate.Combat.Progress.LevelProgress(new Ashgate.Combat.Progress.LevelTuning(), 7);
        var tree = new SkillTree(TreeData, Skills);
        var player = new ServerPlayer(w.Session.For(3), level, tree, new Skillbar(tree), w.Session.EnhancementOf(3));
        Assert.Equal((7, 7), (player.Items.Equipment.Level, player.Items.RuneBoard.Level));
    }

    [Fact]
    public void A_branch_choice_below_the_advanced_level_and_a_second_choice_are_refused()
    {
        var w = new RequestWorld();
        w.Player.SetLevel(9, 0);
        Assert.Equal(RequestRefusal.LevelTooLow, w.Send(new ChooseBranchRequest(SkillSection.BranchA)).Refusal);
        Assert.Null(w.Player.Tree.Branch);

        w.Player.SetLevel(10, 0);
        Assert.True(w.Send(new ChooseBranchRequest(SkillSection.BranchA)).Done);
        var second = w.Send(new ChooseBranchRequest(SkillSection.BranchB));
        Assert.Equal(RequestRefusal.BranchAlreadyChosen, second.Refusal);
        Assert.False(second.Changed);
        Assert.Equal(SkillSection.BranchA, w.Player.Tree.Branch);
        Assert.Equal(RequestRefusal.BranchAlreadyChosen, w.Send(new ChooseBranchRequest(SkillSection.BranchA)).Refusal);
    }

    [Fact]
    public void Change_branch_is_no_request_and_a_packet_asking_for_it_is_refused()
    {
        Assert.DoesNotContain(Enum.GetNames<RequestKind>(), n => n.Contains("Change", StringComparison.Ordinal));
        Assert.Equal(15, Enum.GetValues<RequestKind>().Length);
        // The next free kind id (where a change-branch request would go) and any other unknown id decode as out of range.
        foreach (byte kind in new byte[] { 0, 16, 255 })
        {
            var packet = new byte[] { (byte)MessageKind.PlayerRequest, 1, 0, 0, 0, kind, 1 };
            Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
        }
    }

    [Fact]
    public void A_request_touching_a_frozen_item_is_refused_with_its_reason_and_goes_through_once_thawed()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm);
        var ore = w.Give(Ore, 20);
        w.Player.FreezeItem(helm.Id, FreezeReason.Trade);
        w.Player.FreezeItem(ore.Id, FreezeReason.ThrownDrop);
        w.AddChest(new LootDrop(Ore.Id, Ore.Rarity, 2));
        var before = w.State;

        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.Trade), Refusal(w.Send(new EquipRequest(helm.Id))));
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.Trade), Refusal(w.Send(new DropRequest(helm.Id, 1))));
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.ThrownDrop), Refusal(w.Send(new SplitRequest(ore.Id, 3))));
        // The helm's own freeze shows first; then the frozen ore stack an attempt would pay from.
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.Trade), Refusal(w.Send(new EnhanceRequest(helm.Id))));
        w.Player.ThawItem(helm.Id, FreezeReason.Trade);
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.ThrownDrop), Refusal(w.Send(new EnhanceRequest(helm.Id))));
        // A chest whose contents would merge into the frozen stack stays shut.
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.ThrownDrop), Refusal(w.Send(new OpenChestRequest(null))));
        Assert.Equal(before, w.State);

        w.Player.ThawItem(ore.Id, FreezeReason.ThrownDrop);
        Assert.True(w.Send(new EnhanceRequest(helm.Id)).Done);
        Assert.True(w.Send(new OpenChestRequest(null)).Done);
        Assert.True(w.Send(new SplitRequest(ore.Id, 3)).Done);
    }

    [Fact]
    public void Freeze_reasons_are_held_apart()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm);
        w.Player.FreezeItem(helm.Id, FreezeReason.Trade);
        w.Player.FreezeItem(helm.Id, FreezeReason.DungeonStart);
        w.Player.ThawItem(helm.Id, FreezeReason.Trade);
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.DungeonStart), Refusal(w.Send(new EquipRequest(helm.Id))));
        w.Player.ThawItem(helm.Id, FreezeReason.DungeonStart);
        Assert.Empty(w.Player.FrozenItems);
        Assert.True(w.Send(new EquipRequest(helm.Id)).Done);

        w.Player.Freeze(FreezeReason.DungeonStart);
        w.Player.Freeze(FreezeReason.Trade);
        w.Player.Thaw(FreezeReason.DungeonStart);
        Assert.Equal(FreezeReason.Trade, w.Player.PlayerFreeze);
        Assert.Throws<ArgumentOutOfRangeException>(() => w.Player.Freeze(FreezeReason.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => w.Player.FreezeItem(helm.Id, FreezeReason.None));
    }

    [Fact]
    public void A_frozen_worn_item_blocks_an_equip_that_would_swap_it_out()
    {
        var w = new RequestWorld();
        var cap = w.Give(Cap);
        w.Wear(cap);
        var helm = w.Give(Helm);
        w.Player.FreezeItem(cap.Id, FreezeReason.Trade);
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.Trade), Refusal(w.Send(new EquipRequest(helm.Id))));
        Assert.Equal((RequestRefusal.ItemFrozen, FreezeReason.Trade), Refusal(w.Send(new UnequipRequest(cap.Id))));
        Assert.Equal(cap.Id, w.Items.Equipment.In("head")!.Id);
    }

    [Fact]
    public void Any_request_from_a_frozen_player_is_refused_with_its_reason()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm);
        w.Player.Freeze(FreezeReason.DungeonStart);
        PlayerRequest[] requests =
        [
            new EquipRequest(helm.Id), new UnequipRequest(helm.Id), new SplitRequest(helm.Id, 1), new DropRequest(helm.Id, 1),
            new EnhanceRequest(helm.Id), new OpenChestRequest(null), new PlaceRuneRequest(helm.Id), new RemoveRuneRequest(helm.Id),
            new UnlockRequest("warrior.stomp"), new RankUpRequest("warrior.rise"), new PickModifierRequest("warrior.lunge", "pull"),
            new ChooseBranchRequest(SkillSection.BranchA), new ResetTreeRequest(), new SetSkillbarSlotRequest(1, "warrior.rise"),
            new ClearSkillbarSlotRequest(1),
        ];
        Assert.Equal(Enum.GetValues<RequestKind>().ToHashSet(), requests.Select(r => r.Kind).ToHashSet());
        var before = w.State;
        foreach (var request in requests)
            Assert.Equal((RequestRefusal.PlayerFrozen, FreezeReason.DungeonStart), Refusal(w.Send(request)));
        Assert.Equal(before, w.State);
        Assert.Equal(0, w.Player.Revision);

        w.Player.Thaw(FreezeReason.DungeonStart);
        Assert.True(w.Send(new SetSkillbarSlotRequest(1, "warrior.rise")).Done);
    }

    [Fact]
    public void A_request_naming_another_players_item_or_an_unknown_id_is_refused()
    {
        var w = new RequestWorld();
        var theirs = w.Give(Helm, player: w.OtherPlayer);
        var theirRune = w.Give(LungeRune, player: w.OtherPlayer);
        var theirOre = w.Give(Ore, 20, player: w.OtherPlayer);
        var before = (w.State, PlayerStateMessages.Items(w.OtherPlayer));

        PlayerRequest[] requests =
        [
            new EquipRequest(theirs.Id), new UnequipRequest(theirs.Id), new EnhanceRequest(theirs.Id), new DropRequest(theirs.Id, 1),
            new SplitRequest(theirOre.Id, 2), new PlaceRuneRequest(theirRune.Id), new RemoveRuneRequest(theirRune.Id),
            new EquipRequest(999_999),
        ];
        foreach (var request in requests) Assert.Equal(RequestRefusal.ItemNotHeld, w.Send(request).Refusal);
        Assert.Equal(before, (w.State, PlayerStateMessages.Items(w.OtherPlayer)));
    }

    [Fact]
    public void An_own_item_in_the_wrong_place_is_refused()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm);
        var rune = w.Give(LungeRune);
        Assert.Equal(RequestRefusal.WrongPlace, w.Send(new UnequipRequest(helm.Id)).Refusal);
        Assert.Equal(RequestRefusal.WrongPlace, w.Send(new RemoveRuneRequest(rune.Id)).Refusal);
        w.Wear(helm);
        w.Place(rune);
        Assert.Equal(RequestRefusal.WrongPlace, w.Send(new EquipRequest(helm.Id)).Refusal);
        Assert.Equal(RequestRefusal.WrongPlace, w.Send(new SplitRequest(helm.Id, 1)).Refusal);
        Assert.Equal(RequestRefusal.WrongPlace, w.Send(new DropRequest(helm.Id, 1)).Refusal);
        Assert.Equal(RequestRefusal.WrongPlace, w.Send(new PlaceRuneRequest(rune.Id)).Refusal);
        Assert.Equal(RequestRefusal.WrongPlace, w.Send(new EnhanceRequest(rune.Id)).Refusal);
    }

    [Fact]
    public void An_own_item_kept_aside_past_the_slots_is_unusable_not_someone_elses()
    {
        var kept = new ItemInstance(5, Ore.Id, Ore.Rarity) { Count = 10 };
        var w = new RequestWorld(stored: new StoredItems([new StoredSlot(40, kept)], [], [], [], null));
        Assert.True(w.Items.Holds(kept.Id));
        var before = w.State;
        Assert.Equal(RequestRefusal.Unusable, w.Send(new SplitRequest(kept.Id, 1)).Refusal);
        Assert.Equal(RequestRefusal.Unusable, w.Send(new EquipRequest(kept.Id)).Refusal);
        Assert.Equal(before, w.State);
    }

    [Fact]
    public void Opening_the_oldest_chest_says_no_room_when_a_later_chest_lacks_only_room()
    {
        var w = new RequestWorld();
        for (var i = 0; i < 9; i++) w.Give(Helm);
        w.AddChest(new LootDrop("gear.gone", Rarity.Rare, 1));
        w.AddChest(new LootDrop(Ore.Id, Ore.Rarity, 1), new LootDrop(Gem.Id, Gem.Rarity, 1), new LootDrop(Dust.Id, Dust.Rarity, 1));
        Assert.Equal(1, w.Bag.FreeSlots);
        Assert.Equal(ItemRefusal.UnknownItem, w.Items.PendingChests.CanOpen(0, w.Bag));
        Assert.Equal(ItemRefusal.InventoryFull, w.Items.PendingChests.CanOpen(1, w.Bag));

        Assert.Equal(RequestRefusal.InventoryFull, w.Send(new OpenChestRequest(null)).Refusal);
        // A named chest keeps its own reason.
        Assert.Equal(RequestRefusal.UnknownItem, w.Send(new OpenChestRequest(0)).Refusal);
        Assert.Equal(2, w.Items.PendingChests.Chests.Count);
    }

    [Fact]
    public void Requests_past_the_limit_in_one_second_are_refused_and_counted_again_after_it()
    {
        var w = new RequestWorld();
        var handler = new RequestHandler(new RequestLimits { MaxPerSecond = 3 });
        var tick = 500L;
        RequestRefusal Send(long t) => handler.Handle(w.Player, new ClearSkillbarSlotRequest(1), new RequestContext(t)).Refusal;

        Assert.Equal(RequestRefusal.SlotAlreadyEmpty, Send(tick));
        Assert.Equal(RequestRefusal.SlotAlreadyEmpty, Send(tick));
        Assert.Equal(RequestRefusal.SlotAlreadyEmpty, Send(tick + 30));
        Assert.Equal(RequestRefusal.RateLimited, Send(tick + 59));
        // A refused request isn't counted: the two from the first tick leave the window at tick + 60.
        Assert.Equal(RequestRefusal.SlotAlreadyEmpty, Send(tick + 60));
        Assert.Equal(RequestRefusal.SlotAlreadyEmpty, Send(tick + 60));
        Assert.Equal(RequestRefusal.RateLimited, Send(tick + 60));
        Assert.Equal(RequestRefusal.SlotAlreadyEmpty, Send(tick + 90));
    }

    [Fact]
    public void The_default_limit_is_20_a_second_and_each_player_has_their_own()
    {
        var w = new RequestWorld();
        var handler = new RequestHandler();
        Assert.Equal(20, handler.Limits.MaxPerSecond);
        for (var i = 0; i < 20; i++) Assert.NotEqual(RequestRefusal.RateLimited, handler.Handle(w.Player, new ResetTreeRequest(), new RequestContext(7)).Refusal);
        Assert.Equal(RequestRefusal.RateLimited, handler.Handle(w.Player, new ResetTreeRequest(), new RequestContext(7)).Refusal);
        Assert.NotEqual(RequestRefusal.RateLimited, handler.Handle(w.OtherPlayer, new ResetTreeRequest(), new RequestContext(7)).Refusal);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(-5, 20)]
    [InlineData(1, 1)]
    [InlineData(601, 600)]
    public void Request_limits_are_sanitized(int raw, int expected) =>
        Assert.Equal(expected, new RequestLimits { MaxPerSecond = raw }.Sanitized().MaxPerSecond);

    [Fact]
    public void A_request_that_changes_nothing_changes_no_revision()
    {
        var w = new RequestWorld();
        Assert.True(w.Send(new SetSkillbarSlotRequest(1, "warrior.rise")).Changed);
        Assert.Equal(1, w.Player.Revision);

        var again = w.Send(new SetSkillbarSlotRequest(1, "warrior.rise"));
        Assert.True(again.Done);
        Assert.False(again.Changed);
        // A reset with nothing to refund is done but changes nothing either.
        var reset = w.Send(new ResetTreeRequest());
        Assert.True(reset.Done);
        Assert.False(reset.Changed);
        Assert.False(w.Send(new UnlockRequest("nobody")).Changed);
        Assert.Equal(1, w.Player.Revision);
        Assert.Equal(1, reset.Revision);
    }

    private static (RequestRefusal, FreezeReason) Refusal(RequestResult result) => (result.Refusal, result.Freeze);
}
