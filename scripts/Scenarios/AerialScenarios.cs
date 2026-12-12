using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Per-frame record of the player's air time for the aerial scenarios: jumps, landings, aerial starts, slams and frozen frames.</summary>
internal sealed class AirWatch
{
    public readonly record struct AirStart(int Frame, int Step, float Height, float VerticalSpeed);

    public List<int> Jumps { get; } = [];
    public List<int> Landings { get; } = [];
    public List<AirStart> AirStarts { get; } = [];
    public List<(int Frame, float Height)> Slams { get; } = [];

    /// <summary>Ground chain steps started.</summary>
    public int GroundStarts;

    /// <summary>Frames the player's gameplay clock was frozen by hit-stop while off the floor.</summary>
    public int FrozenInAir;

    /// <summary>Frame the slam's recovery started (the landing tick), and the frame the slam ended.</summary>
    public int SlamRecoveryAt = -1;
    public int SlamEndedAt = -1;

    private bool _wasSlamDropping;
    private bool _wasSlam;

    public void Observe(ScenarioContext ctx)
    {
        var player = AttackWatch.Player(ctx);
        var events = player.LastEvents;
        var chain = player.Motor.Chain;
        if (player.InHitStop && !player.StandsOnFloor) FrozenInAir++;
        if (events.HasFlag(MotorEvents.Jumped)) Jumps.Add(ctx.Frame);
        if (events.HasFlag(MotorEvents.Landed)) Landings.Add(ctx.Frame);
        if (events.HasFlag(MotorEvents.SlamStarted)) Slams.Add((ctx.Frame, player.FloorDistance));
        if (events.HasFlag(MotorEvents.AttackStarted) && chain.Step is not null) GroundStarts++;
        else if (events.HasFlag(MotorEvents.AttackStarted) && chain.AirStep is { } step)
            AirStarts.Add(new AirStart(ctx.Frame, step, player.FloorDistance, player.Motor.Velocity.Y));
        var dropping = chain.IsSlam && chain.Phase != AttackPhase.Recovery;
        if (_wasSlamDropping && chain.IsSlam && chain.Phase == AttackPhase.Recovery) SlamRecoveryAt = ctx.Frame;
        if (_wasSlam && !chain.IsSlam) SlamEndedAt = ctx.Frame;
        _wasSlamDropping = dropping;
        _wasSlam = chain.IsSlam;
    }
}

/// <summary>Jump and LMB tapped on the same tick: the jump starts on that tick and the aerial attack on the next one, while rising.</summary>
public sealed class JumpLmbSameTickScenario : Scenario
{
    private const int TapAt = 20;
    private const int Last = 80;

    private readonly AirWatch _air = new();

    public override string Name => "jump_lmb_same_tick_aerial";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => new LaunchWatch().Setup(ctx, yaw: Mathf.Pi), "player in the open, facing away from the dummy")
            .Check(TapAt - 1, "the player stands on the floor", ctx => AttackWatch.Player(ctx).Motor.State == MotorState.Grounded)
            .Tap(TapAt, InputActions.Jump)
            .Tap(TapAt, InputActions.AttackLeft);
        for (var f = TapAt; f <= Last; f++) s.At(f, _air.Observe, "watch the air time");
        s.Check(Last, "the jump on the tapped tick, the aerial attack on the next tick, rising, and no ground attack", ctx =>
            {
                ctx.Log($"jumps {string.Join(",", _air.Jumps)} air starts {string.Join(",", _air.AirStarts)}");
                return _air.Jumps.Count == 1 && _air.Jumps[0] <= TapAt + 1 && _air.AirStarts.Count >= 1
                    && _air.AirStarts[0] is { Step: 1 } a && a.Frame == _air.Jumps[0] + 1 && a.VerticalSpeed > 0f
                    && _air.GroundStarts == 0;
            })
            .End(Last);
    }
}

/// <summary>
/// Jumping in place and clicking LMB every other tick through the whole air time gives at most the data's
/// aerial chain, and the player lands; after landing a new jump allows a new aerial chain.
/// </summary>
public sealed class AirChainOncePerAirtimeScenario : Scenario
{
    private const int JumpAt = 20;
    private const int Last = 200;

    private readonly AirWatch _air = new();
    private int _secondJumpAt = -1;

