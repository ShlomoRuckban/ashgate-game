#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the bot routines: the bot's own client, connected to the server it was told to use.</summary>
public abstract class OnlineBotRoutine : BotRoutine
{
    protected const double NetSeconds = 20;

    protected ClientConnection? Client { get; private set; }

    /// <summary>On <paramref name="frame"/>: connects a client under the bot's conditions, then waits for the welcome.</summary>
    protected void Connect(ScenarioScript s, int frame) => s
        .At(frame, ctx =>
        {
            var (host, port) = Server();
            Client = new ClientConnection { Name = "BotClient", Conditions = Conditions() };
            ctx.Scene.AddChild(Client);
            // Served between paced frames too, so delays and pings aren't rounded to whole frames.
            Action service = Client.Service;
            ScenarioRunner.BetweenFrames += service;
            Client.TreeExiting += () => ScenarioRunner.BetweenFrames -= service;
            Client.ConnectTo(host, port);
        }, "connect to the server")
        .WaitUntil(frame, "the bot is welcomed", _ => Client!.Status is ConnectionStatus.Connected
            || (Client.Status is not ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {Client.Status}: {Client.StatusText}") : false), NetSeconds)
        .At(frame, _ => Report("connected", Client!.Welcome!.PeerId.ToString(CultureInfo.InvariantCulture)), "report the welcome");

    /// <summary>Says goodbye; the server then logs this bot's leave.</summary>
    protected void Quit(ScenarioScript s, int frame) => s.At(frame, _ => Client!.Quit(), "say goodbye");

    protected static string Ms(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
}

/// <summary>Connects, walks a two-leg path in the test room (W, then D) and reports each leg, then pings once and leaves.</summary>
public sealed class WalkPathBot : OnlineBotRoutine
{
    private const int FirstLeg = 1;
    private const int SecondLeg = 61;
    private const int Stop = 91;
    private const int ReportAt = 110;
    private readonly List<Vector3> _corners = [];

    public override string Name => "walk_path";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        Connect(s, 0);
        s.At(0, ctx => _corners.Add(ctx.Get<PlayerController>("Player").GlobalPosition), "note the start")
            .Press(FirstLeg, InputActions.MoveForward)
            .Release(SecondLeg, InputActions.MoveForward)
            .Press(SecondLeg, InputActions.MoveRight)
            .At(SecondLeg, ctx => _corners.Add(ctx.Get<PlayerController>("Player").GlobalPosition), "note the first corner")
            .Release(Stop, InputActions.MoveRight)
            .At(ReportAt, ctx =>
            {
                _corners.Add(ctx.Get<PlayerController>("Player").GlobalPosition);
                var legs = _corners.Zip(_corners.Skip(1), (a, b) => b - a).ToList();
                Report("legs", string.Join(" ", legs.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.X:0.00},{l.Z:0.00}"))));
                Report("status", Client!.Status.ToString());
            }, "report the path walked")
            .Check(ReportAt, "a ping can be sent", _ => Client!.SendPing())
            .WaitUntil(ReportAt, "the pong came back", _ => Client!.RoundTripMs is not null, NetSeconds)
            .At(ReportAt + 1, _ => Report("ping_ms", Ms(Client!.RoundTripMs!.Value)), "report the ping");
        Quit(s, ReportAt + 1);
        s.At(ReportAt + 2, _ => Report("done", "walk_path"), "report done").End(ReportAt + 2);
    }
}

/// <summary>
/// Connects and sends 20 pings one after another, reporting each round trip in real time. Then it says goodbye, reports
/// <c>bye_us</c>, when it sent the goodbye (its last packet) on the PC's shared clock (<see cref="Ashgate.Online.Testing.MachineClock"/>),
/// and keeps running until its connection closed, so the goodbye goes out as late as its conditions delay it.
/// </summary>
public sealed class PingRttBot : OnlineBotRoutine
{
    public const int Pings = 20;
    private readonly List<double> _rtts = [];
    private bool _waiting;
    private int _handedBetweenFrames;

    public override string Name => "ping_rtt";

    public override void Build(ScenarioScript s)
    {
        Connect(s, 0);
        s.At(1, _ => Client!.MessageReceived += m =>
            {
                if (ScenarioRunner.IsBetweenFrames) _handedBetweenFrames++;
                if (m is not Pong) return;
                _rtts.Add(Client.RoundTripMs ?? -1);
                _waiting = false;
            }, "watch the pongs")
            .WaitUntil(1, $"{Pings} pings came back one after another", _ =>
            {
                if (_rtts.Count >= Pings) return true;
                if (!_waiting && Client!.SendPing()) _waiting = true;
                return false;
            }, NetSeconds)
            .At(2, _ =>
            {
                Report("rtt_ms", string.Join(",", _rtts.Select(Ms)));
                Report("rtt_median_ms", Ms(Median(_rtts)));
                Report("handed_between_frames", _handedBetweenFrames.ToString(CultureInfo.InvariantCulture));
            }, "report the round trips")
            .At(2, _ =>
            {
                var sentUs = Ashgate.Online.Testing.MachineClock.NowUs();
                Client!.Quit();
                Report("bye_us", sentUs.ToString(CultureInfo.InvariantCulture));
            }, "say goodbye and note when")
            .WaitUntil(2, "the connection closed after the goodbye", _ => !Client!.TransportOpen, NetSeconds)
            .At(3, _ => Report("done", Name), "report done").End(3);
    }

    public static double Median(IReadOnlyList<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }
}

/// <summary>
/// Connects and sends 100 reliable pings (at most 8 waiting at a time), each with two unreliable probes next to it,
/// then reports the pongs in the order they arrived and what its network conditions dropped.
/// </summary>
public sealed class ReliableStreamBot : OnlineBotRoutine
{
    public const int Pings = 100;
    private const int Window = 8;
    private readonly List<uint> _arrived = [];
    private int _sent;

    public override string Name => "reliable_stream";

    public override void Build(ScenarioScript s)
    {
        Connect(s, 0);
        s.At(1, _ => Client!.MessageReceived += m =>
            {
                if (m is Pong pong) _arrived.Add(pong.Sequence);
            }, "watch the pongs")
            .WaitUntil(1, $"{Pings} pongs came back", _ =>
            {
                if (_arrived.Count >= Pings) return true;
                while (_sent < Pings && _sent - _arrived.Count < Window && Client!.SendPing())
                {
                    _sent++;
                    Client.SendUnreliableProbe();
                    Client.SendUnreliableProbe();
                }
                return false;
            }, NetSeconds)
            .At(2, _ =>
            {
                Report("pongs", string.Join(",", _arrived));
                var (unreliable, dropped) = Client!.ConditionedUnreliable;
                Report("unreliable", $"{unreliable} {dropped}");
                Report("refused", Client.RefusedPackets.ToString(CultureInfo.InvariantCulture));
            }, "report the stream");
        Quit(s, 2);
        s.At(3, _ => Report("done", Name), "report done").End(3);
    }
}

/// <summary>Connects and holds the connection until it ends (up to 90 s), then reports how it ended and the server's goodbye (or none).</summary>
public sealed class HoldBot : OnlineBotRoutine
{
    public override string Name => "hold";

    public override void Build(ScenarioScript s)
    {
        Connect(s, 0);
        s.WaitUntil(1, "the connection ends", _ => Client!.Status is not ConnectionStatus.Connected, 90)
            .At(2, _ =>
            {
                Report("ended", Client!.Status.ToString());
                Report("goodbye", Client.Goodbye?.Reason.ToString() ?? "none");
            }, "report the end")
            .End(2);
    }
}

/// <summary>
/// Connects, reports <c>held</c> and stops reading (<see cref="ClientConnection.HoldForTest"/>: ENet acknowledges nothing), as a
/// client whose process stalls, until its scenario signals <see cref="Release"/>; then reports <c>done</c>.
/// </summary>
public sealed class HoldSilentBot : OnlineBotRoutine
{
    public const string Release = "release";

    public override string Name => "hold_silent";

    public override void Build(ScenarioScript s)
    {
        Connect(s, 0);
        s.At(1, _ =>
            {
                Client!.HoldForTest = true;
                Report("held", "yes");
            }, "stop reading")
            .WaitUntil(1, $"the scenario's signal {Release}", _ => ScenarioRunner.HasSignal(Release), 90)
            .At(2, _ => Report("done", Name), "report done")
            .End(2);
    }
}

/// <summary>
/// Connects and floods the server with <see cref="PerFrame"/> unreliable probes a frame (600 a second, paced) until its scenario
/// signals <see cref="Stop"/>; then waits past the server's packet window, pings once and reports whether the pong came back
/// (the flood didn't cost it the connection), and leaves.
/// </summary>
public sealed class FloodBot : OnlineBotRoutine
{
    public const string Stop = "stop";
    public const int PerFrame = 10;
    /// <summary>
    /// The flood reports <c>progress &lt;sent&gt; &lt;frames&gt; &lt;ms&gt;</c> this often (real milliseconds since it began), so a
    /// stalled scenario can tell a starved bot: one pacing to real time floods 60 frames a second.
    /// </summary>
    public const int ProgressFrames = 60;
    private long _sent, _frames;
    private ulong _fromMs;

    public override string Name => "flood";

    public override void Build(ScenarioScript s)
    {
        Connect(s, 0);
        s.At(1, _ => Report("flooding", "yes"), "report the flood's start")
            .WaitUntil(1, $"the scenario's signal {Stop}", _ =>
            {
                if (ScenarioRunner.HasSignal(Stop)) return true;
                if (Client!.Status is not ConnectionStatus.Connected) throw new ScenarioFailure($"the connection ended mid-flood: {Client.Status}");
                for (var i = 0; i < PerFrame; i++)
                    if (Client.SendUnreliableProbe()) _sent++;
                if (_frames == 0) _fromMs = Time.GetTicksMsec();
                if (++_frames % ProgressFrames == 0)
                    Report("progress", string.Create(CultureInfo.InvariantCulture, $"{_sent} {_frames} {Time.GetTicksMsec() - _fromMs}"));
                return false;
            }, 90)
            .At(2, _ => Report("sent", _sent.ToString(CultureInfo.InvariantCulture)), "report the probes sent")
            // Past the server's packet window (60 ticks), so the ping is the new window's first packet.
            .Check(80, "a ping can be sent after the flood", _ => Client!.SendPing())
            .WaitUntil(80, "the pong came back", _ => Client!.RoundTripMs is not null, NetSeconds)
            .At(81, _ => Report("status", Client!.Status.ToString()), "report the connection");
        Quit(s, 81);
        s.At(82, _ => Report("done", Name), "report done").End(82);
    }
}

/// <summary>
/// Connects, then closes its client's transport under it as a socket error does (no disconnect signal), and reports
/// how the connection ended; it must end within 1 s.
/// </summary>
public sealed class TransportClosedBot : OnlineBotRoutine
{
    public override string Name => "transport_closed";

    public override void Build(ScenarioScript s)
    {
        Connect(s, 0);
        s.At(1, _ => Client!.CloseTransportForTest(), "close the transport under the client")
            .WaitUntil(1, "the connection ends", _ => Client!.Status is not ConnectionStatus.Connected, 1)
            .At(2, _ => Report("ended", Client!.Status.ToString()), "report the end")
            .End(2);
    }
}

/// <summary>
/// A second game of an account: logs in on the game's own login screen (the fake backend, listing <c>--character &lt;id&gt;</c>
/// as <c>--name</c> at <c>--level</c> for <c>--account</c>) and presses Enter world, so it joins through the client's join path.
/// It reports <c>joined &lt;player id&gt;</c>, then waits until the connection ends or its scenario signals <c>leave</c>.
/// Sent back by a goodbye, it reports <c>goodbye &lt;reason&gt;</c>, and two seconds later <c>after</c> with whether a join is
/// out again (it must not be after a replacement); on <c>leave</c> it says goodbye and reports <c>left</c>.
/// </summary>
public sealed class LoginJoinBot : BotRoutine
{
    public const string Leave = "leave";
    private const double NetSeconds = 20;
    private bool _sentBack;

    public override string Name => "login_join";
    public override string ScenePath => "res://scenes/Main.tscn";

    private static LoginScreen? Screen(ScenarioContext ctx) => ctx.Tree.CurrentScene?.GetNodeOrNull<LoginScreen>("LoginScreen");

    public override void Build(ScenarioScript s)
    {
        EnterWorld(s);
        s.At(3, ctx => Report("joined", Connection(ctx).JoinResult!.PlayerId.ToString(CultureInfo.InvariantCulture)), "report the join")
            .WaitUntil(3, $"sent back to the select view, or the scenario's signal {Leave}", ctx =>
            {
                if (ScenarioRunner.HasSignal(Leave)) return true;
                _sentBack = Screen(ctx) is { Shown: LoginScreen.View.Select } && !WorldEntry.InTown;
                return _sentBack;
            }, 120)
            .At(4, ctx =>
            {
                if (!_sentBack)
                {
                    Connection(ctx).Quit();
                    return;
                }
                Report("goodbye", Connection(ctx).Goodbye?.Reason.ToString() ?? "none");
                Report("message", Screen(ctx)!.SelectMessage.Text);
            }, "say goodbye on the signal, or report the goodbye heard")
            .At(124, ctx =>
            {
                if (_sentBack) Report("after", $"joining={Screen(ctx)?.Joining is not null} connecting={Connection(ctx).Status is ConnectionStatus.Connecting or ConnectionStatus.Connected}");
                else if (Connection(ctx).Status is not ConnectionStatus.Closed) ScenarioContext.Fail($"the goodbye didn't close the connection: {Connection(ctx).Status}");
                else Report("left", "yes");
            }, "report what came after")
            .End(125);
    }

    /// <summary>Frames 0 to 2: logs in with the command line's account and character and enters the world; the town is loaded on frame 3.</summary>
    public static void EnterWorld(ScenarioScript s)
    {
        var account = "";
        var name = "";
        var id = Guid.Empty;
        var level = 1;
        s.At(0, ctx =>
            {
                account = Arg("--account");
                name = Arg("--name");
                if (!Guid.TryParse(Arg("--character"), out id) || !int.TryParse(Arg("--level"), out level)) ScenarioContext.SetupError("--character must be a guid and --level a number");
                LoginSteps.Use(new FakeAccountService()).Seed(account, name, level, id: id);
                var (host, port) = Server();
                LoginSteps.UseServer(ctx, port, host);
                Connection(ctx).EnterWorldBudgetMs = LoginSteps.NoEnterWorldBudgetMs;
            }, "list the character in the fake account, and the server on the server view")
            .At(1, ctx => LoginSteps.LogIn(ctx, account), "log in and choose the server")
            .WaitUntil(1, "the select view shows the character with its item read done", ctx =>
                Screen(ctx) is { Shown: LoginScreen.View.Select, Busy: false, Selected: { } selected } screen && selected.Id == id
                && !screen.Summary.Text.Contains("reading"), NetSeconds, setup: true)
            .At(2, ctx => LoginSteps.Press(Screen(ctx)!.EnterWorldButton), "press Enter world")
            .WaitUntil(2, "the town is loaded with the player", ctx =>
                ctx.Tree.CurrentScene?.SceneFilePath == WorldEntry.TownScene && PlayerController.Local is { } p && p.IsNodeReady(), NetSeconds);
    }

    public static ClientConnection Connection(ScenarioContext ctx) =>
        WorldEntry.Connection(ctx.Tree) ?? throw new ScenarioSetupError("no OnlineConnection autoload");
}

/// <summary>
/// Enters the world as <see cref="LoginJoinBot"/> does and reports <c>joined</c>, waits for the signal <c>walk</c>, then walks a
/// fixed path in town: forward 1 s, right 0.5 s, a jump, a dodge, then holsters and sprints forward 0.5 s. It reports the
/// corner (<c>corner x,z</c>), the real time the dodge started (<c>dodge_ms</c>), the end pose once it stood still for half a
/// second (<c>end x,y,z</c>) with the real time it got there (<c>end_ms</c>), the motor states it went through, and how many
/// other players it was shown. On the signal <c>leave</c> it says goodbye and reports <c>left</c>.
/// </summary>
public sealed class TownWalkBot : BotRoutine
{
    public const string Walk = "walk";
    private const double NetSeconds = 20;
    private const int Go = 4;
    private const int Corner = Go + 60;
    private const int CornerEnd = Corner + 30;
    private const int JumpAt = CornerEnd + 20;
    private const int DodgeAt = JumpAt + 70;
    private const int HolsterAt = DodgeAt + 60;
    private const int SprintAt = HolsterAt + 40;
    private const int SprintEnd = SprintAt + 30;
    private const int SettleTicks = 30;
    private readonly HashSet<string> _states = [];
    private Vector3 _last;
    private long _lastMovedMs;
    private int _still;
    private bool _dodgeReported;

    public override string Name => "town_walk";
    public override string ScenePath => "res://scenes/Main.tscn";

    private static PlayerController Player() => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public override void Build(ScenarioScript s)
    {
        LoginJoinBot.EnterWorld(s);
        s.At(3, ctx => Report("joined", LoginJoinBot.Connection(ctx).JoinResult!.PlayerId.ToString(CultureInfo.InvariantCulture)), "report the join")
            .WaitUntil(3, $"the scenario's signal {Walk}", _ => ScenarioRunner.HasSignal(Walk), 120)
            .Press(Go, InputActions.MoveForward)
            .Release(Corner, InputActions.MoveForward)
            .Press(Corner, InputActions.MoveRight)
            .At(Corner, _ => Report("corner", Xz(Player().GlobalPosition)), "report the corner")
            .Release(CornerEnd, InputActions.MoveRight)
            .Tap(JumpAt, InputActions.Jump)
            .Tap(DodgeAt, InputActions.Dodge)
            .Tap(HolsterAt, InputActions.Holster)
            .Press(SprintAt, InputActions.MoveForward)
            .Release(SprintEnd, InputActions.MoveForward);
        // Every frame of the walk: the states gone through, the dodge's start and the last time the body moved.
        for (var f = Go; f <= SprintEnd + 1; f++)
            s.At(f, _ => Watch(), "watch the motor");
        s.WaitUntil(SprintEnd + 1, "the body stood still for half a second", _ =>
            {
                Watch();
                return _still >= SettleTicks;
            }, NetSeconds)
            .At(SprintEnd + 2, ctx =>
            {
                var p = Player().GlobalPosition;
                Report("end", string.Create(CultureInfo.InvariantCulture, $"{p.X:0.000},{p.Y:0.000},{p.Z:0.000}"));
                Report("end_ms", _lastMovedMs.ToString(CultureInfo.InvariantCulture));
                Report("states", string.Join(",", _states.Order(StringComparer.Ordinal)));
                var shown = ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.ShownIds.Count ?? -1;
                Report("shown", shown.ToString(CultureInfo.InvariantCulture));
            }, "report the end of the walk")
            .WaitUntil(SprintEnd + 2, $"the scenario's signal {LoginJoinBot.Leave}", _ => ScenarioRunner.HasSignal(LoginJoinBot.Leave), 120)
            .At(SprintEnd + 3, ctx => LoginJoinBot.Connection(ctx).Quit(), "say goodbye")
            .WaitUntil(SprintEnd + 3, "the connection closed", ctx => LoginJoinBot.Connection(ctx).Status is ConnectionStatus.Closed, NetSeconds)
            .At(SprintEnd + 4, _ => Report("left", "yes"), "report the leave")
            .End(SprintEnd + 4);
    }

    private void Watch()
    {
        var player = Player();
        var motor = player.Motor;
        _states.Add(motor.Holstered ? $"{motor.State}+holstered" : motor.State.ToString());
        if (motor.State == MotorState.Dodging && !_dodgeReported)
        {
            _dodgeReported = true;
            Report("dodge_ms", NowMs().ToString(CultureInfo.InvariantCulture));
        }
        var p = player.GlobalPosition;
        if (p.DistanceTo(_last) > 0.0005f)
        {
            _last = p;
            _lastMovedMs = NowMs();
            _still = 0;
        }
        else _still++;
    }

    private static string Xz(Vector3 p) => string.Create(CultureInfo.InvariantCulture, $"{p.X:0.000},{p.Z:0.000}");
}

/// <summary>Connects to nothing; reports that it started and then waits (up to 60 s), for a bot a self-test kills.</summary>
public sealed class IdleBot : BotRoutine
{
    public override string Name => "idle";

    public override void Build(ScenarioScript s) => s
        .At(0, _ => Report("started", "idle"), "report the start")
        .WaitUntil(1, "nothing (killed before this times out)", _ => false, 60)
        .End(1);
}

/// <summary>Reports that it started, runs 300 frames and reports how long they took in real time, for the check that a bot is paced.</summary>
public sealed class PaceBot : BotRoutine
{
    public const int Frames = 300;
    private ulong _startMs;

    public override string Name => "pace";

    private int _services;

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _startMs = Time.GetTicksMsec();
            ScenarioRunner.BetweenFrames += () => _services++;
            Report("started", "pace");
        }, "note the start, count the services between frames and report the start")
        .At(Frames, _ =>
        {
            Report("wall_ms", (Time.GetTicksMsec() - _startMs).ToString(CultureInfo.InvariantCulture));
            Report("services", _services.ToString(CultureInfo.InvariantCulture));
        }, "report the wall time and the services")
        .End(Frames);
}

/// <summary>Quits with exit code 0 on frame 1, without its routine's verdict, for the self-test that such a bot isn't a pass.</summary>
public sealed class QuitEarlyBot : BotRoutine
{
    public override string Name => "quit_early";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx => ctx.Tree.Quit(0), "quit without a verdict")
        .End(30);
}

