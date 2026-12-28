using Ashgate.Online.Hosting;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

public class JoinRetryTests
{
    [Theory]
    [InlineData(DisconnectReason.ServerShutdown)]
    [InlineData(DisconnectReason.ServerFull)]
    [InlineData(DisconnectReason.HandshakeTimeout)]
    public void A_goodbye_that_can_pass_is_retried(DisconnectReason why) =>
        Assert.True(JoinRetry.ShouldRetry(1, JoinEnd.Goodbye, goodbye: why));

    [Fact]
    public void Replaced_by_a_newer_join_is_never_retried()
    {
        for (var attempt = 1; attempt <= JoinRetry.MaxAttempts; attempt++)
        {
            Assert.False(JoinRetry.ShouldRetry(attempt, JoinEnd.Goodbye, goodbye: DisconnectReason.ReplacedByNewerJoin));
            Assert.False(JoinRetry.ShouldRetry(attempt, JoinEnd.JoinRefused, refusal: JoinRefusal.Replaced));
        }
    }

    [Fact]
    public void Every_other_goodbye_is_not_retried()
    {
        var retried = new[] { DisconnectReason.ServerShutdown, DisconnectReason.ServerFull, DisconnectReason.HandshakeTimeout };
        foreach (var why in Enum.GetValues<DisconnectReason>().Except(retried))
            Assert.False(JoinRetry.ShouldRetry(1, JoinEnd.Goodbye, goodbye: why), why.ToString());
    }

    [Fact]
    public void Only_refusals_that_can_pass_are_retried()
    {
        var retried = new[] { JoinRefusal.ServerStarting, JoinRefusal.ServerStopping, JoinRefusal.CheckUnavailable, JoinRefusal.CharacterUnavailable, JoinRefusal.InDungeon };
        foreach (var refusal in Enum.GetValues<JoinRefusal>())
            Assert.Equal(retried.Contains(refusal), JoinRetry.ShouldRetry(1, JoinEnd.JoinRefused, refusal: refusal));
    }

    [Theory]
    [InlineData(JoinEnd.CouldNotConnect, true)]
    [InlineData(JoinEnd.HelloRefused, false)]
    [InlineData(JoinEnd.JoinTimedOut, false)]
    [InlineData(JoinEnd.Lost, false)]
    public void Other_ends(JoinEnd end, bool retried) => Assert.Equal(retried, JoinRetry.ShouldRetry(1, end));

    [Fact]
    public void Attempts_stop_at_the_cap()
    {
        Assert.True(JoinRetry.ShouldRetry(JoinRetry.MaxAttempts - 1, JoinEnd.CouldNotConnect));
        Assert.False(JoinRetry.ShouldRetry(JoinRetry.MaxAttempts, JoinEnd.CouldNotConnect));
        Assert.False(JoinRetry.ShouldRetry(0, JoinEnd.CouldNotConnect));
        Assert.False(JoinRetry.ShouldRetry(1, JoinEnd.CouldNotConnect, maxAttempts: 1));
        Assert.False(JoinRetry.ShouldRetry(JoinRetry.MaxAttempts, JoinEnd.CouldNotConnect, maxAttempts: 100));
    }

    [Fact]
    public void Delays_grow_and_stay_bounded()
    {
        Assert.Equal(1.0, JoinRetry.DelayAfter(1));
        Assert.Equal(2.0, JoinRetry.DelayAfter(2));
        Assert.Equal(2.0, JoinRetry.DelayAfter(50));
        Assert.Equal(1.0, JoinRetry.DelayAfter(0));
    }

    [Fact]
    public void The_budget_runs_out_once_its_frames_add_up_to_it()
    {
        var budget = new JoinBudget(1000);
        for (var frame = 1; frame < 60; frame++) Assert.False(budget.Advance(1.0 / 60), $"frame {frame}");
        Assert.True(budget.Advance(1.0 / 60 + 1e-9));
        Assert.True(budget.RunOut);
        Assert.Equal(1.0, budget.TotalSeconds);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_bad_delta_counts_as_nothing(double delta)
    {
        var budget = new JoinBudget(1000);
        Assert.False(budget.Advance(delta));
        Assert.Equal(0, budget.SpentSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_budget_that_isnt_positive_has_run_out_at_once(int ms) => Assert.True(new JoinBudget(ms).RunOut);

    [Fact]
    public void The_default_budget_outlasts_every_attempt_timing_out_at_the_hello()
    {
        // With defaults, a town that never answers ends with its own reason after the last attempt, not at the budget.
        var allHellosMs = JoinRetry.MaxAttempts * ClientConfig.DefaultAnswerTimeoutMs + JoinRetry.DelaysSeconds.Sum() * 1000;
        Assert.True(ClientConfig.DefaultEnterWorldBudgetMs > allHellosMs, $"{ClientConfig.DefaultEnterWorldBudgetMs} ms is not more than {allHellosMs} ms");
    }

    [Fact]
    public void Giving_up_keeps_the_last_failure_and_adds_the_budget()
    {
        Assert.Equal("Could not reach the server. Gave up after 35 s.", ConnectionText.GaveUp(ConnectionText.CouldNotConnect, 35));
        Assert.Equal("Could not reach the server. Gave up after 1.5 s.", ConnectionText.GaveUp(ConnectionText.CouldNotConnect, 1.5));
        Assert.Equal(ConnectionText.EnterWorldTooLong, ConnectionText.GaveUp(null, 35));
        Assert.Equal(ConnectionText.EnterWorldTooLong, ConnectionText.GaveUp(" ", 35));
    }
}
