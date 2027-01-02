#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Motion;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Testing;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>A scenario's own dungeon reports for a bot connection, stamped with its estimate of the server's tick.</summary>
internal static class BotReports
{
    /// <summary>
    /// The server's tick now as <paramref name="c"/> estimates it: the welcome's tick plus the ticks since it came (the scenarios that
    /// use it run at real time, so its ticks keep pace with the server's).
    /// </summary>
    public static long OwnTick(ClientConnection c) => (c.Welcome?.ServerTick ?? 0) + c.LocalTick - c.WelcomeLocalTick;

    /// <summary>
    /// A report numbered <paramref name="sequence"/> of <paramref name="pose"/> on the connection's own tick (moved by
    /// <paramref name="ownShift"/>: a clock set ahead or running fast), with one input frame; an <paramref name="attackId"/>
    /// names a basic attack started on that tick by its frame data id.
    /// </summary>
    public static PlayerReportMessage Report(ClientConnection c, uint sequence, PresencePose pose, MotorKind motor = MotorKind.Walk, uint appliedForcedId = 0,
        bool dodgePress = false, bool dodgeStart = false, string? attackId = null, long ownShift = 0)
    {
        var own = OwnTick(c) + ownShift;
        var presses = dodgePress ? new[] { new ReportedPress(CommandKind.Dodge, Direction.Forward, 0) } : [];
        var frame = new ReportedInput(own, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>(presses));
        var starts = new List<ReportedStart>();
        if (dodgeStart) starts.Add(new ReportedStart(own, StartKind.Dodge, ""));
        if (attackId is not null) starts.Add(new ReportedStart(own, StartKind.Attack, attackId));
        return new PlayerReportMessage(sequence, own, Math.Max(own - 6, 0), appliedForcedId, pose, motor, MotionFlags.None,
            new ValueList<ReportedInput>([frame]), new ValueList<ReportedStart>(starts));
    }
}

/// <summary>
/// A bot connection that reports its player by hand and applies the forced states it is sent, as an honest client would (unless
/// <see cref="IgnoreForced"/>: then it keeps its pose and the id it names).
/// </summary>
internal sealed class HandReporter(ClientConnection connection)
{
    private uint _sequence;

    public PresencePose Pose { get; set; }

    public uint Applied { get; private set; }

    public List<ForcedStateMessage> Forced { get; } = [];

    public bool IgnoreForced { get; set; }

    public void Watch()
    {
        Pose = connection.StartPose!.Pose;
        Applied = connection.StartPose.ForcedId;
        connection.MessageReceived += m =>
        {
            if (m is not ForcedStateMessage f) return;
            Forced.Add(f);
            if (!IgnoreForced) Apply();
        };
    }

    /// <summary>Applies the newest forced state it was sent, if newer than the one it names.</summary>
    public void Apply()
    {
        if (Forced.Count == 0 || Forced.MaxBy(f => f.Id) is not { } newest || newest.Id <= Applied) return;
        Applied = newest.Id;
        Pose = newest.Pose;
    }

    /// <summary>The number of the last report sent.</summary>
    public uint Sequence => _sequence;

    public bool Send(PresencePose? pose = null, MotorKind motor = MotorKind.Walk, bool dodgePress = false, bool dodgeStart = false, string? attackId = null,
        uint? applied = null) =>
        connection.SendPlayerReport(BotReports.Report(connection, ++_sequence, pose ?? Pose, motor, applied ?? Applied, dodgePress, dodgeStart, attackId, Shift()));

    private double _rate = 1;
    private long _rateFrom;
    private long _shiftBase;

    /// <summary>From now on its own ticks run <paramref name="rate"/> times as fast as its local ticks (1 is an honest clock).</summary>
    public void RunClock(double rate)
    {
        _shiftBase = Shift();
        _rateFrom = connection.LocalTick;
        _rate = rate;
    }

    /// <summary>Own ticks its clock is ahead of the honest one.</summary>
    public long Shift() => _shiftBase + (long)Math.Floor((_rate - 1) * (connection.LocalTick - _rateFrom));

}

