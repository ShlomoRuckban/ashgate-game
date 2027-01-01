#if DEBUG
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Items;
using Ashgate.Online;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Ana (the game) and Bo (a bot connection reporting by hand), a party in one dungeon process, at real time. On Ana's client the
/// server decides hits and loot: her hit pipeline is held quiet, the ground drops roll and claim nothing, the run starts nothing
/// and no enemy is in her scene. Bo swings L1 twice (his reports name the starts) while Ana does an L1 chain and presses pick-up:
/// her local pipeline opens no activation (its opened count stays 0) though her swings asked it to, and no pick-up claim is made.
/// The dungeon takes both players' swings with no limit broken.
/// </summary>
public sealed class DungeonClientNoAuthorityScenario : DungeonDropScenario
{
    private const int Go = 30;
    private const int BoSwing = Go + 5;
    private const int BoSwingAgain = BoSwing + 50;
    private const int SwingFrames = 40;
    private const int PickUpAt = Go + 80;
    private const int Last = BoSwingAgain + SwingFrames + 10;
    private HandReporter? _boHand;
    private int _refusedBefore = -1;
    private int _anaStarts;

    public override string Name => "dungeon_client_no_authority";

    private static PlayerController Ana => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.WaitUntil(17, "Ana's game reports to the dungeon (its ping samples agreed on the server's tick)", ctx =>
            ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { Synced: true }, NetSeconds, setup: true);
        s.At(17, _ =>
            {
                if (HitPipeline.Instance is not { ActivationsBegun: 0 } pipeline)
                    throw new ScenarioSetupError($"Ana's client opened {HitPipeline.Instance?.ActivationsBegun} activations before the swings");
                _refusedBefore = pipeline.QuietRefusals;
                _boHand = new HandReporter(_bo.Connection!);
                _boHand.Watch();
            }, "note the pipeline's refusals; Bo reports by hand")
            .Tap(Go, InputActions.AttackLeft)
            .Tap(Go + 12, InputActions.AttackLeft)
            .Tap(Go + 24, InputActions.AttackLeft)
            .Tap(PickUpAt, InputActions.PickUp);
        for (var f = 18; f <= Last; f++)
        {
            var at = f;
            s.At(f, _ =>
            {
                if ((Ana.LastEvents & MotorEvents.AttackStarted) != 0) _anaStarts++;
                var swing = (at >= BoSwing && at < BoSwing + SwingFrames) || (at >= BoSwingAgain && at < BoSwingAgain + SwingFrames);
                var start = at == BoSwing || at == BoSwingAgain ? "L1" : null;
                _boHand!.Send(_boHand.Pose with { State = swing ? PoseState.Other : PoseState.Idle }, swing ? MotorKind.Attack : MotorKind.Walk, attackStart: start);
            }, "count Ana's attack starts; Bo swings L1 (his report names it) and stands");
        }
        s.Check(Last, "Ana did an L1 chain", ctx =>
            {
                ctx.Measured($"Ana started {_anaStarts} attacks");
                return _anaStarts >= 3;
            })
            .Check(Last, "Ana's local hit pipeline opened no activation while Bo and she swung (its opened count stays 0)", _ => HitPipeline.Instance!.ActivationsBegun == 0)
            .Check(Last, "her swings asked the quiet pipeline for activations", ctx =>
            {
                var asked = HitPipeline.Instance!.QuietRefusals - _refusedBefore;
                ctx.Measured($"{asked} activations refused while quiet");
                return asked >= 3;
            })
            .Check(Last, "Ana's pick-up press made no claim on her client", ctx => Drops(ctx) is { LastClaimTick: -1 })
            .Check(Last, "no enemy is in Ana's scene", ctx => !HasEnemy(ctx.Tree.CurrentScene))
            .Check(Last, "Ana's hit pipeline is held quiet", _ => HitPipeline.Instance!.Quiet)
            .Check(Last, "Ana's ground drops are quiet", ctx => Drops(ctx) is { Quiet: true })
            .Check(Last, "Ana's dungeon run started nothing and its rooms are quiet", _ => DungeonRun.Current is { Online: true, Run: null } run && run.Rooms.All(r => r.Quiet))
            .Check(Last, "Ana's game was sent no forced state", ctx => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { ForcedApplied: 0, AppliedForcedId: 0 });
        WaitDungeon(s, Last + 1, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", "0", "0", "0", "0", ..], "the dungeon took Ana's L1 chain with 0 limit breaks, 0 clamps and no forced state");
        WaitDungeon(s, Last + 2, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "0", _, "0", ..], "the dungeon took Bo's swings with no limit broken and no forced state");
        AnaLeavesRun(s, Last + 3);
        WaitRoutine(s, Last + 6, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, Last + 7);
        s.At(Last + 8, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(Last + 9);
    }

    private static GroundDrops? Drops(ScenarioContext ctx) => ctx.Tree.CurrentScene?.GetChildren().OfType<GroundDrops>().FirstOrDefault();

    private static bool HasEnemy(Node? node) => node is not null && (node is Enemy || node.GetChildren().Any(HasEnemy));
}

