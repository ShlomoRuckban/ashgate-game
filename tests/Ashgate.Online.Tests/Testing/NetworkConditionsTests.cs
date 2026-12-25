using Ashgate.Online.Protocol;
using Ashgate.Online.Testing;

namespace Ashgate.Online.Tests.Testing;

public class NetworkConditionsTests
{
    private const long Ms = 1000;

    [Fact]
    public void Every_packet_waits_the_one_way_delay_exactly()
    {
        var link = new ConditionedLink<int>(new NetworkConditions(50, 0, 0, 1), 0);
        Assert.True(link.Submit(1, PacketDelivery.Reliable, 0, 0));
        Assert.True(link.Submit(2, PacketDelivery.Unreliable, 0, 10 * Ms));
        var got = new List<int>();
        link.TakeDue(50 * Ms - 1, got);
        Assert.Empty(got);
        link.TakeDue(50 * Ms, got);
        Assert.Equal([1], got);
        link.TakeDue(60 * Ms - 1, got);
        Assert.Equal([1], got);
        link.TakeDue(60 * Ms, got);
        Assert.Equal([1, 2], got);
        Assert.Equal(0, link.Held);
    }

    [Fact]
    public void No_conditions_pass_packets_at_once()
    {
        var link = new ConditionedLink<int>(NetworkConditions.None, 0);
        Assert.True(NetworkConditions.None.IsNone);
        for (var i = 0; i < 100; i++) Assert.True(link.Submit(i, PacketDelivery.Unreliable, 0, 5));
        var got = new List<int>();
        link.TakeDue(5, got);
        Assert.Equal(Enumerable.Range(0, 100), got);
        Assert.Equal(0, link.Dropped);
    }

    [Fact]
    public void The_drop_takes_only_unreliable_packets_at_about_its_rate()
    {
        var link = new ConditionedLink<int>(new NetworkConditions(0, 0, 0.1, 7), 0);
        var kept = 0;
        for (var i = 0; i < 10_000; i++)
        {
            Assert.True(link.Submit(i, PacketDelivery.Reliable, 0, i));
            if (link.Submit(i, PacketDelivery.Unreliable, 1, i)) kept++;
        }
        Assert.Equal(20_000, link.Submitted);
        Assert.Equal(10_000, link.SubmittedUnreliable);
        Assert.Equal(10_000 - kept, link.Dropped);
        // 10% of 10,000 is 1000; the binomial spread (sigma 30) stays well inside 100.
        Assert.InRange(link.Dropped, 900, 1100);
    }

    [Fact]
    public void A_drop_rate_of_one_still_keeps_every_reliable_packet()
    {
        var link = new ConditionedLink<int>(new NetworkConditions(0, 0, 1, 3), 0);
        for (var i = 0; i < 100; i++)
        {
            Assert.True(link.Submit(i, PacketDelivery.Reliable, 0, 0));
            Assert.False(link.Submit(i, PacketDelivery.Unreliable, 0, 0));
            Assert.False(link.Submit(i, PacketDelivery.UnreliableOrdered, 0, 0));
        }
        var got = new List<int>();
        link.TakeDue(0, got);
        Assert.Equal(Enumerable.Range(0, 100), got);
        Assert.Equal(200, link.Dropped);
    }

    [Fact]
    public void The_drop_choices_repeat_for_a_seed_whatever_reliable_traffic_comes_between()
    {
        static List<int> DroppedIndexes(ulong seed, int reliableBetween)
        {
            var link = new ConditionedLink<int>(new NetworkConditions(0, 5, 0.1, seed), 0);
            var dropped = new List<int>();
            for (var i = 0; i < 1000; i++)
            {
                for (var r = 0; r < reliableBetween; r++) link.Submit(-1, PacketDelivery.Reliable, 0, i);
                if (!link.Submit(i, PacketDelivery.Unreliable, 0, i)) dropped.Add(i);
            }
            return dropped;
        }

        Assert.Equal(DroppedIndexes(11, 0), DroppedIndexes(11, 3));
        Assert.NotEqual(DroppedIndexes(11, 0), DroppedIndexes(12, 0));
    }

    [Fact]
    public void Jitter_stays_within_its_bound_and_never_reorders_a_channels_ordered_packets()
    {
        var link = new ConditionedLink<int>(new NetworkConditions(20, 15, 0, 5), 0);
        var got = new List<int>();
        var dueTimes = new List<long>();
        for (var i = 0; i < 2000; i++)
        {
            link.Submit(i, PacketDelivery.Reliable, 0, i * 100);
            for (var t = i * 100 - 100 + 1; t <= i * 100; t++)
            {
                var before = got.Count;
                link.TakeDue(t, got);
                for (var k = before; k < got.Count; k++) dueTimes.Add(t);
            }
        }
        for (var t = 200_000; t < 300_000; t++)
        {
            var before = got.Count;
            link.TakeDue(t, got);
            for (var k = before; k < got.Count; k++) dueTimes.Add(t);
        }
        Assert.Equal(Enumerable.Range(0, 2000), got);
        // Held at least delay - jitter (5 ms) after it went in; ordering may hold one longer than delay + jitter.
        for (var i = 0; i < got.Count; i++) Assert.True(dueTimes[i] - got[i] * 100 >= 5 * Ms, $"packet {i} left after {dueTimes[i] - got[i] * 100} us");
    }

