#if DEBUG
using System;
using System.Globalization;
using System.Linq;
using Ashgate.Online.Testing;
using Ashgate.Steam;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Online scenarios with bots: extra headless clients running a <see cref="BotRoutine"/>, read by their reports.</summary>
public abstract class OnlineBotScenario : OnlineScenario
{
    /// <summary>One frame of a scenario run at 60 frames a second, in milliseconds (the plan's "± 2 ticks").</summary>
    protected const double TickMs = 1000.0 / 60;

    /// <summary>Starts a bot on <paramref name="frame"/>; a bot that can't be started is a setup ERROR.</summary>
    protected static void StartBot(ScenarioScript s, int frame, string routine, Action<BotProcess> keep, Func<int?>? port = null,
        NetworkConditions? conditions = null) =>
        s.At(frame, _ =>
        {
            var bot = BotProcess.Start(routine, out var error, port?.Invoke(), conditions);
            if (bot is null) ScenarioContext.SetupError(error ?? "the bot did not start");
            keep(bot);
        }, $"start a {routine} bot");

    /// <summary>
    /// Waits until the bot reports <paramref name="key"/>. A bot that ends first fails the wait at once with what
    /// happened to it (gone is never a pass). At the timeout, a bot that hasn't reported <c>connected</c> (welcomed by
    /// the server) or <c>started</c> (a routine that connects to nothing) yet is a setup ERROR; one that has, fails.
    /// </summary>
    protected static ScenarioScript WaitForReport(ScenarioScript s, int frame, Func<BotProcess> bot, string key, double seconds = BootSeconds) =>
        s.WaitUntil(frame, $"the bot reported {key}", _ => bot().ReportedOrFail(key, $"before it reported {key}"), seconds, setupWhile: () => bot().Report("connected") is null && bot().Report("started") is null);

    /// <summary>Waits until the bot exits on its own and checks that it passed.</summary>
    protected static ScenarioScript WaitForPass(ScenarioScript s, int frame, Func<BotProcess> bot) =>
        s.WaitUntil(frame, "the bot finished its routine", _ => bot().Outcome != BotOutcome.Running, NetSeconds)
            .Check(frame + 1, "the bot passed", _ => bot().Outcome == BotOutcome.Passed);

    protected static double[] Numbers(string? report) =>
        (report ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
}

/// <summary>A bot connects, walks a two-leg path and reports it; the scenario reads its report, and the bot and the server are both gone at the end.</summary>
public sealed class OnlineBotWalkScenario : OnlineBotScenario
{
    private ServerProcess? _server;
    private BotProcess? _bot;

    public override string Name => "online_bot_walk";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        StartBot(s, 1, "walk_path", b => _bot = b, () => _server!.Port);
        WaitForReport(s, 1, () => _bot!, "done");
        s.Check(2, "the bot was welcomed by the server", _ => int.TryParse(_bot!.Report("connected"), out var id) && id > 1)
            .Check(2, "the bot walked both legs of its path, the second one turned from the first", ctx =>
            {
                var legs = _bot!.Report("legs")!.Split(' ').Select(l => l.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray())
                    .Select(v => new Vector2(v[0], v[1])).ToArray();
                ctx.Log($"bot legs {_bot.Report("legs")}");
                return legs.Length == 2 && legs[0].Length() > 1 && legs[1].Length() > 1
                    && Mathf.Abs(Mathf.RadToDeg(legs[0].AngleTo(legs[1]))) is > 60 and < 120;
            })
            .Check(2, "the bot stayed connected while it walked, and saw its ping come back", _ =>
                _bot!.Report("status") == "Connected" && double.TryParse(_bot.Report("ping_ms"), CultureInfo.InvariantCulture, out var ms) && ms >= 0)
            .Check(2, "the bot didn't start Steam, for the bot-run reason", _ =>
                _bot!.LineWith($"{SteamHost.NotAvailableText} ({SteamHost.BotRunReason})") is not null);
        WaitForPass(s, 2, () => _bot!);
        s.WaitUntil(3, "the server logged the bot's goodbye", _ => _server!.LineWith("left (said goodbye)") is not null, NetSeconds)
            .At(4, _ => _server!.Send("quit"), "tell the server to quit")
            .WaitUntil(4, "the server process exited", _ => !OS.IsProcessRunning(_server!.Pid), NetSeconds)
            .Check(5, "the bot and the server processes are gone", _ =>
                !OS.IsProcessRunning(_bot!.Pid) && ChildProcess.IsGone(_bot.Pid) && !OS.IsProcessRunning(_server!.Pid) && ChildProcess.IsGone(_server.Pid))
            .End(5);
    }
}

