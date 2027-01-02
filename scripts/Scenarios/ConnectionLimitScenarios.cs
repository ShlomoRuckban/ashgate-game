#if DEBUG
using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>
/// A bot floods the town with 600 packets a second against a limit of 120 per 60 ticks: the server refuses the rest of each
/// window and logs it once per window, a second bot measures its 20 pings meanwhile, and the flooding bot keeps its connection
/// (a ping after the flood comes back).
/// </summary>
public sealed class OnlinePacketRateLimitScenario : OnlineBotScenario
{
    private const int Limit = 120;
    private const int Window = 60;
    // The refusal log's one line per window is a refusal's own line, or, when no refusal came on the tick the window opened, the
    // end-of-tick line counting the ones skipped; once that one takes a slot, later slots keep its phase.
    private static readonly Regex RateLine = new(@"refused PacketRate from peer (\d+) at tick (\d+) \(\d+ more not logged since the last line, (\d+) in all\)", RegexOptions.CultureInvariant);
    private static readonly Regex SkippedLine = new(@"\d+ more refusals not logged since the last line, at tick (\d+) \((\d+) in all\)", RegexOptions.CultureInvariant);
    private ServerProcess? _server;
    private BotProcess? _flood;
    private BotProcess? _plain;
    private ulong _laterWaitFromMs;

    public override string Name => "online_packet_rate_limit";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p,
            $$$"""{ "port": {port}, "store": "memory", "max_packets_per_window": {{{Limit}}}, "packet_window_ticks": {{{Window}}} }""");
        StartBot(s, 1, "flood", b => _flood = b, () => _server!.Port);
        WaitForReport(s, 1, () => _flood!, "flooding");
        s.WaitUntil(2, "the server refused the flood for its rate", _ => RateLines().Length > 0, NetSeconds);
        StartBot(s, 3, "ping_rtt", b => _plain = b, () => _server!.Port);
        WaitForReport(s, 3, () => _plain!, "done");
        s.Check(4, $"the other bot measured all {PingRttBot.Pings} round trips during the flood", _ =>
                Numbers(_plain!.Report("rtt_ms")).Length == PingRttBot.Pings)
            .Check(4, "the flood was still going (the flooding bot hadn't stopped)", _ => _flood!.Report("sent") is null && _flood.Outcome == BotOutcome.Running)
            // The flood runs until a later window is logged: on CI it was stopped after one (1160 probes in all, 1 line). Its own
            // deadline names the bot's progress and every log line seen, so a repeat tells a starved bot from a log that stopped.
            .WaitUntil(4, "the server logged the flood in a later window too", _ =>
            {
                if (LogLines().Length >= 2) return true;
                if (_flood!.Outcome != BotOutcome.Running) throw new ScenarioFailure($"the flooding bot ended mid-flood: {_flood.Outcome}");
                if (_laterWaitFromMs == 0) _laterWaitFromMs = Godot.Time.GetTicksMsec();
                if (Godot.Time.GetTicksMsec() - _laterWaitFromMs < NetSeconds * 1000) return false;
                throw new ScenarioFailure($"no later window's refusal line within {NetSeconds} s: the flood's progress (sent, frames, ms) is "
                    + $"{_flood.Report("progress") ?? "not reported"}; {Describe(LogLines())}");
            }, NetSeconds + 5)
            .At(4, _ => _flood!.Signal(FloodBot.Stop), "stop the flood");
        WaitForReport(s, 4, () => _flood!, "done");
        s.Check(5, "the flooding bot's ping after the flood came back on the same connection", _ => _flood!.Report("status") == nameof(ConnectionStatus.Connected))
            // No upper bound on the gaps: PeerRegistryLimitsTests.A_flood_is_logged_once_per_log_window covers each window's line.
            .Check(5, "a rate refusal line names the flooding bot and none names another, at least two windows logged, at most once per window, the total growing", ctx =>
            {
                var lines = LogLines();
                var floodId = _flood!.Report("connected");
                var gaps = lines.Zip(lines.Skip(1), (a, b) => b.Tick - a.Tick).ToArray();
                ctx.Log($"{Describe(lines)}; the flood sent {_flood.Report("sent")} probes");
                // The flood's first refusal always gets its own line, so a PacketRate line must be there, not only end-of-tick ones.
                return lines.Length >= 2 && RateLines().Length >= 1 && RateLines().All(m => m.Groups[1].Value == floodId)
                    && gaps.All(g => g >= Window) && lines.Zip(lines.Skip(1), (a, b) => b.Total > a.Total).All(x => x);
            })
            .Check(5, "the flood sent more than the limit allowed in its time", _ =>
                long.Parse(_flood!.Report("sent")!, CultureInfo.InvariantCulture) > 2L * Limit * LogLines().Length);
        WaitForPass(s, 5, () => _plain!);
        WaitForPass(s, 6, () => _flood!);
        s.End(7);
    }

    private Match[] RateLines() => _server!.Lines.Select(l => RateLine.Match(l)).Where(m => m.Success).ToArray();

    /// <summary>Every refusal log line in order: a refusal's own line (with its peer) or an end-of-tick one (no peer).</summary>
    private (string? Peer, long Tick, long Total)[] LogLines() => _server!.Lines.Select(l =>
        RateLine.Match(l) is { Success: true } r ? (r.Groups[1].Value, Long(r.Groups[2]), Long(r.Groups[3]))
        : SkippedLine.Match(l) is { Success: true } k ? ((string?)null, Long(k.Groups[1]), Long(k.Groups[2]))
        : ((string?)null, -1L, -1L)).Where(x => x.Item2 >= 0).ToArray();

    private static long Long(Group g) => long.Parse(g.Value, CultureInfo.InvariantCulture);

    private static string Describe((string? Peer, long Tick, long Total)[] lines) =>
        $"{lines.Length} refusal line(s): " + string.Join(", ", lines.Select(l => $"{(l.Peer is null ? "skipped" : $"peer {l.Peer}")} at tick {l.Tick} ({l.Total} in all)"));
}