/// <summary>
/// Ana (the game, level 5 with the shield charge and Lunge rank 3 with its "far" pick learned) and Bo (a bot connection), a party in
/// one dungeon process, at real time. Ana runs, jumps, dodges, holsters and sprints, unholsters, does an L1 chain, a shield charge
/// run, then walks back and does a far Lunge. Bo's connection gets each of her poses (moving, airborne, dodging, moving holstered, and in an action; he
/// stands still, reporting) within two snapshots of her game entering it, so his view shows it within the interpolation delay plus
/// two snapshots; the dungeon process took her whole sweep with no limit broken and no tick clamped, so it sent her no forced state.
/// <see cref="DelayMs"/> puts a one-way delay on Ana's connection (the reporting side); Bo then gets each pose that much later too.
/// </summary>
public class DungeonMovementSweepScenario : DungeonDropScenario
{
    private const int Go = 20;
    private const int JumpAt = Go + 40;
    private const int DodgeAt = JumpAt + 50;
    private const int HolsterAt = DodgeAt + 50;
    private const int SprintEnd = HolsterAt + 50;
    private const int UnholsterAt = SprintEnd + 20;
    private const int ChainAt = UnholsterAt + 30;
    private const int ChargeAt = ChainAt + 70;
    private const int ChargeEnd = ChargeAt + 60;
    private const int TurnAt = ChargeEnd + 20;
    private const int LungeAt = TurnAt + 60;
    private const int Last = LungeAt + 60;
    private const string LungeId = "warrior.lunge";
    private readonly Dictionary<string, int> _anaFirst = [];
    private readonly Dictionary<string, int> _boFirst = [];
    private HandReporter? _boHand;
    private int _frame;
    private Godot.Vector3? _lungeFrom;
    private float _lungeTravel = -1;

    public override string Name => "dungeon_movement_sweep";

    protected override int AnaLevel => 5;

    /// <summary>The one-way delay on Ana's connection (0 for none).</summary>
    protected virtual int DelayMs => 0;

    /// <summary>A long frame of Ana's game while she sprints, inside the measured window (0 for none).</summary>
    protected virtual int LongFrameMs => 0;