/// <summary>
/// Two bots ping one server at the same time, one with no conditions and one with 50 ms of one-way delay: the delayed
/// bot's median ping is 100 ms ± 2 ticks, no delayed round trip is under 100 ms, and the 90th percentile is at most
/// 100 ms + 2 ticks. Each ping also waits up to one server tick for the pong. The difference between the two medians is
/// only printed: over 8 CI runs it spread from 90.4 to 114.5 ms, too wide to bound usefully. Each bot then says goodbye: the
/// server reads the delayed bot's goodbye no earlier than 50 ms after the bot sent it (a leave under latency).
/// </summary>
public sealed class OnlineBotDelayScenario : OnlineBotScenario
{
    private ServerProcess? _server;
    private BotProcess? _plain;
    private BotProcess? _delayed;

    public override string Name => "online_bot_delay";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        StartBot(s, 1, "ping_rtt", b => _plain = b, () => _server!.Port);
        StartBot(s, 1, "ping_rtt", b => _delayed = b, () => _server!.Port, new NetworkConditions(50, 0, 0, 274));
        WaitForReport(s, 1, () => _plain!, "done");
        WaitForReport(s, 1, () => _delayed!, "done");
        s.Check(2, $"each bot measured {PingRttBot.Pings} round trips", _ =>
                Numbers(_plain!.Report("rtt_ms")).Length == PingRttBot.Pings && Numbers(_delayed!.Report("rtt_ms")).Length == PingRttBot.Pings)
            .Check(2, "the delayed bot's link says 50 ms of one-way delay", _ => _delayed!.LineWith("test link conditions: delay 50 ms") is not null)
            .Check(2, "neither bot handed a message on between its frames (only on a tick, as a real client)", _ =>
                _plain!.Report("handed_between_frames") == "0" && _delayed!.Report("handed_between_frames") == "0")
            .At(2, ctx =>
            {
                var plain = Numbers(_plain!.Report("rtt_ms"));
                var delayed = Numbers(_delayed!.Report("rtt_ms"));
                ctx.Measured($"median round trip {PingRttBot.Median(delayed):0.0} ms delayed (90th percentile {Percentile90(delayed):0.0}, max {delayed.Max():0.0}), "
                    + $"{PingRttBot.Median(plain):0.0} ms without delay (max {plain.Max():0.0}); bounds 100 ± {2 * TickMs:0.0} ms");
            }, "print both medians and the delayed maximum")
            .Check(2, "no delayed round trip is under the 100 ms the delay adds", _ => Numbers(_delayed!.Report("rtt_ms")).Min() >= 100)
            .Check(2, "the delayed bot's 90th-percentile round trip is at most 100 ms + 2 ticks", _ => Percentile90(Numbers(_delayed!.Report("rtt_ms"))) <= 100 + 2 * TickMs)
            .Check(2, "the delayed bot's median ping is 100 ms ± 2 ticks", _ => Math.Abs(PingRttBot.Median(Numbers(_delayed!.Report("rtt_ms"))) - 100) <= 2 * TickMs);
        WaitForPass(s, 2, () => _plain!);
        WaitForPass(s, 3, () => _delayed!);
        // The server stamps a goodbye right after it logs the leave, in the same call.
        s.WaitUntil(4, "the server logged both bots' goodbyes", _ => _server!.Lines.Count(l => l.Contains("left (said goodbye)")) >= 2, NetSeconds)
            .At(5, _ => _delayedClock = AskRoutine(_server!, $"goodbye_clock {_delayed!.Report("connected")}"), "ask when the server read the delayed bot's goodbye")
            .WaitUntil(5, "the server answered", _ => RoutineReply(_server!, _delayedClock, "goodbye_clock") is not null, NetSeconds)
            .At(6, _ => _plainClock = AskRoutine(_server!, $"goodbye_clock {_plain!.Report("connected")}"), "ask when the server read the plain bot's goodbye")
            .WaitUntil(6, "the server answered", _ => RoutineReply(_server!, _plainClock, "goodbye_clock") is not null, NetSeconds)
            .At(7, ctx => ctx.Measured($"goodbye read {HeardAfterMs(_delayed!, _delayedClock):0.0} ms after the delayed bot sent it, "
                + $"{HeardAfterMs(_plain!, _plainClock):0.0} ms after the plain bot did"), "print when the server read each goodbye")
            .Check(7, "the server read the delayed bot's goodbye no earlier than the 50 ms delay after the bot sent it (its last packet)", _ =>
                HeardAfterMs(_delayed!, _delayedClock) >= 50)
            .End(7);
    }

    private int _delayedClock;
    private int _plainClock;

    /// <summary>When the server read <paramref name="bot"/>'s goodbye, in milliseconds after the bot sent it (both on the PC's shared clock).</summary>
    private double HeardAfterMs(BotProcess bot, int mark)
    {
        var reply = RoutineReply(_server!, mark, "goodbye_clock")!;
        if (!reply.StartsWith("ok ", StringComparison.Ordinal) || !long.TryParse(reply[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var heardUs))
            throw new ScenarioFailure($"the server's goodbye_clock answer: {reply}");
        return (heardUs - long.Parse(bot.Report("bye_us")!, CultureInfo.InvariantCulture)) / 1000.0;
    }

    /// <summary>The 18th of 20 sorted values: two late samples (scheduler stalls) pass, a share of late packets doesn't.</summary>
    private static double Percentile90(double[] values) => values.OrderBy(v => v).ElementAt((int)Math.Ceiling(0.9 * values.Length) - 1);
}

