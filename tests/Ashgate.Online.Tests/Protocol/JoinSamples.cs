using Ashgate.BackendClient;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Join messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class JoinSamples
{
    public static readonly Guid Character = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    public static readonly string Token = new('k', Ashgate.Online.Instances.Secrets.TextLength);

    public static IMessage[] Ordinary =>
    [
        new JoinTownMessage("Kq3v-session_token.43chars-long-xxxxxxxxxxx", Character),
        new JoinTownMessage("t", Guid.Parse("00000000-0000-0000-0000-000000000001")),
        new JoinResultMessage(JoinRefusal.None, 1, Character, "Ember"),
        new JoinResultMessage(JoinRefusal.None, long.MaxValue, Character, "Bram_12"),
        JoinResultMessage.Refused(JoinRefusal.NotYourCharacter),
        JoinResultMessage.Refused(JoinRefusal.Replaced),
        JoinResultMessage.Refused(JoinRefusal.CantBeSaved),
        JoinResultMessage.Refused(JoinRefusal.InDungeon),
        JoinResultMessage.Refused(JoinRefusal.BadToken),
        new DungeonHandoffMessage("", 24651, Token),
        new DungeonHandoffMessage("dungeons.example.org", 1, Token),
        new JoinDungeonMessage(Character, Token),
        new LeaveRunMessage(),
        new StartPoseMessage(new PresencePose(0, 0, 22, 0, PoseState.Idle, PoseFlags.None), StartLife.Living, null),
        new StartPoseMessage(new PresencePose(1, 0, 19.5f, 1.2f, PoseState.Idle, PoseFlags.Holstered), StartLife.Dead, 2),
        new StartPoseMessage(new PresencePose(2, 0, 18, 0, PoseState.Idle, PoseFlags.None), StartLife.Out, 0),
        new StartPoseMessage(new PresencePose(-3, 1, 4, -0.5f, PoseState.Airborne, PoseFlags.None), StartLife.Living, 0),
    ];

    public static IMessage[] Largest =>
    [
        new JoinTownMessage(new string('x', PlayerTokenClient.MaxTokenLength), Character),
        new JoinResultMessage(JoinRefusal.None, long.MaxValue, Character, new string('n', JoinResultMessage.MaxNameBytes)),
        new DungeonHandoffMessage(new string('h', DungeonHandoffMessage.MaxAddressBytes), 65535, Token),
        new JoinDungeonMessage(Character, Token),
        new LeaveRunMessage(),
        new StartPoseMessage(new PresencePose(-PresencePose.MaxCoordinate, PresencePose.MaxCoordinate, PresencePose.MaxCoordinate, PresencePose.MaxYaw,
            PoseState.Idle, PoseFlags.Holstered), StartLife.Dead, StartPoseMessage.MaxRevives),
    ];
}
