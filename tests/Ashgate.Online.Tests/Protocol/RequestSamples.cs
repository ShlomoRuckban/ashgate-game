using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Request, result and state messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class RequestSamples
{
    private static string Id(char c, int n = ItemWire.MaxIdBytes) => new(c, n);

    private static ItemInstance Item(long id) => new(id, "gear.helm", Rarity.Rare) { Level = 3 };

    /// <summary>An item with every field at its widest.</summary>
    private static ItemInstance Full(long id) =>
        new(long.MaxValue - id, Id('d'), Enum.GetValues<Rarity>().Max()) { Level = EnhancementTuning.MaxMaxLevel, Count = int.MaxValue };

    /// <summary>A distinct id of exactly <paramref name="bytes"/> bytes.</summary>
    private static string Numbered(int i, int bytes) => i.ToString("D3").PadRight(bytes, 'x');

    public static IMessage[] Ordinary =>
    [
        new PlayerRequestMessage(0, new EquipRequest(1)),
        new PlayerRequestMessage(1, new UnequipRequest(5)),
        new PlayerRequestMessage(2, new SplitRequest(5, 3)),
        new PlayerRequestMessage(3, new DropRequest(5, -1)),
        new PlayerRequestMessage(4, new EnhanceRequest(long.MaxValue)),
        new PlayerRequestMessage(5, new OpenChestRequest(null)),
        new PlayerRequestMessage(6, new OpenChestRequest(0)),
        new PlayerRequestMessage(7, new PlaceRuneRequest(9)),
        new PlayerRequestMessage(8, new RemoveRuneRequest(9)),
        new PlayerRequestMessage(9, new UnlockRequest("warrior.stomp")),
        new PlayerRequestMessage(10, new RankUpRequest("warrior.rise")),
        new PlayerRequestMessage(11, new PickModifierRequest("warrior.lunge", "pull")),
        new PlayerRequestMessage(12, new ChooseBranchRequest(SkillSection.BranchB)),
        new PlayerRequestMessage(13, new ChooseBranchRequest(SkillSection.Base)),
        new PlayerRequestMessage(14, new ResetTreeRequest()),
        new PlayerRequestMessage(15, new SetSkillbarSlotRequest(9, "warrior.rise")),
        new PlayerRequestMessage(16, new ClearSkillbarSlotRequest(0)),
        new RequestResultMessage(3, RequestKind.Equip, RequestRefusal.None, FreezeReason.None, 0, -1, null, []),
        new RequestResultMessage(4, RequestKind.Split, RequestRefusal.ItemFrozen, FreezeReason.Trade, 12, -1, null, []),
        new RequestResultMessage(5, RequestKind.Enhance, RequestRefusal.None, FreezeReason.None, 13, -1, new EnhanceOutcome(false, 6, 5, 4), []),
        new RequestResultMessage(6, RequestKind.OpenChest, RequestRefusal.None, FreezeReason.None, 14, -1, null, [Item(20), Item(21) with { Count = 7, Level = 0 }]),
        new RequestResultMessage(7, RequestKind.Equip, RequestRefusal.Unusable, FreezeReason.None, 15, -1, null, []),
        new RequestResultMessage(8, RequestKind.OpenChest, RequestRefusal.ChestCap, FreezeReason.None, 16, -1, null, []),
        new ItemStateMessage(0, [], [], [], 0),
        new ItemStateMessage(9, [new SlotItem(0, Item(1)), new SlotItem(4, Item(2))], [new WornItem("head", Item(3))], [new SlotItem(2, Item(4))], 3),
        new ItemStateMessage(10, [new SlotItem(1, Item(5), Unusable: true), new SlotItem(2, Item(6))],
            [new WornItem("head", Item(7), Unusable: true), new WornItem("hands", Item(8))], [new SlotItem(0, Item(9), Unusable: true)], 0),
        new ItemStateMessage(11, [new SlotItem(0, Item(10))], [], [], 2, KeptAside: 5),
        new SkillStateMessage(0, 1, 0, 0, null, [], new string?[9]),
        new SkillStateMessage(5, 12, 340, 7, SkillSection.BranchA,
            [new LearnedSkillView("warrior.lunge", 3, ["pull"]), new LearnedSkillView("warrior.rise", 1, [])],
            ["warrior.rise", null, null, "warrior.lunge", null, null, null, null, null]),
        new SkillStateMessage(6, 11, 0, 3, null, [new LearnedSkillView("warrior.rise", 2, [])], new string?[9],
            [new HeldPoints("warrior.lunge", 4), new HeldPoints("warrior.wall", 1)], 7),
    ];

    public static IMessage[] Largest =>
    [
        new PlayerRequestMessage(uint.MaxValue, new PickModifierRequest(Id('s'), Id('m'))),
        new RequestResultMessage(uint.MaxValue, RequestKind.OpenChest, RequestRefusal.Unmapped, FreezeReason.DungeonStart, long.MaxValue, int.MaxValue,
            new EnhanceOutcome(true, EnhancementTuning.MaxMaxLevel, EnhancementTuning.MaxMaxLevel, int.MaxValue),
            [.. Enumerable.Range(0, RequestResultMessage.MaxOpenedItems).Select(i => Full(i))]),
        new ItemStateMessage(long.MaxValue,
            [.. Enumerable.Range(0, ItemTuning.MaxInventorySlots).Select(i => new SlotItem(i, Full(i)))],
            [.. Enumerable.Range(0, ItemStateMessage.MaxEquipmentSlots).Select(i => new WornItem(Numbered(i, ItemWire.MaxEquipmentSlotIdBytes), Full(1000 + i)))],
            [.. Enumerable.Range(0, ItemTuning.MaxRuneBoardSlots).Select(i => new SlotItem(i, Full(2000 + i)))],
            ushort.MaxValue, ushort.MaxValue),
        new SkillStateMessage(long.MaxValue, 20, long.MaxValue, int.MaxValue, SkillSection.BranchB,
            [.. Enumerable.Range(0, SkillStateMessage.MaxLearned).Select(i => new LearnedSkillView(Numbered(i, ItemWire.MaxIdBytes), 255,
                [.. Enumerable.Range(0, SkillStateMessage.MaxModifiers).Select(m => Numbered(m, ItemWire.MaxIdBytes))]))],
            [.. Enumerable.Range(0, 9).Select(i => Numbered(i, ItemWire.MaxIdBytes))],
            [.. Enumerable.Range(0, SkillStateMessage.MaxHeld).Select(i => new HeldPoints(Numbered(i, ItemWire.MaxIdBytes), int.MaxValue))], int.MaxValue),
    ];
}