    public override string Name => "air_chain_once_per_airtime";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => new LaunchWatch().Setup(ctx, yaw: Mathf.Pi), "player in the open, facing away from the dummy")
            .Check(JumpAt - 1, "the player stands on the floor", ctx => AttackWatch.Player(ctx).Motor.State == MotorState.Grounded)
            .Press(JumpAt, InputActions.Jump);
        for (var f = JumpAt; f <= Last; f++)
        {
            var frame = f;
            s.At(f, ctx =>
            {
                _air.Observe(ctx);
                if (frame == JumpAt + 2) ctx.SendNextFrame(InputActions.Jump, false);
                var landed = _air.Landings.Count > 0;
                if (!landed && frame > JumpAt) ctx.SendNextFrame(InputActions.AttackLeft, frame % 2 == 0);
                if (landed && _secondJumpAt < 0 && frame >= _air.Landings[0] + 10 && !AttackWatch.Player(ctx).Motor.Chain.IsAttacking)
                {
                    _secondJumpAt = frame;
                    ctx.SendNextFrame(InputActions.AttackLeft, false);
                    ctx.SendNextFrame(InputActions.Jump, true);
                }
                if (_secondJumpAt > 0 && frame == _secondJumpAt + 1) ctx.SendNextFrame(InputActions.Jump, false);
                if (_secondJumpAt > 0 && frame == _secondJumpAt + 6) ctx.SendNextFrame(InputActions.AttackLeft, true);
                if (_secondJumpAt > 0 && frame == _secondJumpAt + 7) ctx.SendNextFrame(InputActions.AttackLeft, false);
            }, "jump, click through the air time, land, jump again");
        }
        s.Check(Last, "at most the aerial chain in the first air time, which ended in a landing; a new chain after the next jump", ctx =>
            {
                var count = AttackWatch.Player(ctx).Motor.Chain.Tuning.Air.Count;
                ctx.Log($"jumps {string.Join(",", _air.Jumps)} landings {string.Join(",", _air.Landings)} air starts {string.Join(",", _air.AirStarts)}");
                if (_air.Landings.Count == 0 || _air.Jumps.Count < 2) return false;
                var first = _air.AirStarts.Where(a => a.Frame < _air.Landings[0]).ToList();
                var second = _air.AirStarts.Where(a => a.Frame > _air.Jumps[1]).ToList();
                return first.Count == count && first.Select(a => a.Step).SequenceEqual(Enumerable.Range(1, count))
                    && second.Count >= 1 && second[0].Step == 1;
            })
            .End(Last);
    }
}

