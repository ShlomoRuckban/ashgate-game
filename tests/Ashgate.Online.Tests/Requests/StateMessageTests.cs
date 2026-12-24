using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using static Ashgate.Online.Tests.Requests.RequestWorld;

namespace Ashgate.Online.Tests.Requests;

/// <summary>The state a client is sent of its player, and the request fields the codec refuses.</summary>
public class StateMessageTests
{
    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal), $"encode refused: {refusal}");
        return packet;
    }

    [Fact]
    public void The_item_state_holds_bag_worn_gear_and_runes_and_only_a_count_of_the_chests()
    {
        var w = new RequestWorld();
        var helm = w.Give(Helm, level: 2);
        var ore = w.Give(Ore, 13);
        var rune = w.Give(LungeRune);
        var cap = w.Give(Cap);
        w.Wear(cap);
        w.Place(rune);
        w.AddChest(new LootDrop(HighHelm.Id, Rarity.Mythic, 1));
        w.AddChest(new LootDrop(Ore.Id, Ore.Rarity, 5));

        var state = PlayerStateMessages.Items(w.Player);
        Assert.Equal([new SlotItem(0, helm), new SlotItem(1, ore)], state.Bag);
        Assert.Equal([new WornItem("head", cap)], state.Equipment);
        Assert.Equal([new SlotItem(0, rune)], state.Runes);
        Assert.Equal(2, state.ChestCount);
        var decoded = MessageCodec.Decode(Encode(state));
        Assert.Equal(state, decoded.Message);
        // The message carries no chest contents at all: nothing of the unopened mythic helm's definition reaches the client.
        Assert.DoesNotContain(HighHelm.Id, System.Text.Encoding.UTF8.GetString(Encode(state)));
    }

    [Fact]
    public void Loaded_items_the_data_cant_use_are_marked_and_items_kept_aside_past_the_slots_are_not_sent()
    {
        var gone = new ItemInstance(1, "gear.gone", Rarity.Rare);
        var helm = new ItemInstance(2, Helm.Id, Rarity.Rare);
        var wornOre = new ItemInstance(3, Ore.Id, Ore.Rarity);
        var boardHelm = new ItemInstance(4, Helm.Id, Rarity.Rare);
        var rune = new ItemInstance(5, LungeRune.Id, LungeRune.Rarity);
        var kept = new ItemInstance(6, Ore.Id, Ore.Rarity);
        var w = new RequestWorld(stored: new StoredItems(
            [new StoredSlot(0, gone), new StoredSlot(1, helm), new StoredSlot(40, kept)],
            [new StoredWorn("head", wornOre)],
            [new StoredSlot(0, boardHelm), new StoredSlot(1, rune)],
            [], null));

        var state = PlayerStateMessages.Items(w.Player);
        Assert.Equal([new SlotItem(0, gone, Unusable: true), new SlotItem(1, helm)], state.Bag);
        Assert.Equal([new WornItem("head", wornOre, Unusable: true)], state.Equipment);
        Assert.Equal([new SlotItem(0, boardHelm, Unusable: true), new SlotItem(1, rune)], state.Runes);
        Assert.Equal(state, MessageCodec.Decode(Encode(state)).Message);
    }

    [Fact]
    public void An_unusable_flag_other_than_0_or_1_is_refused_when_read()
    {
        var item = new ItemInstance(1, "gear.helm", Rarity.Common);
        var packet = Encode(new ItemStateMessage(0, [new SlotItem(1, item, Unusable: true)], [], [], 0));
        var flag = 11 + 2 + ItemWire.ItemBytes - ItemWire.MaxIdBytes + "gear.helm".Length;
        Assert.Equal(1, packet[flag]);
        packet[flag] = 2;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_skill_state_holds_level_points_branch_learned_skills_and_the_skillbar()
    {
        var w = new RequestWorld();
        w.Player.SetLevel(10, 25);
        Assert.True(w.Send(new ChooseBranchRequest(SkillSection.BranchA)).Done);
        Assert.True(w.Send(new UnlockRequest("warrior.stomp")).Done);
        Assert.True(w.Send(new SetSkillbarSlotRequest(4, "warrior.stomp")).Done);

        var state = PlayerStateMessages.Skills(w.Player);
        Assert.Equal((w.Player.Revision, 10, 25L, 1, (SkillSection?)SkillSection.BranchA), (state.Revision, state.Level, state.Exp, state.PointsSpent, state.Branch));
        Assert.Equal(["warrior.bulwark", "warrior.rise", "warrior.stomp"], state.Learned.Select(l => l.SkillId));
        Assert.Equal([null, null, null, "warrior.stomp", null, null, null, null, null], state.Skillbar);
        Assert.Equal(state, MessageCodec.Decode(Encode(state)).Message);
        Assert.Equal(PlayerStateMessages.Items(w.Player).Revision, state.Revision);
    }

    [Fact]
    public void A_result_message_carries_the_result()
    {
        var w = new RequestWorld(enhanceChance: 100);
        var helm = w.Give(Helm);
        w.Give(Ore, 20);
        var result = w.Send(new EnhanceRequest(helm.Id));
        var message = result.ToMessage(77);
        Assert.Equal(new RequestResultMessage(77, RequestKind.Enhance, RequestRefusal.None, FreezeReason.None, 1, -1, result.Enhance, []), message);
        Assert.Equal(message, MessageCodec.Decode(Encode(message)).Message);
    }

    [Fact]
    public void Slots_out_of_order_twice_or_past_the_limit_are_refused_both_ways()
    {
        var item = new ItemInstance(1, "gear.helm", Rarity.Common);
        ItemStateMessage[] bad =
        [
            new(0, [new SlotItem(3, item), new SlotItem(1, item)], [], [], 0),
            new(0, [new SlotItem(1, item), new SlotItem(1, item)], [], [], 0),
            new(0, [new SlotItem(ItemTuning.MaxInventorySlots, item)], [], [], 0),
            new(0, [], [], [new SlotItem(ItemTuning.MaxRuneBoardSlots, item)], 0),
            new(0, [], [new WornItem("head", item), new WornItem("head", item)], [], 0),
            new(0, [], [], [], -1),
        ];
        foreach (var message in bad)
            Assert.False(MessageCodec.TryEncode(message, out _, out _));

        // The same shapes built by hand are refused when read: a bag of two items in slots 3 then 1.
        var good = Encode(new ItemStateMessage(0, [new SlotItem(1, item), new SlotItem(3, item)], [], [], 0));
        var swapped = (byte[])good.Clone();
        swapped[11] = 3;
        swapped[11 + 2 + ItemWire.ItemBytes - ItemWire.MaxIdBytes + "gear.helm".Length + 1] = 1;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(swapped).Refusal);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-4L)]
    public void An_item_id_below_one_is_refused(long id)
    {
        Assert.False(MessageCodec.TryEncode(new PlayerRequestMessage(1, new EquipRequest(id)), out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
        var packet = Encode(new PlayerRequestMessage(1, new EquipRequest(1)));
        BitConverter.GetBytes(id).CopyTo(packet, 6);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_chest_index_below_minus_one_and_an_unknown_section_are_refused()
    {
        var chest = Encode(new PlayerRequestMessage(1, new OpenChestRequest(0)));
        BitConverter.GetBytes(-2).CopyTo(chest, 6);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(chest).Refusal);
        Assert.False(MessageCodec.TryEncode(new PlayerRequestMessage(1, new OpenChestRequest(-1)), out _, out _));

        var branch = Encode(new PlayerRequestMessage(1, new ChooseBranchRequest(SkillSection.BranchA)));
        branch[6] = 3;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(branch).Refusal);
    }

    [Fact]
    public void The_request_and_state_kinds_go_one_way_each()
    {
        Assert.True(MessageCatalog.Protocol.Find((byte)MessageKind.PlayerRequest)!.ClientMaySend);
        Assert.False(MessageCatalog.Protocol.Find((byte)MessageKind.RequestResult)!.ClientMaySend);
        Assert.False(MessageCatalog.Protocol.Find((byte)MessageKind.ItemState)!.ClientMaySend);
        Assert.False(MessageCatalog.Protocol.Find((byte)MessageKind.SkillState)!.ClientMaySend);
        Assert.True(ItemStateMessage.MaxBytes <= MessageCatalog.MaxPacketBytes);
    }
}