/// <summary>
/// A bot under a 10% drop of unreliable packets (with delay and jitter) sends 100 reliable pings and unreliable probes
/// next to them: every pong arrives, in order, while the drop took between half and twice its rate of the probes.
/// </summary>
public sealed class OnlineBotDropScenario : OnlineBotScenario
{
    private static readonly NetworkConditions Link = new(20, 10, 0.1, 274);
    private ServerProcess? _server;
    private BotProcess? _bot;

    public override string Name => "online_bot_drop";

    public override void Build(ScenarioScript s)
    {
        // The players' packet rate limit, not the scenario servers' higher one: the stream must fit under it.
        StartServer(s, 0, p => _server = p,
            $$"""{ "port": {port}, "store": "memory", "max_packets_per_window": {{Ashgate.Online.Sessions.OnlineLimits.DefaultMaxPacketsPerWindow}} }""");
        StartBot(s, 1, "reliable_stream", b => _bot = b, () => _server!.Port, Link);
        WaitForReport(s, 1, () => _bot!, "done");
        s.Check(2, $"all {ReliableStreamBot.Pings} reliable pongs arrived, in the order they were sent", ctx =>
            {
                var pongs = Numbers(_bot!.Report("pongs"));
                ctx.Log($"{pongs.Length} pongs; unreliable through the link and dropped: {_bot.Report("unreliable")}; refused by the bot: {_bot.Report("refused")}");
                return pongs.SequenceEqual(Enumerable.Range(1, ReliableStreamBot.Pings).Select(i => (double)i));
            })
            .Check(2, $"the drop took between {Link.UnreliableDropRate * 50:0}% and {Link.UnreliableDropRate * 200:0}% of the unreliable probes (rate {Link.UnreliableDropRate * 100:0}%)", _ =>
            {
                var parts = _bot!.Report("unreliable")!.Split(' ').Select(long.Parse).ToArray();
                var expected = parts[0] * Link.UnreliableDropRate;
                return parts[0] > 0 && parts[1] >= expected / 2 && parts[1] <= expected * 2;
            })
            .Check(2, "the bot refused nothing the server sent", _ => _bot!.Report("refused") == "0")
            .Check(2, "the server refused none of the stream for its packet rate", _ => _server!.LineWith("refused PacketRate") is null);
        WaitForPass(s, 2, () => _bot!);
        s.End(3);
    }
}

