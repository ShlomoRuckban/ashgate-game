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
        var retried = new[] { JoinRefusal.ServerStarting, JoinRefusal.ServerStopping, JoinRefusal.CheckUnavailable, JoinRefusal.CharacterUnavailable };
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
}
