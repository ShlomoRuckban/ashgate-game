#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the town presence scenarios: the game's presence node and the shown players.</summary>
public abstract class TownPresenceScenario : EnterWorldScenario
{
    protected static TownPresenceClient Presence(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName) ?? throw new ScenarioFailure("the town has no presence node");

    protected static Vector3 Spawn(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene?.GetNodeOrNull<Node3D>("SpawnPoint")?.GlobalPosition ?? throw new ScenarioSetupError("the town has no spawn point");

    protected static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    protected static Vector3 ParseVector(string text)
    {
        var parts = text.Split(',').Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        return parts.Length == 3 ? new Vector3(parts[0], parts[1], parts[2]) : new Vector3(parts[0], 0, parts[1]);
    }

    protected static ScenarioScript WaitBotPassed(ScenarioScript s, int frame, Func<BotProcess> bot) =>
        s.WaitUntil(frame, "the bot passed", _ => bot().Outcome == BotOutcome.Passed || (bot().Outcome != BotOutcome.Running
            ? throw new ScenarioFailure(bot().Describe()) : false), NetSeconds);
}

/// <summary>
/// The scenario's game and one bot in town: the bot appears with its name at the spawn point, then walks a fixed path (forward,
/// right, a jump, a dodge, a holstered sprint). The game's node of it passes the path's corner, shows it moving, airborne,
/// dodging (the dodge pose) and holstered, and reaches the bot's end pose within the interpolation delay plus two snapshots
/// of the bot getting there (real time; this game ticks faster than real time, so the delay it waits is shorter than in
/// play). The server took the bot's reports with 0 clamps, and the bot was shown the game's player. When the bot leaves,
/// its node goes.
/// </summary>
public sealed class TownTwoPlayersScenario : TownPresenceScenario
{
    private const string BotAccount = "bobo";
    private BotProcess? _bot;
    private Guid _botHero;
    private long _botId;
    private readonly List<(long Ms, PresencePose Pose, bool DodgePose)> _seen = [];
    private long? _reachedMs;
    private bool _walkShot, _landingShot;
    private int _dodgeTicks;

