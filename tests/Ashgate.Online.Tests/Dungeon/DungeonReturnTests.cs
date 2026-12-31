using Ashgate.Online.Dungeon;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Dungeon;

/// <summary>Where a player that joined a dungeon starts: the entry for a first join, the held pose for a return unless a living player's has no floor below it.</summary>
public class DungeonReturnTests
{
    private static readonly PresencePose Entry = new(0, 0, 22, 0, PoseState.Idle, PoseFlags.None);
    private static readonly PresencePose Held = new(1, 0, 19.5f, 1.2f, PoseState.Moving, PoseFlags.Holstered);

    [Fact]
    public void A_first_join_starts_at_the_entry_and_never_asks_for_floor()
    {
        var asked = 0;
        var start = DungeonReturn.Choose(resumed: false, Held, Entry, DungeonLife.Living, _ =>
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
        var start = DungeonReturn.Choose(resumed: true, Held, Entry, DungeonLife.Living, p =>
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
        Assert.Equal(new DungeonStart(Entry, StartReason.NoFloor), DungeonReturn.Choose(resumed: true, Held, Entry, DungeonLife.Living, _ => false));
    }

    [Theory]
    [InlineData(StartLife.Dead, 2)]
    [InlineData(StartLife.Dead, 0)]
    [InlineData(StartLife.Out, 0)]
    public void A_dead_or_out_return_stays_at_its_bodys_held_pose_and_never_asks_for_floor(StartLife state, int revives)
    {
        var asked = 0;
        var start = DungeonReturn.Choose(resumed: true, Held, Entry, new DungeonLife(state, revives), _ =>
        {
            asked++;
            return false;
        });
        Assert.Equal(new DungeonStart(Held, StartReason.Held), start);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void A_dead_return_with_no_held_pose_starts_at_the_entry()
    {
        Assert.Equal(new DungeonStart(Entry, StartReason.NoHeldPose), DungeonReturn.Choose(resumed: true, null, Entry, new DungeonLife(StartLife.Dead, 1), _ => true));
    }

    [Fact]
    public void A_return_with_no_held_pose_starts_at_the_entry()
    {
        Assert.Equal(new DungeonStart(Entry, StartReason.NoHeldPose), DungeonReturn.Choose(resumed: true, null, Entry, DungeonLife.Living, _ => true));
    }

    [Fact]
    public void The_message_carries_the_start_and_the_life_held()
    {
        var start = new DungeonStart(Held, StartReason.Held);
        Assert.Equal(new StartPoseMessage(Held, StartLife.Dead, 2), DungeonReturn.Message(start, new DungeonLife(StartLife.Dead, 2)));
        Assert.Equal(new StartPoseMessage(Held, StartLife.Out, 0), DungeonReturn.Message(start, new DungeonLife(StartLife.Out, 0)));
        Assert.Equal(new StartPoseMessage(Held, StartLife.Living, null), DungeonReturn.Message(start, DungeonLife.Living));
    }

    [Theory]
    [InlineData(StartLife.Dead, null, true)]
    [InlineData(StartLife.Dead, 0, true)]
    [InlineData(StartLife.Dead, StartPoseMessage.MaxRevives, true)]
    [InlineData(StartLife.Dead, -1, false)]
    [InlineData(StartLife.Dead, StartPoseMessage.MaxRevives + 1, false)]
    [InlineData(StartLife.Living, StartPoseMessage.MaxRevives, true)]
    [InlineData(StartLife.Out, null, true)]
    [InlineData(StartLife.Out, 0, true)]
    [InlineData(StartLife.Out, 1, false)]
    [InlineData((StartLife)3, null, false)]
    public void A_life_fits_a_start_pose_only_with_a_count_it_can_carry(StartLife state, int? revives, bool fits) =>
        Assert.Equal(fits, new DungeonLife(state, revives).IsInRange);
}
