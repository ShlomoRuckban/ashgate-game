using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Dungeon skill messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class SkillSamples
{
    private static readonly string LongId = new('s', ItemWire.MaxIdBytes);

    public static IMessage[] Ordinary =>
    [
        new SkillRefusedMessage(1200, "warrior.shield_charge", SkillRefusalReason.Cooldown),
        new SkillRefusedMessage(0, "x", SkillRefusalReason.ForcedState),
        new SkillResourcesMessage(5000, 80, 120, true, 2500, 10_000, "warrior.ultimate_a", 300,
            new ValueList<CooldownEntry>([new CooldownEntry("warrior.lunge", 40, 300), new CooldownEntry("warrior.stomp", 1, 1)])),
        new SkillResourcesMessage(0, 0, 0, false, 0, 1, "", 0, ValueList<CooldownEntry>.Empty),
    ];

    public static IMessage[] Largest =>
    [
        new SkillRefusedMessage(long.MaxValue, LongId, SkillRefusalReason.ShortMp),
        new SkillResourcesMessage(long.MaxValue, int.MaxValue, int.MaxValue, true, int.MaxValue, int.MaxValue, LongId, UltimateBuff.MaxDurationTicks,
            new ValueList<CooldownEntry>(Enumerable.Range(0, SkillResourcesMessage.MaxCooldowns)
                .Select(i => new CooldownEntry(i.ToString("D2") + new string('c', ItemWire.MaxIdBytes - 2), int.MaxValue, int.MaxValue)))),
    ];
}