/// <summary>
/// Ana (the game) and Bo (a bot connection reporting by hand), a party in one dungeon process, at real time. Ana taps L1 and, a
/// few ticks before its dodge cancel window opens, presses dodge: her buffered dodge fires on the window's first tick, and the
/// dungeon takes it (no limit broken). Bo reports an L1 start and a dodge two ticks later, inside its commitment: the dungeon sends
/// him a forced state and logs the commitment he broke with its numbers. His second L1, dodged out of once its commitment is over,
/// is taken.
/// </summary>
public sealed class DungeonActionCommitmentScenario : DungeonDropScenario
{
    private const int Go = 30;
    private const int BoEarly = Go + 60;
    private const int BoLate = BoEarly + 80;
    private const int Last = BoLate + 60;
    private HandReporter? _boHand;
    private int _commit = -1;
    private int _anaAttackAt = -1;
    private int _anaDodgeAt = -1;
    private int _anaDodgeTick = -1;
    private bool _dodgeSent;

    public override string Name => "dungeon_action_commitment";

    private static PlayerController Ana => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.WaitUntil(17, "Ana's game reports to the dungeon (its ping samples agreed on the server's tick)", ctx =>
            ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { Synced: true }, NetSeconds, setup: true);
        s.At(17, ctx =>
            {
                var l1 = Ana.ReportData().Attacks.Left[0];
                _commit = ActionTimings.Of(l1, Ana.ReportData().Movement).CommitTicks;
                if (_commit < 4 || l1.CancelWindow.IsEmpty) throw new ScenarioSetupError($"L1 commits for {_commit} ticks (cancel window {l1.CancelWindow}); the scenario needs a dodge cancel window");
                ctx.Log($"L1 commits for {_commit} ticks");
                _boHand = new HandReporter(_bo.Connection!);
                _boHand.Watch();
            }, "read L1's commitment; Bo reports by hand")
            .Tap(Go, InputActions.AttackLeft);
        for (var f = 18; f <= Last; f++)
        {
            var at = f;
            s.At(f, ctx =>
            {
                WatchAna(ctx);
                Bo(at);
            }, "Ana dodges as soon as her L1 lets her; Bo swings and dodges");
        }
        s.Check(BoEarly - 1, "Ana's buffered dodge fired as soon as her L1's cancel window opened", ctx =>
            {
                ctx.Measured($"Ana's dodge started on L1's tick {_anaDodgeTick} ({_anaDodgeAt - _anaAttackAt} frames after the attack), commitment {_commit}");
                // The dodge is taken on the tick the motor checks it, at the window's first tick or the one after.
                return _anaAttackAt > 0 && _anaDodgeAt > 0 && _anaDodgeTick >= _commit && _anaDodgeTick <= _commit + 1;
            })
            .WaitUntil(BoEarly + 3, "Bo was sent forced state 1 for the dodge inside his L1's commitment", _ => _boHand!.Forced.Any(m => m.Id == 1), NetSeconds)
            .WaitUntil(BoEarly + 3, "the dungeon logged the commitment with its numbers",
                _ => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ForcedLine}: Committed (2 ticks after its start, committed for {_commit})"), NetSeconds)
            .Check(Last, "Ana's game was sent no forced state", ctx => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { ForcedApplied: 0, AppliedForcedId: 0 });
        WaitDungeon(s, Last + 1, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", "0", "0", "0", "0", ..], "the dungeon took Ana's L1 and her dodge out of it with 0 limit breaks, 0 clamps and no forced state");
        WaitDungeon(s, Last + 2, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "1", _, "1", "0", ..], "the dungeon holds 1 break for Bo (his early dodge; his late one was taken), forced state 1 acknowledged");
        AnaLeavesRun(s, Last + 3);
        WaitRoutine(s, Last + 6, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, Last + 7);
        s.At(Last + 8, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(Last + 9);
    }

    private void WatchAna(ScenarioContext ctx)
    {
        var motor = Ana.Motor;
        if ((Ana.LastEvents & MotorEvents.AttackStarted) != 0 && motor.Chain.Attack?.Id == "L1" && _anaAttackAt < 0)
        {
            _anaAttackAt = ctx.Frame;
            ctx.SendNextFrame(InputActions.AttackLeft, false);
        }
        // Pressed a few ticks before the window, the dodge waits in the buffer and fires on the window's first tick.
        if (_anaAttackAt > 0 && !_dodgeSent && motor.State == MotorState.Attacking && motor.Chain.Tick >= _commit - 4)
        {
            _dodgeSent = true;
            ctx.SendNextFrame(InputActions.Dodge, true);
        }
        else if (_dodgeSent && _anaDodgeAt < 0 && ctx.Frame > _anaAttackAt) ctx.SendNextFrame(InputActions.Dodge, false);
        if (_anaDodgeAt < 0 && (Ana.LastEvents & MotorEvents.DodgeStarted) != 0)
        {
            _anaDodgeAt = ctx.Frame;
            _anaDodgeTick = _anaDodgeAt - _anaAttackAt;
        }
    }

    // Bo: L1 then a dodge 2 ticks in (early), later L1 then a dodge once its commitment is over (late); he stands otherwise.
    private void Bo(int frame)
    {
        var hand = _boHand!;
        foreach (var (swing, dodgeAfter) in new[] { (BoEarly, 2), (BoLate, _commit) })
        {
            if (frame == swing)
            {
                hand.Send(hand.Pose with { State = PoseState.Other }, MotorKind.Attack, attackStart: "L1");
                return;
            }
            if (frame > swing && frame < swing + dodgeAfter)
            {
                hand.Send(hand.Pose with { State = PoseState.Other }, MotorKind.Attack);
                return;
            }
            if (frame == swing + dodgeAfter)
            {
                hand.Send(hand.Pose with { State = PoseState.Dodging }, MotorKind.Dodge, dodgePress: true, dodgeStart: true);
                return;
            }
        }
        hand.Send();
    }
}
#endif
