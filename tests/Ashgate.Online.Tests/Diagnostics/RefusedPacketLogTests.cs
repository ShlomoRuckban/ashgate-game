using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Diagnostics;

public class RefusedPacketLogTests
{
    [Fact]
    public void A_flood_prints_at_most_one_line_per_second_and_counts_every_refusal()
    {
        var lines = new List<(long Tick, string Text)>();
        long now = 1000; // the fake clock, in ticks (60 per second)
        var log = new RefusedPacketLog(text => lines.Add((now, text)));

        // 5 seconds of 20 bad packets per tick from two peers.
        for (var tick = 0; tick < 300; tick++, now++)
            for (var i = 0; i < 20; i++)
                log.Report(i % 2 == 0 ? RefusalReason.UnknownKind : RefusalReason.Truncated, 2 + i % 2, now);

        Assert.Equal(5, lines.Count);
        for (var i = 1; i < lines.Count; i++) Assert.True(lines[i].Tick - lines[i - 1].Tick >= 60);
        Assert.Equal(6000, log.Total);
        Assert.Equal(3000, log.Count(RefusalReason.UnknownKind));
        Assert.Equal(3000, log.Count(RefusalReason.Truncated));
        Assert.Equal(0, log.Count(RefusalReason.TooLarge));
        // Each later line names the refusals skipped since the one before (one second of 20 per tick, less the logged one).
        Assert.Contains("(1199 more not logged", lines[1].Text);
    }

    [Fact]
    public void Every_reason_has_its_own_count_including_an_undefined_one()
    {
        var log = new RefusedPacketLog(_ => { });
        foreach (var reason in Enum.GetValues<RefusalReason>()) log.Report(reason, 2, 0);
        log.Report((RefusalReason)255, 2, 0);
        foreach (var reason in Enum.GetValues<RefusalReason>()) Assert.Equal(1, log.Count(reason));
        Assert.Equal(1, log.Count((RefusalReason)255));
        Assert.Equal(Enum.GetValues<RefusalReason>().Length + 1, log.Total);
    }

    [Fact]
    public void A_quiet_peer_gets_every_line()
    {
        var lines = new List<string>();
        var log = new RefusedPacketLog(lines.Add);
        log.Report(RefusalReason.Empty, 2, 0);
        log.Report(RefusalReason.Empty, 2, 60);
        log.Report(RefusalReason.Empty, 2, 120);
        Assert.Equal(3, lines.Count);
        Assert.Contains("refused Empty from peer 2", lines[0]);
    }
}
