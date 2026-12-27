using Ashgate.Online.Diagnostics;

namespace Ashgate.Online.Tests.Diagnostics;

public class DataRefusalWarningsTests
{
    [Fact]
    public void Each_version_is_named_once_and_the_first_carries_the_digests()
    {
        var w = new DataRefusalWarnings(100);
        Assert.True(w.ShouldWarn("a", "v1", 0, out var digests));
        Assert.True(digests);
        Assert.False(w.ShouldWarn("b", "v1", 1, out _));
        Assert.True(w.ShouldWarn("b", "v2", 2, out digests));
        Assert.False(digests);
    }

    [Fact]
    public void One_source_cannot_use_up_the_window()
    {
        var w = new DataRefusalWarnings(1000, maxPerWindow: 8, maxPerSource: 2);
        var named = Enumerable.Range(0, 50).Count(i => w.ShouldWarn("flooder", $"fake{i}", i, out _));
        Assert.Equal(2, named);
        Assert.True(w.ShouldWarn("player", "real", 60, out _));
    }

    [Fact]
    public void The_window_caps_lines_from_many_sources()
    {
        var w = new DataRefusalWarnings(1000, maxPerWindow: 8, maxPerSource: 2);
        var named = Enumerable.Range(0, 50).Count(i => w.ShouldWarn($"src{i}", $"v{i}", i, out _));
        Assert.Equal(8, named);
    }

    [Fact]
    public void A_new_window_starts_over_with_digests()
    {
        var w = new DataRefusalWarnings(100, maxPerSource: 1);
        Assert.True(w.ShouldWarn("a", "v1", 0, out _));
        Assert.False(w.ShouldWarn("a", "v2", 99, out _));
        Assert.True(w.ShouldWarn("a", "v1", 100, out var digests));
        Assert.True(digests);
    }

    [Fact]
    public void Bad_limits_fall_back_to_at_least_one()
    {
        var w = new DataRefusalWarnings(0, maxPerWindow: 0, maxPerSource: -3);
        Assert.Equal(1, w.WindowTicks);
        Assert.Equal(1, w.MaxPerWindow);
        Assert.Equal(1, w.MaxPerSource);
    }
}