    protected override void BeforeEnter(ScenarioScript s, int frame)
    {
        if (DelayMs > 0) s.At(frame, ctx => Connection(ctx).Conditions = new NetworkConditions(DelayMs, 0, 0, 1), $"{DelayMs} ms one way on Ana's connection");
    }

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.WaitUntil(17, "Ana's game reports to the dungeon (its ping samples agreed on the server's tick)", ctx =>
            ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { Synced: true }, NetSeconds, setup: true);
        s.At(17, ctx =>
            {
                var progress = PlayerController.Local!.SkillProgress ?? throw new ScenarioFailure("Ana has no skill progress");
                var unlock = progress.Tree.Unlock(ChargeWatch.ChargeId, 5, progress.Tree.PointsSpent + progress.Tree.Data.PointsPerRank);
                if (unlock != SkillTreeResult.Done) throw new ScenarioSetupError($"learning the shield charge at level 5: {unlock}");
                var tree = progress.Tree;
                if (!tree.IsLearned(LungeId) && tree.Unlock(LungeId, 5, tree.PointsSpent + tree.Data.PointsPerRank) is var learn and not SkillTreeResult.Done)
                    throw new ScenarioSetupError($"learning Lunge at level 5: {learn}");
                while (tree.Find(LungeId)?.Rank < 3)
                    if (tree.RankUp(LungeId, 5, tree.PointsSpent + tree.Data.PointsPerRank) is var up and not SkillTreeResult.Done)
                        throw new ScenarioSetupError($"raising Lunge to rank 3 at level 5: {up}");
                if (tree.Pick(LungeId, "far") is var pick and not SkillTreeResult.Done) throw new ScenarioSetupError($"picking Lunge's far: {pick}");
                if (progress.Bar.Assign(1, LungeId) is var slot and not SkillbarResult.Done) throw new ScenarioSetupError($"putting Lunge on slot 1: {slot}");
                _bo.Connection!.MessageReceived += OnBoMessage;
                _boHand = new HandReporter(_bo.Connection);
                _boHand.Watch();
            }, "Ana learns the shield charge and a far Lunge on slot 1; Bo stands and reports (a client is sent the others once it reported); watch what Bo is shown of her")
            .Press(Go, InputActions.MoveForward)
            .Tap(JumpAt, InputActions.Jump)
            .Tap(DodgeAt, InputActions.Dodge)
            .Tap(HolsterAt, InputActions.Holster)
            .Release(SprintEnd, InputActions.MoveForward)
            .Tap(UnholsterAt, InputActions.Holster)
            .Tap(ChainAt, InputActions.AttackLeft)
            .Tap(ChainAt + 12, InputActions.AttackLeft)
            .Tap(ChainAt + 24, InputActions.AttackLeft)
            .Press(ChargeAt, InputActions.MoveForward)
            .Press(ChargeAt, InputActions.Dodge)
            .Release(ChargeEnd, InputActions.Dodge)
            .Release(ChargeEnd, InputActions.MoveForward)
            .Press(TurnAt, InputActions.MoveBack)
            .Release(TurnAt + 45, InputActions.MoveBack)
            .Tap(LungeAt, InputActions.Skill(1));
        if (LongFrameMs > 0) s.At(HolsterAt + 25, ctx => LongFrame.Hold(LongFrameMs, Connection(ctx), _bo.Connection), $"Ana's game takes one {LongFrameMs} ms frame");
        for (var f = 18; f <= Last; f++)
            s.At(f, _ =>
            {
                WatchAna();
                _boHand!.Send();
            }, "watch Ana's motor; Bo stands");
        // Read before the logging and checks below: that step costs Ana's game one long frame (about 130 ms measured), which the
        // reports sent after it show as extra lag, past the cap at the delay.
        WaitDungeon(s, Last, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", "0", "0", "0", "0", ..], "the dungeon took Ana's sweep with 0 limit breaks, 0 clamps and no forced state");
        s.At(Last, ctx =>
            {
                _bo.Connection!.MessageReceived -= OnBoMessage;
                ctx.Log($"Ana entered {Describe(_anaFirst)}; Bo was shown {Describe(_boFirst)}");
                ctx.Measured($"Ana's far Lunge carried her {_lungeTravel:0.00} m");
            }, "log the sweep")
            .Check(Last, "Ana's far Lunge, turned away from the wall she charged at, went further than a plain Lunge's 3 m", _ => _lungeTravel > 3.5f)
            .Check(Last, "Ana went through every pose of the sweep", _ => new[] { "Moving", "Airborne", "Dodging", "Moving+holstered", "Attack", "ChargeRun", "Lunge+far" }.All(_anaFirst.ContainsKey));
        foreach (var (pose, ana) in new[] { ("Moving", "Moving"), ("Airborne", "Airborne"), ("Dodging", "Dodging"), ("Moving+holstered", "Moving+holstered"),
                     ("Other", "Attack"), ("Other@charge", "ChargeRun") })
        {
            s.Check(Last, $"Bo got Ana's {ana} pose within two snapshots (plus the delay on her connection), so his view shows it within the interpolation delay plus two snapshots", ctx =>
            {
                var most = 2 * TownPresenceData.Load("[scenario]").SnapshotIntervalTicks + (DelayMs * 60 + 999) / 1000;
                if (!_boFirst.TryGetValue(pose, out var shown) || !_anaFirst.TryGetValue(ana, out var entered)) return false;
                ctx.Measured($"Bo got {ana} {shown - entered} frames after Ana entered it (most {most})");
                return shown >= entered && shown - entered <= most;
            });
        }
        s.Check(Last, "Ana's game was sent no forced state", ctx => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { ForcedApplied: 0, AppliedForcedId: 0 });
        AnaLeavesRun(s, Last + 2);
        WaitRoutine(s, Last + 5, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, Last + 6);
        s.At(Last + 7, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(Last + 8);
    }

    private void WatchAna()
    {
        _frame++;
        var motor = PlayerController.Local!.Motor;
        var speed = new Godot.Vector2(motor.Velocity.X, motor.Velocity.Z).Length();
        var name = motor.State switch
        {
            MotorState.Attacking when motor.IsRunning => "ChargeRun",
            MotorState.Attacking => "Attack",
            MotorState.Airborne => "Airborne",
            MotorState.Dodging => "Dodging",
            MotorState.Grounded when speed >= PresenceRules.MovingSpeed => motor.Holstered ? "Moving+holstered" : "Moving",
            _ => null,
        };
        if (name is not null) _anaFirst.TryAdd(name, _frame);
        var at = PlayerController.Local.GlobalPosition;
        if ((PlayerController.Local.LastEvents & MotorEvents.SkillStarted) != 0 && motor.Chain.Skill is { Id: LungeId } lunge && lunge.Modifiers.Contains("far")
            && _anaFirst.TryAdd("Lunge+far", _frame))
            _lungeFrom = at;
        if (_lungeFrom is { } from && _lungeTravel < 0 && motor.State != MotorState.Attacking)
            _lungeTravel = new Godot.Vector2(at.X - from.X, at.Z - from.Z).Length();
    }

    private void OnBoMessage(IMessage m)
    {
        if (m is not TownSnapshotMessage snapshot || !snapshot.Players.Any(p => p.PlayerId == _anaDungeonId)) return;
        var pose = snapshot.Players.First(p => p.PlayerId == _anaDungeonId).Pose;
        var name = pose.State switch
        {
            PoseState.Moving => (pose.Flags & PoseFlags.Holstered) != 0 ? "Moving+holstered" : "Moving",
            PoseState.Airborne => "Airborne",
            PoseState.Dodging => "Dodging",
            PoseState.Other => "Other",
            _ => null,
        };
        if (name is null) return;
        _boFirst.TryAdd(name, _frame);
        if (name == "Other" && _anaFirst.ContainsKey("ChargeRun")) _boFirst.TryAdd("Other@charge", _frame);
    }

    private static string Describe(Dictionary<string, int> first) => string.Join(", ", first.OrderBy(p => p.Value).Select(p => $"{p.Key}@{p.Value}"));
}

/// <summary>
/// Bo (a bot connection, in a party with Ana in one dungeon process, at real time) reports his player by hand and breaks the
/// movement limits one at a time, a second apart: a report 3 m from the last one tick later (over the walk's speed cap), a dodge
/// reported for a second (longer than the dodge's data), then dodge starts every 4 ticks, each with its press. Each time the dungeon
/// keeps his pose, sends him a forced state back to its pose with the next id, and logs the limit he broke. Between them his reports
/// from the forced pose, naming its id, are taken again, and no forced state needs a re-send.
/// </summary>
public sealed class DungeonReportLimitsScenario : DungeonDropScenario
{
    private const int Settle = 30;
    private HandReporter? _hand;
    private PresencePose _before;