/// <summary>
/// Launch, jump, two aerial hits keep the dummy airborne, then S+LMB in the air slams it down and it lands downed.
/// The dummy's air time stays within the juggle bound (plus hit-stop in world ticks), and the player's own
/// hit-stop in the air is at most one freeze per aerial attack and the slam. Screenshots of the juggle.
/// </summary>
public sealed class LaunchJuggleSlamScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 260;

    // Taps take two ticks to reach gameplay; at 1.5 m/s (the slowed fall) that is 0.05 m lower.
    private const float SlamHeightMargin = 0.1f;

    private readonly LaunchWatch _w = new();
    private readonly AirWatch _air = new();
    private int _phase;
    private int _jumpAt = -1;
    private bool _shotJuggle;
    private bool _shotSlam;
    private bool _shotDown;

    public override string Name => "launch_juggle_slam";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "launcher, then A1 and A2 on the airborne dummy, then the slam on it while still airborne", ctx =>
            {
                var p = LaunchWatch.Player(ctx);
                ctx.Log($"hits: {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId}/{h.Hit.Outcome}/{h.Before}@{h.Hit.Tick}"))}");
                ctx.Log($"air starts {string.Join(",", _air.AirStarts)} slams {string.Join(",", _air.Slams)}");
                var ids = _w.Hits.Where(h => h.Hit.Outcome == HitOutcome.Hit).Select(h => h.Hit.AttackId).ToList();
                return ids.SequenceEqual([p.LauncherAttackId, p.AirAttackId(1), p.AirAttackId(2), p.SlamAttackId])
                    && _w.Hits.Skip(1).All(h => h.Before == TargetState.Airborne)
                    && _w.Hits[3].Hit.Kind == AttackKind.Slam;
            })
            .Check(Last, "the slam drove the dummy down: it landed downed within a few ticks of the slam's hit-stop", ctx =>
            {
                var i = _w.Hits.FindLastIndex(h => h.Hit.Kind == AttackKind.Slam);
                ctx.Log($"slam hit at {(i < 0 ? "-" : _w.Hits[i].Hit.Tick)}, landed at {_w.LandWorldTick}, changes {string.Join(", ", _w.Changes)}");
                if (i < 0) return false;
                var hit = _w.Hits[i].Hit;
                return _w.LandWorldTick is { } land
                    && land > hit.Tick && land - hit.Tick <= hit.Reaction.HitStopTicks + 12
                    && _w.Changes.SkipWhile(c => c.State != TargetState.Airborne).Select(c => c.State).Take(2).SequenceEqual([TargetState.Airborne, TargetState.Downed]);
            })
            .Check(Last, "the dummy's air time stays within the juggle bound (own ticks) and the bound plus hit-stop (world ticks)", ctx =>
            {
                var bound = JuggleMath.AirtimeBoundTicks(LaunchWatch.Dummy(ctx).State.Tuning);
                if (_w.LaunchOwnTick is not { } up || _w.LandOwnTick is not { } down || _w.LaunchWorldTick is not { } wUp || _w.LandWorldTick is not { } wDown) return false;
                ctx.Log($"airtime {down - up} own, {wDown - wUp} world ticks; bound {bound}, hit-stop {_w.HitStopInAirtime}");
                return down - up <= bound && wDown - wUp <= bound + _w.HitStopInAirtime;
            })
            .Check(Last, "the player's hit-stop in the air is at most one freeze per aerial attack and the slam", ctx =>
            {
                var t = LaunchWatch.Player(ctx).Motor.Chain.Tuning;
                var bound = t.Air.Sum(a => a.HitStopTicks) + t.Slam.HitStopTicks;
                ctx.Log($"player frozen in the air {_air.FrozenInAir} frames, bound {bound}");
                return _air.FrozenInAir > 0 && _air.FrozenInAir <= bound;
            })
            .Check(Last, "the slam started at or above its minimum height, and the player landed", ctx =>
                _air.Slams.Count == 1 && _air.Slams[0].Height >= LaunchWatch.Player(ctx).Motor.Chain.Tuning.SlamMinHeight
                && _air.SlamRecoveryAt > 0)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        _air.Observe(ctx);
        var player = LaunchWatch.Player(ctx);
        var dummy = LaunchWatch.Dummy(ctx);
        var chain = player.Motor.Chain;
        switch (_phase)
        {
            case 0 when ctx.Frame == Begin:
                _w.TapLaunch(ctx);
                _phase = 1;
                break;
            case 1 when ctx.Frame == Begin + AttackWatch.InputLatency:
                // A side view for the screenshots, once the launcher faced the dummy.
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(100), Mathf.DegToRad(-10));
                break;
            case 1 when _w.Launches.Count == 1 && !chain.IsAttacking && player.Motor.State == MotorState.Grounded:
                _jumpAt = ctx.Frame;
                ctx.SendNextFrame(InputActions.Jump, true);
                _phase = 2;
                break;
            case 2 when player.Motor.State == MotorState.Airborne && !chain.IsAttacking:
                _w.Attacks.Tap(ctx, InputActions.AttackLeft);
                _phase = 3;
                break;
            case 3 when chain is { AirStep: 1, InChainWindow: true }:
                _w.Attacks.Tap(ctx, InputActions.AttackLeft);
                _phase = 4;
                break;
            case 4 when chain.AirStep == 2 && chain.CanCancel(AttackCancels.Slam)
                && player.FloorDistance >= chain.Tuning.SlamMinHeight + SlamHeightMargin:
                _w.TapLaunch(ctx);
                ctx.SendNextFrame(InputActions.Jump, false);
                _phase = 5;
                break;
        }
        if (!_shotJuggle && _w.Hits.Count(h => h.Hit.Outcome == HitOutcome.Hit) == 3)
        {
            _shotJuggle = true;
            ctx.Screenshot("juggle");
        }
        if (!_shotSlam && chain.IsSlam && chain.Phase == AttackPhase.Active)
        {
            _shotSlam = true;
            ctx.Screenshot("slam");
        }
        if (!_shotDown && _air.Slams.Count == 1 && dummy.State.State == TargetState.Downed && dummy.State.StateTicksLeft < dummy.State.Tuning.DownedTicks - 5)
        {
            _shotDown = true;
            ctx.Screenshot("slammed_down");
        }
    }
}

