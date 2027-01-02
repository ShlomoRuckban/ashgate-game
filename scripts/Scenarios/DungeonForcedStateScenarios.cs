#if DEBUG
using System;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Online.Testing;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>
/// Bo (a bot connection, in a party with Ana in one dungeon process, at real time) reports by hand but ignores forced states: after
/// one report over the speed cap he keeps naming applied id 0 and reports poses 20 m away, with dodge and attack starts. The
/// dungeon's pose for him stays the forced one, Ana's game never shows him move, the dungeon re-sends the forced state within its
/// acknowledgement limit and logs it, and it takes none of his starts. Once he applies it, his reports and an honest dodge are taken.
/// </summary>
public sealed class ForcedStateNeverAckedScenario : DungeonDropScenario
{
    private const int Settle = 30;
    private const int Ignored = 30;
    private HandReporter? _hand;
    private PresencePose _forcedPose;
    private long _firstAt = -1;
    private long _resentAt = -1;
    private int _shownFrames;
    private float _shownAway;

    public override string Name => "forced_state_never_acked";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, _ =>
        {
            _hand = new HandReporter(_bo.Connection!) { IgnoreForced = true };
            _hand.Watch();
            _bo.Connection!.MessageReceived += m =>
            {
                if (m is not ForcedStateMessage { Id: 1 }) return;
                var now = (long)Godot.Engine.GetPhysicsFrames();
                if (_firstAt < 0) _firstAt = now;
                else if (_resentAt < 0) _resentAt = now;
            };
        }, "Bo reports by hand from his start pose and ignores forced states");
        var f = 18;
        for (var i = 0; i < Settle; i++, f++) s.At(f, _ => _hand!.Send(), "Bo stands still");
        s.At(f, _ => _hand!.Send(_hand.Pose with { Z = _hand.Pose.Z - 3, State = PoseState.Moving }), "Bo reports a pose 3 m away one tick later")
            .WaitUntil(f, "Bo was sent forced state 1", _ => _firstAt >= 0, NetSeconds)
            .At(f, _ => _forcedPose = _hand!.Forced[0].Pose, "note the pose the dungeon forces him back to (the one it held)");
        f++;
        for (var i = 0; i < Ignored; i++, f++)
        {
            var step = i;
            s.At(f, ctx =>
            {
                var away = _hand!.Pose with { Z = _hand.Pose.Z - 20, State = PoseState.Moving };
                if (step % 10 == 2) _hand.Send(away with { State = PoseState.Dodging }, MotorKind.Dodge, dodgePress: true, dodgeStart: true);
                else if (step % 10 == 7) _hand.Send(away, MotorKind.Attack, attackId: "L1");
                else _hand.Send(away);
                WatchAna(ctx);
            }, "Bo, still naming id 0, reports poses 20 m away with dodge and attack starts; watch Ana's view of him");
        }
        // Re-sends come every acknowledgement limit while he ignores it, so any count from 1 on holds (the check's timing varies under load).
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "1", _, "1", var resends, _, _, _, "0", ..]
                && int.TryParse(resends, out var n) && n >= 1,
            "the dungeon holds 1 break for Bo, forced state 1 still unacknowledged and re-sent, and took none of his starts");
        s.WaitUntil(f, "the dungeon re-sent forced state 1 and logged it", _ => _resentAt >= 0 && DungeonLogged($"player {_boDungeonId} {DungeonMotion.ResendLine} 1"), NetSeconds)
            .Check(f, "the re-send came within the acknowledgement limit", ctx =>
            {
                var limit = DungeonMotionData.Load("[scenario]").ForcedAckLimitTicks;
                ctx.Measured($"the re-send reached Bo {_resentAt - _firstAt} frames after the first (limit {limit} ticks)");
                return _resentAt - _firstAt <= limit + 6;
            })
            .Check(f, "Ana's game showed Bo through those reports and never away from the forced pose", ctx =>
            {
                ctx.Measured($"Ana showed Bo on {_shownFrames} of {Ignored} frames, at most {_shownAway:0.00} m from the forced pose");
                return _shownFrames >= Ignored - 5 && _shownAway < 0.5f;
            });
        s.At(f + 1, _ =>
            {
                _hand!.IgnoreForced = false;
                _hand.Apply();
            }, "Bo applies the forced state");
        f += 2;
        for (var i = 0; i < 40; i++, f++)
        {
            var step = i;
            s.At(f, _ =>
            {
                if (step == 10) _hand!.Send(dodgePress: true);
                else if (step == 11) _hand!.Send(_hand.Pose with { State = PoseState.Dodging }, MotorKind.Dodge, dodgeStart: true);
                else _hand!.Send();
            }, "Bo stands at the forced pose, naming its id, and dodges once in place");
        }
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "1", _, "1", "0", _, _, _, "1", ..],
            "the acknowledgement came: 1 break, nothing pending, and his honest dodge was taken");
        WaitDungeon(s, f, () => $"presence {_bo.Character}", r => r.Split(' ') is ["ok", var x, var y, var z, ..]
            && Math.Abs(P(x) - _forcedPose.X) < 0.01f && Math.Abs(P(y) - _forcedPose.Y) < 0.01f && Math.Abs(P(z) - _forcedPose.Z) < 0.01f,
            "the dungeon holds Bo at the forced pose");
        AnaLeavesRun(s, f + 1);
        WaitRoutine(s, f + 4, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, f + 5);
        s.At(f + 6, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(f + 7);
    }

    private void WatchAna(ScenarioContext ctx)
    {
        var presence = ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName);
        if (presence?.Remote(_boDungeonId) is not { } node) return;
        _shownFrames++;
        var at = node.GlobalPosition;
        var away = new Godot.Vector2(at.X - _forcedPose.X, at.Z - _forcedPose.Z).Length();
        _shownAway = Math.Max(_shownAway, away);
    }

    private static float P(string text) => float.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>
