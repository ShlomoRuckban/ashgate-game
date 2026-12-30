using Ashgate.Online.Dungeon;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Dungeon;

/// <summary>Where a player that joined a dungeon starts: the entry for a first join, the held pose for a return unless it has no floor below it.</summary>
public class DungeonReturnTests
{
    private static readonly PresencePose Entry = new(0, 0, 22, 0, PoseState.Idle, PoseFlags.None);
    private static readonly PresencePose Held = new(1, 0, 19.5f, 1.2f, PoseState.Moving, PoseFlags.Holstered);

    [Fact]
    public void A_first_join_starts_at_the_entry_and_never_asks_for_floor()
    {
        var asked = 0;
        var start = DungeonReturn.Choose(resumed: false, Held, Entry, _ =>
        {
            asked++;
            return true;
        });
        Assert.Equal(new DungeonStart(Entry, StartReason.FirstJoin), start);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void A_return_starts_at_the_held_pose_when_it_has_floor_below_it()
    {
        PresencePose? probed = null;
        var start = DungeonReturn.Choose(resumed: true, Held, Entry, p =>
        {
            probed = p;
            return true;
        });
        Assert.Equal(new DungeonStart(Held, StartReason.Held), start);
        Assert.Equal(Held, probed);
    }

    [Fact]
    public void A_return_whose_held_pose_has_no_floor_below_it_starts_at_the_entry()
    {
        Assert.Equal(new DungeonStart(Entry, StartReason.NoFloor), DungeonReturn.Choose(resumed: true, Held, Entry, _ => false));
    }

    [Fact]
    public void A_return_with_no_held_pose_starts_at_the_entry()
    {
        Assert.Equal(new DungeonStart(Entry, StartReason.NoHeldPose), DungeonReturn.Choose(resumed: true, null, Entry, _ => true));
    }

    [Fact]
    public void The_message_carries_the_start_and_the_life_held()
    {
        var start = new DungeonStart(Held, StartReason.Held);
        Assert.Equal(new StartPoseMessage(Held, true, 2), DungeonReturn.Message(start, new DungeonLife(true, 2)));
        Assert.Equal(new StartPoseMessage(Held, false, null), DungeonReturn.Message(start, DungeonLife.Living));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(StartPoseMessage.MaxRevives, true)]
    [InlineData(-1, false)]
    [InlineData(StartPoseMessage.MaxRevives + 1, false)]
    public void A_life_fits_a_start_pose_only_with_a_count_it_can_carry(int? revives, bool fits) =>
        Assert.Equal(fits, new DungeonLife(true, revives).IsInRange);
}