/// <summary>
/// A slam on a standing dummy is a normal hit (it flinches, is knocked back and stays upright), and after
/// landing the player recovers for exactly the slam's recovery ticks.
/// </summary>
public sealed class SlamStandingTargetScenario : Scenario
{
    private const int JumpAt = 20;
    private const int Last = 160;

    private readonly LaunchWatch _w = new();
    private readonly AirWatch _air = new();
    private bool _sent;
    private Vector3 _dummyStart;

    public override string Name => "slam_standing_target";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy")
            .At(JumpAt - 1, ctx => _dummyStart = LaunchWatch.Dummy(ctx).GlobalPosition, "remember where the dummy stands")
            .Press(JumpAt, InputActions.Jump);
        LaunchWatch.EveryFrame(s, _w, JumpAt, Last, ctx =>
        {
            _air.Observe(ctx);
            var player = LaunchWatch.Player(ctx);
            if (_sent || player.Motor.State != MotorState.Airborne) return;
            if (player.FloorDistance < player.Motor.Chain.Tuning.SlamMinHeight + 0.15f) return;
            _sent = true;
            _w.TapLaunch(ctx);
            ctx.SendNextFrame(InputActions.Jump, false);
        });
        s.Check(Last, "one slam hit on the standing dummy: it flinched, was pushed back and never went airborne or down", ctx =>
            {
                var dummy = LaunchWatch.Dummy(ctx);
                ctx.Log($"hits {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId}/{h.Before}"))} changes {string.Join(", ", _w.Changes)}; moved {dummy.GlobalPosition.DistanceTo(_dummyStart):0.000} m");
                return _w.Hits.Count == 1 && _w.Hits[0] is { Hit: { Kind: AttackKind.Slam, Outcome: HitOutcome.Hit } }
                    && _w.Changes.Select(c => c.State).Contains(TargetState.Flinch)
                    && _w.Changes.All(c => c.State is not (TargetState.Airborne or TargetState.Downed))
                    && dummy.GlobalPosition.DistanceTo(_dummyStart) > 0.2f;
            })
            .Check(Last, "after landing the slam recovers for exactly its recovery ticks", ctx =>
            {
                var recovery = LaunchWatch.Player(ctx).Motor.Chain.Tuning.Slam.RecoveryTicks;
                ctx.Log($"slam recovery from {_air.SlamRecoveryAt} to {_air.SlamEndedAt}, data {recovery}");
                return _air.Slams.Count == 1 && _air.SlamRecoveryAt > 0 && _air.SlamEndedAt - _air.SlamRecoveryAt == recovery;
            })
            .End(Last);
    }
}

/// <summary>
/// A slam that comes down on the dummy's head (the dummy is never floor) still ends: its recovery starts
/// within 20 frames of the slam starting, on top of the dummy; the player starts sliding off within 6 frames of
/// the recovery starting (feet 5 cm lower, still during the recovery) and ends on the floor.
/// The standing case takes the dummy's hurtbox off the hurtbox layer, so the slam misses and the dummy stays put;
/// the downed case puts the dummy down with a scripted launcher first (its body stays upright), and the slam passes over it.
/// </summary>
public abstract class SlamOntoEnemyScenarioBase : Scenario
{
    private const int Last = 240;
    private const int Window = 20;

    // The room's ceiling is 4.5 m up, so the 1.8 m player fits over the 2.1 m dummy only with the feet below 2.7 m.
    // Put 0.4 m off its axis, the straight-down height probe misses the dummy (radius 0.35) and finds the floor,
    // while the bodies (radius 0.35 each) still meet on the dummy's rounded top at a floor-steep angle (35°).
    private static readonly Vector3 OverDummy = new(0.4f, 2.6f, 0f);
    private const float DummyTop = 2.1f;

    // Pushed off the rounded top, the player slides down the dummy's side: measured 3 frames to drop 5 cm.
    // Without the push it stands on the top for the whole 18-tick recovery.
    private const float SlideDrop = 0.05f;
    private const int SlideFrames = 6;

    private readonly LaunchWatch _w = new();
    private readonly AirWatch _air = new();
    private Hitbox? _scripted;
    private int _placedAt = -1;
    private float _landedY = float.NaN;
    private int _slidAt = -1;
    private bool _backOnFloor;
    private bool _tapped;