/// Bo (a bot connection, in a party with Ana in one dungeon process, at real time) reports naming forced state 3 while none was sent:
/// refused and counted, and his connection stays, so his next honest reports are taken. Then he breaks the speed cap, ignores forced
/// state 1 and his game quits; a fresh game process reconnects, its start pose names forced state 1, and its first report is taken.
/// </summary>
public sealed class ForcedStateIdsRejoinScenario : DungeonDropScenario
{
    private const int Settle = 30;
    private HandReporter? _hand;
    private uint _honest;

    public override string Name => "forced_state_ids_rejoin";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, _ =>
        {
            _hand = new HandReporter(_bo.Connection!) { IgnoreForced = true };
            _hand.Watch();
        }, "Bo reports by hand from his start pose");
        var f = 18;
        for (var i = 0; i < Settle; i++, f++) s.At(f, _ => _hand!.Send(), "Bo stands still");
        for (var i = 0; i < 5; i++, f++) s.At(f, _ => _hand!.Send(applied: 3), "Bo names forced state 3, never sent");
        for (var i = 0; i < 10; i++, f++) s.At(f, _ => { _hand!.Send(); _honest = _hand.Sequence; }, "Bo stands still, naming no forced state");
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "0", _, "0", "0", _, var refused, ..] && refused == "5",
            "the dungeon refused and counted his 5 reports naming an id never sent");
        WaitDungeon(s, f, () => $"presence {_bo.Character}", r => r.Split(' ') is ["ok", _, _, _, var seq, ..] && seq == _honest.ToString(CultureInfo.InvariantCulture),
            "his connection stayed: the dungeon took his honest reports after them");
        s.Check(f, "Bo is still connected", _ => _bo.Connection!.Status == ConnectionStatus.Connected);
        f++;
        s.At(f, _ => _hand!.Send(_hand.Pose with { Z = _hand.Pose.Z - 3, State = PoseState.Moving }), "Bo reports a pose 3 m away one tick later")
            .WaitUntil(f, "Bo was sent forced state 1, which he ignores", _ => _hand!.Forced.Any(m => m.Id == 1), NetSeconds)
            .At(f + 1, _ => _bo.Connection!.Quit(), "Bo's game quits before applying it")
            .WaitUntil(f + 1, "the dungeon dropped Bo", _ => DungeonLogged($"player {_boDungeonId} dropped; held for"), NetSeconds);
        ReconnectBo(s, f + 2);
        f += 7;
        s.WaitUntil(f, "Bo's new connection has its start pose", _ => _bo.Connection!.StartPose is not null, NetSeconds)
            .Check(f, "its start pose names forced state 1, the latest sent to him", _ => _bo.Connection!.StartPose!.ForcedId == 1)
            .At(f, _ =>
            {
                _hand = new HandReporter(_bo.Connection!);
                _hand.Watch();
            }, "Bo's fresh game reports by hand from its start pose");
        f++;
        s.At(f, _ => _hand!.Send(), "Bo's fresh game sends its first report, naming forced state 1");
        WaitDungeon(s, f + 1, () => $"presence {_bo.Character}", r => r.Split(' ') is ["ok", _, _, _, var seq, ..] && seq == "1",
            "the dungeon took the fresh game's first report");
        f += 2;
        for (var i = 0; i < 9; i++, f++) s.At(f, _ => _hand!.Send(), "Bo's fresh game stands still, naming forced state 1");
        WaitDungeon(s, f, () => $"presence {_bo.Character}", r => r.Split(' ') is ["ok", _, _, _, var seq, ..] && seq == "10",
            "the dungeon took the fresh game's reports after it");
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "1", _, "1", "0", ..], "1 break, forced state 1 acknowledged by the rejoin");
        AnaLeavesRun(s, f + 1);
        WaitRoutine(s, f + 4, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, f + 5);
        s.At(f + 6, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(f + 7);
    }
}

