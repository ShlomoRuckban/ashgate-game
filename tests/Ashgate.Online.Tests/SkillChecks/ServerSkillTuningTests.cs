using Ashgate.Combat.Players;
using Ashgate.Online.SkillChecks;

namespace Ashgate.Online.Tests.SkillChecks;

public class ServerSkillTuningTests
{
    [Fact]
    public void The_default_wrath_multiplier_is_one_for_every_party_size()
    {
        var tuning = new ServerSkillTuning();
        for (var size = 0; size <= ServerSkillTuning.MaxSizes + 1; size++) Assert.Equal(1.0, tuning.WrathFillFor(size));
        Assert.Same(tuning, tuning.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(ServerSkillTuning.MaxHitStopSlackTicks + 1)]
    public void A_hit_stop_slack_out_of_range_is_replaced_with_the_default_and_a_line(int slack)
    {
        var clean = new ServerSkillTuning { HitStopSlackTicks = slack }.Sanitized(out var problems);
        Assert.Equal(new ServerSkillTuning().HitStopSlackTicks, clean.HitStopSlackTicks);
        Assert.Contains(problems, p => p.Contains(nameof(ServerSkillTuning.HitStopSlackTicks)));
        var withList = new ServerSkillTuning { HitStopSlackTicks = slack, WrathFillByPartySize = null! }.Sanitized(out _);
        Assert.Equal(new ServerSkillTuning().HitStopSlackTicks, withList.HitStopSlackTicks);
    }

    [Fact]
    public void A_size_past_the_list_uses_its_last_entry_and_an_empty_list_is_one()
    {
        var tuning = new ServerSkillTuning { WrathFillByPartySize = [1.0, 1.4] };
        Assert.Equal(1.0, tuning.WrathFillFor(1));
        Assert.Equal(1.4, tuning.WrathFillFor(2));
        Assert.Equal(1.4, tuning.WrathFillFor(4));
        Assert.Equal(1.0, tuning.WrathFillFor(0));
        Assert.Equal(1.0, new ServerSkillTuning { WrathFillByPartySize = [] }.WrathFillFor(3));
    }

    [Fact]
    public void Bad_or_missing_multipliers_are_replaced_with_a_line_each()
    {
        var bad = new ServerSkillTuning { WrathFillByPartySize = [1.0, double.NaN, -1, WrathGauge.MaxFillScale + 1] }.Sanitized(out var problems);
        Assert.Equal([1.0, 1.0, 1.0, 1.0], bad.WrathFillByPartySize);
        Assert.Equal(3, problems.Count);
        var missing = new ServerSkillTuning { WrathFillByPartySize = null! }.Sanitized(out problems);
        Assert.Equal([1.0, 1.0, 1.0, 1.0], missing.WrathFillByPartySize);
        Assert.Single(problems);
        Assert.Equal(1.0, new ServerSkillTuning { WrathFillByPartySize = null! }.WrathFillFor(2));
        var tooMany = new ServerSkillTuning { WrathFillByPartySize = [.. Enumerable.Repeat(1.0, ServerSkillTuning.MaxSizes + 2)] }.Sanitized(out problems);
        Assert.Equal(ServerSkillTuning.MaxSizes, tooMany.WrathFillByPartySize.Count);
        Assert.Single(problems);
    }

    [Fact]
    public void An_unsanitized_bad_entry_reads_as_one()
    {
        var tuning = new ServerSkillTuning { WrathFillByPartySize = [1.0, double.PositiveInfinity] };
        Assert.Equal(1.0, tuning.WrathFillFor(2));
    }
}