    protected abstract bool Downed { get; }

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx, at: new Vector3(2f, 0f, -2f));
            if (!Downed)
            {
                LaunchWatch.Dummy(ctx).GetNode<Area3D>("Hurtbox").CollisionLayer = 0;
                return;
            }
            _scripted = new Hitbox
            {
                Name = "ScenarioLauncher", AttackId = "scenario_launcher", Damage = 1, Kind = AttackKind.Launcher,
                Team = Team.Players, Position = LaunchWatch.Dummy(ctx).GlobalPosition, StepsItself = true,
            };
            ctx.Scene.AddChild(_scripted);
        }, Downed ? "player off to the side, a scripted launcher hitbox on the dummy" : "player off to the side, the dummy's hurtbox off");
        if (Downed) s.At(10, _ => _scripted!.Activate(1), "launch the dummy with the scripted hitbox");
        LaunchWatch.EveryFrame(s, _w, 1, Last, Drive);
        s.Check(Last, "the player was put over the dummy and slammed", _ => _placedAt > 0 && _air.Slams.Count == 1)
            .Check(Last, "the slam's recovery started on top of the dummy within 20 frames of the slam starting", ctx =>
            {
                ctx.Log($"placed {_placedAt}, slam {string.Join(",", _air.Slams)}, recovery at {_air.SlamRecoveryAt}, ended {_air.SlamEndedAt}, feet at {_landedY:0.000}");
                var started = _air.Slams[0].Frame;
                return _air.SlamRecoveryAt > started && _air.SlamRecoveryAt - started <= Window && _landedY > DummyTop - 0.3f;
            })
            .Check(Last, "the player started sliding off the dummy at once, early in the slam's recovery", ctx =>
            {
                ctx.Log($"recovery at {_air.SlamRecoveryAt}, feet {SlideDrop} m below the landing height at {_slidAt}, slam ended {_air.SlamEndedAt}");
                return _slidAt > 0 && _slidAt - _air.SlamRecoveryAt <= SlideFrames && _slidAt < _air.SlamEndedAt;
            })
            .Check(Last, "no hit landed on the dummy", _ => _w.Hits.All(h => h.Hit.Outcome != HitOutcome.Hit))
            .Check(Last, "after the slam the player slid off the dummy and stands on the floor", _ => _backOnFloor)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        _air.Observe(ctx);
        var player = LaunchWatch.Player(ctx);
        var dummy = LaunchWatch.Dummy(ctx);
        var ready = Downed ? dummy.State.State == TargetState.Downed : ctx.Frame >= 10;
        if (_placedAt < 0 && ready)
        {
            _placedAt = ctx.Frame;
            player.Teleport(dummy.GlobalPosition + OverDummy);
        }
        else if (_placedAt > 0 && !_tapped && player.Motor.State == MotorState.Airborne
            && player.FloorDistance >= player.Motor.Chain.Tuning.SlamMinHeight + 0.3f)
        {
            _tapped = true;
            _w.TapLaunch(ctx);
        }
        var p = player.GlobalPosition;
        if (_air.SlamRecoveryAt == ctx.Frame) _landedY = p.Y;
        if (_air.SlamRecoveryAt > 0 && _slidAt < 0 && p.Y <= _landedY - SlideDrop) _slidAt = ctx.Frame;
        if (_air.SlamEndedAt > 0 && player.StandsOnFloor && player.GlobalPosition.Y < 0.1f) _backOnFloor = true;
        if (Downed && _placedAt > 0 && _air.SlamRecoveryAt < 0 && dummy.State.State != TargetState.Downed)
            ScenarioContext.Fail("the dummy got up while the slam was still dropping onto it (the drop never ended on its body)");
    }
}

public sealed class SlamOntoEnemyLandsScenario : SlamOntoEnemyScenarioBase
{
    public override string Name => "slam_onto_enemy_lands";
    protected override bool Downed => false;
}

public sealed class SlamOntoDownedEnemyLandsScenario : SlamOntoEnemyScenarioBase
{
    public override string Name => "slam_onto_downed_enemy_lands";
    protected override bool Downed => true;
}

/// <summary>A tapped Jump+LMB (a short hop) can still slam: S+LMB in A1's chain window starts the slam.</summary>
public sealed class HopSlamScenario : Scenario
{
    private const int TapAt = 20;
    private const int Last = 100;

    private readonly AirWatch _air = new();
    private readonly AttackWatch _attacks = new();
    private bool _sent;
    private float _peak;

