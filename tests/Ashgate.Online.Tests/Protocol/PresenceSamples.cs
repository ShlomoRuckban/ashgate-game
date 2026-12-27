using Ashgate.Combat.Input;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Town presence messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class PresenceSamples
{
    public static readonly PresencePose Walking = new(1.5f, 0f, -3.25f, 0.75f, PoseState.Moving, PoseFlags.None);

    public static readonly PresencePose Sprinting = new(-12f, 0f, 9f, -3.1f, PoseState.Moving, PoseFlags.Holstered);

    public static ReportedInput Input(long tick, params ReportedPress[] presses) =>
        new(tick, 0f, 1f, 0.5f, HeldButtons.Jump | HeldButtons.Dodge, RawInput.SkillBit(1) | RawInput.SkillBit(9), new ValueList<ReportedPress>(presses));

    public static IMessage[] Ordinary =>
    [
        new PoseReportMessage(1, Walking, Input(10)),
        new PoseReportMessage(uint.MaxValue, new PresencePose(0, 1.2f, 0, 0, PoseState.Airborne, PoseFlags.None),
            Input(11, new ReportedPress(CommandKind.Jump, Direction.None, 0), new ReportedPress(CommandKind.Skill, Direction.Forward, 9))),
        new PoseReportMessage(7, new PresencePose(3, 0, 3, 1, PoseState.Dodging, PoseFlags.Holstered),
            new ReportedInput(0, -0.6f, -0.8f, -1f, HeldButtons.None, 0, ValueList<ReportedPress>.Empty)),
        new TownSnapshotMessage(0, ValueList<SnapshotEntry>.Empty),
        new TownSnapshotMessage(360, new ValueList<SnapshotEntry>([new SnapshotEntry(2, Walking), new SnapshotEntry(9, Sprinting)])),
        new PlayerShownMessage(2, "Bram"),
        new PlayerHiddenMessage(long.MaxValue),
    ];

    public static IMessage[] Largest =>
    [
        new PoseReportMessage(uint.MaxValue, Sprinting, Input(long.MaxValue,
            [.. Enumerable.Range(0, ReportedInput.MaxPresses).Select(i => new ReportedPress(CommandKind.Skill, Direction.Back, 1 + i % 9))])),
        new TownSnapshotMessage(long.MaxValue, new ValueList<SnapshotEntry>(
            Enumerable.Range(1, TownSnapshotMessage.MaxPlayers).Select(i => new SnapshotEntry(i, Walking)))),
        new PlayerShownMessage(long.MaxValue, new string('n', ChatWire.MaxNameBytes)),
        new PlayerHiddenMessage(long.MaxValue),
    ];
}