/// <summary>A bot killed mid-scenario is reported as gone, not as a pass, and its process is gone.</summary>
public sealed class OnlineBotKilledScenario : OnlineBotScenario
{
    private ServerProcess? _server;
    private BotProcess? _bot;

    public override string Name => "online_bot_killed";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        StartBot(s, 1, "hold", b => _bot = b, () => _server!.Port);
        WaitForReport(s, 1, () => _bot!, "connected");
        s.At(2, _ =>
            {
                _bot!.MayEndEarly = true;
                ScenarioChildren.Kill(_bot.Pid);
            }, "kill the bot mid-scenario")
            .WaitUntil(2, "the bot is no longer running", _ => _bot!.Outcome != BotOutcome.Running, NetSeconds)
            .Check(3, "the harness reports it as gone, not as a pass", ctx =>
            {
                var outcome = _bot!.Outcome;
                var text = _bot.Describe(outcome);
                ctx.Log(text);
                return outcome == BotOutcome.Gone && text.Contains("is gone", StringComparison.Ordinal);
            })
            .Check(3, "it never printed its routine's verdict or its last report", _ => _bot!.Verdict is null && _bot.Report("ended") is null)
            .Check(3, "the bot process is gone", _ => ChildProcess.IsGone(_bot!.Pid))
            .End(3);
    }
}

/// <summary>
/// The server quits under a connected bot: the bot's connection ends as lost with the server's shutdown goodbye, the
/// bot passes its routine, and no child logs an engine error.
/// </summary>
public sealed class OnlineBotServerQuitsScenario : OnlineBotScenario
{
    private ServerProcess? _server;
    private BotProcess? _bot;

    public override string Name => "online_bot_server_quits";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        StartBot(s, 1, "hold", b => _bot = b, () => _server!.Port);
        WaitForReport(s, 1, () => _bot!, "connected");
        s.At(2, _ => _server!.Send("quit"), "tell the server to quit");
        WaitForReport(s, 2, () => _bot!, "goodbye");
        s.Check(3, "the bot's connection ended as lost, with the server's shutdown goodbye", ctx =>
            {
                ctx.Log($"bot ended {_bot!.Report("ended")}, goodbye {_bot.Report("goodbye")}");
                return _bot.Report("ended") == nameof(Ashgate.Online.ConnectionStatus.Lost)
                    && _bot.Report("goodbye") == nameof(Ashgate.Online.Protocol.DisconnectReason.ServerShutdown);
            });
        WaitForPass(s, 3, () => _bot!);
        s.WaitUntil(4, "the server process exited", _ => !OS.IsProcessRunning(_server!.Pid), NetSeconds)
            .End(5);
    }
}

/// <summary>
/// A server routine sends a bot a goodbye and force-closes its connection in the same tick: the bot still hears the goodbye
/// (its connection ends as lost, with the goodbye's reason), since the server closes it after the goodbye instead, and the
/// server is left holding nothing.
/// </summary>
public sealed class OnlineForcedCloseGoodbyeScenario : OnlineBotScenario
{
    private ServerProcess? _server;
    private BotProcess? _bot;
    private int _mark;

