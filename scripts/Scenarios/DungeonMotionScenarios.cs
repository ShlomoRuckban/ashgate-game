#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Motion;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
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

    /// <summary>A report numbered <paramref name="sequence"/> of <paramref name="pose"/> on the connection's own tick, with one input frame.</summary>
    public static PlayerReportMessage Report(ClientConnection c, uint sequence, PresencePose pose, MotorKind motor = MotorKind.Walk, uint appliedForcedId = 0,
        bool dodgePress = false, bool dodgeStart = false)
    {
        var own = OwnTick(c);
        var presses = dodgePress ? new[] { new ReportedPress(CommandKind.Dodge, Direction.Forward, 0) } : [];
        var frame = new ReportedInput(own, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>(presses));
        var starts = dodgeStart ? new[] { new ReportedStart(own, StartKind.Dodge, "") } : [];
        return new PlayerReportMessage(sequence, own, Math.Max(own - 6, 0), appliedForcedId, pose, motor, MotionFlags.None,
            new ValueList<ReportedInput>([frame]), new ValueList<ReportedStart>(starts));
    }
}

/// <summary>A bot connection that reports its player by hand and applies the forced states it is sent, as an honest client would.</summary>
internal sealed class HandReporter(ClientConnection connection)
{
    private uint _sequence;

    public PresencePose Pose { get; set; }

    public uint Applied { get; private set; }

    public List<ForcedStateMessage> Forced { get; } = [];


    public void Watch()
    {
        Pose = connection.StartPose!.Pose;
        Applied = connection.StartPose.ForcedId;
        connection.MessageReceived += m =>
        {
            if (m is not ForcedStateMessage f) return;
            Forced.Add(f);
            if (f.Id <= Applied) return;
            Applied = f.Id;
            Pose = f.Pose;
        };
    }

    public bool Send(PresencePose? pose = null, MotorKind motor = MotorKind.Walk, bool dodgePress = false, bool dodgeStart = false) =>
        connection.SendPlayerReport(BotReports.Report(connection, ++_sequence, pose ?? Pose, motor, Applied, dodgePress, dodgeStart));

}

/// <summary>
/// Ana (the game, level 5 with the shield charge learned) and Bo (a bot connection), a party in one dungeon process, at real time.
/// Ana runs, jumps, dodges, holsters and sprints, unholsters, does an L1 chain and a shield charge run. Bo's connection is shown each
/// of her poses (moving, airborne, dodging, moving holstered, and in an action; he stands still, reporting) within the interpolation delay plus two snapshots of
/// her game entering it; the dungeon process took her whole sweep with no limit broken and no tick clamped, so it sent her no forced
/// state.
/// </summary>
public sealed class DungeonMovementSweepScenario : DungeonDropScenario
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
    private const int Last = ChargeEnd + 40;
    private readonly Dictionary<string, int> _anaFirst = [];
    private readonly Dictionary<string, int> _boFirst = [];
    private HandReporter? _boHand;
    private int _frame;

    public override string Name => "dungeon_movement_sweep";

    protected override int AnaLevel => 5;

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, ctx =>
            {
                var progress = PlayerController.Local!.SkillProgress ?? throw new ScenarioFailure("Ana has no skill progress");
                var unlock = progress.Tree.Unlock(ChargeWatch.ChargeId, 5, progress.Tree.PointsSpent + progress.Tree.Data.PointsPerRank);
                if (unlock != SkillTreeResult.Done) throw new ScenarioSetupError($"learning the shield charge at level 5: {unlock}");
                _bo.Connection!.MessageReceived += OnBoMessage;
                _boHand = new HandReporter(_bo.Connection);
                _boHand.Watch();
            }, "Ana learns the shield charge; Bo stands and reports (a client is sent the others once it reported); watch what Bo is shown of her")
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
            .Release(ChargeEnd, InputActions.MoveForward);
        for (var f = 18; f <= Last; f++)
            s.At(f, _ =>
            {
                WatchAna();
                _boHand!.Send();
            }, "watch Ana's motor; Bo stands");
        s.At(Last, ctx =>
            {
                _bo.Connection!.MessageReceived -= OnBoMessage;
                ctx.Log($"Ana entered {Describe(_anaFirst)}; Bo was shown {Describe(_boFirst)}");
            }, "log the sweep")
            .Check(Last, "Ana went through every pose of the sweep", _ => new[] { "Moving", "Airborne", "Dodging", "Moving+holstered", "Attack", "ChargeRun" }.All(_anaFirst.ContainsKey));
        foreach (var (pose, ana) in new[] { ("Moving", "Moving"), ("Airborne", "Airborne"), ("Dodging", "Dodging"), ("Moving+holstered", "Moving+holstered"),
                     ("Other", "Attack"), ("Other@charge", "ChargeRun") })
        {
            s.Check(Last, $"Bo was shown Ana's {ana} pose within the interpolation delay plus two snapshots", ctx =>
            {
                var tuning = TownPresenceData.Load("[scenario]");
                var most = tuning.InterpolationDelayTicks + 2 * tuning.SnapshotIntervalTicks;
                if (!_boFirst.TryGetValue(pose, out var shown) || !_anaFirst.TryGetValue(ana, out var entered)) return false;
                ctx.Measured($"Bo shown {ana} {shown - entered} frames after Ana entered it (most {most})");
                return shown >= entered && shown - entered <= most;
            });
        }
        s.Check(Last, "Ana's game was sent no forced state", ctx => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { ForcedApplied: 0, AppliedForcedId: 0 });
        WaitDungeon(s, Last + 1, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", "0", "0", "0", "0", ..], "the dungeon took Ana's sweep with 0 limit breaks, 0 clamps and no forced state");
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
#endif
