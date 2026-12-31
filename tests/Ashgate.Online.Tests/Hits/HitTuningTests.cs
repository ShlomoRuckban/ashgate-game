using Ashgate.Online.Hits;

namespace Ashgate.Online.Tests.Hits;

public class HitTuningTests
{
    [Fact]
    public void The_defaults_need_no_fix()
    {
        var tuning = new HitTuning();
        Assert.Equal(tuning, tuning.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Each_bad_value_falls_back_to_its_default_with_a_line()
    {
        var bad = new HitTuning
        {
            HitStopAllowanceTicks = -1,
            WindowSlackTicks = 61,
            DefaultReach = float.NaN,
            ReachSlack = -1,
            MaxWaitingClaims = 0,
            LogIntervalTicks = 0,
            ResendAllowanceTicks = -1,
        };
        Assert.Equal(new HitTuning(), bad.Sanitized(out var problems));
        Assert.Equal(7, problems.Count);
    }
}