    public override string Name => "town_two_players";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 1, 0);
        Seed(s, 3, BotAccount, FakeAccountService.TokenOf(BotAccount), "Bo", 1, 0, id => _botHero = id);
        EnterTown(s, 4);
        s.At(5, ctx =>
        {
            // The first frame drawn with the bot's node visible: a missing interpolation reset streaks it in from the origin.
            Presence(ctx).Others.ChildEnteredTree += child =>
            {
                if (child is not RemotePlayer node) return;
                void Shown()
                {
                    if (!node.Visible) return;
                    node.VisibilityChanged -= Shown;
                    ctx.Screenshot("remote_first_frame");
                }
                node.VisibilityChanged += Shown;
            };
        }, "screenshot the first frame the bot's node is drawn");
        s.At(5, _ =>
        {
            _bot = BotProcess.Start("town_walk", out var error, Server!.Port, routineArgs:
                ["--account", BotAccount, "--character", _botHero.ToString(), "--name", "Bo", "--level", "1"]);
            if (_bot is null) ScenarioContext.SetupError(error ?? "the bot did not start");
        }, "start the bot entering the world as Bo");
        WaitForBot(s, 5, () => _bot!, "joined");
        s.At(6, _ => _botId = long.Parse(_bot!.Report("joined")!, CultureInfo.InvariantCulture), "note the bot's player id")
            .WaitUntil(6, "the bot is shown, named Bo, at the spawn point", ctx => Presence(ctx).Remote(_botId) is { Visible: true } r
                && r.CharacterName == "Bo" && r.NameLabel.Text == "Bo" && r.GlobalPosition.DistanceTo(Spawn(ctx)) < 0.05f, NetSeconds)
            .Check(7, "the game's own player is not shown to itself", ctx => !Presence(ctx).ShownIds.Contains(WorldEntry.PlayerId))
            .At(7, _ => _bot!.Signal(TownWalkBot.Walk), "let the bot walk")
            .WaitUntil(7, "the bot finished its walk", ctx =>
            {
                Record(ctx);
                // "shown" is the last line of the walk's report.
                if (_bot!.Report("shown") is not null) return true;
                if (_bot.Outcome != BotOutcome.Running) throw new ScenarioFailure($"{_bot.Describe()}, before it finished its walk");
                return false;
            }, NetSeconds)
            .WaitUntil(8, "the bot's node reached its end pose", ctx =>
            {
                Record(ctx);
                return _reachedMs is not null;
            }, NetSeconds)
            .At(9, ctx =>
            {
                var states = _bot!.Report("states") ?? "";
                foreach (var needed in new[] { "Airborne", "Dodging", "Grounded+holstered" })
                    if (!states.Split(',').Contains(needed)) ScenarioContext.SetupError($"the bot's walk never went {needed}: {states}");
                var tuning = Presence(ctx).Tuning;
                var lag = _reachedMs!.Value - long.Parse(_bot.Report("end_ms")!, CultureInfo.InvariantCulture);
                var most = (tuning.InterpolationDelayTicks + 2 * tuning.SnapshotIntervalTicks) * 1000.0 / PresenceRules.TicksPerSecond;
                ctx.Measured($"the node reached the bot's end pose {lag} ms after the bot (most {most:0} ms); {_seen.Count} poses seen");
                if (lag > most) ScenarioContext.Fail($"the node reached the end pose {lag} ms after the bot, over {most:0} ms");
            }, "the node followed within the interpolation delay plus two snapshots")
            .Check(9, "the node passed within 0.25 m of the path's corner", _ =>
            {
                var corner = ParseVector(_bot!.Report("corner")!);
                return _seen.Min(p => new Vector2(p.Pose.X - corner.X, p.Pose.Z - corner.Z).Length()) < 0.25f;
            })
            .Check(9, "the node showed the bot moving", _ => _seen.Any(p => p.Pose.State == PoseState.Moving))
            .Check(9, "the node showed the bot airborne", _ => _seen.Any(p => p.Pose.State == PoseState.Airborne))
            .Check(9, "the node showed the bot dodging, in the dodge pose", _ => _seen.Any(p => p.Pose.State == PoseState.Dodging && p.DodgePose))
            .Check(9, "the node showed the dodge pose only while dodging", _ => _seen.All(p => p.DodgePose == (p.Pose.State == PoseState.Dodging)))
            .Check(9, "the node showed the bot sprinting holstered", _ =>
                _seen.Any(p => p.Pose.State == PoseState.Moving && (p.Pose.Flags & PoseFlags.Holstered) != 0))
            .Check(9, "the bot was shown the game's player", _ => _bot!.Report("shown") == "1");
        WaitRoutine(s, 9, () => $"pose {_botId}", r => r.Split(' ') is ["ok", var x, var y, var z, _, _, var clamps]
            && clamps == "0" && new Vector3(F(x), F(y), F(z)).DistanceTo(ParseVector(_bot!.Report("end")!)) < 0.01f,
            "the server holds the bot at its end pose, with 0 clamps");
        s.At(10, _ => _bot!.Signal(LoginJoinBot.Leave), "let the bot leave");
        WaitForBot(s, 10, () => _bot!, "left", NetSeconds);
        s.WaitUntil(11, "the bot's node is gone", ctx => Presence(ctx).Remote(_botId) is null
            && Presence(ctx).Others.GetNodeOrNull(RemotePlayer.NodeName(_botId)) is null, NetSeconds)
            .Check(12, "no other player is shown", ctx => Presence(ctx).ShownIds.Count == 0);
        WaitRoutine(s, 12, () => "presence", r => r.Split(' ') is ["ok", "1", ..], "the town's presence holds the game's player only");
        WaitBotPassed(s, 13, () => _bot!);
        s.End(14);
    }

    // Screenshots of the bot's node (screenshot mode only), each taken a tick after the state was seen.
    private void Shoot(ScenarioContext ctx, RemotePlayer node, PresencePose pose)
    {
        if (!_walkShot && pose.State == PoseState.Moving && (pose.Flags & PoseFlags.Holstered) == 0
            && node.GlobalPosition.DistanceTo(Spawn(ctx)) > 1.5f)
        {
            _walkShot = true;
            ctx.Screenshot("remote_walk");
        }
        _dodgeTicks = node.ShowsDodgePose ? _dodgeTicks + 1 : 0;
        if (_dodgeTicks == 3) ctx.Screenshot("remote_dodge");
        if (!_landingShot && pose.State == PoseState.Landing)
        {
            _landingShot = true;
            ctx.Screenshot("remote_landing");
        }
    }

    private void Record(ScenarioContext ctx)
    {
        if (Presence(ctx).Remote(_botId) is not { ShownPose: { } pose } node) return;
        _seen.Add((NowMs(), pose, node.ShowsDodgePose));
        Shoot(ctx, node, pose);
        // The end pose is known only once the bot stood still for a while: the first pose seen there counts.
        if (_reachedMs is null && _bot!.Report("end") is { } text)
        {
            var end = ParseVector(text);
            var first = _seen.FindIndex(p => new Vector3(p.Pose.X, p.Pose.Y, p.Pose.Z).DistanceTo(end) < 0.005f);
            if (first >= 0) _reachedMs = _seen[first].Ms;
        }
    }

    private static float F(string text) => float.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>