    [Fact]
    public void Jitter_lets_unreliable_packets_overtake_and_spreads_them_over_its_whole_range()
    {
        var link = new ConditionedLink<int>(new NetworkConditions(20, 15, 0, 9), 0);
        for (var i = 0; i < 1000; i++) link.Submit(i, PacketDelivery.Unreliable, 0, i * 10);
        var got = new List<int>();
        var lowest = long.MaxValue;
        var highest = long.MinValue;
        for (long t = 0; t < 100_000; t++)
        {
            var before = got.Count;
            link.TakeDue(t, got);
            for (var k = before; k < got.Count; k++)
            {
                var held = t - got[k] * 10;
                lowest = Math.Min(lowest, held);
                highest = Math.Max(highest, held);
            }
        }
        Assert.Equal(1000, got.Count);
        Assert.NotEqual(Enumerable.Range(0, 1000), got);
        Assert.InRange(lowest, 5 * Ms, 6 * Ms);
        Assert.InRange(highest, 34 * Ms, 35 * Ms);
    }

    [Fact]
    public void Ordered_packets_keep_order_per_channel_only()
    {
        var link = new ConditionedLink<string>(new NetworkConditions(0, 0, 0, 1), 0);
        link.Submit("a0", PacketDelivery.Reliable, 0, 100);
        link.Submit("b0", PacketDelivery.Reliable, 1, 0);
        var got = new List<string>();
        link.TakeDue(0, got);
        Assert.Equal(["b0"], got);
        link.TakeDue(100, got);
        Assert.Equal(["b0", "a0"], got);
    }

    [Fact]
    public void TakeAll_empties_the_link_in_order()
    {
        var link = new ConditionedLink<int>(new NetworkConditions(100, 0, 0, 1), 0);
        for (var i = 0; i < 5; i++) link.Submit(i, PacketDelivery.Reliable, 0, i);
        var got = new List<int>();
        link.TakeAll(got);
        Assert.Equal([0, 1, 2, 3, 4], got);
        Assert.Equal(0, link.Held);
    }

    [Fact]
    public void The_arguments_round_trip()
    {
        var c = new NetworkConditions(50, 10, 0.1, ulong.MaxValue);
        Assert.Equal(c, NetworkConditions.Parse(c.ToArgs().ToList(), out var error));
        Assert.Null(error);
    }

    [Fact]
    public void Missing_settings_are_none()
    {
        Assert.Equal(NetworkConditions.None, NetworkConditions.Parse(["--bot", "walk_path"], out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("--net-delay", "-1")]
    [InlineData("--net-delay", "2001")]
    [InlineData("--net-delay", "fast")]
    [InlineData("--net-jitter", "2001")]
    [InlineData("--net-drop", "1.01")]
    [InlineData("--net-drop", "-0.1")]
    [InlineData("--net-drop", "NaN")]
    [InlineData("--net-seed", "-1")]
    [InlineData("--net-seed", "x")]
    public void A_bad_setting_is_refused_naming_it(string flag, string value)
    {
        Assert.Null(NetworkConditions.Parse([flag, value], out var error));
        Assert.Contains(flag, error);
        Assert.Contains($"'{value}'", error);
    }

    [Fact]
    public void A_setting_without_a_value_is_refused()
    {
        Assert.Null(NetworkConditions.Parse(["--net-delay", "--net-drop", "0.1"], out var error));
        Assert.Contains("--net-delay ''", error);
    }

    [Theory]
    [InlineData("--net-delay", "2000")]
    [InlineData("--net-jitter", "2000")]
    [InlineData("--net-jitter", "0")]
    [InlineData("--net-drop", "1")]
    [InlineData("--net-drop", "0")]
    public void The_edges_are_accepted(string flag, string value)
    {
        Assert.NotNull(NetworkConditions.Parse([flag, value], out var error));
        Assert.Null(error);
    }

    [Fact]
    public void A_round_trip_at_the_caps_stays_under_the_answer_timeout() =>
        Assert.True(2 * (NetworkConditions.MaxDelayMs + NetworkConditions.MaxJitterMs) < Ashgate.Online.Hosting.ClientConfig.DefaultAnswerTimeoutMs);

    [Fact]
    public void A_hello_at_the_caps_reaches_the_server_inside_its_handshake_timeout() =>
        Assert.True(NetworkConditions.MaxDelayMs + NetworkConditions.MaxJitterMs
            < Ashgate.Online.Sessions.OnlineLimits.DefaultHandshakeTimeoutTicks * 1000 / Ashgate.Online.Sessions.OnlineLimits.TicksPerSecond);
}
