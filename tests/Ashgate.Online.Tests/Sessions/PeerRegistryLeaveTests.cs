using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

/// <summary>What the glue learns when a session ends, so "player left" reaches the game once and only for a joined peer.</summary>
public class PeerRegistryLeaveTests
{
    private const string ServerData = "data-server";
    private readonly RefusedPacketLog _log = new(_ => { });

    private PeerRegistry Registry() => new(new OnlineLimits(), ServerData, _log);

    private static byte[] Bytes(IMessage m) => MessageCodec.TryEncode(m, out var p, out _) ? p : throw new InvalidOperationException();

    private static void Join(PeerRegistry reg, int id)
    {
        reg.Connect(id, 0);
        reg.Receive(id, Bytes(new Hello(OnlineProtocol.Version, ServerData)), 1);
        Assert.Equal(PeerState.Joined, reg.StateOf(id));
    }

    [Fact]
    public void Remove_returns_the_state_before_and_null_the_second_time()
    {
        var reg = Registry();
        Join(reg, 2);
        reg.Connect(3, 0);
        Assert.Equal(PeerState.Joined, reg.Remove(2));
        Assert.Null(reg.Remove(2));
        Assert.Equal(PeerState.Connecting, reg.Remove(3));
        Assert.Null(reg.Remove(9));
    }

    [Fact]
    public void Remove_after_a_goodbye_reports_leaving()
    {
        var reg = Registry();
        Join(reg, 2);
        reg.Receive(2, Bytes(new Disconnect(DisconnectReason.ClientQuit, "")), 2);
        Assert.Equal(PeerState.Leaving, reg.Remove(2));
    }

    [Fact]
    public void A_duplicate_connect_names_the_dropped_sessions_state()
    {
        var reg = Registry();
        Join(reg, 2);
        Assert.Equal(PeerState.Joined, reg.Connect(2, 5).Dropped);
        reg.Connect(3, 0);
        Assert.Equal(PeerState.Connecting, reg.Connect(3, 5).Dropped);
        Assert.Null(reg.Connect(1, 5).Dropped);
    }

    [Fact]
    public void A_server_leave_sends_the_goodbye_once_and_names_the_state()
    {
        var reg = Registry();
        Join(reg, 2);
        var outcome = reg.Leave(2, DisconnectReason.ServerShutdown, 10);
        Assert.Equal(new Disconnect(DisconnectReason.ServerShutdown, ""), outcome.Reply);
        Assert.True(outcome.Close);
        Assert.Equal(PeerState.Joined, outcome.Dropped);
        Assert.Equal(PeerState.Leaving, reg.StateOf(2));
        Assert.Equal(PeerOutcome.None, reg.Leave(2, DisconnectReason.ServerShutdown, 11));
        Assert.Equal(PeerOutcome.None, reg.Leave(9, DisconnectReason.ServerShutdown, 11));
        // The leaving peer is forgotten after the leaving timeout like any other.
        var expired = reg.Expire(10 + new OnlineLimits().LeavingTimeoutTicks);
        Assert.Equal([new PeerExpiry(2, null, true)], expired);
    }

    [Theory]
    [InlineData(DisconnectReason.Unknown)]
    [InlineData(DisconnectReason.ClientQuit)]
    public void The_server_never_leaves_with_a_client_or_unknown_reason(DisconnectReason reason)
    {
        var reg = Registry();
        Join(reg, 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => reg.Leave(2, reason, 1));
    }

    [Fact]
    public void The_held_ids_are_listed()
    {
        var reg = Registry();
        Join(reg, 2);
        reg.Connect(5, 0);
        Assert.Equal([2, 5], reg.PeerIds.Order());
    }
}

public class RefusedPacketLogFlushTests
{
    [Fact]
    public void Flush_logs_the_last_window_of_a_flood()
    {
        var lines = new List<string>();
        var log = new RefusedPacketLog(lines.Add);
        for (var tick = 0; tick < 30; tick++) log.Report(RefusalReason.UnknownKind, 2, tick);
        Assert.Single(lines);

        log.Flush(59); // the window isn't over yet
        Assert.Single(lines);
        log.Flush(60);
        Assert.Equal(2, lines.Count);
        Assert.Contains("29 more refusals not logged", lines[1]);
        Assert.Contains("30 in all", lines[1]);

        // Nothing skipped since: no more lines, and the next refusal reports none skipped.
        log.Flush(500);
        Assert.Equal(2, lines.Count);
        log.Report(RefusalReason.Empty, 2, 600);
        Assert.Contains("(0 more not logged", lines[2]);
    }

    [Fact]
    public void A_flush_starts_a_new_window()
    {
        var lines = new List<string>();
        var log = new RefusedPacketLog(lines.Add);
        log.Report(RefusalReason.Empty, 2, 0);
        log.Report(RefusalReason.Empty, 2, 1);
        log.Flush(60);
        log.Report(RefusalReason.Empty, 2, 61); // inside the flush's window: counted, not logged
        Assert.Equal(2, lines.Count);
        log.Flush(120);
        Assert.Contains("1 more refusals not logged", lines[2]);
        Assert.Equal(3, log.Total);
    }
}

public class LogTextTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("two\nlines", "two?lines")]
    [InlineData("esc\u001b[31mred", "esc?[31mred")]
    [InlineData("rtl‮override", "rtl?override")]
    [InlineData(null, "")]
    public void Control_and_format_characters_are_replaced(string? text, string expected)
    {
        Assert.Equal(expected, LogText.Clean(text));
    }

    [Fact]
    public void Long_text_is_cut()
    {
        Assert.Equal(new string('a', 10) + "...", LogText.Clean(new string('a', 50), 10));
    }
}
