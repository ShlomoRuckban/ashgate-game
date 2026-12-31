using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class SkillMessageTests
{
    private static SkillResourcesMessage Resources(int mp = 10, int maxMp = 100, bool unlocked = true, int wrath = 5, int wrathMax = 100,
        string buff = "", int buffTicks = 0, params CooldownEntry[] cooldowns) =>
        new(10, mp, maxMp, unlocked, wrath, wrathMax, buff, buffTicks, new ValueList<CooldownEntry>(cooldowns));

    public static TheoryData<IMessage> OutOfRange() =>
    [
        new SkillRefusedMessage(-1, "a", SkillRefusalReason.Cooldown),
        new SkillRefusedMessage(1, "", SkillRefusalReason.Cooldown),
        new SkillRefusedMessage(1, "a", (SkillRefusalReason)0),
        new SkillRefusedMessage(1, "a", (SkillRefusalReason)6),
        Resources() with { ServerTick = -1 },
        Resources(mp: -1),
        Resources(mp: 101),
        Resources(maxMp: -1, mp: 0),
        Resources(wrath: -1),
        Resources(wrath: 101),
        Resources(wrathMax: 0, wrath: 0),
        Resources(unlocked: false, wrath: 1),
        Resources(buff: "ult", buffTicks: 0),
        Resources(buff: "", buffTicks: 5),
        Resources(buff: "ult", buffTicks: UltimateBuff.MaxDurationTicks + 1),
        Resources(cooldowns: [new CooldownEntry("a", 0, 10)]),
        Resources(cooldowns: [new CooldownEntry("a", 11, 10)]),
        Resources(cooldowns: [new CooldownEntry("", 1, 10)]),
        Resources(cooldowns: [new CooldownEntry("a", 1, 10), new CooldownEntry("a", 2, 10)]),
        Resources(cooldowns: [.. Enumerable.Range(0, SkillResourcesMessage.MaxCooldowns + 1).Select(i => new CooldownEntry($"s{i}", 1, 1))]),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_skill_message_out_of_range_is_refused(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.NotNull(refusal);
    }

    [Fact]
    public void A_decoded_resources_message_with_mp_over_its_max_is_out_of_range()
    {
        Assert.True(MessageCodec.TryEncode(Resources(mp: 100, maxMp: 100), out var packet, out _));
        // Max MP sits after the kind byte, the server tick and MP.
        packet[1 + 8 + 4] = 99;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_decoded_resources_message_with_a_wrath_flag_other_than_0_or_1_is_out_of_range()
    {
        Assert.True(MessageCodec.TryEncode(Resources(), out var packet, out _));
        packet[1 + 8 + 4 + 4] = 2;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_new_kinds_take_ids_from_the_reserved_range_and_travel_reliably_to_the_client()
    {
        foreach (var kind in new[] { MessageKind.SkillRefused, MessageKind.SkillResources })
        {
            Assert.InRange((byte)kind, 150, 159);
            var type = MessageCatalog.Protocol.Find((byte)kind)!;
            Assert.Equal(PacketDelivery.Reliable, type.Delivery);
            Assert.Equal(0, type.Channel);
            Assert.Equal(MessageDirection.ServerToClient, type.Direction);
        }
    }
}