/// A cheating client's reports in town: the game is in town, and a second connection joins and reports its player 40 m
/// away, ten times in a row. The server cuts each report back to the speed cap, holds the player well short of the target,
/// and the game shows the clamped pose. The burst is logged in one line; a clamp after the log interval logs a second line
/// that counts the clamps since the first.
/// </summary>
public sealed class TownPresenceClampScenario : TownPresenceScenario
{
    private const string Token = "token_presence_clamp_dee";
    private const float Teleport = 40;
    private ClientConnection? _cheat;
    private Guid _cheatHero;
    private long _cheatId;
    private uint _sequence;
    private Vector3 _spawn;
    private Vector3 _held;
    private readonly Stopwatch _sinceBurst = new();

    public override string Name => "town_presence_clamp";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "cyan", "Cyan", 1, 0);
        Seed(s, 3, "dee", Token, "Dee", 1, 0, id => _cheatHero = id);
        EnterTown(s, 4);
        s.At(5, ctx =>
            {
                // Under the root: the scene the scenario started in is gone.
                _cheat = new ClientConnection { Name = "Cheat" };
                ctx.Tree.Root.AddChild(_cheat);
                _cheat.TreeExiting += () => _cheat = null;
                _cheat.ConnectTo("127.0.0.1", Server!.Port);
                _spawn = Spawn(ctx);
            }, "connect the cheating client")
            .WaitUntil(5, "the cheating client is welcomed", _ => _cheat!.Status == ConnectionStatus.Connected, NetSeconds);
        Join(s, 6, () => _cheat!, Token, () => _cheatHero);
        s.Check(7, "the cheating client joined", _ => _cheat!.JoinResult is { Joined: true })
            .At(7, _ =>
            {
                _cheatId = _cheat!.JoinResult!.PlayerId;
                SendAt(_spawn, PoseState.Idle);
            }, "report the cheating player standing at the spawn point")
            .WaitUntil(7, "the game shows the cheating player at the spawn point", ctx =>
                Presence(ctx).Remote(_cheatId) is { Visible: true } r && r.GlobalPosition.DistanceTo(_spawn) < 0.02f, NetSeconds)
            .At(8, _ =>
            {
                for (var i = 0; i < 10; i++) SendAt(_spawn + new Vector3(Teleport, 0, 0), PoseState.Moving);
                _sinceBurst.Restart();
            }, $"report the player {Teleport} m away, ten times");
        WaitRoutine(s, 8, () => $"pose {_cheatId}", r =>
        {
            if (r.Split(' ') is not ["ok", var x, var y, var z, _, _, "10"]) return false;
            _held = new Vector3(F(x), F(y), F(z));
            return true;
        }, "the server clamped all ten reports");
        s.Check(9, "the server holds the player at most ten ticks of the ground cap from the spawn point, toward the target", _ =>
            {
                var t = new PresenceTuning();
                // The slack bank is spent once, plus what it refilled while the reports were in flight.
                var most = 10 * t.GroundSpeedCap * t.SpeedSlack / PresenceRules.TicksPerSecond + 2 * t.SlackDistance + 0.01f;
                var moved = _held - _spawn;
                return moved.X > 0 && moved.Length() <= most && Mathf.Abs(moved.Z) < 0.01f;
            })
            .WaitUntil(9, "the game shows the clamped pose", ctx =>
                Presence(ctx).Remote(_cheatId) is { } r && r.GlobalPosition.DistanceTo(_held) < 0.01f, NetSeconds)
            .Check(10, "the game never showed the player near the target", ctx =>
                Presence(ctx).Remote(_cheatId)!.GlobalPosition.DistanceTo(_spawn + new Vector3(Teleport, 0, 0)) > Teleport - 5)
            .Check(10, "the burst was logged in one line", _ => ClampLines().Count == 1)
            .WaitUntil(10, "the log interval passed (1.5 s real time)", _ => _sinceBurst.Elapsed.TotalSeconds >= 1.5, NetSeconds)
            .At(11, _ => SendAt(_spawn + new Vector3(Teleport, 0, 0), PoseState.Moving), "report the player far away once more");
        WaitRoutine(s, 11, () => $"pose {_cheatId}", r => r.Split(' ') is ["ok", _, _, _, _, _, "11"], "the server clamped it too");
        s.Check(12, "a second line counts the clamps since the first", _ => ClampLines() is [_, var second]
                && second.Contains("clamped 10 reports since the last line, 11 in all", StringComparison.Ordinal))
            .At(12, _ => _cheat?.QueueFree(), "close the cheating client")
            .End(13);
    }

    private List<string> ClampLines() =>
        Server!.Lines.Where(l => l.Contains($"player {_cheatId} {TownPresence.ClampLine}", StringComparison.Ordinal)).ToList();

    private void SendAt(Vector3 at, PoseState state) =>
        _cheat!.SendPoseReportForTest(new PoseReportMessage(++_sequence, new PresencePose(at.X, at.Y, at.Z, 0, state, PoseFlags.None),
            new ReportedInput(_sequence, 0, 0, 0, HeldButtons.None, 0, ValueList<ReportedPress>.Empty)));

    private static float F(string text) => float.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>
