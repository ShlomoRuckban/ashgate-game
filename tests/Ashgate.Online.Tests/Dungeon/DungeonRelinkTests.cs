using Ashgate.Online.Dungeon;
using Ashgate.Online.Instances;

namespace Ashgate.Online.Tests.Dungeon;

/// <summary>A dungeon's relink window after its link dropped: attempts while no link is open, every retry wait, until the window ends.</summary>
public class DungeonRelinkTests
{
    private static DungeonRelink Relink() => new(new InstanceLimits { RelinkTicks = 100, RelinkRetryTicks = 30 });

    [Fact]
    public void Nothing_is_due_before_the_link_drops()
    {
        var r = Relink();
        Assert.False(r.Active);
        Assert.False(r.AttemptDue(0, linkOpen: false));
        Assert.False(r.Expired(1_000_000));
    }

    [Fact]
    public void After_a_drop_an_attempt_is_due_at_once_then_every_retry_wait_while_no_link_is_open()
    {
        var r = Relink();
        r.Lost(10);
        Assert.True(r.Active);
        Assert.Equal(10, r.Since);
        Assert.True(r.AttemptDue(10, linkOpen: false));
        r.Attempted(10);
        Assert.False(r.AttemptDue(39, linkOpen: false));
        Assert.True(r.AttemptDue(40, linkOpen: false));
        // An open link waits for the town's answer instead of opening another.
        Assert.False(r.AttemptDue(40, linkOpen: true));
        // A second drop inside the window keeps the window's start.
        r.Lost(50);
        Assert.Equal(10, r.Since);
    }

    [Fact]
    public void The_window_ends_after_its_ticks_with_no_more_attempts_and_a_relink_ends_it_too()
    {
        var r = Relink();
        r.Lost(10);
        Assert.False(r.Expired(109));
        Assert.True(r.Expired(110));
        Assert.False(r.AttemptDue(110, linkOpen: false));

        r.End();
        Assert.False(r.Active);
        Assert.False(r.Expired(1_000));
        r.Lost(500);
        Assert.Equal(500, r.Since);
        Assert.True(r.AttemptDue(500, linkOpen: false));
    }
}