    public override string Name => "online_forced_close_goodbye";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        StartBot(s, 1, "hold", b => _bot = b, () => _server!.Port);
        WaitForReport(s, 1, () => _bot!, "connected");
        s.At(2, _ => _mark = AskRoutine(_server!, $"goodbye_force_close {_bot!.Report("connected")} {nameof(Ashgate.Online.Protocol.DisconnectReason.Kicked)}"),
                "send the bot a goodbye and force-close it in the same tick")
            .WaitUntil(2, "the server sent it", _ => RoutineReply(_server!, _mark, "goodbye_force_close") is { } reply
                && (reply == "ok sent" ? true : throw new ScenarioFailure($"the routine answered {reply}")), NetSeconds);
        WaitForReport(s, 3, () => _bot!, "goodbye");
        s.Check(4, "the bot's connection ended as lost, with the goodbye's reason", ctx =>
            {
                ctx.Log($"bot ended {_bot!.Report("ended")}, goodbye {_bot.Report("goodbye")}");
                return _bot.Report("ended") == nameof(Ashgate.Online.ConnectionStatus.Lost)
                    && _bot.Report("goodbye") == nameof(Ashgate.Online.Protocol.DisconnectReason.Kicked);
            });
        WaitForPass(s, 4, () => _bot!);
        s.WaitUntil(5, "the server holds nothing for the bot", RoutineBecomes(() => _server!, "leftovers", "ok 0 0 0"), NetSeconds)
            .End(6);
    }
}

/// <summary>
/// As <see cref="OnlineForcedCloseGoodbyeScenario"/>, but the bot reads nothing, so it never acknowledges the goodbye: the server
/// holds the close for the leaving timeout, then forces it (its force-closed line) and is left holding nothing.
/// </summary>
public sealed class OnlineForcedCloseGoodbyeSilentScenario : OnlineBotScenario
{
    // Well past the leaving timeout (120 ticks, 2 s) and well before the dead-connection timeout would drop the peer instead.
    private const double ForcedWithinSeconds = 10;
    private ServerProcess? _server;
    private BotProcess? _bot;
    private int _mark;

    public override string Name => "online_forced_close_goodbye_silent";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        StartBot(s, 1, "hold_silent", b => _bot = b, () => _server!.Port);
        WaitForReport(s, 1, () => _bot!, "held");
        s.At(2, _ => _mark = AskRoutine(_server!, $"goodbye_force_close {_bot!.Report("connected")} {nameof(Ashgate.Online.Protocol.DisconnectReason.Kicked)}"),
                "send the held bot a goodbye and force-close it in the same tick")
            .WaitUntil(2, "the server sent it", _ => RoutineReply(_server!, _mark, "goodbye_force_close") is { } reply
                && (reply == "ok sent" ? true : throw new ScenarioFailure($"the routine answered {reply}")), NetSeconds)
            .Check(3, "the close is held for the goodbye, not forced at once", _ => _server!.CountLinesWith(ForcedLine()) == 0)
            .WaitUntil(3, "the server force-closed the bot after the leaving timeout", _ => _server!.CountLinesWith(ForcedLine()) == 1, ForcedWithinSeconds)
            .WaitUntil(4, "the server holds nothing for the bot", RoutineBecomes(() => _server!, "leftovers", "ok 0 0 0"), ForcedWithinSeconds)
            .At(5, _ => _bot!.Signal(HoldSilentBot.Release), "let the bot finish");
        WaitForPass(s, 5, () => _bot!);
        s.End(7);
    }

    private string ForcedLine() => $"peer {_bot!.Report("connected")} {Ashgate.Online.TownServer.ForceClosedLine}";
}

/// <summary>A bot whose transport closes without the disconnect signal (a socket error) ends its connection as lost.</summary>
public sealed class OnlineBotTransportClosedScenario : OnlineBotScenario
{
    private ServerProcess? _server;
    private BotProcess? _bot;

    public override string Name => "online_bot_transport_closed";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        StartBot(s, 1, "transport_closed", b => _bot = b, () => _server!.Port);
        WaitForReport(s, 1, () => _bot!, "ended");
        s.Check(2, "the bot's connection ended as lost", ctx =>
        {
            ctx.Log($"bot ended {_bot!.Report("ended")}");
            return _bot.Report("ended") == nameof(Ashgate.Online.ConnectionStatus.Lost);
        });
        WaitForPass(s, 2, () => _bot!);
        s.End(3);
    }
}