/// No combat in town (assumption 2): a level 5 character with Lunge on skillbar slot 1 and the launcher learned presses LMB,
/// RMB, S+LMB, skill key 1, Q (tapped and held), F in the air and a held LMB. The motor never attacks or guards, no hit
/// activation opens, and MP and Lunge's cooldown stay as they were. Space, Shift and the holstered sprint still work.
/// </summary>
public sealed class TownNoCombatScenario : TownPresenceScenario
{
    private const string Lunge = "warrior.lunge";
    private readonly HashSet<MotorState> _states = [];
    private MotorEvents _events;
    private int _begun;
    private int _mp;

    public override string Name => "town_no_combat";

    private static PlayerController Player => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "eve", "Eve", 5, 0, skills: $"warrior.launcher:2,{Lunge}:1", bar: $"1:{Lunge}");
        EnterTown(s, 4);
        s.Check(5, "the player can't fight here", _ => !Player.CombatAllowed)
            .WaitUntil(5, "Lunge is on slot 1 and ready, and MP is full", _ => Player.SkillProgress is { } p && p.Bar.SkillAt(1) == Lunge
                && p.User.Cooldowns.IsReady(Lunge) && p.User.Mp.Current == p.User.Mp.Max && p.User.Mp.CanPay(1), NetSeconds, setup: true)
            .At(6, _ =>
            {
                _begun = HitPipeline.Instance!.ActivationsBegun;
                _mp = Player.SkillProgress!.User.Mp.Current;
            }, "note the activations opened and the MP")
            .Tap(10, InputActions.AttackLeft)
            .Tap(30, InputActions.AttackRight)
            .Press(50, InputActions.MoveBack)
            .Tap(51, InputActions.AttackLeft)
            .Release(53, InputActions.MoveBack)
            .Tap(70, InputActions.Skill(1))
            .Tap(90, InputActions.Guard)
            .Press(110, InputActions.Guard)
            .Release(150, InputActions.Guard)
            .Tap(170, InputActions.Jump)
            .Tap(180, InputActions.DownAttack)
            .Press(240, InputActions.AttackLeft)
            .Release(300, InputActions.AttackLeft);
        for (var f = 6; f <= 330; f++) s.At(f, _ => Watch(), "watch the motor");
        s.Check(330, "the motor never attacked, used a skill or guarded", _ =>
                !_states.Contains(MotorState.Attacking) && !_states.Contains(MotorState.Guarding)
                && (_events & (MotorEvents.AttackStarted | MotorEvents.GuardStarted | MotorEvents.SkillStarted | MotorEvents.LauncherStarted)) == 0)
            .Check(330, "the jump for F left the ground", _ => _states.Contains(MotorState.Airborne))
            .Check(330, "no hit activation opened", _ => HitPipeline.Instance!.ActivationsBegun == _begun)
            .Check(330, "MP and Lunge's cooldown didn't change", _ => Player.SkillProgress!.User.Mp.Current == _mp
                && Player.SkillProgress.User.Cooldowns.IsReady(Lunge))
            .Tap(340, InputActions.Jump)
            .Check(345, "Space jumps", _ => Player.Motor.State == MotorState.Airborne)
            .Tap(400, InputActions.Dodge)
            .Check(403, "Shift dodges", _ => Player.Motor.State == MotorState.Dodging)
            .Tap(460, InputActions.Holster)
            .WaitUntil(461, "the weapons are stowed", _ => Player.Motor.Holstered, NetSeconds)
            .Press(462, InputActions.MoveForward)
            .Check(492, "the holstered sprint runs faster than the run", _ =>
                Player.Motor.State == MotorState.Grounded && new Vector2(Player.Motor.Velocity.X, Player.Motor.Velocity.Z).Length() > Player.RunSpeed + 0.5f)
            .Release(493, InputActions.MoveForward)
            .End(494);
    }

    private void Watch()
    {
        _states.Add(Player.Motor.State);
        _events |= Player.LastEvents;
    }
}

