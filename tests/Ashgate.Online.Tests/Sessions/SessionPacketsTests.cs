using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

/// <summary>A batch of packets handed to the client's session: a handler that reconnects ends the old connection's batch.</summary>
public class SessionPacketsTests
{
    private sealed class Session(string name)
    {
        public List<int> Got { get; } = [];
        public override string ToString() => name;
    }

    [Fact]
    public void Every_packet_reaches_the_session_while_it_stays()
    {
        var session = new Session("old");
        var handed = SessionPackets.HandOn([1, 2, 3], () => session, session.Got.Add);
        Assert.Equal(3, handed);
        Assert.Equal([1, 2, 3], session.Got);
    }

    [Fact]
    public void A_handler_that_reconnects_keeps_the_old_connections_later_packets_from_the_new_session()
    {
        var old = new Session("old");
        var current = old;
        var handed = SessionPackets.HandOn([1, 2, 3, 4], () => current, p =>
        {
            current.Got.Add(p);
            if (p == 2) current = new Session("new");
        });
        Assert.Equal(2, handed);
        Assert.Equal([1, 2], old.Got);
        Assert.NotSame(old, current);
        Assert.Empty(current.Got);
    }

    [Fact]
    public void A_handler_that_ends_the_session_stops_the_batch_and_no_session_gets_nothing()
    {
        Session? current = new("old");
        var got = new List<int>();
        Assert.Equal(1, SessionPackets.HandOn([1, 2], () => current, p =>
        {
            got.Add(p);
            current = null;
        }));
        Assert.Equal([1], got);
        Assert.Equal(0, SessionPackets.HandOn<Session, int>([1, 2], () => null, got.Add));
        Assert.Equal([1], got);
    }
}
