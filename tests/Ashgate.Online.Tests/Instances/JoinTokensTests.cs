using Ashgate.Online.Instances;

namespace Ashgate.Online.Tests.Instances;

public class JoinTokensTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly InstanceLimits Limits = new() { TokenExpiryTicks = 3600 };

    private static JoinTokens Tokens() => new([A, B], Limits, new SeededSecrets());

    [Fact]
    public void A_token_works_once()
    {
        var t = Tokens();
        var token = t.Issue(A, 0)!;
        Assert.Equal(JoinCheck.Accepted, t.TryJoin(A, token, 10));
        Assert.Equal(JoinCheck.NoToken, t.TryJoin(A, token, 11));
    }

    [Fact]
    public void A_token_works_until_its_expiry_and_not_after()
    {
        var t = Tokens();
        var token = t.Issue(A, 100)!;
        Assert.Equal(3700, t.ExpiresAt(A));
        Assert.Equal(JoinCheck.Accepted, t.TryJoin(A, token, 3699));

        token = t.Issue(A, 100)!;
        Assert.Equal(JoinCheck.Expired, t.TryJoin(A, token, 3700));
        Assert.Equal(JoinCheck.NoToken, t.TryJoin(A, token, 3700));
    }

    [Fact]
    public void A_token_does_not_work_for_another_character()
    {
        var t = Tokens();
        var forA = t.Issue(A, 0)!;
        Assert.Equal(JoinCheck.NoToken, t.TryJoin(B, forA, 1));
        t.Issue(B, 0);
        Assert.Equal(JoinCheck.WrongToken, t.TryJoin(B, forA, 1));
        // The failed tries left A's own token working.
        Assert.Equal(JoinCheck.Accepted, t.TryJoin(A, forA, 1));
    }

    [Fact]
    public void A_forged_token_is_refused_and_leaves_the_real_one_working()
    {
        var t = Tokens();
        var real = t.Issue(A, 0)!;
        var oneOff = real[..^1] + (real[^1] == '0' ? '1' : '0');
        Assert.Equal(JoinCheck.WrongToken, t.TryJoin(A, oneOff, 1));
        Assert.Equal(JoinCheck.WrongToken, t.TryJoin(A, new string('0', Secrets.TextLength), 1));
        Assert.Equal(JoinCheck.WrongToken, t.TryJoin(A, "", 1));
        Assert.NotEqual(real, real.ToUpperInvariant());
        Assert.Equal(JoinCheck.WrongToken, t.TryJoin(A, real.ToUpperInvariant(), 1));
        Assert.Equal(JoinCheck.Accepted, t.TryJoin(A, real, 1));
    }

    [Fact]
    public void A_fresh_token_works_and_the_older_one_no_longer_does()
    {
        var t = Tokens();
        var old = t.Issue(A, 0)!;
        var fresh = t.Issue(A, 50)!;
        Assert.NotEqual(old, fresh);
        Assert.Equal(3650, t.ExpiresAt(A));
        Assert.Equal(JoinCheck.WrongToken, t.TryJoin(A, old, 60));
        Assert.Equal(JoinCheck.Accepted, t.TryJoin(A, fresh, 60));
    }

    [Fact]
    public void Only_a_roster_character_gets_a_token_or_joins()
    {
        var t = Tokens();
        var stranger = Guid.NewGuid();
        Assert.Null(t.Issue(stranger, 0));
        var forA = t.Issue(A, 0)!;
        Assert.Equal(JoinCheck.NotOnRoster, t.TryJoin(stranger, forA, 1));
    }

    [Fact]
    public void A_removed_character_gets_no_token_and_cannot_join_again()
    {
        var t = Tokens();
        Assert.Equal(JoinCheck.Accepted, t.TryJoin(A, t.Issue(A, 0)!, 1));
        var open = t.Issue(A, 2)!;
        Assert.True(t.Remove(A));
        Assert.Null(t.Issue(A, 3));
        Assert.Equal(JoinCheck.NotOnRoster, t.TryJoin(A, open, 3));
        Assert.Null(t.ExpiresAt(A));
        Assert.False(t.Remove(A));
        Assert.NotNull(t.Issue(B, 3));
    }

    [Fact]
    public void Tokens_come_from_the_injected_source_and_the_real_one_gives_distinct_hex()
    {
        var source = new SeededSecrets(9);
        var t = new JoinTokens([A], Limits, source);
        var first = t.Issue(A, 0);
        Assert.Equal(1, source.Fills);
        Assert.Equal(first, new JoinTokens([A], Limits, new SeededSecrets(9)).Issue(A, 0));

        var real = new JoinTokens([A, B]);
        var x = real.Issue(A, 0)!;
        var y = real.Issue(B, 0)!;
        Assert.Matches("^[0-9a-f]{64}$", x);
        Assert.NotEqual(x, y);
    }

    [Fact]
    public void Secret_match_is_exact()
    {
        var s = Secrets.New(new SeededSecrets());
        Assert.True(Secrets.Match(s, s));
        Assert.True(Secrets.Match(s, new string(s.ToCharArray())));
        Assert.False(Secrets.Match(s, s[1..] + s[0]));
        Assert.False(Secrets.Match(s, s + "0"));
        Assert.False(Secrets.Match(s, s[..^1]));
        // Same length in characters, different bytes: never equal.
        Assert.False(Secrets.Match(s, s[..^1] + "é"));
    }
}