    public override string Name => "dungeon_report_limits";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, _ =>
        {
            _hand = new HandReporter(_bo.Connection!);
            _hand.Watch();
        }, "Bo reports by hand from his start pose");
        var f = 18;
        f = Stand(s, f, Settle);
        s.At(f, _ =>
            {
                _before = _hand!.Pose;
                if (!_hand.Send(_before with { Z = _before.Z - 3, State = PoseState.Moving })) throw new ScenarioFailure("the report couldn't be sent");
            }, "Bo reports a pose 3 m away one tick later")
            .WaitUntil(f, "Bo was sent forced state 1, back to the pose the dungeon held", _ => _hand!.Forced.Count == 1
                && _hand.Forced[0] is { Id: 1 } forced && Near(forced.Pose, _before), NetSeconds)
            .WaitUntil(f, "the dungeon logged the speed cap he broke", _ => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ForcedLine}: Speed"), NetSeconds);
        f = Stand(s, f + 1, 70);
        for (var d = 0; d < 60; d++)
        {
            var first = d == 0;
            s.At(f + d, _ =>
            {
                if (_hand!.Forced.Count >= 2) _hand.Send();
                else _hand.Send(_hand.Pose with { State = PoseState.Dodging }, MotorKind.Dodge, dodgePress: first, dodgeStart: first);
            }, "Bo reports one dodge, a second long");
        }
        f += 60;
        s.WaitUntil(f, "Bo was sent forced state 2", _ => _hand!.Forced.Any(m => m.Id == 2), NetSeconds)
            .WaitUntil(f, "the dungeon logged the dodge's length", _ => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ForcedLine}: DodgeLength"), NetSeconds);
        f = Stand(s, f + 1, 70);
        for (var d = 0; d < 40; d++)
        {
            var start = d % 4 == 0;
            s.At(f + d, _ =>
            {
                if (_hand!.Forced.Count >= 3) _hand.Send();
                else _hand.Send(_hand.Pose with { State = PoseState.Dodging }, MotorKind.Dodge, dodgePress: start, dodgeStart: start);
            }, "Bo reports a dodge start every 4 ticks");
        }
        f += 40;
        s.WaitUntil(f, "Bo was sent forced state 3", _ => _hand!.Forced.Any(m => m.Id == 3), NetSeconds)
            .WaitUntil(f, "the dungeon logged the dodges too close together", _ => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ForcedLine}: DodgeTooSoon"), NetSeconds);
        f = Stand(s, f + 1, Settle);
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "3", _, "3", "0", ..], "the dungeon holds 3 breaks for Bo, forced state 3 acknowledged");
        s.Check(f, "each forced state went out when its limit broke: the dungeon never had to re-send one", _ => !Resent());
        AnaLeavesRun(s, f + 1);
        WaitRoutine(s, f + 4, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, f + 5);
        s.At(f + 6, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(f + 7);
    }

    // Bo stands where the dungeon holds him for `frames` frames, a report each; returns the frame after.
    private int Stand(ScenarioScript s, int from, int frames)
    {
        for (var i = 0; i < frames; i++) s.At(from + i, _ => _hand!.Send(), "Bo stands still");
        return from + frames;
    }

    // A forced state that reached Bo only as a re-send (after the acknowledgement limit) was never sent when the limit broke.
    private bool Resent() => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ResendLine}");

    private static bool Near(PresencePose a, PresencePose b) => Math.Abs(a.X - b.X) < 0.01f && Math.Abs(a.Y - b.Y) < 0.01f && Math.Abs(a.Z - b.Z) < 0.01f;
}
/// <summary>
/// Ana (the game) and Bo (a bot connection reporting by hand), a party in one dungeon process, at real time, against the dungeon
/// scene's floor on the server. Bo stands at his start pose (taken: it is on the floor), then reports walking up off the floor, 0.07 m
/// a tick: forced state 1 and the <c>Floor</c> log line, before he is half a metre up. Back at the held pose, he reports an air
/// state rising 0.3 m and hovers there: forced state 2 and the <c>Fall</c> log line within a second.
/// </summary>
public sealed class DungeonFloorLimitsScenario : DungeonDropScenario
{
    private const int Settle = 30;
    private HandReporter? _hand;
    private PresencePose _floor;
    private float _risen;

