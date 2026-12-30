using Ashgate.Online.Motion;

namespace Ashgate.Online.Tests.Motion;

public class TickClockTests
{
    private const double TickMs = 1000.0 / 60;

    private static readonly MotionTuning Tuning = new();

    [Theory]
    [InlineData(1L)]
    [InlineData(2L)]
    [InlineData(3L)]
    public void The_estimate_stays_within_the_own_tick_tolerance_under_50_ms_one_way_delay_with_10_ms_jitter(long seed)
    {
        var worst = Simulate(seed, oneWayMs: 50, jitterMs: 10, stallAtTick: null, out var firstPongTick);
        Assert.True(firstPongTick is > 0 and < 30, $"first pong on local tick {firstPongTick}");
        Assert.True(worst <= Tuning.OwnTickToleranceTicks, $"worst error {worst} ticks");
    }

    [Fact]
    public void After_a_30_tick_stall_the_estimate_snaps_back_with_the_next_pong()
    {
        var worst = Simulate(7, oneWayMs: 50, jitterMs: 10, stallAtTick: 600, out _, recoverTicks: 30);
        Assert.True(worst <= Tuning.OwnTickToleranceTicks, $"worst error {worst} ticks outside the recovery");
    }

    /// <summary>
    /// Runs a client against a server whose clock is ahead by a random offset; the client pings every 10 local ticks and the
    /// server answers with its tick. Returns the worst |estimate - server tick| from the first pong on, skipping
    /// <paramref name="recoverTicks"/> after a stall (the client's ticks stop for 30 while real time goes on).
    /// </summary>
    private static long Simulate(long seed, int oneWayMs, int jitterMs, int? stallAtTick, out long firstPongTick, int recoverTicks = 0)
    {
        var rng = new Random((int)seed);
        var serverOffsetMs = 1000 + rng.NextDouble() * 100_000;
        long ServerTick(double ms) => (long)Math.Floor((ms + serverOffsetMs) / TickMs);
        double Delay() => oneWayMs + (rng.NextDouble() * 2 - 1) * jitterMs;

        var estimate = new ServerTickEstimate(Tuning);
        var pending = new List<(double ArriveMs, long SentLocal, long Reply)>();
        var welcomeArrives = Delay();
        var welcomeTick = ServerTick(0);
        var welcomed = false;
        firstPongTick = -1;
        long worst = 0;
        var stalledMs = 0.0;
        long? recoverUntil = null;
        for (long local = 0; local < 3600; local++)
        {
            if (stallAtTick == local)
            {
                stalledMs = 30 * TickMs;
                recoverUntil = local + recoverTicks;
            }
            var now = local * TickMs + stalledMs + 1;
            if (!welcomed && now >= welcomeArrives)
            {
                estimate.Welcome(welcomeTick, local);
                welcomed = true;
            }
            foreach (var pong in pending.Where(p => p.ArriveMs <= now).ToList())
            {
                estimate.Pong(pong.SentLocal, pong.Reply, local);
                pending.Remove(pong);
                if (firstPongTick < 0) firstPongTick = local;
            }
            if (local % 10 == 0)
            {
                var atServer = now + Delay();
                pending.Add((atServer + Delay(), local, ServerTick(atServer)));
            }
            if (firstPongTick < 0 || local < recoverUntil) continue;
            worst = Math.Max(worst, Math.Abs(estimate.OwnTick(local) - ServerTick(now)));
        }
        return worst;
    }

    [Fact]
    public void The_first_pong_replaces_the_welcome_sample_and_a_far_sample_snaps()
    {
        var estimate = new ServerTickEstimate(Tuning);
        Assert.False(estimate.Ready);
        estimate.Welcome(1000, 10);
        Assert.Equal(1000, estimate.OwnTick(10));
        // Round trip 6, the server answered on 1007: the welcome was 3 ticks late, so the estimate moves to 1010 on local 16.
        estimate.Pong(10, 1007, 16);
        Assert.Equal(1010, estimate.OwnTick(16));
        Assert.Equal(0, estimate.Snaps);
        estimate.Pong(16, 1013, 22);
        Assert.Equal(1016, estimate.OwnTick(22));
        // A sample 30 ticks off (the client stalled) is taken whole, not eased in.
        estimate.Pong(22, 1049, 28);
        Assert.Equal(1052, estimate.OwnTick(28));
        Assert.Equal(1, estimate.Snaps);
        // A small one eases in by the smoothing share.
        estimate.Pong(28, 1059, 34);
        Assert.Equal(1058, estimate.OwnTick(34));
    }

    [Theory]
    [InlineData(100L, 100L, false)]
    [InlineData(83L, 83L, false)]
    [InlineData(82L, 83L, true)]
    [InlineData(0L, 83L, true)]
    [InlineData(101L, 100L, true)]
    [InlineData(long.MaxValue, 100L, true)]
    public void A_tick_older_than_the_cap_is_clamped_to_the_cap_and_one_ahead_to_the_server_tick(long tick, long expected, bool clamped)
    {
        var result = TickClamp.Clamp(tick, 100, Tuning.ViewLagCapTicks);
        Assert.Equal(new ClampedTick(expected, clamped), result);
    }
}
