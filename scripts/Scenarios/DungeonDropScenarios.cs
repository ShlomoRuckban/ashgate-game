#if DEBUG
using System;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Hosting;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Shared parts of the drop scenarios: Ana (the game) and Bo (a bot connection) in one dungeon process, the dungeon's own state
/// asked until it reads as expected, the town's party of Ana, and Bo's way back through the town (routed with a fresh token).
/// </summary>
public abstract class DungeonDropScenario : DungeonLeaveScenario
{
    /// <summary>
    /// The latest a silent connection is dropped, in ms after it went silent. ENet checks its timeout only when a resend falls due,
    /// and its resends back off by doubling, so the drop lands between the dead-connection timeout and about twice it (measured:
    /// 9.5 to 20.1 s, CI and load here included); the 2 s cover the first resend's delay and the keep-alive ping's interval.
    /// </summary>
    private protected const int SilentDropMaxMs = 2 * ServerConfig.DefaultDeadConnectionTimeoutMs + 2000;

    /// <summary>The wait for a silent connection's drop: <see cref="SilentDropMaxMs"/> with 8 s to spare (estimate) for a slow runner.</summary>
    private protected const double SilentDropSeconds = SilentDropMaxMs / 1000.0 + 8;

    private protected long _anaDungeonId, _boDungeonId;
    private DungeonHandoffMessage? _routed;

    /// <summary>Frame 16: notes the dungeon player ids Ana and Bo play under.</summary>
    private protected void NoteDungeonIds(ScenarioScript s) =>
        s.At(16, _ =>
        {
            _anaDungeonId = AnaId;
            _boDungeonId = _bo.Connection!.JoinResult!.PlayerId;
        }, "note the dungeon's player ids");