/// <summary>
/// Ana (the game, 50 ms one way on her connection) and Bo (a bot connection standing still, reporting), a party in one dungeon
/// process, at real time. Three times, Ana holds forward and dodges, presses dodge twice more while that dodge runs (her buffer
/// holds the presses), and meanwhile a routine makes the dungeon move her to the pose it holds (as a room seal would), so the forced
/// state lands while a press stamped inside its window is buffered. Her game applies each of the three and starts no dodge from
/// those presses; the dungeon takes every report after each acknowledgement: no limit broken, so no forced state of its own. A
/// fresh dodge after the last one is taken.
/// </summary>
public sealed class MashDodgeAcrossForcedStateScenario : DungeonDropScenario
{
    private const int Go = 20;
    private const int Cycle = 60;
    private const int Cycles = 3;
    private const int Last = Go + Cycles * Cycle + 60;
    private HandReporter? _boHand;
    private readonly int[] _appliedAt = [-1, -1, -1];
    private int _dodgesAfterLast;

    public override string Name => "mash_dodge_across_forced_state";

    private static PlayerController Ana => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    protected override void BeforeEnter(ScenarioScript s, int frame) =>
        s.At(frame, ctx => Connection(ctx).Conditions = new NetworkConditions(50, 0, 0, 1), "50 ms one way on Ana's connection");

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.WaitUntil(17, "Ana's game reports to the dungeon (its ping samples agreed on the server's tick)", ctx => Presence(ctx)?.Dungeon is { Synced: true, Started: true },
                NetSeconds, setup: true)
            .At(17, _ =>
            {
                _boHand = new HandReporter(_bo.Connection!);
                _boHand.Watch();
            }, "Bo stands and reports")
            .Press(Go, InputActions.MoveForward)
            .Release(Last - 10, InputActions.MoveForward);
        for (var c = 0; c < Cycles; c++)
        {
            // The routine's forced state reached Ana 5 to 10 frames after it was asked (measured: 5 to 7 on CI, 7 to 10 under
            // load here): the press at +3 is buffered behind the running dodge (it ends at +14) and stamped inside the forced
            // state's window, and so is the one at +5 unless the forced state came first; then the carried hold drops it.
            var ask = Go + 20 + c * Cycle;
            s.Tap(ask - 10, InputActions.Dodge)
                .Tap(ask + 3, InputActions.Dodge)
                .Tap(ask + 5, InputActions.Dodge)
                .At(ask, _ => AskRoutine(Server!, $"dungeon_routine {InstanceId} force {Hero}"), "a routine makes the dungeon move Ana to the pose it holds");
        }
        s.Tap(Last - 30, InputActions.Dodge);
        for (var f = 18; f <= Last; f++)
        {
            var frame = f;
            s.At(f, ctx =>
            {
                _boHand!.Send();
                var applied = Presence(ctx)?.Dungeon?.ForcedApplied ?? 0;
                if (applied is > 0 and <= Cycles && _appliedAt[applied - 1] < 0) _appliedAt[applied - 1] = frame;
                if (applied == Cycles && (Ana.LastEvents & MotorEvents.DodgeStarted) != 0) _dodgesAfterLast++;
            }, "Bo stands; note when Ana's game applies each forced state, and her dodges after the last");
        }
        s.Check(Last, "the dungeon answered the last routine with forced state 3", _ => DungeonReply("force")?.EndsWith("ok 3", StringComparison.Ordinal) == true)
            .Check(Last, "Ana's game applied those three forced states and no other", ctx =>
            {
                ctx.Measured($"Ana's game applied them on frames {string.Join(", ", _appliedAt)} (asked on {string.Join(", ", Enumerable.Range(0, Cycles).Select(c => Go + 20 + c * Cycle))})");
                return Presence(ctx)?.Dungeon is { ForcedApplied: Cycles, AppliedForcedId: Cycles };
            })
            .Check(Last, "Ana's fresh dodge after the last one started", ctx =>
            {
                ctx.Measured($"Ana's game started {_dodgesAfterLast} dodges after the last forced state");
                return _dodgesAfterLast == 1;
            });
        WaitDungeon(s, Last + 1, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", _, "3", "0", ..],
            "the dungeon holds 0 limit breaks for Ana and forced state 3 acknowledged");
        AnaLeavesRun(s, Last + 2);
        WaitRoutine(s, Last + 5, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, Last + 6);
        s.At(Last + 7, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(Last + 8);
    }

    private static TownPresenceClient? Presence(ScenarioContext ctx) => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName);
}
#endif