/// <summary>
/// With a join deadline of 120 ticks, a connection that is welcomed but never sends its join is told "handshake timeout" and closed
/// at the deadline after its welcome, and the refusal is logged; a client that joined before it stays in town.
/// </summary>
public sealed class TownJoinDeadlineScenario : TownJoinScenario
{
    private const int Deadline = 120;
    private const string Token = "token_join_deadline_ann";
    private static readonly Regex TimeoutLine = new(@"refused JoinTimeout from peer (\d+) at tick (\d+)", RegexOptions.CultureInvariant);
    private Guid _hero;
    private ClientConnection? _joined;
    private ClientConnection? _idle;

    public override string Name => "town_join_deadline";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0, $$$"""{ "port": {port}, "store": "memory", "join_deadline_ticks": {{{Deadline}}} }""");
        Seed(s, 1, "ann", Token, "Hero", 3, 0, id => _hero = id);
        Connect(s, 2, "Joined", c => _joined = c);
        Join(s, 3, () => _joined!, Token, () => _hero);
        s.Check(4, "the first client joined the town", _ => _joined!.JoinResult is { Joined: true });
        Connect(s, 4, "Idle", c => _idle = c);
        s.WaitUntil(5, "the idle connection ended", _ => _idle!.Status is not ConnectionStatus.Connected, NetSeconds)
            .Check(6, "it heard the handshake timeout goodbye", _ => _idle!.Goodbye?.Reason == DisconnectReason.HandshakeTimeout
                ? true
                : throw new ScenarioFailure($"status {_idle.Status}, goodbye {_idle.Goodbye?.Reason.ToString() ?? "none"}"))
            .WaitUntil(6, "the server logged the join timeout", _ => Timeout() is not null, NetSeconds)
            .Check(7, $"the timeout names the idle peer, {Deadline} ticks or more after its welcome", ctx =>
            {
                var m = Timeout()!;
                var tick = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                ctx.Log($"idle peer {_idle!.Welcome!.PeerId} welcomed at server tick {_idle.Welcome.ServerTick}, timed out at {tick}; "
                    + $"the joined peer was welcomed at {_joined!.Welcome!.ServerTick}");
                return m.Groups[1].Value == _idle.Welcome.PeerId.ToString(CultureInfo.InvariantCulture)
                    && tick - _idle.Welcome.ServerTick >= Deadline && tick - _idle.Welcome.ServerTick < Deadline + 30;
            })
            .Check(7, "the joined client, welcomed earlier, is still connected", _ =>
                _joined!.Status == ConnectionStatus.Connected && _idle!.Welcome!.ServerTick > _joined.Welcome!.ServerTick)
            .Check(7, "only one join timeout was logged", _ => Server!.Lines.Count(l => TimeoutLine.IsMatch(l)) == 1)
            .WaitUntil(7, "the server holds the joined peer only", RoutineBecomes(() => Server!, "peer_count", "ok 1 1"), NetSeconds)
            .At(8, _ => _joined!.Quit(), "the joined client quits")
            .End(8);
    }

    private Match? Timeout() => Server!.Lines.Select(l => TimeoutLine.Match(l)).FirstOrDefault(m => m.Success);
}

/// <summary>
/// With one connection per address, a second client from the same address hears "server full" before any welcome and is
/// logged as an address-limit refusal; the first stays connected.
/// </summary>
public sealed class OnlineAddressLimitScenario : OnlineScenario
{
    private ServerProcess? _server;
    private ClientConnection? _first;
    private ClientConnection? _second;

    public override string Name => "online_address_limit";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p, """{ "port": {port}, "store": "memory", "max_peers_per_address": 1 }""");
        s.At(1, ctx =>
            {
                _first = AddClient(ctx, "First");
                _first.ConnectTo("127.0.0.1", _server!.Port);
            }, "connect the first client")
            .WaitUntil(1, "the first client is welcomed", _ => _first!.Status is ConnectionStatus.Connected
                || (_first.Status is not ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_first.Status}: {_first.StatusText}") : false), NetSeconds)
            .At(2, ctx =>
            {
                _second = AddClient(ctx, "Second");
                _second.ConnectTo("127.0.0.1", _server!.Port);
            }, "connect a second client from the same address")
            .WaitUntil(2, "the second client got an answer", _ => _second!.Status is not ConnectionStatus.Connecting, NetSeconds)
            .Check(3, "the second was turned away with server full, never welcomed", _ => _second!.Goodbye?.Reason == DisconnectReason.ServerFull && _second.Welcome is null
                ? true
                : throw new ScenarioFailure($"status {_second.Status}, goodbye {_second.Goodbye?.Reason.ToString() ?? "none"}"))
            .WaitUntil(3, "the server logged the address limit", _ => _server!.LineWith("refused AddressLimit") is not null, NetSeconds)
            .WaitUntil(3, "the server holds one joined peer", RoutineBecomes(() => _server!, "peer_count", "ok 1 1"), NetSeconds)
            .Check(4, "the first client is still connected", _ => _first!.Status == ConnectionStatus.Connected)
            .At(4, _ => _first!.Quit(), "the first client quits")
            .End(4);
    }
}
#endif