/// <summary>
/// The cost of town presence, for the PR (measured, not a pass condition beyond the sanity checks): 16 characters join on
/// their own connections, each reporting a pose walking a circle at 60 reports a second of real time. With 4 players and
/// then 16 it logs one client's ENet bytes a second received and sent (UDP payload, ENet's headers and acknowledgements
/// included) over 3 s, and the server's presence time a tick. It also logs the
/// snapshots a second the client got (the server sends 20, assumption 3) and those missing. It checks that the last one held
/// all the others, and that none went missing with 16 players: a slow runner sends fewer, but only a lost one leaves a gap
/// in the server's tick numbers (ENet's throttle dropped them before the server set it not to).
/// </summary>
public sealed class TownPresenceCostScenario : TownJoinScenario
{
    private const int Players = 16;
    private const double MeasureSeconds = 3;
    private readonly ClientConnection?[] _clients = new ClientConnection?[Players];
    private readonly Guid[] _heroes = new Guid[Players];
    private readonly uint[] _sequences = new uint[Players];
    private readonly Stopwatch _clock = new();
    private readonly Stopwatch _costClock = new();
    private long _reportsDue;
    private int _active;
    private int _snapshots;
    private int _lastSnapshotPlayers;
    private long? _lastSnapshotTick;
    private int _missing;
    private Stopwatch? _window;
    private (double Received, double Sent) _bytes;

    public override string Name => "town_presence_cost";

    public override void Build(ScenarioScript s)
    {
        // Sixteen joins from one address in a few seconds: over the default per-address cap.
        StartTown(s, 0, """{ "port": {port}, "store": "memory", "joins_per_address": 32 }""");
        for (var i = 0; i < Players; i++)
        {
            var n = i;
            Seed(s, 1, $"cost{n}", $"token_cost_{n}", $"Walker{n}", 1, 0, id => _heroes[n] = id);
        }
        for (var i = 0; i < Players; i++)
        {
            var n = i;
            Connect(s, 2, $"Walker{n}", c => _clients[n] = c);
        }
        s.At(2, _ =>
        {
            _clients[0]!.MessageReceived += m =>
            {
                if (m is not TownSnapshotMessage snapshot) return;
                _snapshots++;
                _lastSnapshotPlayers = snapshot.Players.Count;
                // The server sends one every 3 ticks: a bigger step is a snapshot sent and never handed on.
                if (_lastSnapshotTick is { } last && snapshot.ServerTick > last + 3) _missing += (int)((snapshot.ServerTick - last) / 3 - 1);
                if (_lastSnapshotTick is null || snapshot.ServerTick > _lastSnapshotTick) _lastSnapshotTick = snapshot.ServerTick;
            };
            _clock.Start();
        }, "count the first client's snapshots, and start the report clock");
        JoinSome(s, 3, 0, 4);
        Measure(s, 4, 4);
        JoinSome(s, 6, 4, Players);
        Measure(s, 7, Players);
        s.End(9);
    }

