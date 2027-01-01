using Ashgate.Combat.Input;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Dungeon motion messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class MotionSamples
{
    public static readonly PresencePose Dodging = new(4f, 0f, -2f, 1.5f, PoseState.Dodging, PoseFlags.None);

    public static ReportedInput Frame(long tick, params ReportedPress[] presses) =>
        new(tick, 0.6f, 0.8f, -0.25f, HeldButtons.Guard, 0, new ValueList<ReportedPress>(presses));

    public static IMessage[] Ordinary =>
    [
        new PlayerReportMessage(1, 100, 92, 0, PresenceSamples.Walking, MotorKind.Walk, MotionFlags.None,
            new ValueList<ReportedInput>([Frame(97), Frame(98), Frame(99), Frame(100)]), ValueList<ReportedStart>.Empty),
        new PlayerReportMessage(uint.MaxValue, 5000, 4990, 3, Dodging, MotorKind.Dodge, MotionFlags.Guarding,
            new ValueList<ReportedInput>([Frame(4996, new ReportedPress(CommandKind.Dodge, Direction.Left, 0)), Frame(5000)]),
            new ValueList<ReportedStart>([new ReportedStart(4996, StartKind.Dodge, ""), new ReportedStart(4999, StartKind.Skill, "ShieldCharge")]), 4998),
        new PlayerReportMessage(2, 0, 0, 0, PresenceSamples.Sprinting, MotorKind.Other, MotionFlags.None,
            new ValueList<ReportedInput>([Frame(0)]), new ValueList<ReportedStart>([new ReportedStart(0, StartKind.Attack, "warrior.l1")])),
        new ForcedStateMessage(1, 600, 583, PresenceSamples.Walking),
        new ForcedStateMessage(uint.MaxValue, 0, 0, Dodging),
    ];

    public static IMessage[] Largest =>
    [
        new PlayerReportMessage(uint.MaxValue, long.MaxValue, long.MaxValue, uint.MaxValue, PresenceSamples.Sprinting, MotorKind.ChargeRun, MotionFlags.Guarding,
            new ValueList<ReportedInput>(Enumerable.Range(0, PlayerReportMessage.MaxFrames).Select(i => PresenceSamples.Input(long.MaxValue - PlayerReportMessage.MaxFrames + 1 + i,
                [.. Enumerable.Range(0, ReportedInput.MaxPresses).Select(j => new ReportedPress(CommandKind.Skill, Direction.Back, 1 + j % 9))]))),
            new ValueList<ReportedStart>(Enumerable.Range(0, PlayerReportMessage.MaxStarts).Select(i =>
                new ReportedStart(long.MaxValue - PlayerReportMessage.MaxStarts + i, StartKind.Attack, new string('a', ItemWire.MaxIdBytes)))), long.MaxValue),
        new ForcedStateMessage(uint.MaxValue, long.MaxValue, long.MaxValue, PresenceSamples.Sprinting, PlayerHitSamples.Longest),
    ];
}