    /// <summary>The dungeon's routine answer ("ok ..." or "failed ...") in its process's first line after <paramref name="mark"/>, or null.</summary>
    private string? DungeonReplyAfter(int mark, string routine)
    {
        var prefix = $"{DungeonRoutines.ReplyPrefix} {routine} ";
        var line = Server!.Lines.Skip(mark).FirstOrDefault(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal) && l.Contains(prefix, StringComparison.Ordinal));
        return line?[(line.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length)..];
    }

    /// <summary>Asks the dungeon <paramref name="routine"/> (built when asked) again after each answer until one passes <paramref name="accept"/>.</summary>
    private protected void WaitDungeon(ScenarioScript s, int frame, Func<string> routine, Func<string, bool> accept, string description, double seconds = NetSeconds)
    {
        var mark = -1;
        var name = "";
        s.WaitUntil(frame, description, _ =>
        {
            if (mark >= 0 && DungeonReplyAfter(mark, name) is { } reply)
            {
                if (accept(reply)) return true;
                mark = -1;
            }
            if (mark < 0)
            {
                var command = routine();
                name = command.Split(' ')[0];
                mark = AskRoutine(Server!, $"dungeon_routine {InstanceId} {command}");
            }
            return false;
        }, seconds);
    }

    /// <summary>The town's party of Ana as <c>party_of</c> answers it, after its party id: "ana:place:dropped bo:place:dropped".</summary>
    private protected void WaitParty(ScenarioScript s, int frame, Func<string, bool> accept, string description) =>
        WaitRoutine(s, frame, () => $"party_of {_anaTownId}", r => r.StartsWith("ok ", StringComparison.Ordinal) && accept(string.Join(' ', r.Split(' ').Skip(2))), description);

    /// <summary>The dungeon's entry: its scene's Player node (it has no SpawnPoint).</summary>
    private protected static readonly Vector3 Entry = new(0, 0, 22);

    /// <summary>The first three numbers of a "presence" answer ("ok &lt;x&gt; &lt;y&gt; &lt;z&gt; ..."), or null.</summary>
    private protected static Vector3? Pose(string reply) =>
        reply.Split(' ') is ["ok", var x, var y, var z, ..] ? new Vector3(P(x), P(y), P(z)) : null;

    private protected static Vector3 At(PresencePose pose) => new(pose.X, pose.Y, pose.Z);

    private static float P(string text) => float.Parse(text, CultureInfo.InvariantCulture);

    /// <summary>"<ticks left>" of a <c>window</c> answer for a player held dropped (1) or connected (0), or null.</summary>
    private protected static long? WindowLeft(string reply, bool dropped) =>
        reply.Split(' ') is ["ok", var left, var flag] && flag == (dropped ? "1" : "0") ? long.Parse(left, CultureInfo.InvariantCulture) : null;

    /// <summary>
    /// From <paramref name="frame"/> (4 frames): Bo's old connection goes, a new one joins the town as Bo, the town routes it back to
    /// the dungeon with a fresh token, and it joins the dungeon with it: the same player in the same run, nothing read.
    /// </summary>
    private protected void ReconnectBo(ScenarioScript s, int frame)
    {
        s.At(frame, _ =>
            {
                _bo.Connection?.QueueFree();
                _routed = null;
            }, "Bo's old connection is gone")
            .At(frame + 1, ctx => _bo.Connect(ctx, Server!.Port), "Bo's game connects to the town again")
            .WaitUntil(frame + 1, "the town welcomed Bo", _ => _bo.Connection?.Status == ConnectionStatus.Connected, NetSeconds)
            .Check(frame + 2, "Bo's town join is sent", _ => _bo.Connection!.SendJoin(_bo.Token, _bo.Character))
            .WaitUntil(frame + 2, "the town routed it back to the dungeon: its port and a fresh token, no join result", _ =>
                (_routed = _bo.Connection!.Handoff) is { Address: "" } h && h.Port == DungeonPort && h.Token != _boHandoff!.Token && _bo.Connection.JoinResult is null, NetSeconds)
            .At(frame + 3, _ => _bo.Connection!.Hop("127.0.0.1", _routed!.Port), "Bo's connection hops to the dungeon")
            .WaitUntil(frame + 3, "the dungeon welcomed Bo", _ => _bo.Connection!.Status == ConnectionStatus.Connected, NetSeconds)
            .Check(frame + 3, "Bo's dungeon join is sent with the fresh token", _ => _bo.Connection!.SendJoinDungeon(_bo.Character, _routed!.Token))
            .WaitUntil(frame + 3, "the dungeon let Bo in", _ => _bo.Connection!.JoinResult is { Joined: true, CharacterName: "Bo" }, NetSeconds)
            .Check(frame + 4, "as the player he was in the same run", _ => _bo.Connection!.JoinResult!.PlayerId == _boDungeonId)
            .WaitUntil(frame + 4, "the dungeon took him back within his window, reading nothing", _ =>
                DungeonLogged($"player {_boDungeonId} is back within its reconnect window") && DungeonLogged($"as player {_boDungeonId} again (resumed, nothing read)"), NetSeconds);
    }

    /// <summary>From <paramref name="frame"/> (3 frames): Ana uses Leave run and her game joins the town again on its own.</summary>
    private protected static void AnaLeavesRun(ScenarioScript s, int frame)
    {
        OpenMenuWithLeaveRun(s, frame);
        s.At(frame + 2, ctx => LoginSteps.Press(Menu(ctx).LeaveRunButton), "Ana presses Leave run")
            .WaitUntil(frame + 2, "Ana's game joined the town again on its own", BackInTown, NetSeconds);
    }
}

/// <summary>
/// Bo's packets stop in the dungeon: his connection sends and acknowledges nothing, as a pulled cable's does. The dungeon process
/// drops him once ENet's own peer timeout ends the connection (the dead-connection timeout, set to 15 s here, to about twice
/// it, see <see cref="DungeonDropScenario.SilentDropMaxMs"/>; ENet's default took 7.4 to 10.1 s under load here), keeps him
/// for his reconnect window, and the town's party marks him dropped; the run goes on with Ana connected. Bo's game then joins
/// the town again: the town routes the join back to the dungeon with a fresh token, and the dungeon takes him back as the same
/// player in the same run, reading nothing; his party mark goes. Bo is sent back and Ana leaves with Leave run; the dungeon
/// exits cleanly.
/// </summary>
public sealed class DungeonDropReconnectScenario : DungeonDropScenario
{
    // Far from ENet's default drop, which also lands on a resend: 7.4 to 10.1 s under load here, so a 10 s timeout can't be told
    // from it. The drop lands from the timeout to about twice it (measured up to 29.1 s), as SilentDropMaxMs has it.
    private const int Timeout = 15_000;
    private const int DropMaxMs = 2 * Timeout + 2000;
    // The check only tells the timeout from ENet's default, so its upper end is the wait's own length, not DropMaxMs.
    private const int DropWaitMs = DropMaxMs + 8000;
    private ulong _silentAtMs, _droppedAfterMs;

