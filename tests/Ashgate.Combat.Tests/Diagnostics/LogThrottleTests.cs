using Ashgate.Combat.Diagnostics;

namespace Ashgate.Combat.Tests.Diagnostics;

public class LogThrottleTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(1000L)]
    public void First_is_logged_reports_in_the_window_are_counted_and_the_next_after_it_carries_the_count(long start)
    {
        var t = new LogThrottle(60);
        Assert.True(t.ShouldLog(start, out var skipped));
        Assert.Equal(0, skipped);
        Assert.False(t.ShouldLog(start + 1, out _));
        Assert.False(t.ShouldLog(start + 59, out _));
        Assert.True(t.ShouldLog(start + 60, out skipped));
        Assert.Equal(2, skipped);
        Assert.False(t.ShouldLog(start + 61, out _));
    }

    [Fact]
    public void A_report_long_after_the_last_is_logged_with_no_count()
    {
        var t = new LogThrottle(60);
        t.ShouldLog(5, out _);
        Assert.True(t.ShouldLog(5000, out var skipped));
        Assert.Equal(0, skipped);
    }
}