/// <summary>
/// Reports <c>x</c> and passes, then exits with code 3, for the self-test that a bot which printed PASS but exited
/// with another code than 0 as its scenario ends still fails it.
/// </summary>
public sealed class PassThenCrashBot : BotRoutine
{
    public const int ExitCode = 3;

    public override string Name => "pass_then_crash";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            ctx.Tree.Root.AddChild(new PassThenCrashExitCode());
            Report("x", "1");
        }, "report x and set the exit code for the shutdown")
        .End(1);
}

/// <summary>Left on the root, so it exits the tree only at shutdown, after the runner's PASS line and its quit.</summary>
public sealed partial class PassThenCrashExitCode : Node
{
    public override void _ExitTree() => GetTree().Quit(PassThenCrashBot.ExitCode);
}

/// <summary>Reports <c>x</c> and fails a check on the same frame, for the self-test that a bot failing as its scenario ends still fails it.</summary>
public sealed class FailAtEndBot : BotRoutine
{
    public override string Name => "fail_at_end";

    public override void Build(ScenarioScript s) => s
        .At(1, _ => Report("x", "1"), "report x")
        .Check(1, "nothing (fails on purpose, scenario self-test)", _ => false)
        .End(2);
}

/// <summary>Fails a check described like an ERROR verdict, for the self-test that such a bot still counts as failed.</summary>
public sealed class FailLikeErrorBot : BotRoutine
{
    public override string Name => "fail_like_error";

    public override void Build(ScenarioScript s) => s
        .Check(1, "x: ERROR (y), fails on purpose (scenario self-test)", _ => false)
        .End(2);
}

/// <summary>Logs one engine error, for the self-test that a bot's engine error fails its scenario.</summary>
public sealed class EngineErrorBot : BotRoutine
{
    public override string Name => "engine_error";

    public override void Build(ScenarioScript s) => s
        .At(0, _ => GD.PushError("[bot] engine error logged on request (scenario self-test)"), "log an engine error")
        .End(5);
}
#endif
