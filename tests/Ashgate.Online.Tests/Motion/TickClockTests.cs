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
    /// server answers with its tick. Returns the worst |own tick - server tick| from the first pong on (the own tick stepped
    /// once per local tick, as the client stamps it), skipping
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
            var own = estimate.Step(local, timedAction: false);
            if (firstPongTick < 0 || local < recoverUntil) continue;
            worst = Math.Max(worst, Math.Abs(own - ServerTick(now)));
        }
        return worst;
    }

    [Fact]
    public void The_first_pong_replaces_the_welcome_sample_and_a_far_sample_snaps()
    {
        var estimate = new ServerTickEstimate(Tuning);
        Assert.False(estimate.Ready);
        estimate.Welcome(1000, 10);
        Assert.Equal(1000, estimate.TargetTick(10));
        // Round trip 6, the server answered on 1007: the welcome was 3 ticks late, so the estimate moves to 1010 on local 16.
        estimate.Pong(10, 1007, 16);
        Assert.Equal(1010, estimate.TargetTick(16));
        Assert.Equal(0, estimate.Snaps);
        estimate.Pong(16, 1013, 22);
        Assert.Equal(1016, estimate.TargetTick(22));
        // A sample 30 ticks off (the client stalled) is taken whole, not eased in.
        estimate.Pong(22, 1049, 28);
        Assert.Equal(1052, estimate.TargetTick(28));
        Assert.Equal(1, estimate.Snaps);
        // A small one eases in by the smoothing share.
        estimate.Pong(28, 1059, 34);
        Assert.Equal(1058, estimate.TargetTick(34));
    }

    [Fact]
    public void The_own_tick_moves_one_per_local_tick_and_slews_toward_the_estimate_never_back()
    {
        var estimate = new ServerTickEstimate(Tuning);
        estimate.Welcome(1000, 0);
        Assert.Equal(1000, estimate.Step(0, false));
        // The estimate moves 2 ticks back (the welcome came early): the own tick holds once per slew interval, never goes back.
        estimate.Pong(0, 1002, 8);
        Assert.Equal(1006, estimate.TargetTick(8));
        var ticks = new List<long>();
        for (long local = 1; local <= 20; local++) ticks.Add(estimate.Step(local, false));
        Assert.All(ticks.Zip(ticks.Skip(1)), pair => Assert.InRange(pair.Second - pair.First, 0, 1));
        Assert.Equal(2, ticks.Zip(ticks.Skip(1)).Count(pair => pair.Second == pair.First));
        Assert.Equal(estimate.TargetTick(20), estimate.OwnTick);
        Assert.Equal(0, estimate.Jumps);
    }

    [Fact]
    public void Behind_the_estimate_by_more_than_the_tolerance_it_jumps_but_never_during_a_dodge_or_an_attack()
    {
        var estimate = new ServerTickEstimate(Tuning);
        estimate.Welcome(1000, 0);
        estimate.Step(0, false);
        // The first pong says the welcome was 5 ticks late.
        estimate.Pong(0, 1010, 10);
        Assert.Equal(1015, estimate.TargetTick(10));
        Assert.Equal(1010, estimate.Step(10, timedAction: true));
        // During the dodge neither a jump nor a slew: exactly 1 a local tick.
        for (long local = 11; local <= 20; local++) Assert.Equal(1000 + local, estimate.Step(local, timedAction: true));
        Assert.Equal(1026, estimate.Step(21, timedAction: false));
        Assert.Equal(1, estimate.Jumps);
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
