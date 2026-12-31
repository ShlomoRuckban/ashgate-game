using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

/// <summary>The client's own clock (<see cref="ServerTickEstimate"/>) stamping the reports <see cref="DungeonMotion"/> judges.</summary>
public class ClockMotionTests
{
    private const double TickMs = 1000.0 / 60;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void An_honest_walk_on_the_client_s_own_clock_gets_no_forced_state_through_lag_jitter_and_a_server_hitch(int seed)
    {
        var tuning = new MotionTuning();
        var log = new List<string>();
        var motion = new DungeonMotion(tuning, new DodgeTuning(), _ => null, log.Add);
        var rng = new Random(seed);
        double Delay() => 50 + (rng.NextDouble() * 2 - 1) * 10;

        const long serverStart = 5000;
        const int hitchAt = 1800, hitchTicks = 10, run = 3600;
        var estimate = new ServerTickEstimate(tuning);
        var reports = new List<(double At, PlayerReportMessage Report)>();
        var pings = new List<(double At, long SentLocal)>();
        var pongs = new List<(double At, long SentLocal, long Reply)>();
        var frames = new List<ReportedInput>();
        var welcomeAt = Delay();
        var lastReportAt = 0.0;
        uint sequence = 0;
        float x = 0;
        var forced = 0;
        var taken = 0;
        motion.Join(1, MotionBot.Pose(0), serverStart);

        for (var k = 0; k < run; k++)
        {
            // The client ticks a third of a tick after the server, on its own local tick k.
            var serverNow = k * TickMs;
            var clientNow = serverNow + TickMs / 3;
            var serverTick = serverStart + k;

            // The server, unless in its hitch: every report and ping that arrived, in order, judged on this tick.
            if (k < hitchAt || k >= hitchAt + hitchTicks)
            {
                foreach (var (at, report) in reports.Where(r => r.At <= serverNow).ToList())
                {
                    var result = motion.Report(1, report, serverTick);
                    if (result.Outcome == MotionOutcome.Forced) forced++;
                    if (result.Outcome == MotionOutcome.Taken) taken++;
                    reports.Remove((at, report));
                }
                foreach (var ping in pings.Where(p => p.At <= serverNow).ToList())
                {
                    pongs.Add((serverNow + Delay(), ping.SentLocal, serverTick));
                    pings.Remove(ping);
                }
                motion.Step(serverTick);
            }

            // The client: the welcome, its pongs, then one report a tick stamped with its own tick, walking at the run speed.
            if (!estimate.Ready && clientNow >= welcomeAt) estimate.Welcome(serverStart, k);
            foreach (var pong in pongs.Where(p => p.At <= clientNow).ToList())
            {
                estimate.Pong(pong.SentLocal, pong.Reply, k);
                pongs.Remove(pong);
            }
            if (!estimate.Ready) continue;
            var own = estimate.Step(k, timedAction: false);
            x += tuning.WalkSpeedCap / 60f;
            if (frames.Count == 0 || frames[^1].Tick < own) frames.Add(MotionBot.Frame(own));
            if (frames.Count > tuning.RedundantInputFrames) frames.RemoveAt(0);
            var sent = new PlayerReportMessage(++sequence, own, Math.Max(own - 6, 0), 0, MotionBot.Pose(x), MotorKind.Walk,
                MotionFlags.None, new ValueList<ReportedInput>(frames), ValueList<ReportedStart>.Empty);
            // The reports channel is ordered: a report never overtakes the one before.
            lastReportAt = Math.Max(clientNow + Delay(), lastReportAt);
            reports.Add((lastReportAt, sent));
            if (k % 10 == 0) pings.Add((clientNow + Delay(), k));
        }

        Assert.True(taken > run - 120, $"only {taken} reports taken");
        Assert.Equal(0, forced);
        Assert.Equal(0, motion.BreaksOf(1));
        Assert.DoesNotContain(log, l => l.Contains(DungeonMotion.ForcedLine));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Slew_holds_and_leads_on_a_short_noisy_link_get_no_forced_state(int seed)
    {
        // A client clock 1% fast, so its own tick holds to slew back, on a link with 8 ms one-way delay and 8 ms jitter, so
        // reports bunch and their own ticks may lead the server's on arrival.
        var tuning = new MotionTuning();
        var log = new List<string>();
        var motion = new DungeonMotion(tuning, new DodgeTuning(), _ => null, log.Add);
        var rng = new Random(seed);
        double Delay() => 8 + (rng.NextDouble() * 2 - 1) * 8;

        const long serverStart = 5000;
        const int run = 3600;
        const double clientTickMs = TickMs / 1.01;
        var estimate = new ServerTickEstimate(tuning);
        var reports = new List<(double At, PlayerReportMessage Report)>();
        var pings = new List<(double At, long SentLocal)>();
        var pongs = new List<(double At, long SentLocal, long Reply)>();
        var frames = new List<ReportedInput>();
        var welcomeAt = Delay();
        var lastReportAt = 0.0;
        uint sequence = 0;
        float x = 0;
        int forced = 0, taken = 0, holds = 0, s = 0, k = 0;
        long lastOwn = -1;
        motion.Join(1, MotionBot.Pose(0), serverStart);

        while (k < run)
        {
            var serverNow = s * TickMs;
            var clientNow = k * clientTickMs + TickMs / 3;
            if (serverNow <= clientNow)
            {
                var serverTick = serverStart + s++;
                foreach (var (at, report) in reports.Where(r => r.At <= serverNow).ToList())
                {
                    var result = motion.Report(1, report, serverTick);
                    if (result.Outcome == MotionOutcome.Forced) forced++;
                    if (result.Outcome == MotionOutcome.Taken) taken++;
                    reports.Remove((at, report));
                }
                foreach (var ping in pings.Where(p => p.At <= serverNow).ToList())
                {
                    pongs.Add((serverNow + Delay(), ping.SentLocal, serverTick));
                    pings.Remove(ping);
                }
                motion.Step(serverTick);
                continue;
            }

            var local = k++;
            if (!estimate.Ready && clientNow >= welcomeAt) estimate.Welcome(serverStart + (long)(clientNow / TickMs), local);
            foreach (var pong in pongs.Where(p => p.At <= clientNow).ToList())
            {
                estimate.Pong(pong.SentLocal, pong.Reply, local);
                pongs.Remove(pong);
            }
            if (!estimate.Ready) continue;
            var own = estimate.Step(local, timedAction: false);
            if (own == lastOwn) holds++;
            lastOwn = own;
            x += tuning.WalkSpeedCap / 60f;
            if (frames.Count == 0 || frames[^1].Tick < own) frames.Add(MotionBot.Frame(own));
            if (frames.Count > tuning.RedundantInputFrames) frames.RemoveAt(0);
            var sent = new PlayerReportMessage(++sequence, own, Math.Max(own - 6, 0), 0, MotionBot.Pose(x), MotorKind.Walk,
                MotionFlags.None, new ValueList<ReportedInput>(frames), ValueList<ReportedStart>.Empty);
            lastReportAt = Math.Max(clientNow + Delay(), lastReportAt);
            reports.Add((lastReportAt, sent));
            if (local % 10 == 0) pings.Add((clientNow + Delay(), local));
        }

        Assert.True(holds >= 10, $"only {holds} holds");
        Assert.True(taken > run - 120, $"only {taken} reports taken");
        Assert.Equal(0, forced);
        Assert.DoesNotContain(log, l => l.Contains(DungeonMotion.ForcedLine));
    }
}
