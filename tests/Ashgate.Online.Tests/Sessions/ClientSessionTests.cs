using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

public class ClientSessionTests
{
    private const string Data = "data-client";
    private readonly RefusedPacketLog _log = new(_ => { });

    private ClientSession Session() => new(OnlineProtocol.Version, Data, _log);

    private static byte[] Bytes(IMessage m) => MessageCodec.TryEncode(m, out var p, out _) ? p : throw new InvalidOperationException();

    private static ClientSession Joined(ClientSession s)
    {
        s.Receive(Bytes(new Welcome(7, 100)), 1);
        Assert.Equal(ClientState.Joined, s.State);
        return s;
    }

    [Fact]
    public void The_hello_carries_the_given_versions()
    {
        var s = new ClientSession(9, "other", _log);
        Assert.Equal(new Hello(9, "other"), MessageCodec.Decode(s.HelloPacket).Message);
        Assert.Equal(ClientState.Connecting, s.State);
    }

    [Fact]
    public void A_data_version_the_hello_cannot_carry_is_a_setup_error()
    {
        Assert.Throws<ArgumentException>(() => new ClientSession(OnlineProtocol.Version, "", _log));
        Assert.Throws<ArgumentException>(() => new ClientSession(OnlineProtocol.Version, new string('a', 65), _log));
    }

    [Fact]
    public void A_welcome_joins()
    {
        var s = Session();
        var outcome = s.Receive(Bytes(new Welcome(7, 100)), 1);
        Assert.Equal(new Welcome(7, 100), outcome.Message);
        Assert.Equal(ClientState.Joined, s.State);
        Assert.Equal(new Welcome(7, 100), s.Welcome);
    }

    [Fact]
    public void A_refusal_is_kept_and_closes()
    {
        var s = Session();
        var refused = new HelloRefused(HandshakeRefusal.DataVersion, 1, 1, "data-server", Data);
        var outcome = s.Receive(Bytes(refused), 1);
        Assert.True(outcome.Close);
        Assert.Equal(ClientState.Refused, s.State);
        Assert.Equal(refused, s.Refusal);
        // Later packets (even a welcome) change nothing and aren't counted.
        Assert.Equal(ClientOutcome.None, s.Receive(Bytes(new Welcome(7, 1)), 2));
        Assert.Equal(ClientState.Refused, s.State);
        Assert.Equal(0, _log.Total);
    }