    public override string Name => "dungeon_floor_limits";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, _ =>
        {
            _hand = new HandReporter(_bo.Connection!);
            _hand.Watch();
            _floor = _hand.Pose;
        }, "Bo reports by hand from his start pose");
        var f = Stand(s, 18, Settle);
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "0", _, "0", ..], "standing on the floor at his start pose broke nothing");
        f++;
        for (var d = 0; d < 40; d++)
        {
            s.At(f + d, _ =>
            {
                if (_hand!.Forced.Count >= 1)
                {
                    _hand.Send();
                    return;
                }
                _risen += 0.07f;
                _hand.Send(_floor with { Y = _floor.Y + _risen, State = PoseState.Moving });
            }, "Bo walks up off the floor, 0.07 m a tick");
        }
        f += 40;
        s.WaitUntil(f, "Bo was sent forced state 1, back on the floor", _ => _hand!.Forced.Any(m => m.Id == 1 && Math.Abs(m.Pose.Y - _floor.Y) < 0.5f), NetSeconds)
            .WaitUntil(f, "the dungeon logged the floor limit", _ => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ForcedLine}: Floor"), NetSeconds);
        f = Stand(s, f + 1, 70);
        for (var d = 0; d < 90; d++)
        {
            var up = Math.Min(0.1f * (d + 1), 0.3f);
            s.At(f + d, _ =>
            {
                if (_hand!.Forced.Count >= 2) _hand.Send();
                else _hand.Send(_floor with { Y = _floor.Y + up, State = PoseState.Airborne }, MotorKind.Air);
            }, "Bo jumps 0.3 m and hovers there");
        }
        f += 90;
        s.WaitUntil(f, "Bo was sent forced state 2", _ => _hand!.Forced.Any(m => m.Id == 2), NetSeconds)
            .WaitUntil(f, "the dungeon logged the fall limit", _ => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ForcedLine}: Fall"), NetSeconds);
        f = Stand(s, f + 1, Settle);
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "2", _, "2", "0", ..], "the dungeon holds 2 breaks for Bo, forced state 2 acknowledged");
        AnaLeavesRun(s, f + 1);
        WaitRoutine(s, f + 4, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, f + 5);
        s.At(f + 6, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(f + 7);
    }

    // Bo stands where the dungeon holds him for `frames` frames, a report each; returns the frame after.
    private int Stand(ScenarioScript s, int from, int frames)
    {
        for (var i = 0; i < frames; i++) s.At(from + i, _ => _hand!.Send(), "Bo stands still");
        return from + frames;
    }
}