/// <summary>Expected to fail: a bot stopped by the scenario's end before its routine ended fails the scenario (it was never waited for).</summary>
public sealed class SelftestOnlineBotStoppedMidRoutineScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_stopped_mid_routine";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "stopped before its routine ended";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "idle", b => _bot = b);
        WaitForReport(s, 0, () => _bot!, "started");
        s.End(1);
    }
}

/// <summary>Expected to fail: a bot whose routine fails on the frame its scenario ends fails the scenario.</summary>
public sealed class SelftestOnlineBotFailAtEndScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_fail_at_end";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "failed: [bot] fail_at_end: FAIL (frame 1: check failed: nothing";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "fail_at_end", b => _bot = b);
        WaitForReport(s, 0, () => _bot!, "x");
        s.End(1);
    }
}

/// <summary>Expected to fail: a bot that prints PASS but exits with another code than 0 as its scenario ends fails the scenario.</summary>
public sealed class SelftestOnlineBotPassThenCrashScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_pass_then_crash";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => $"printed PASS but exited with code {PassThenCrashBot.ExitCode}";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "pass_then_crash", b => _bot = b);
        WaitForReport(s, 0, () => _bot!, "x");
        s.End(0);
    }
}

/// <summary>Expected to fail, not to end as an ERROR: a bot's FAIL whose check description reads like an ERROR verdict is still a FAIL.</summary>
public sealed class SelftestOnlineBotFailLikeErrorScenario : OnlineBotScenario
{
    public override string Name => "selftest_online_bot_fail_like_error";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "failed: [bot] fail_like_error: FAIL (";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "fail_like_error", _ => { });
        // Only the harness's own check can end this before the timeout.
        s.WaitUntil(0, "nothing (the harness fails the scenario first)", _ => false, BootSeconds)
            .End(1);
    }
}

/// <summary>Expected to fail: a bot that started but never reports what its scenario waits for (here, a key it never sends) fails at the timeout, not as a setup error.</summary>
public sealed class SelftestOnlineBotNeverReportsScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_never_reports";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "timed out after 5 s waiting for: the bot reported never_sent";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "idle", b => _bot = b);
        WaitForReport(s, 0, () => _bot!, "never_sent", seconds: 5);
        s.End(1);
    }
}

/// <summary>Expected to fail: a bot that goes away without passing fails its scenario, though nothing waits on it.</summary>
public sealed class SelftestOnlineBotGoneScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_gone";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "is gone (exit code -1)";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "idle", b => _bot = b);
        WaitForReport(s, 0, () => _bot!, "started");
        s.At(1, _ => ScenarioChildren.Kill(_bot!.Pid), "kill the bot without allowing it")
            // Only the harness's own check can end this before the timeout.
            .WaitUntil(1, "nothing (the harness fails the scenario first)", _ => false, NetSeconds)
            .End(2);
    }
}

/// <summary>Expected to fail: an engine error a bot logs fails its scenario (the bot may end; only the error check is left).</summary>
public sealed class SelftestOnlineBotErrorScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_error";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "engine error logged on request";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "engine_error", b =>
        {
            _bot = b;
            b.MayEndEarly = true;
        });
        s.WaitUntil(0, "the bot ended", _ => _bot!.Outcome != BotOutcome.Running, BootSeconds)
            .End(1);
    }
}

/// <summary>A bot runs paced to real time: 300 frames take between 4.5 s and 6 s (5 s at 60 frames a second).</summary>
public sealed class OnlineBotPacingScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "online_bot_pacing";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "pace", b => _bot = b);
        WaitForReport(s, 0, () => _bot!, "wall_ms");
        // 5 s at 60 frames a second (4997 ms measured); the 6 s cap is an estimate with room for slow frames, and 30 Hz takes 10 s.
        s.Check(1, $"{PaceBot.Frames} bot frames took between 4.5 s and 6 s of real time", ctx =>
        {
            ctx.Log($"{PaceBot.Frames} bot frames took {_bot!.Report("wall_ms")} ms");
            return long.Parse(_bot.Report("wall_ms")!, CultureInfo.InvariantCulture) is >= 4500 and <= 6000;
        })
            // About 16 at 1 ms slices; a sleep rounded up to a whole frame (a coarse system timer) would give about 1.
            .Check(1, "the bot served its connections at least 4 times a frame while it waited", ctx =>
            {
                ctx.Log($"{_bot!.Report("services")} services between {PaceBot.Frames} frames");
                return long.Parse(_bot.Report("services")!, CultureInfo.InvariantCulture) >= 4 * PaceBot.Frames;
            });
        WaitForPass(s, 1, () => _bot!);
        s.End(2);
    }
}

