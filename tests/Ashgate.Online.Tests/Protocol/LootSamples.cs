using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Loot messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class LootSamples
{
    private static readonly ItemInstance Helm = new(7, "gear.helm", Rarity.Epic) { Level = 3 };

    private static ItemInstance Longest(long id) => new(id, new string('d', ItemWire.MaxIdBytes), Rarity.Mythic) { Level = EnhancementTuning.MaxMaxLevel, Count = int.MaxValue };

    public static IMessage[] Ordinary =>
    [
        new PickUpMessage(0, 0),
        new PickUpMessage(1200, 1194),
        new PickUpResultMessage(1200, PickupVerdict.Took, 3, 5),
        new PickUpResultMessage(0, PickupVerdict.NotLanded, 0, 0),
        new DropsLandedMessage(new ValueList<DropEntry>([new DropEntry(3, Helm, 1.5f, 0f, -2.25f, 900, 0), new DropEntry(4, Helm with { Id = 8 }, 0, 0.1f, 0, 901, 2)])),
        new DropsChangedMessage(new ValueList<DropChange>([new DropChange(3, 0, 2), new DropChange(4, 7, 1), new DropChange(5, 0, 0)])),
    ];

    public static IMessage[] Largest =>
    [
        new PickUpMessage(long.MaxValue, long.MaxValue),
        new PickUpResultMessage(long.MaxValue, PickupVerdict.Took, long.MaxValue, int.MaxValue),
        new DropsLandedMessage(new ValueList<DropEntry>(Enumerable.Range(1, DropsLandedMessage.MaxDrops)
            .Select(i => new DropEntry(i, Longest(i), -PresencePose.MaxCoordinate, 0, PresencePose.MaxCoordinate, long.MaxValue, long.MaxValue)))),
        new DropsChangedMessage(new ValueList<DropChange>(Enumerable.Range(1, DropsChangedMessage.MaxChanges)
            .Select(i => new DropChange(i, int.MaxValue, long.MaxValue)))),
    ];
}