    public override string Name => "dungeon_drop_reconnect";

    protected override string ExtraConfig => $", \"dead_connection_timeout_ms\": {Timeout}";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        WaitDungeon(s, 16, () => $"window {_bo.Character}", r => WindowLeft(r, dropped: false) == DungeonPlayers.DefaultReconnectWindowTicks,
            "Bo is connected with his whole reconnect window left");
        s.At(17, _ =>
            {
                _bo.Connection!.HoldForTest = true;
                _silentAtMs = Time.GetTicksMsec();
            }, "Bo's packets stop: his connection sends and acknowledges nothing")
            .WaitUntil(17, "the dungeon dropped Bo once his connection was ended for its silence", _ =>
            {
                if (!DungeonLogged($"player {_boDungeonId} dropped; held for {DungeonPlayers.DefaultReconnectWindowTicks} more ticks")) return false;
                _droppedAfterMs = Time.GetTicksMsec() - _silentAtMs;
                return true;
            }, DropWaitMs / 1000.0)
            .At(18, ctx => ctx.Log($"Bo was dropped {_droppedAfterMs} ms after his packets stopped"), "log how long the drop took")
            .Check(18, "it took at least the configured dead-connection timeout (15 s), not ENet's default (7.4 to 10.1 s under load here)",
                _ => _droppedAfterMs is >= Timeout - 500 and < DropWaitMs);
        WaitParty(s, 18, m => m == $"{_anaTownId}:Dungeon:0 {_boTownId}:Dungeon:1", "the town's party shows Bo dropped and Ana not");
        WaitDungeon(s, 18, () => "run_state", r => r == "ok 0 1 none", "the run goes on, not paused: Ana is connected, Bo dropped");
        ReconnectBo(s, 19);
        WaitParty(s, 23, m => m == $"{_anaTownId}:Dungeon:0 {_boTownId}:Dungeon:0", "the town's party shows Bo back");
        WaitDungeon(s, 23, () => $"window {_bo.Character}", r => WindowLeft(r, dropped: false) is > 0 and < DungeonPlayers.DefaultReconnectWindowTicks,
            "Bo is connected again with less of his window left");
        WaitDungeon(s, 23, () => "run_state", r => r == "ok 0 0 none", "nobody is dropped");
        WaitRoutine(s, 24, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        s.WaitUntil(24, "the dungeon sent Bo back: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds);
        AnaLeavesRun(s, 25);
        WaitInstanceEnded(s, 28);
        s.At(29, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(30);
    }
}

/// <summary>
/// Bo comes back from four drops with the state the dungeon held (plan assumption 5). He reports a step away from the entry; his
/// packets stop, the dungeon drops him after the dead-connection timeout, and his routed return starts at that pose (its start pose
/// message), living. A routine then moves his held pose off the floor; after a goodbye his return starts at the dungeon's entry. A
/// routine then holds him dead with 2 revives left at a pose on the floor; after a goodbye he comes back dead there with 2 revives
/// left. A routine then holds him out off the floor; after a goodbye his body stays there, out, with no floor check. Each living
/// return, the dungeon holds him at the pose it sent. Bo is sent back and Ana leaves with Leave run; the dungeon exits.
/// </summary>
public sealed class DungeonReconnectStateScenario : DungeonDropScenario
{
    // A pose 40 m to the side of every floor, and one on the entrance hall's floor.
    private static readonly Vector3 OffFloor = new(40, 0, 0);
    private static readonly Vector3 OnFloor = new(1, 0, 19.5f);
    private const float OnFloorYaw = 1.2f;
    private Vector3 _held;

    public override string Name => "dungeon_reconnect_state";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.Check(17, "Bo reports a step away from the entry", _ => _bo.Connection!.SendPlayerReport(BotReports.Report(_bo.Connection, 1,
            new PresencePose(1.2f, 0, 20.4f, 0.8f, PoseState.Moving, PoseFlags.None))));
        WaitDungeon(s, 17, () => $"presence {_bo.Character}", r =>
        {
            if (Pose(r) is not { } at || at.DistanceTo(Entry) < 1) return false;
            _held = at;
            return true;
        }, "the dungeon holds Bo's reported pose, away from the entry");

        s.At(18, ctx =>
            {
                ctx.Log(FormattableString.Invariant($"the dungeon holds Bo at ({_held.X:0.###}, {_held.Y:0.###}, {_held.Z:0.###})"));
                _bo.Connection!.HoldForTest = true;
            }, "Bo's packets stop")
            .WaitUntil(18, "the dungeon dropped Bo once his connection was ended for its silence", _ => DropCount() == 1, SilentDropSeconds);
        ReconnectBo(s, 19);
        s.WaitUntil(23, "Bo's new connection has its start pose", _ => _bo.Connection!.StartPose is not null, NetSeconds)
            .Check(23, "Bo is back at the pose he dropped at, living", _ => _bo.Connection!.StartPose is { Life: StartLife.Living, RevivesLeft: null } start && At(start.Pose).DistanceTo(_held) < 0.01f)
            .WaitUntil(23, "the dungeon logged it", _ => DungeonLogged($"player {_boDungeonId} comes back at its held pose"), NetSeconds);
        WaitDungeon(s, 23, () => $"presence {_bo.Character}", r => Pose(r) is { } at && at.DistanceTo(_held) < 0.01f, "the dungeon holds him there");

        WaitDungeon(s, 24, () => $"place {_bo.Character} {F(OffFloor.X)} {F(OffFloor.Y)} {F(OffFloor.Z)} 0", r => r == "ok placed", "a routine moves Bo's held pose off the floor");
        s.At(25, _ => _bo.Connection!.Quit(), "Bo's game says goodbye")
            .WaitUntil(25, "the dungeon dropped Bo again", _ => DropCount() == 2, NetSeconds);
        ReconnectBo(s, 26);
        s.WaitUntil(30, "Bo's new connection has its start pose", _ => _bo.Connection!.StartPose is not null, NetSeconds)
            .Check(30, "Bo is back at the dungeon's entry, living", _ => _bo.Connection!.StartPose is { Life: StartLife.Living } start && At(start.Pose).DistanceTo(Entry) < 0.01f)
            .WaitUntil(30, "the dungeon logged that his pose had no floor below it", _ => DungeonLogged($"player {_boDungeonId}'s held pose (40, 0, 0) has no floor within"), NetSeconds);
        WaitDungeon(s, 30, () => $"presence {_bo.Character}", r => Pose(r) is { } at && at.DistanceTo(Entry) < 0.01f, "the dungeon holds him at the entry");

        WaitDungeon(s, 31, () => $"place {_bo.Character} {F(OnFloor.X)} {F(OnFloor.Y)} {F(OnFloor.Z)} {F(OnFloorYaw)}", r => r == "ok placed", "a routine moves Bo's held pose onto the hall's floor");
        WaitDungeon(s, 31, () => $"life {_bo.Character} dead 2", r => r == "ok dead 2", "a routine holds Bo dead with 2 revives left");
        s.At(32, _ => _bo.Connection!.Quit(), "Bo's game says goodbye")
            .WaitUntil(32, "the dungeon dropped Bo a third time", _ => DropCount() == 3, NetSeconds);
        ReconnectBo(s, 33);
        s.WaitUntil(37, "Bo's new connection has its start pose", _ => _bo.Connection!.StartPose is not null, NetSeconds)
            .Check(37, "Bo is back dead at his body's pose with 2 revives left", _ => _bo.Connection!.StartPose is { Life: StartLife.Dead, RevivesLeft: 2 } start
                && At(start.Pose).DistanceTo(OnFloor) < 0.01f && Math.Abs(start.Pose.Yaw - OnFloorYaw) < 0.001f);

        WaitDungeon(s, 38, () => $"place {_bo.Character} {F(OffFloor.X)} {F(OffFloor.Y)} {F(OffFloor.Z)} 0", r => r == "ok placed", "a routine moves Bo's held body off the floor");
        WaitDungeon(s, 38, () => $"life {_bo.Character} out 0", r => r == "ok out 0", "a routine holds Bo out, no revive left");
        s.At(39, _ => _bo.Connection!.Quit(), "Bo's game says goodbye")
            .WaitUntil(39, "the dungeon dropped Bo a fourth time", _ => DropCount() == 4, NetSeconds);
        ReconnectBo(s, 40);
        s.WaitUntil(44, "Bo's new connection has its start pose", _ => _bo.Connection!.StartPose is not null, NetSeconds)
            .Check(44, "Bo is back out at his body's pose off the floor, not moved to the entry", _ => _bo.Connection!.StartPose is { Life: StartLife.Out, RevivesLeft: 0 } start
                && At(start.Pose).DistanceTo(OffFloor) < 0.01f)
            .WaitUntil(44, "the dungeon logged it", _ => DungeonLogged($"player {_boDungeonId} comes back at its held pose (40, 0, 0), out, 0 revives left"), NetSeconds);

        WaitRoutine(s, 45, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        s.WaitUntil(45, "the dungeon sent Bo back: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds);
        AnaLeavesRun(s, 46);
        WaitInstanceEnded(s, 49);
        s.At(50, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(51);
    }

    private int DropCount() => Server!.Lines.Count(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal)
        && l.Contains($"player {_boDungeonId} dropped; held for", StringComparison.Ordinal));

    private static string F(float value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The game's own reconnect after a drop: Ana (the game) walks a step away from the dungeon's entry and stops; her game's packets
/// stop, and the dungeon drops her once ENet's peer timeout ends her silent connection, holding her pose for her reconnect window.
/// Her game then reads again, finds its dungeon connection lost without a goodbye and, with nobody pressing anything, goes back to
/// the town, which routes the join back to the dungeon still holding her; her game joins it with the fresh token and comes back
/// into the same run as the same player, at the held pose, living, within her window. The login screen never shows, the trip took
/// two legs, and the store saw no read of her between the drop and the return. Bo is sent back and Ana leaves with Leave run.
/// </summary>
public sealed class DungeonGameDropReconnectScenario : DungeonDropScenario
{
    // The game hears its silent connection is gone at ENet's own peer timeout (30 s at most on the client), then travels.
    private const double LossSeconds = 30 + NetSeconds;
    private Vector3 _held;
    private string _storeBefore = "";
    private int _townMark;
    private Godot.Node? _oldScene;

    public override string Name => "dungeon_game_drop_reconnect";

    // The return used 31 s of the default 60 s window here, nearly all of it the client's own ENet timeout (30 s at most), so a
    // loaded runner could run it out: 120 s keeps the check on the return path, not on the runner's speed.
    protected override string ExtraConfig => ", \"dungeon_reconnect_window_ticks\": 7200";

    private static float Speed()
    {
        var velocity = PlayerController.Local!.Motor.Velocity;
        return new Vector2(velocity.X, velocity.Z).Length();
    }

    private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        WaitRoutine(s, 16, () => $"store_log {Hero}", r =>
        {
            if (!r.StartsWith("ok ", StringComparison.Ordinal)) return false;
            _storeBefore = Calls(r);
            return true;
        }, "note the store's calls for Ana so far");
        s.Press(17, InputActions.MoveForward);
        WaitDungeon(s, 17, () => $"presence {Hero}", r => Pose(r) is { } at && at.DistanceTo(Entry) >= 1, "the dungeon holds Ana a step away from the entry");
        s.Release(18, InputActions.MoveForward)
            .WaitUntil(18, "Ana's player stopped on the floor", _ => PlayerController.Local!.Motor.State == MotorState.Grounded && Speed() < 0.01f, NetSeconds);
        WaitDungeon(s, 19, () => $"presence {Hero}", r =>
        {
            if (Pose(r) is not { } at || FlatDistance(at, PlayerController.Local!.GlobalPosition) >= 0.05f) return false;
            _held = at;
            return true;
        }, "the dungeon holds Ana where her player stands");

        s.At(20, ctx =>
            {
                ctx.Log(FormattableString.Invariant($"the dungeon holds Ana at ({_held.X:0.###}, {_held.Y:0.###}, {_held.Z:0.###})"));
                _oldScene = ctx.Tree.CurrentScene;
                Connection(ctx).HoldForTest = true;
            }, "Ana's game's packets stop")
            .WaitUntil(20, "the dungeon dropped Ana once her connection was ended for its silence", _ => DungeonLogged($"player {_anaDungeonId} dropped; held for"), SilentDropSeconds)
            .Check(20, "her game is still in the dungeon and hasn't seen the loss yet", ctx => InDungeonScene(ctx) && ctx.Tree.CurrentScene == _oldScene
                && Connection(ctx).Status == ConnectionStatus.Connected)
            .At(21, ctx =>
            {
                _townMark = Server!.Lines.Count;
                Connection(ctx).HoldForTest = false;
            }, "Ana's game reads again")
            .WaitUntil(21, "her game joined the dungeon again on its own, in a new scene, never at the login screen", ctx =>
                NotAtLogin(ctx) && InDungeonScene(ctx) && ctx.Tree.CurrentScene != _oldScene, LossSeconds)
            .WaitUntil(22, "the town routed her join back to the dungeon holding her", _ =>
                Server!.Lines.Skip(_townMark).Any(l => l.Contains($"is routed back to the dungeon holding character {Hero}", StringComparison.Ordinal)), NetSeconds)
            .WaitUntil(22, "the dungeon took her back within her window as the same player, reading nothing", _ =>
                DungeonLogged($"player {_anaDungeonId} is back within its reconnect window") && DungeonLogged($"as player {_anaDungeonId} again (resumed, nothing read)"), NetSeconds)
            .Check(22, "she is the same player in the same run", ctx => Connection(ctx).JoinResult is { Joined: true, CharacterName: "Ana" } r && r.PlayerId == _anaDungeonId
                && WorldEntry.InDungeon && !WorldTravel.Active(ctx.Tree))
            .Check(22, "her start pose is the held pose, living", ctx => Connection(ctx).StartPose is { Life: StartLife.Living, RevivesLeft: null } start
                && At(start.Pose).DistanceTo(_held) < 0.01f)
            .Check(22, "her player is there, away from the entry", _ => FlatDistance(PlayerController.Local!.GlobalPosition, _held) < 0.1f
                && FlatDistance(PlayerController.Local.GlobalPosition, Entry) >= 1)
            .WaitUntil(22, "the dungeon logged the return at the held pose", _ => DungeonLogged($"player {_anaDungeonId} comes back at its held pose"), NetSeconds)
            .Check(22, "the trip took two legs: back to town, then routed to the dungeon", _ => WorldEntry.Legs.Taken == 2)
            .At(22, ctx =>
            {
                var line = Server!.Lines.Last(l => l.Contains($"player {_anaDungeonId} is back within its reconnect window", StringComparison.Ordinal));
                ctx.Measured($"window left at Ana's return: {line[(line.IndexOf('(') + 1)..line.IndexOf(')')]}");
            }, "log what was left of her window");
        WaitInstance(s, 22);
        WaitRoutine(s, 22, () => $"store_log {Hero}", r =>
        {
            if (!r.StartsWith("ok ", StringComparison.Ordinal)) return false;
            var now = Calls(r);
            return now.StartsWith(_storeBefore, StringComparison.Ordinal) && !now[_storeBefore.Length..].Contains('R', StringComparison.Ordinal)
                ? true : throw new ScenarioFailure($"the store read Ana between the drop and the return: '{_storeBefore}' then '{now}'");
        }, "the store saw no read of Ana since she entered the dungeon");

        WaitRoutine(s, 23, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        s.WaitUntil(23, "the dungeon sent Bo back: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds);
        AnaLeavesRun(s, 24);
        WaitInstanceEnded(s, 27);
        s.At(28, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(29);
    }

    // The same instance still runs on the dungeon port.
    private void WaitInstance(ScenarioScript s, int frame) =>
        WaitRoutine(s, frame, () => "instances", r => r.Split(' ') is ["ok", "1", var row] && row == $"{InstanceId}:Running:None:{DungeonPort}", "the same instance still runs the run");
}

/// <summary>
/// With a short reconnect window (5 s): Bo gains 3 EXP in the dungeon, then his game says goodbye. The dungeon drops him at once (a
/// clean disconnect counts at once, well within the 10 s dead-connection timeout), the town's party marks him dropped, and when his
/// window ends the dungeon saves him and lets him go as a Leave run; the town takes him back and he leaves the party. Bo's game
/// then joins the town: he is in town with the dungeon's save (the 3 EXP) and in no party. Ana leaves with Leave run and the
/// dungeon exits cleanly.
/// </summary>
public sealed class DungeonDropWindowEndedScenario : DungeonDropScenario
{
    private const int Window = 300;

    public override string Name => "dungeon_drop_window_ended";

    protected override string ExtraConfig => $", \"dungeon_reconnect_window_ticks\": {Window}";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        WaitRoutine(s, 17, () => $"dungeon_routine {InstanceId} add_exp {_bo.Character} 3", r => r == "ok sent", "Bo gains 3 EXP in the dungeon");
        s.WaitUntil(17, "the dungeon granted it", _ => DungeonLogged($"{DungeonRoutines.ReplyPrefix} add_exp ok 4 3"), NetSeconds)
            .At(18, _ => _bo.Connection!.Quit(), "Bo's game says goodbye")
            .WaitUntil(18, "the dungeon dropped Bo at once, well within the dead-connection timeout, with his whole window left", _ =>
                DungeonLogged($"player {_boDungeonId} dropped; held for {Window} more ticks"), 5);
        WaitParty(s, 18, m => m == $"{_anaTownId}:Dungeon:0 {_boTownId}:Dungeon:1", "the town's party shows Bo dropped");
        s.WaitUntil(19, "his window ended: he leaves as a Leave run", _ =>
                DungeonLogged($"player {_boDungeonId}'s reconnect window ended (it ran out); it leaves as a Leave run"), NetSeconds)
            .WaitUntil(19, "the dungeon saved him and the town has him back", _ =>
                Server!.LineWith($"character {_bo.Character} is the town's again (saved by the dungeon)") is not null, NetSeconds)
            .WaitUntil(19, "the town heard the window end", _ => Server!.LineWith($"character {_bo.Character}'s reconnect window ended; it leaves its party") is not null, NetSeconds);
        WaitParty(s, 19, m => !m.Contains($"{_boTownId}:", StringComparison.Ordinal), "Bo is out of Ana's party");
        WaitDungeon(s, 19, () => "players", r => r == "ok 1 1 0", "the dungeon holds only Ana");
        s.At(20, _ => _bo.Connection?.QueueFree(), "Bo's old connection is gone")
            .At(21, ctx => _bo.Connect(ctx, Server!.Port), "Bo's game connects to the town again")
            .WaitUntil(21, "the town welcomed Bo", _ => _bo.Connection?.Status == ConnectionStatus.Connected, NetSeconds);
        Join(s, 22, () => _bo.Connection!, _bo.Token, () => _bo.Character);
        s.Check(22, "Bo joined the town (not routed: no dungeon holds him)", _ => _bo.Connection!.JoinResult is { Joined: true } && _bo.Connection.Handoff is null)
            .WaitUntil(22, "his state came: level 4 with the 3 EXP the dungeon saved", _ => _bo.Connection!.OwnSkills is { Level: 4, Exp: 3 }, NetSeconds)
            .WaitUntil(22, "he is in no party", _ => _bo.View.State.PartyId == 0 && _bo.Connection!.JoinResult is { Joined: true }, NetSeconds);
        AnaLeavesRun(s, 23);
        WaitInstanceEnded(s, 26);
        s.At(27, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(28);
    }
}

/// <summary>
/// With a 33 s reconnect window: Bo says goodbye and is dropped while Ana plays on, so the run isn't paused; he comes back
/// through the town, which takes part of his window, then says goodbye again: the second drop gets only what was left of it. Ana's
/// game then goes silent too. With both roster players dropped the dungeon reports the run paused; Bo's shorter window ends first
/// and the run waits on, and when Ana's, the last, ends the run fails and the town hears it. The dungeon saves both and exits
/// cleanly; Ana's game, reading again, finds its connection lost and goes back to town on its own, where the town reads her.
/// </summary>
public sealed class DungeonBothDroppedPausedScenario : DungeonDropScenario
{
    // What Bo's reconnect leaves of it (24 to 30 ticks used under load here, 1 s allowed) must outlast Ana's latest silent drop
    // with 10 s to spare for the pause to be seen (at 20 s it ran out first on CI when her drop took the doubled time).
    private const int Window = (SilentDropMaxMs + 1000 + 10_000) * MotionRules.TicksPerSecond / 1000;
    private long _left;
    private ulong _silentAtMs, _droppedAfterMs, _boDroppedAtMs;

    public override string Name => "dungeon_both_dropped_paused";

    protected override string ExtraConfig => $", \"dungeon_reconnect_window_ticks\": {Window}";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, _ => _bo.Connection!.Quit(), "Bo's game says goodbye")
            .WaitUntil(17, "the dungeon dropped Bo with his whole window", _ => DungeonLogged($"player {_boDungeonId} dropped; held for {Window} more ticks"), NetSeconds);
        WaitDungeon(s, 17, () => "run_state", r => r == "ok 0 1 none", "the run goes on, not paused: Ana is connected");
        ReconnectBo(s, 18);
        WaitDungeon(s, 22, () => $"window {_bo.Character}", r =>
        {
            if (WindowLeft(r, dropped: false) is not { } left || left is <= 0 or >= Window) return false;
            _left = left;
            return true;
        }, "Bo is back with part of his window used");
        s.At(23, ctx =>
            {
                ctx.Log($"Bo has {_left} ticks of his window left");
                _bo.Connection!.Quit();
            }, "Bo's game says goodbye again")
            .WaitUntil(23, "the second drop gets only what was left of his window", _ =>
            {
                if (!DungeonLogged($"player {_boDungeonId} dropped; held for {_left} more ticks")) return false;
                _boDroppedAtMs = Time.GetTicksMsec();
                return true;
            }, NetSeconds)
            .At(24, ctx =>
            {
                Connection(ctx).HoldForTest = true;
                _silentAtMs = Time.GetTicksMsec();
            }, "Ana's game's packets stop")
            .WaitUntil(24, "the dungeon dropped Ana once her connection was ended for its silence", _ =>
            {
                if (!DungeonLogged($"player {_anaDungeonId} dropped; held for {Window} more ticks")) return false;
                _droppedAfterMs = Time.GetTicksMsec() - _silentAtMs;
                return true;
            }, SilentDropSeconds)
            .At(25, ctx =>
            {
                ctx.Log($"Ana was dropped {_droppedAfterMs} ms after her packets stopped");
                // Approximate under load: the dungeon's ticks left, less the scenario's wall-clock time between the two drops.
                var spareMs = (long)_left * 1000 / MotionRules.TicksPerSecond - (long)(_silentAtMs + _droppedAfterMs - _boDroppedAtMs);
                ctx.Measured($"Bo's window had about {spareMs} ms left when Ana was dropped (reconnect used {Window - _left} ticks)");
            }, "log how long the drop took and what was left of Bo's window");
        WaitDungeon(s, 25, () => "run_state", r => r == "ok 1 2 none", "with both dropped the dungeon reports the run paused");
        s.WaitUntil(25, "and logged the pause", _ => DungeonLogged("the run is paused: no roster player is connected"), NetSeconds)
            .WaitUntil(26, "Bo's window ended first", _ => DungeonLogged($"player {_boDungeonId}'s reconnect window ended (it ran out)"), BootSeconds)
            .Check(26, "the run hasn't failed while Ana's window lasts", _ => !DungeonLogged("the run fails"));
        WaitDungeon(s, 26, () => "run_state", r => r == "ok 1 1 none", "still paused, Ana dropped, no outcome yet");
        s.WaitUntil(27, "Ana's window, the last, ended and the run failed", _ =>
                DungeonLogged($"player {_anaDungeonId}'s reconnect window ended (it ran out)")
                && DungeonLogged("the last reconnect window ended with no roster player connected; the run fails"), BootSeconds)
            .WaitUntil(27, "the town heard the run failed", _ => Server!.LineWith($"instance {InstanceId} (") is not null
                && Server.Lines.Any(l => l.Contains($"instance {InstanceId} (", StringComparison.Ordinal) && l.Contains("run ended (Failed)", StringComparison.Ordinal)), NetSeconds);
        WaitInstanceEnded(s, 28);
        s.At(29, ctx => Connection(ctx).HoldForTest = false, "Ana's game reads again")
            .WaitUntil(29, "her game went back to town on its own", BackInTown, BootSeconds)
            .At(30, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(31);
    }
}
#endif