/// <summary>
/// Ana (the game) and Bo (a bot connection standing still, reporting), a party in one dungeon process, at real time. Ana jumps,
/// slams with S+LMB once she is high enough, lands, and taps L1 on the tick after the slam's recovery ends, well inside the slam's
/// whole length (its drop is only the longest it may last). The L1 starts, and the dungeon took it all with no limit broken and no
/// tick clamped, so it sent her no forced state.
/// </summary>
public sealed class SlamThenAttackScenario : DungeonDropScenario
{
    private const int JumpAt = 30;
    private const int Last = JumpAt + 150;
    private HandReporter? _boHand;
    private bool _slamSent;
    private int _slamAt = -1;
    private int _landedAt = -1;
    private int _endedAt = -1;
    private int _l1At = -1;
    private bool _wasSlam;

    public override string Name => "slam_then_attack";

    private static PlayerController Ana => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.WaitUntil(17, "Ana's game reports to the dungeon (its ping samples agreed on the server's tick)", ctx =>
            ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { Synced: true }, NetSeconds, setup: true);
        s.At(17, _ =>
            {
                _boHand = new HandReporter(_bo.Connection!);
                _boHand.Watch();
            }, "Bo stands and reports")
            .Check(JumpAt - 1, "Ana stands on the floor", _ => Ana.Motor.State == MotorState.Grounded)
            .Tap(JumpAt, InputActions.Jump);
        for (var f = 18; f <= Last; f++)
            s.At(f, Drive, "Bo stands; slam once high enough, then L1 right after the slam's recovery");
        s.Check(Last, "Ana slammed, landed, and her L1 started on the tick after the slam ended", ctx =>
            {
                ctx.Log($"slam on {_slamAt}, landed on {_landedAt}, ended on {_endedAt}, L1 on {_l1At}");
                return _slamAt > 0 && _landedAt > _slamAt && _endedAt > _landedAt && _l1At > _endedAt && _l1At - _endedAt <= 3;
            })
            .Check(Last, "the L1 came well inside the slam's whole length", ctx =>
            {
                var slam = Ana.ReportData().Attacks.Slam;
                ctx.Measured($"L1 {_l1At - _slamAt} frames after the slam started (its whole length {slam.TotalTicks})");
                return _l1At - _slamAt < slam.TotalTicks;
            })
            .Check(Last, "Ana's game was sent no forced state", ctx => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { ForcedApplied: 0, AppliedForcedId: 0 });
        WaitDungeon(s, Last + 1, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", "0", "0", "0", "0", ..], "the dungeon took the slam and the L1 with 0 limit breaks, 0 clamps and no forced state");
        AnaLeavesRun(s, Last + 2);
        WaitRoutine(s, Last + 5, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, Last + 6);
        s.At(Last + 7, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(Last + 8);
    }

    private void Drive(ScenarioContext ctx)
    {
        _boHand!.Send();
        var motor = Ana.Motor;
        var chain = motor.Chain;
        if ((Ana.LastEvents & MotorEvents.SlamStarted) != 0 && _slamAt < 0)
        {
            _slamAt = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveBack, false);
            ctx.SendNextFrame(InputActions.AttackLeft, false);
        }
        if (_slamAt > 0 && _landedAt < 0 && chain.IsSlam && chain.Phase == AttackPhase.Recovery) _landedAt = ctx.Frame;
        if (_wasSlam && !chain.IsSlam && _endedAt < 0)
        {
            _endedAt = ctx.Frame;
            ctx.SendNextFrame(InputActions.AttackLeft, true);
        }
        if (_endedAt > 0 && _l1At < 0 && (Ana.LastEvents & MotorEvents.AttackStarted) != 0 && chain.Attack?.Id == "L1")
        {
            _l1At = ctx.Frame;
            ctx.SendNextFrame(InputActions.AttackLeft, false);
        }
        _wasSlam = chain.IsSlam;
        if (_slamSent || ctx.Frame <= JumpAt || motor.State != MotorState.Airborne || !motor.CanSlam(Ana.FloorDistance)) return;
        _slamSent = true;
        ctx.SendNextFrame(InputActions.MoveBack, true);
        ctx.SendNextFrame(InputActions.AttackLeft, true);
    }
}
/// <summary>
/// Ana (the game, 100 ms one way on her connection, a round trip of about 12 ticks) and Bo (a bot connection standing still,
/// reporting), a party in one dungeon process, at real time. Ana holds forward from the first frame her game is in the dungeon,
/// with no wait for her clock, walking and then sprinting holstered.
/// Her first report, whenever her clock lets it go, is taken: the dungeon sends her no forced state and breaks no limit, so she
/// is never moved back to where she came in.
/// </summary>
// Ana moves from the first frame of the dungeon scene, on a 100 ms delay, with no wait for her game to sync: the dungeon takes her
// first report with no limit broken.
public abstract class DungeonEntryMotionScenario : DungeonDropScenario
{
    protected const int Go = 17;
    protected const int Last = Go + 160;
    private HandReporter? _boHand;
    private Godot.Vector3 _entry;