    [Fact]
    public void A_kind_only_a_client_sends_is_refused_from_the_server()
    {
        var s = Session();
        var outcome = s.Receive(Bytes(new Hello(OnlineProtocol.Version, "x")), 1);
        Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
        Assert.Equal(ClientState.Connecting, s.State);
        // Checked on the kind byte, before decoding: a malformed hello counts the same.
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(new byte[] { (byte)MessageKind.Hello }, 2).Refusal);
        Assert.Equal(2, _log.Count(RefusalReason.UnexpectedMessage));
    }

    [Fact]
    public void Before_the_welcome_only_a_welcome_refusal_or_goodbye_is_taken()
    {
        var s = Session();
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Ping(1, 0)), 1).Refusal);
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Pong(1, 0, 0)), 1).Refusal);
        Assert.Equal(ClientState.Connecting, s.State);
    }

    [Fact]
    public void A_second_welcome_or_a_late_refusal_is_refused()
    {
        var s = Joined(Session());
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Welcome(8, 1)), 2).Refusal);
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new HelloRefused(HandshakeRefusal.ProtocolVersion, 2, 1, "a", "b")), 2).Refusal);
        Assert.Equal(ClientState.Joined, s.State);
        Assert.Equal(new Welcome(7, 100), s.Welcome);
    }

    [Fact]
    public void A_pong_for_a_ping_it_sent_measures_the_round_trip()
    {
        var s = Joined(Session());
        var ping = s.NextPing(10)!;
        Assert.Equal(1, s.PendingPings);
        var outcome = s.Receive(Bytes(new Pong(ping.Sequence, ping.SentTick, 555)), 16);
        Assert.Null(outcome.Refusal);
        Assert.Equal(6, s.LastRoundTripTicks);
        Assert.Equal(0, s.PendingPings);
    }

    [Fact]
    public void A_pong_for_no_ping_it_sent_is_refused()
    {
        var s = Joined(Session());
        var ping = s.NextPing(10)!;
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Pong(ping.Sequence + 1, ping.SentTick, 0)), 12).Refusal);
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Pong(ping.Sequence, 0, 0)), 12).Refusal);
        Assert.Null(s.LastRoundTripTicks);
        // The same pong twice measures once.
        s.Receive(Bytes(new Pong(ping.Sequence, ping.SentTick, 0)), 13);
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Pong(ping.Sequence, ping.SentTick, 0)), 14).Refusal);
        Assert.Equal(3, s.LastRoundTripTicks);
    }

    [Fact]
    public void Pending_pings_are_bounded()
    {
        var s = Joined(Session());
        var first = s.NextPing(0)!;
        for (var i = 1; i < ClientSession.MaxPendingPings + 5; i++) s.NextPing(i);
        Assert.Equal(ClientSession.MaxPendingPings, s.PendingPings);
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Pong(first.Sequence, first.SentTick, 0)), 30).Refusal);
    }

    [Fact]
    public void No_ping_before_the_welcome()
    {
        Assert.Null(Session().NextPing(0));
    }

    [Fact]
    public void A_ping_from_the_server_is_answered()
    {
        var s = Joined(Session());
        Assert.Equal(new Pong(4, 50, 60), s.Receive(Bytes(new Ping(4, 50)), 60).Reply);
    }

    [Fact]
    public void A_goodbye_from_the_server_closes_and_is_kept()
    {
        var s = Joined(Session());
        var outcome = s.Receive(Bytes(new Disconnect(DisconnectReason.ServerShutdown, "")), 5);
        Assert.True(outcome.Close);
        Assert.Equal(ClientState.Closed, s.State);
        Assert.Equal(DisconnectReason.ServerShutdown, s.Goodbye!.Reason);
        s.TransportClosed();
        Assert.Equal(ClientState.Closed, s.State);
    }

    [Theory]
    [InlineData(DisconnectReason.ServerFull)]
    [InlineData(DisconnectReason.HandshakeTimeout)]
    public void A_goodbye_before_the_welcome_is_a_refusal_not_a_loss(DisconnectReason reason)
    {
        var s = Session();
        var outcome = s.Receive(Bytes(new Disconnect(reason, "")), 1);
        Assert.True(outcome.Close);
        Assert.Equal(ClientState.Refused, s.State);
        Assert.Equal(reason, s.Goodbye!.Reason);
        Assert.Null(s.Refusal);
        s.TransportClosed();
        Assert.Equal(ClientState.Refused, s.State);
    }

    [Fact]
    public void A_kind_on_another_channel_or_delivery_is_refused_and_counted()
    {
        var s = Session();
        var welcome = Bytes(new Welcome(7, 100));
        Assert.Equal(RefusalReason.WrongChannel, s.Receive(welcome, 0, PacketDelivery.Unreliable, 1).Refusal);
        Assert.Equal(RefusalReason.WrongChannel, s.Receive(welcome, 0, PacketDelivery.UnreliableOrdered, 1).Refusal);
        Assert.Equal(RefusalReason.WrongChannel, s.Receive(welcome, 2, PacketDelivery.Reliable, 1).Refusal);
        Assert.Equal(3, _log.Total);
        Assert.Equal(ClientState.Connecting, s.State);
        // A kind only clients send is refused as unexpected on any channel, an unknown kind as unknown.
        Assert.Equal(RefusalReason.UnexpectedMessage, s.Receive(Bytes(new Hello(1, "x")), 3, PacketDelivery.Unreliable, 1).Refusal);
        Assert.Equal(RefusalReason.UnknownKind, s.Receive(new byte[] { 200 }, 3, PacketDelivery.Unreliable, 1).Refusal);
        Assert.Equal(new Welcome(7, 100), s.Receive(welcome, 0, PacketDelivery.Reliable, 1).Message);
    }

    [Fact]
    public void A_drop_without_a_word_is_lost_but_a_refusal_stays_a_refusal()
    {
        var s = Joined(Session());
        s.TransportClosed();
        Assert.Equal(ClientState.Lost, s.State);

        var r = Session();
        r.Receive(Bytes(new HelloRefused(HandshakeRefusal.ProtocolVersion, 2, 1, "a", "a")), 1);
        r.TransportClosed();
        Assert.Equal(ClientState.Refused, r.State);
    }

    [Fact]
    public void Quitting_sends_a_client_goodbye_once()
    {
        var s = Joined(Session());
        Assert.Equal(new Disconnect(DisconnectReason.ClientQuit, ""), s.Quit());
        Assert.Equal(ClientState.Closed, s.State);
        Assert.Null(s.Quit());
    }

    [Fact]
    public void Garbage_never_throws_and_is_counted()
    {
        var s = Joined(Session());
        var rng = new Random(5);
        for (var i = 0; i < 2000; i++)
        {
            var packet = new byte[rng.Next(0, 40)];
            rng.NextBytes(packet);
            s.Receive(packet, i);
            if (s.State != ClientState.Joined) s = Joined(Session());
        }
        Assert.True(_log.Total > 0);
    }

    [Fact]
    public void Refusal_texts_name_both_versions()
    {
        var protocol = ConnectionText.Refused(new HelloRefused(HandshakeRefusal.ProtocolVersion, 3, 1, "a", "a"));
        Assert.Contains("3", protocol);
        Assert.Contains("1", protocol);
        var data = ConnectionText.Refused(new HelloRefused(HandshakeRefusal.DataVersion, 1, 1, "aaaaaaaa1111", "bbbbbbbb2222"));
        Assert.Contains("aaaaaaaa", data);
        Assert.Contains("bbbbbbbb", data);
        foreach (var reason in Enum.GetValues<DisconnectReason>()) Assert.NotEmpty(ConnectionText.Goodbye(new Disconnect(reason, "")));
        // Every reason this build sends has its own text, not the fallback for another version's reasons.
        var fallback = ConnectionText.Goodbye(new Disconnect(DisconnectReason.Unknown, ""));
        foreach (var reason in Enum.GetValues<DisconnectReason>().Where(r => r != DisconnectReason.Unknown))
            Assert.NotEqual(fallback, ConnectionText.Goodbye(new Disconnect(reason, "")));
    }

    [Fact]
    public void Every_join_refusal_a_player_can_see_has_its_own_text()
    {
        // AlreadyJoining answers an extra join, which the client ignores; None is a join.
        var fallback = ConnectionText.JoinRefused((JoinRefusal)200);
        foreach (var refusal in Enum.GetValues<JoinRefusal>().Where(r => r is not (JoinRefusal.None or JoinRefusal.AlreadyJoining)))
            Assert.NotEqual(fallback, ConnectionText.JoinRefused(refusal));
        Assert.Equal(ConnectionText.JoinRefused(JoinRefusal.NotYourCharacter), ConnectionText.JoinRefused(JoinRefusal.CharacterGone));
    }
}
