using Ashgate.Online.Diagnostics;

namespace Ashgate.Online.Tests.Diagnostics;

public class ConnectionLogTests
{
    private readonly List<string> _lines = [];

    [Fact]
    public void Lines_within_the_budget_are_logged_as_given()
    {
        var log = new ConnectionLog(_lines.Add, 3);
        log.Line("peer 2 joined", 10);
        log.Line("peer 2 left (said goodbye)", 11);
        log.Flush(500);

        Assert.Equal(["peer 2 joined", "peer 2 left (said goodbye)"], _lines);
        Assert.Equal(0, log.SkippedTotal);
    }

    [Fact]
    public void Lines_over_the_budget_are_counted_and_the_count_is_logged_once_the_window_is_over()
    {
        var log = new ConnectionLog(_lines.Add, 2);
        for (var i = 0; i < 7; i++) log.Line($"peer {i + 2} joined", 100);
        Assert.Equal(2, _lines.Count);

        log.Flush(159);
        Assert.Equal(2, _lines.Count);
        log.Flush(160);
        Assert.Equal("5 more join and leave lines not logged since tick 100 (5 in all)", _lines[2]);
        Assert.Equal(5, log.SkippedTotal);

        // The next window has its own budget, and the count line isn't repeated.
        log.Line("peer 9 left (connection closed)", 300);
        log.Flush(1000);
        Assert.Equal(["peer 2 joined", "peer 3 joined", _lines[2], "peer 9 left (connection closed)"], _lines);
    }

    [Fact]
    public void A_line_after_the_window_logs_the_count_first()
    {
        var log = new ConnectionLog(_lines.Add, 1, windowTicks: 10);
        log.Line("a", 0);
        log.Line("b", 5);
        log.Line("c", 10);

        Assert.Equal(["a", "1 more join and leave lines not logged since tick 0 (1 in all)", "c"], _lines);
    }
}