    /// <summary>Ana's moves from frame <paramref name="entry"/>, the dungeon scene's first; forward is released at the end.</summary>
    protected abstract void Moves(ScenarioScript s, int entry);

    protected virtual void MoreChecks(ScenarioScript s, int frame) { }

    /// <summary>The one-way delay on Ana's connection.</summary>
    protected virtual int DelayMs => 100;

    /// <summary>Metres from where she came in that her moves take her at least.</summary>
    protected virtual float MinAway => 5;

    protected override void AnaEntered(ScenarioScript s, int frame)
    {
        s.At(frame, _ => _entry = Ana.GlobalPosition, "note where Ana came in");
        Moves(s, frame);
        var reported = false;
        for (var f = frame; f <= Last; f++)
        {
            var at = f;
            s.At(f, ctx =>
            {
                if (reported || Presence(ctx)?.ReportsSent is not > 0) return;
                reported = true;
                ctx.Measured($"Ana's first report went {at - frame} frames after she came in");
            }, "note Ana's first report");
        }
    }

    protected override void BeforeEnter(ScenarioScript s, int frame) =>
        s.At(frame, ctx => Connection(ctx).Conditions = new NetworkConditions(DelayMs, 0, 0, 1), $"{DelayMs} ms one way on Ana's connection");

    protected static PlayerController Ana => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(Go, _ =>
            {
                _boHand = new HandReporter(_bo.Connection!);
                _boHand.Watch();
            }, "Bo stands and reports")
            .Release(Last - 20, InputActions.MoveForward);
        MoreChecks(s, Last);
        for (var f = Go; f <= Last; f++) s.At(f, _ => _boHand!.Send(), "Bo stands");
        s.Check(Last, "Ana's game reports to the dungeon", ctx => Presence(ctx)?.ReportsSent > 0)
            .Check(Last, "Ana's game was sent no forced state", ctx => Presence(ctx)?.Dungeon is { ForcedApplied: 0, AppliedForcedId: 0 })
            .Check(Last, "Ana ran away from where she came in and was never moved back", ctx =>
            {
                var away = Ana.GlobalPosition.DistanceTo(_entry);
                ctx.Measured($"Ana is {away:0.00} m from where she came in");
                return away > MinAway;
            });
        WaitDungeon(s, Last + 1, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", _, "0", "0", ..], "the dungeon took Ana's moves from her first report with no limit broken and no forced state");
        AnaLeavesRun(s, Last + 2);
        WaitRoutine(s, Last + 5, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, Last + 6);
        s.At(Last + 7, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(Last + 8);
    }

    private static TownPresenceClient? Presence(ScenarioContext ctx) => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName);
}

// Walks, then sprints once holstered.
public sealed class DungeonMoveOnEntryScenario : DungeonEntryMotionScenario
{
    public override string Name => "dungeon_move_on_entry";

    protected override void Moves(ScenarioScript s, int entry) => s
        .Press(entry, InputActions.MoveForward)
        .Tap(Go + 40, InputActions.Holster);
}