    private void JoinSome(ScenarioScript s, int frame, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            var n = i;
            Join(s, frame, () => _clients[n]!, $"token_cost_{n}", () => _heroes[n]);
        }
        s.At(frame, _ => _active = to, $"walk {to} players")
            .WaitUntil(frame, $"the first client is sent all {to - 1} others", _ =>
            {
                Walk();
                return _lastSnapshotPlayers == to - 1;
            }, NetSeconds);
    }

    private void Measure(ScenarioScript s, int frame, int players)
    {
        var snapshotsAtStart = 0;
        var missingAtStart = 0;
        var seconds = 0.0;
        var stats = "";
        (long Ticks, double Micros, long Tick) costAtStart = default, cost = default;
        AskCost(s, frame, c => costAtStart = c);
        s.At(frame, _ =>
            {
                _clients[0]!.TakeTransportBytesForTest();
                snapshotsAtStart = _snapshots;
                missingAtStart = _missing;
                _window = Stopwatch.StartNew();
            }, $"start measuring with {players} players")
            .WaitUntil(frame, $"{MeasureSeconds} s of real time with {players} players", _ =>
            {
                Walk();
                if (_window!.Elapsed.TotalSeconds < MeasureSeconds) return false;
                _bytes = _clients[0]!.TakeTransportBytesForTest();
                seconds = _window.Elapsed.TotalSeconds;
                return true;
            }, NetSeconds);
        AskCost(s, frame + 1, c => cost = c);
        WaitRoutine(s, frame + 1, () => $"peer_stats {_clients[0]!.JoinResult!.PlayerId}", r =>
        {
            if (!r.StartsWith("ok ", StringComparison.Ordinal)) return false;
            stats = r[3..];
            return true;
        }, "the server's ENet statistics of the first client");
        s.At(frame + 1, ctx =>
            {
                var rate = (_snapshots - snapshotsAtStart) / seconds;
                var perTick = (cost.Micros - costAtStart.Micros) / Math.Max(1, cost.Ticks - costAtStart.Ticks);
                var serverRate = (cost.Tick - costAtStart.Tick) / _costClock.Elapsed.TotalSeconds;
                ctx.Measured($"presence cost, {players} players: one client received {_bytes.Received / seconds:0} B/s and sent "
                    + $"{_bytes.Sent / seconds:0} B/s; {rate:0.0} snapshots a second of {_lastSnapshotPlayers} players; "
                    + $"the server's presence update {perTick:0.0} us a snapshot tick; the server ran {serverRate:0.0} ticks a second; "
                    + $"{_missing - missingAtStart} snapshots missing; server's ENet peer (loss/65536 throttle/32 limit rtt ms): {stats}");
                // The rate is only reported: on a slower runner the real-time window can see fewer, which is no fault of the town.
                if (_lastSnapshotPlayers != players - 1) ScenarioContext.Fail($"the last snapshot had {_lastSnapshotPlayers} players, not {players - 1}");
                if (players == Players && _missing > missingAtStart)
                    ScenarioContext.Fail($"{_missing - missingAtStart} snapshots sent to the first client never reached it");
            }, $"log the cost with {players} players");
    }

    // The server's presence update time so far: "<snapshot ticks> <microseconds>", from the presence routine.
    private void AskCost(ScenarioScript s, int frame, Action<(long, double, long)> keep) =>
        WaitRoutine(s, frame, () => "presence", r =>
        {
            if (r.Split(' ') is not ["ok", _, _, _, _, _, var ticks, var micros, var tick]) return false;
            keep((long.Parse(ticks, CultureInfo.InvariantCulture), double.Parse(micros, CultureInfo.InvariantCulture), long.Parse(tick, CultureInfo.InvariantCulture)));
            if (_costClock.IsRunning) _costClock.Stop(); else _costClock.Restart();
            return true;
        }, "the server's presence cost so far");

    // Every joined client reports the poses due by real time (60 a second), each walking its own circle at 3 m/s.
    private void Walk()
    {
        var due = (long)(_clock.Elapsed.TotalSeconds * PresenceRules.TicksPerSecond);
        // After a step that didn't walk (a join), go on from now rather than sending the missed reports in one burst.
        if (due - _reportsDue > 2) _reportsDue = due - 1;
        for (; _reportsDue < due; _reportsDue++)
        {
            var t = _reportsDue / (float)PresenceRules.TicksPerSecond;
            for (var i = 0; i < _active; i++)
            {
                var angle = t * 0.6f + i * Mathf.Tau / Players;
                var pose = new PresencePose(5 * Mathf.Cos(angle), 0, 8 + 5 * Mathf.Sin(angle), Mathf.Wrap(angle + Mathf.Pi / 2, -Mathf.Pi, Mathf.Pi),
                    PoseState.Moving, PoseFlags.None);
                _clients[i]!.SendPoseReport(new PoseReportMessage(++_sequences[i], pose,
                    new ReportedInput(_reportsDue, 0, 1, 0, HeldButtons.None, 0, ValueList<ReportedPress>.Empty)));
            }
        }
    }
}
#endif