    public override string Name => "hop_slam";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => new LaunchWatch().Setup(ctx, yaw: Mathf.Pi), "player in the open, facing away from the dummy")
            .Check(TapAt - 1, "the player stands on the floor", ctx => AttackWatch.Player(ctx).Motor.State == MotorState.Grounded)
            .Tap(TapAt, InputActions.Jump)
            .Tap(TapAt, InputActions.AttackLeft);
        for (var f = TapAt; f <= Last; f++)
            s.At(f, ctx =>
            {
                _attacks.Observe(ctx);
                _air.Observe(ctx);
                var player = AttackWatch.Player(ctx);
                _peak = Mathf.Max(_peak, player.GlobalPosition.Y);
                var chain = player.Motor.Chain;
                if (_sent || chain is not { AirStep: 1, InChainWindow: true }) return;
                _sent = true;
                ctx.SendNextFrame(InputActions.MoveBack, true);
                _attacks.Tap(ctx, InputActions.AttackLeft);
            }, "tap S+LMB in A1's chain window");
        s.At(Last - 10, ctx => ctx.SendNextFrame(InputActions.MoveBack, false), "let go of S");
        s.Check(Last, "a short hop, A1, then the slam from A1's chain window", ctx =>
            {
                ctx.Log($"peak {_peak:0.000} m, air starts {string.Join(",", _air.AirStarts)}, slams {string.Join(",", _air.Slams)}");
                return _sent && _air.AirStarts.Count == 1 && _air.Slams.Count == 1 && _air.Slams[0].Frame > _air.AirStarts[0].Frame;
            })
            .End(Last);
    }
}

/// <summary>
/// A slam that grazes the dummy's shoulder goes straight down: between the slam starting and its recovery
/// the player travels at most 0.5 m sideways, so sliding down a steep contact doesn't build up a skid.
/// The dummy's hurtbox is off its layer, so the slam misses and the dummy stays put.
/// </summary>
public sealed class SlamSkimsDummyShoulderScenario : Scenario
{
    private const int Last = 200;
    private const float MaxSideways = 0.5f;

    // 0.5 m off the dummy's axis the capsules (radius 0.35 each) meet 46° from vertical, steeper than the
    // floor angle, so the player slides down the shoulder instead of resting on it. The feet stay below the 4.5 m ceiling.
    private static readonly Vector3 OverShoulder = new(0.5f, 2.6f, 0f);

    private readonly LaunchWatch _w = new();
    private readonly AirWatch _air = new();
    private int _placedAt = -1;
    private bool _tapped;
    private Vector3 _atSlam;
    private float _sideways = float.NaN;

    public override string Name => "slam_skims_dummy_shoulder";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx, at: new Vector3(2f, 0f, -2f));
            LaunchWatch.Dummy(ctx).GetNode<Area3D>("Hurtbox").CollisionLayer = 0;
        }, "player off to the side, the dummy's hurtbox off");
        LaunchWatch.EveryFrame(s, _w, 1, Last, Drive);
        s.Check(Last, "the player was put over the dummy's shoulder, slammed and recovered", _ => _placedAt > 0 && _air.Slams.Count == 1 && _air.SlamRecoveryAt > 0)
            .Check(Last, "at most 0.5 m sideways between the slam starting and its recovery", ctx =>
            {
                ctx.Log($"slam {string.Join(",", _air.Slams)}, recovery at {_air.SlamRecoveryAt}, sideways {_sideways:0.000} m");
                return _sideways <= MaxSideways;
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        _air.Observe(ctx);
        var player = LaunchWatch.Player(ctx);
        if (_placedAt < 0 && ctx.Frame >= 10)
        {
            _placedAt = ctx.Frame;
            player.Teleport(LaunchWatch.Dummy(ctx).GlobalPosition + OverShoulder);
        }
        else if (_placedAt > 0 && !_tapped && player.Motor.State == MotorState.Airborne && player.FloorDistance >= player.Motor.Chain.Tuning.SlamMinHeight)
        {
            _tapped = true;
            _w.TapLaunch(ctx);
        }
        var p = player.GlobalPosition;
        if (_air.Slams.Count == 1 && _air.Slams[0].Frame == ctx.Frame) _atSlam = p;
        if (_air.SlamRecoveryAt == ctx.Frame) _sideways = new Vector2(p.X - _atSlam.X, p.Z - _atSlam.Z).Length();
    }
}