// Dodges on the first frame and again as soon as the first one ends, then walks on.
public sealed class DungeonDodgeOnEntryScenario : DungeonEntryMotionScenario
{
    private int _dodges;
    private bool _dodging;

    public override string Name => "dungeon_dodge_on_entry";

    protected override void Moves(ScenarioScript s, int entry)
    {
        s.Press(entry, InputActions.MoveForward)
            .Tap(entry, InputActions.Dodge);
        var pressed = false;
        for (var f = entry + 1; f <= entry + 90; f++)
            s.At(f, ctx =>
            {
                if (pressed)
                {
                    ctx.SendNextFrame(InputActions.Dodge, false);
                    pressed = false;
                }
                var now = Ana.Motor.State == MotorState.Dodging;
                if (now && !_dodging) _dodges++;
                if (!now && _dodging && _dodges == 1)
                {
                    ctx.SendNextFrame(InputActions.Dodge, true);
                    pressed = true;
                }
                _dodging = now;
            }, "count Ana's dodges; dodge again as the first one ends");
    }

    protected override void MoreChecks(ScenarioScript s, int frame) =>
        s.Check(frame, "Ana dodged twice", _ => _dodges == 2);
}

// Holsters on the first frame and sprints forward, on a delay long enough that the sprint before the first report passes the
// teleport distance.
public sealed class DungeonSprintOnEntryScenario : DungeonEntryMotionScenario
{
    public override string Name => "dungeon_sprint_on_entry";

    protected override int DelayMs => 300;

    protected override void Moves(ScenarioScript s, int entry) => s
        .Tap(entry, InputActions.Holster)
        .Press(entry, InputActions.MoveForward);
}
/// <summary>The sweep with 50 ms one way on Ana's connection: still 0 clamps, no limit broken and no forced state.</summary>
public sealed class DungeonMovementSweepDelayScenario : DungeonMovementSweepScenario
{
    public override string Name => "dungeon_movement_sweep_delay";

    protected override int DelayMs => 50;
}

/// <summary>The sweep with one 130 ms frame of Ana's game while she sprints (a shader compile, a GC): still 0 clamps.</summary>
public sealed class DungeonMovementSweepLongFrameScenario : DungeonMovementSweepScenario
{
    public override string Name => "dungeon_movement_sweep_long_frame";

    protected override int LongFrameMs => 130;
}

/// <summary>The sweep at 50 ms one way on Ana's connection with one 130 ms frame of her game while she sprints: still 0 clamps.</summary>
public sealed class DungeonMovementSweepDelayLongFrameScenario : DungeonMovementSweepScenario
{
    public override string Name => "dungeon_movement_sweep_delay_long_frame";

    protected override int DelayMs => 50;

    protected override int LongFrameMs => 130;
}

// The shield charge from the dungeon scene's first frame (dodge held, forward held until 35 frames in). The scene's load runs
// several physics ticks in its first frames, so the first report can cover the whole 60-tick entry allowance of dodge and charge.
public sealed class DungeonChargeOnEntryScenario : DungeonEntryMotionScenario
{
    private bool _charged;

    public override string Name => "dungeon_charge_on_entry";

    protected override int AnaLevel => 5;

    protected override float MinAway => 4;

    protected override void Moves(ScenarioScript s, int entry)
    {
        s.At(entry, _ =>
            {
                var progress = PlayerController.Local!.SkillProgress ?? throw new ScenarioFailure("Ana has no skill progress");
                var unlock = progress.Tree.Unlock(ChargeWatch.ChargeId, 5, progress.Tree.PointsSpent + progress.Tree.Data.PointsPerRank);
                if (unlock != SkillTreeResult.Done) throw new ScenarioSetupError($"learning the shield charge at level 5: {unlock}");
            }, "Ana learns the shield charge")
            .Press(entry, InputActions.MoveForward)
            .Press(entry, InputActions.Dodge)
            .Release(entry + 35, InputActions.MoveForward)
            .Release(entry + 35, InputActions.Dodge);
        for (var f = entry; f <= entry + 60; f++)
            s.At(f, _ => _charged |= Ana.Motor is { State: MotorState.Attacking, IsRunning: true }, "watch for Ana's charge run");
    }

    protected override void MoreChecks(ScenarioScript s, int frame) =>
        s.Check(frame, "Ana's shield charge ran", _ => _charged);
}
#endif