/// <summary>A bot stops on its own when its parent process exits: its routine fails with the parent's exit, and its process is gone.</summary>
public sealed class OnlineBotParentExitScenario : OnlineBotScenario
{
    private int _parentPid = -1;
    private BotProcess? _bot;

    public override string Name => "online_bot_parent_exit";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _ =>
        {
            // A stand-in parent that only waits: killing it plays a test run killed from outside.
            _parentPid = OperatingSystem.IsWindows()
                ? OS.CreateProcess("C:/Windows/System32/waitfor.exe", ["/t", "300", "AshgateScenarioNeverSignalled"])
                : OS.CreateProcess("sleep", ["300"]);
            if (_parentPid <= 0) ScenarioContext.SetupError("could not start the stand-in parent");
            ScenarioChildren.AddOther(_parentPid, "stand-in parent");
            _bot = BotProcess.Start("idle", out var error, parentPid: _parentPid);
            if (_bot is null) ScenarioContext.SetupError(error ?? "the bot did not start");
            _bot.MayEndEarly = true;
        }, "start an idle bot whose parent is a stand-in process");
        WaitForReport(s, 0, () => _bot!, "started");
        s.At(1, _ => ScenarioChildren.Kill(_parentPid), "kill the stand-in parent")
            // Its process, not only its verdict: the FAIL line is read before the bot has shut down.
            .WaitUntil(1, "the bot ended", _ => !_bot!.Running, NetSeconds)
            .Check(2, "it ended because its parent exited", ctx =>
            {
                var outcome = _bot!.Outcome;
                ctx.Log(_bot.Describe(outcome));
                return outcome == BotOutcome.Failed && _bot.Verdict!.Contains($"the parent process {_parentPid} exited", StringComparison.Ordinal);
            })
            .Check(2, "the bot process is gone", _ => ChildProcess.IsGone(_bot!.Pid))
            .End(2);
    }
}

/// <summary>Expected to fail: a bot that quits with exit code 0 but without its routine's verdict is gone, not a pass.</summary>
public sealed class SelftestOnlineBotQuitEarlyScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_quit_early";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "is gone (exit code 0)";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "quit_early", b => _bot = b);
        // Only the harness's own check can end this before the timeout, with "is gone (exit code 0)".
        s.WaitUntil(0, "nothing (the harness fails the scenario first)", _ => false, BootSeconds)
            .End(1);
    }
}

/// <summary>Expected to fail: a bot that exits without its verdict just before its scenario ends is gone, not a pass.</summary>
public sealed class SelftestOnlineBotDiesAtEndScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_dies_at_end";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "is gone (exit code 0)";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "quit_early", b => _bot = b);
        s.WaitUntil(0, "the bot process exited", _ => !_bot!.Running, 20)
            .End(1);
    }
}

/// <summary>Expected to end as an ERROR: a bot that can't set up its routine (here, no server to connect to) makes its scenario a setup error.</summary>
public sealed class SelftestOnlineBotSetupErrorScenario : OnlineBotScenario
{
    private BotProcess? _bot;

    public override string Name => "selftest_online_bot_setup_error";
    public override bool ExpectSetupError => true;
    public override string ExpectedErrorDetail =>
        $"couldn't set up its routine: [bot] walk_path: ERROR (frame 0: connect to the server: this routine needs {BotArgs.Connect} <host>:<port>)";

    public override void Build(ScenarioScript s)
    {
        StartBot(s, 0, "walk_path", b => _bot = b);
        s.WaitUntil(0, "nothing (the harness ends the scenario first)", _ => false, BootSeconds)
            .End(1);
    }
}
#endif
