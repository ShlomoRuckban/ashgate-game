using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

/// <summary>A forced close never follows a peer's goodbye before the goodbye had its time.</summary>
public class ForcedClosesTests
{
    private const int Grace = 120;

    [Fact]
    public void A_forced_close_with_no_goodbye_goes_at_once()
    {
        var closes = new ForcedCloses(Grace);
        Assert.True(closes.CloseNow(2, 10));
        Assert.Equal(0, closes.HeldCount);
        Assert.Empty(closes.Due(10_000));
    }

    [Fact]
    public void A_forced_close_on_the_goodbyes_tick_is_held_until_the_grace_passed()
    {
        var closes = new ForcedCloses(Grace);
        closes.GoodbyeSent(2, 100);
        Assert.False(closes.CloseNow(2, 100));
        Assert.Equal(1, closes.HeldCount);
        Assert.Empty(closes.Due(100 + Grace - 1));
        Assert.Equal([2], closes.Due(100 + Grace));
        Assert.Equal(0, closes.HeldCount);
        Assert.Empty(closes.Due(100 + Grace + 1));
    }

    [Fact]
    public void The_grace_counts_from_the_goodbye_not_from_the_forced_close()
    {
        var closes = new ForcedCloses(Grace);
        closes.GoodbyeSent(2, 100);
        Assert.False(closes.CloseNow(2, 100 + Grace - 1));
        Assert.Equal([2], closes.Due(100 + Grace));
    }

    [Fact]
    public void A_forced_close_once_the_goodbye_had_its_time_goes_at_once()
    {
        // The leaving timeout's own force-close: the goodbye went out with the leave, the leaving timeout ago.
        var closes = new ForcedCloses(Grace);
        closes.GoodbyeSent(2, 100);
        Assert.True(closes.CloseNow(2, 100 + Grace));
        Assert.Equal(0, closes.HeldCount);
        Assert.Empty(closes.Due(100 + 2 * Grace));
    }

    [Fact]
    public void Only_the_peer_told_goodbye_is_held()
    {
        var closes = new ForcedCloses(Grace);
        closes.GoodbyeSent(2, 100);
        Assert.True(closes.CloseNow(3, 100));
        Assert.False(closes.CloseNow(2, 100));
        Assert.Equal([2], closes.Due(100 + Grace));
    }

    [Fact]
    public void Due_returns_every_ripe_peer_in_id_order_and_keeps_the_rest()
    {
        var closes = new ForcedCloses(Grace);
        closes.GoodbyeSent(5, 100);
        closes.GoodbyeSent(3, 100);
        closes.GoodbyeSent(4, 150);
        Assert.False(closes.CloseNow(5, 100));
        Assert.False(closes.CloseNow(3, 100));
        Assert.False(closes.CloseNow(4, 150));
        Assert.Equal([3, 5], closes.Due(100 + Grace));
        Assert.Equal(1, closes.HeldCount);
        Assert.Equal([4], closes.Due(150 + Grace));
    }

    [Fact]
    public void A_dropped_peer_is_forgotten_and_a_new_connection_with_its_id_closes_at_once()
    {
        var closes = new ForcedCloses(Grace);
        closes.GoodbyeSent(2, 100);
        Assert.False(closes.CloseNow(2, 100));
        closes.Forget(2);
        Assert.Equal(0, closes.HeldCount);
        Assert.Empty(closes.Due(100 + Grace));
        Assert.True(closes.CloseNow(2, 101));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_grace_under_one_tick_is_one_tick(int grace)
    {
        var closes = new ForcedCloses(grace);
        Assert.Equal(1, closes.GraceTicks);
        closes.GoodbyeSent(2, 100);
        Assert.False(closes.CloseNow(2, 100));
        Assert.True(closes.CloseNow(2, 101));
    }
}
