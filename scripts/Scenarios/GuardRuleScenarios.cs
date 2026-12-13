using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Raising the guard to cut L2's recovery short must not out-damage the plain
/// chain. Run 1 mashes LMB (the plain L1 L2 L3 chain, every click waiting when
/// a window opens); run 2 loops L1, L2, Q on L2's first cancel tick, then
/// releases Q and clicks on the next tick, mashing LMB until the next L1. Each
/// run counts the dummy's damage over the 300 world ticks from its first
/// attack. The dummy stands against the north wall so knockback can't carry it
/// out of reach; every attack in each window lands (the last may land just after it).
/// </summary>
public sealed class GuardCancelLoopDpsScenario : Scenario
{
    private const int Window = 300;
    private const int Begin = 20;
    private const int Gap = 40;
    private const int LastFrame = Begin + 2 * Window + 3 * Gap;
    private static readonly Vector3 DummySpot = new(0, 0, HitStopSetup.NorthWallFace + HitStopSetup.DummyRadius);
    private static readonly Vector3 PlayerSpot = DummySpot + new Vector3(0, 0, 1.5f);
    private static readonly ChainStep L2 = new(AttackButton.Left, 2);

    private enum Run { Plain, Loop }

    private readonly List<(int Frame, int Damage)> _hits = [];
    private readonly List<(int Frame, ChainStep Step)> _starts = [];
    private readonly List<int> _guardTicks = [];
    private Run _run = Run.Plain;
    private int _frame;
    private int _runStart = -1;
    private int _loopBegin = -1;
    private int _loopEnd = -1;
    private int _lastTap = -100;
    private int _lastGuardedL2 = -1;
    private int _l2Start = -1;
    private ChainStep? _prevStep;
    private int _prevTick = -1;
    private (int Damage, int Hits, int Starts)? _plain;
    private (int Damage, int Hits, int Starts)? _loop;

    public override string Name => "guard_cancel_loop_dps";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DummySetup.Dummy(ctx).Teleport(DummySpot);
                DodgeSetup.Place(ctx, PlayerSpot);
                var player = DodgeSetup.Player(ctx);
                DummySetup.Dummy(ctx).HitReceived += hit =>
                {
                    if (hit.AttackerId == player.GetInstanceId()) _hits.Add((_frame, hit.Damage));
                };
            }, "dummy against the north wall, the player 1.5 m in front of it facing it")
            .Check(Begin - 1, "the player stands still with the shipped data", ctx =>
                DodgeSetup.Player(ctx) is { Motor.State: MotorState.Grounded, AttackDataProblems.Count: 0 });
        for (var f = Begin; f < LastFrame; f++) s.At(f, Drive, "drive the run");
        s.Check(LastFrame, "both runs finished", ctx =>
            {
                ctx.Log($"plain {_plain}, loop {_loop} (damage, hits, attacks); attacks: "
                        + string.Join(" ", _starts.Select(st => $"{st.Frame}:{PlayerController.StepName(st.Step)}")));
                return _plain is not null && _loop is not null;
            })
            .Check(LastFrame, "the plain run chained L1 L2 L3 and every attack landed", _ =>
                _plain is { } p && p.Hits >= p.Starts - 1 && p.Starts >= 6
                && _starts.Where(st => st.Frame < _loopBegin).Any(st => st.Step.Step == 3))
            .Check(LastFrame, "the loop raised the guard on L2's first cancel tick every time, never reached L3, and every attack landed", ctx =>
            {
                var cancel = DodgeSetup.Player(ctx).Motor.Chain.Tuning[L2].CancelWindow.Start;
                ctx.Log($"guard raised on L2 ticks {string.Join(" ", _guardTicks)} (cancel window opens on {cancel})");
                return _loop is { } l && l.Hits >= l.Starts - 1 && _guardTicks.Count >= 4 && _guardTicks.All(t => t == cancel)
                    && _starts.Where(st => st.Frame >= _loopBegin && st.Frame < _loopEnd).All(st => st.Step.Step < 3);
            })
            .Check(LastFrame, "the guard loop dealt no more damage than the plain chain over the same ticks", ctx =>
            {
                ctx.Log($"plain: {_plain} (damage, hits, attacks); guard loop: {_loop}; guard release {DodgeSetup.Player(ctx).Motor.Guard.GuardReleaseTicks} ticks");
                return _plain is { } p && _loop is { } l && l.Damage <= p.Damage;
            })
            .End(LastFrame);
    }

    private void Drive(ScenarioContext ctx)
    {
        _frame = ctx.Frame + 1;
        if (ctx.Frame == _lastTap + 1) ctx.SendNextFrame(InputActions.AttackLeft, false);
        var player = DodgeSetup.Player(ctx);
        if (ctx.Frame == _loopBegin - Gap / 2)
        {
            DummySetup.Dummy(ctx).Teleport(DummySpot);
            DodgeSetup.Place(ctx, PlayerSpot);
        }
        var chain = player.Motor.Chain;
        var events = player.LastEvents;
        if (events.HasFlag(MotorEvents.AttackStarted) && chain.Step is { } started)
        {
            _starts.Add((ctx.Frame, started));
            if (_runStart < 0 && (_run == Run.Plain || ctx.Frame >= _loopBegin)) _runStart = ctx.Frame;
            if (started == L2) _l2Start = ctx.Frame;
        }
        if (events.HasFlag(MotorEvents.GuardStarted))
        {
            if (_prevStep == L2) _guardTicks.Add(_prevTick + 1);
            ctx.SendNextFrame(InputActions.Guard, false);
            Tap(ctx);
        }
        _prevStep = chain.Step;
        _prevTick = chain.Tick;

        if (_runStart >= 0 && ctx.Frame >= _runStart + Window) FinishRun(ctx);
        if (_loop is not null || (_run == Run.Loop && ctx.Frame < _loopBegin)) return;

        if (_run == Run.Loop && chain.Step == L2 && _lastGuardedL2 != _l2Start)
        {
            // No clicks during L2: Q on its first cancel tick instead.
            if (chain.Tick >= chain.Tuning[L2].CancelWindow.Start - AttackWatch.InputLatency)
            {
                ctx.SendNextFrame(InputActions.Guard, true);
                _lastGuardedL2 = _l2Start;
            }
            return;
        }
        if (_run == Run.Loop && player.Motor.IsGuarding) return;
        if (ctx.Frame - _lastTap >= 2) Tap(ctx);
    }

    private void Tap(ScenarioContext ctx)
    {
        if (ctx.Frame - _lastTap < 2) return;
        ctx.SendNextFrame(InputActions.AttackLeft, true);
        _lastTap = ctx.Frame;
    }

    private void FinishRun(ScenarioContext ctx)
    {
        var from = _runStart;
        var to = _runStart + Window;
        var totals = (_hits.Where(h => h.Frame >= from && h.Frame < to).Sum(h => h.Damage),
            _hits.Count(h => h.Frame >= from && h.Frame < to),
            _starts.Count(st => st.Frame >= from && st.Frame < to));
        if (_run == Run.Plain)
        {
            _plain = totals;
            _run = Run.Loop;
            _runStart = -1;
            // Settle, then start the loop from the same spot.
            _loopBegin = ctx.Frame + Gap;
            return;
        }
        _loop ??= totals;
        _loopEnd = to;
    }
}

/// <summary>
/// Q held in front of the post blocks the red swing; on the next tick Q is
/// released and LMB mashed. The block's stun keeps the guard up for the
/// pushback's ticks, the pushback runs its full distance, and no attack starts
/// before the pushback has ended.
/// </summary>
public sealed class GuardBlockStunScenario : Scenario
{
    private const int LastFrame = 300;
    private const float Tolerance = 0.05f;
    private readonly PostHitLog _log = new();
    private int _blockFrame = -1;
    private Vector3 _atBlock;
    private int _attackFrame = -1;
    private int _droppedFrame = -1;
    private int _lastTap = -100;
    private float _pushed = float.NaN;

    public override string Name => "guard_block_stun";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                PostHitLog.GuardCamera(ctx);
                _log.Start(ctx);
            }, "post in the open, the player in front facing it, the camera behind it")
            .Press(1, InputActions.Guard)
            .Check(2, "guard up", ctx => DodgeSetup.Player(ctx).Motor.IsGuarding);
        for (var f = 2; f <= LastFrame; f++) s.At(f, Watch, "block, then let go of Q and mash LMB");
        s.Check(LastFrame, "the red swing was blocked", _ => _blockFrame > 0 && _log.Hits[0].Hit.Outcome == HitOutcome.Blocked)
            .Check(LastFrame, "the guard stayed up for exactly the pushback's ticks after Q was let go", ctx =>
            {
                ctx.Log($"block seen on frame {_blockFrame}, guard down on frame {_droppedFrame}, first attack on frame {_attackFrame}");
                return _droppedFrame - _blockFrame == DodgeSetup.Player(ctx).Motor.Guard.PushbackTicks + 1;
            })
            .Check(LastFrame, $"the pushback ran its full distance (within {Tolerance} m)", ctx =>
                Mathf.Abs(_pushed - DodgeSetup.Player(ctx).Motor.Guard.PushbackDistance) <= Tolerance)
            .Check(LastFrame, "an attack started, but not before the pushback ended", ctx =>
                _attackFrame > 0 && _attackFrame - _blockFrame > DodgeSetup.Player(ctx).Motor.Guard.PushbackTicks)
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        if (ctx.Frame == _lastTap + 1) ctx.SendNextFrame(InputActions.AttackLeft, false);
        if (_blockFrame < 0)
        {
            if (_log.Hits.Count == 0) return;
            _blockFrame = ctx.Frame;
            _atBlock = player.GlobalPosition;
            ctx.SendNextFrame(InputActions.Guard, false);
        }
        if (_droppedFrame < 0 && !player.Motor.IsGuarding) _droppedFrame = ctx.Frame;
        if (_attackFrame < 0 && player.LastEvents.HasFlag(MotorEvents.AttackStarted)) _attackFrame = ctx.Frame;
        if (_attackFrame < 0 && ctx.Frame - _lastTap >= 2)
        {
            ctx.SendNextFrame(InputActions.AttackLeft, true);
            _lastTap = ctx.Frame;
        }
        if (ctx.Frame == _blockFrame + player.Motor.Guard.PushbackTicks + 1) _pushed = player.GlobalPosition.Z - _atBlock.Z;
    }
}

/// <summary>
/// Q released for 30 ticks, then the player's clock is paused for 6 frames (as
/// hit-stop does) and Q is pressed on the second paused frame and held. The
/// press isn't lost: the first stepped tick raises the guard with a fresh
/// press stamped with the world tick Q went down on.
/// </summary>
public sealed class GuardPressDuringPauseScenario : Scenario
{
    private const int PauseAt = 30;
    private const int PausedFrames = 6;
    private const int LastFrame = 60;
    private long _pausedClockTick = -1;
    private long _pauseWorld = -1;
    private long _resumeWorld = -1;
    private int _pressFrame = -1;
    private int _steppedFrame = -1;
    private int _guardFrame = -1;
    private bool _freshOnStep;

    public override string Name => "guard_press_during_pause";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => DodgeSetup.Place(ctx, new Vector3(2, 0, 2)), "the player in the open, Q released")
            .Check(PauseAt, "no guard, Q released long enough for a fresh press", ctx =>
                DodgeSetup.Player(ctx).Motor is { IsGuarding: false } m && m.GuardReleasedTicks >= m.Guard.FreshPressTicks)
            .At(PauseAt, ctx =>
            {
                AttackWatch.Pi(ctx).Clock.Paused = true;
                _pausedClockTick = AttackWatch.Pi(ctx).Clock.Tick;
                _pauseWorld = (long)Engine.GetPhysicsFrames();
            }, "pause the player's clock")
            .Press(PauseAt + 2, InputActions.Guard)
            .At(PauseAt + PausedFrames, ctx =>
            {
                AttackWatch.Pi(ctx).Clock.Paused = false;
                _resumeWorld = (long)Engine.GetPhysicsFrames();
            }, "resume");
        for (var f = PauseAt + 1; f <= LastFrame; f++) s.At(f, Watch, "watch the press and the first stepped tick");
        s.Check(LastFrame, "Q reached the game on the second paused frame", ctx =>
            {
                // Pressed on gameplay tick PauseAt + 2 (the second paused one); a step sees a tick's input on the next frame.
                return _pressFrame == PauseAt + 3 && _steppedFrame > _pressFrame;
            })
            .Check(LastFrame, "the first stepped tick after the pause raised the guard with a fresh press", ctx =>
            {
                ctx.Log($"Q seen on frame {_pressFrame}, first stepped frame {_steppedFrame}, guard up on frame {_guardFrame}");
                return _steppedFrame > PauseAt + 2 && _guardFrame == _steppedFrame && _freshOnStep;
            })
            .Check(LastFrame, "the fresh press carries a world tick inside the pause", ctx =>
            {
                var tick = DodgeSetup.Player(ctx).FreshGuardPressTick;
                ctx.Log($"fresh press on world tick {tick}; paused on {_pauseWorld}, resumed on {_resumeWorld}");
                return tick > _pauseWorld && tick <= _resumeWorld;
            })
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = DodgeSetup.Player(ctx);
        var input = AttackWatch.Pi(ctx);
        if (_pressFrame < 0 && input.Frame.Presses.Any(c => c.Kind == Ashgate.Combat.Input.CommandKind.Guard)) _pressFrame = ctx.Frame;
        if (_guardFrame < 0 && player.Motor.IsGuarding) _guardFrame = ctx.Frame;
        if (_steppedFrame < 0 && input.Clock.Tick != _pausedClockTick)
        {
            _steppedFrame = ctx.Frame;
            _freshOnStep = player.LastEvents.HasFlag(MotorEvents.FreshGuardPress) && player.LastEvents.HasFlag(MotorEvents.GuardStarted);
        }
    }
}

/// <summary>
/// Guarding on the test-room ledge with the back 0.3 m from its edge, facing a
/// post standing on the ledge: the red swing is blocked, the pushback stops at
/// the edge, and the player stays on the ledge, still guarding.
/// </summary>
public sealed class GuardPushbackStopsAtLedgeScenario : Scenario
{
    private const int LastFrame = 300;
    private const float LedgeTop = TestRoomLayout.LedgeTop;
    private const float LedgeEdgeX = TestRoomLayout.LedgeEdgeX;
    private static readonly Vector3 Start = new(LedgeEdgeX - 0.3f, LedgeTop + 0.05f, 0);
    private readonly PostHitLog _log = new();
    private int _blockFrame = -1;
    private int _offFloorFrame = -1;
    private float _maxX = float.MinValue;

    public override string Name => "guard_pushback_stops_at_ledge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                // The post 1 m deeper on the ledge, facing +X; the player faces it (-X), its back to the edge.
                SparringSetup.Post(ctx).GlobalTransform = new Transform3D(new Basis(Vector3.Up, -Mathf.Pi / 2), new Vector3(Start.X - 1f, LedgeTop, 0));
                DodgeSetup.Player(ctx).Teleport(Start, Mathf.Pi / 2);
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi / 2, Mathf.DegToRad(-30));
                _log.Start(ctx);
            }, "the post on the ledge, the player 0.3 m from the edge facing it, the camera behind it")
            .Press(1, InputActions.Guard)
            .Check(10, "guarding on the ledge, facing the post", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true, StandsOnFloor: true } p && Mathf.IsEqualApprox(p.Rotation.Y, Mathf.Pi / 2, 1e-4f));
        for (var f = 10; f <= LastFrame; f++) s.At(f, Watch, "watch the block and the pushback");
        s.Check(LastFrame, "the red swing was blocked", _ => _blockFrame > 0 && _log.Hits[0].Hit.Outcome == HitOutcome.Blocked)
            .Check(LastFrame, "on the ledge's floor on every tick, the centre never past the edge", ctx =>
            {
                ctx.Log($"farthest x {_maxX:0.000} (edge {LedgeEdgeX}); off the floor on frame {_offFloorFrame}");
                return _offFloorFrame < 0 && _maxX < LedgeEdgeX;
            })
            .Check(LastFrame, "still guarding on the ledge after the pushback", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true, StandsOnFloor: true } p && Mathf.Abs(p.GlobalPosition.Y - LedgeTop) < 0.05f)
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        if (_blockFrame < 0 && _log.Hits.Count >= 1) _blockFrame = ctx.Frame;
        if (_blockFrame > 0 && ctx.Frame == _blockFrame + 4) ctx.Screenshot("ledge_block");
        // Only the block is under test: the orange swing after it would knock the player off the ledge (knockback at ledges is undecided).
        if (_blockFrame > 0 && ctx.Frame == _blockFrame + player.Motor.Guard.PushbackTicks + 4) SparringSetup.Post(ctx).CycleEnabled = false;
        if (!player.StandsOnFloor && _offFloorFrame < 0) _offFloorFrame = ctx.Frame;
        _maxX = Mathf.Max(_maxX, player.GlobalPosition.X);
    }
}

/// <summary>
/// In front of the dummy, S held, then Q and LMB on the same tick: the guard
/// goes up and the launcher doesn't start. After Q is released, S+LMB on the
/// next tick doesn't launch while the guard-release lock runs; it waits in the
/// 18-tick skill buffer and launches on the tick the lock ends, with no basic attack.
/// </summary>
public sealed class GuardBeatsLauncherScenario : Scenario
{
    private const int HoldS = 20;
    private const int Both = HoldS + 3;
    private const int ReleaseQ = Both + 20;
    private const int Last = ReleaseQ + 60;

    private readonly LaunchWatch _w = new();
    private int _guardDownFrame = -1;

    public override string Name => "guard_beats_launcher";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx, yaw: Mathf.Pi), "player in front of the dummy, the launcher ready")
            .Check(HoldS - 1, "standing, launcher ready", ctx =>
                LaunchWatch.Player(ctx) is { Motor: { State: MotorState.Grounded, LauncherCooldownLeft: 0 } })
            .Press(HoldS, InputActions.MoveBack)
            .Press(Both, InputActions.Guard)
            .Tap(Both, InputActions.AttackLeft)
            .Check(Both + 1, "Q and S+LMB on one tick: the guard went up, no attack started", ctx =>
                LaunchWatch.Player(ctx) is { Motor.IsGuarding: true } p && p.LastEvents.HasFlag(MotorEvents.GuardStarted)
                && !p.LastEvents.HasFlag(MotorEvents.AttackStarted))
            .Release(ReleaseQ, InputActions.Guard)
            .Tap(ReleaseQ + 1, InputActions.AttackLeft);
        LaunchWatch.EveryFrame(s, _w, Both, Last, ctx =>
        {
            if (_guardDownFrame < 0 && ctx.Frame > Both + 1 && !LaunchWatch.Player(ctx).Motor.IsGuarding) _guardDownFrame = ctx.Frame;
        });
        s.Check(Last, "no launcher or attack from the S+LMB with Q; the one during the release lock launched on the tick the lock ended", ctx =>
            {
                var lockTicks = LaunchWatch.Player(ctx).Motor.Guard.GuardReleaseTicks;
                ctx.Log($"guard down on frame {_guardDownFrame}, lock {lockTicks} ticks; launches on frames {string.Join(" ", _w.Launches.Select(l => l.Frame))}");
                return _guardDownFrame > 0 && _w.Attacks.Starts.Count == 0
                    && _w.Launches.Count == 1 && _w.Launches[0].Frame == _guardDownFrame + lockTicks;
            })
            .End(Last);
    }
}

/// <summary>
/// Q while holstered draws and raises the guard on the same tick: the shield
/// comes off the back into the guard pose, the sword goes back to rest. An H
/// tapped while guarding doesn't holster after Q is released.
/// </summary>
public sealed class HolsterDrawGuardScenario : Scenario
{
    private const int Guard = 40;
    private const int HWhileGuarding = 50;
    private const int Release = HWhileGuarding + 2;
    private const int LastFrame = 90;

    private Transform3D _swordRest;
    private Transform3D _shieldRest;

    public override string Name => "holster_draw_guard";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DummySetup.MoveAside(ctx);
            DodgeSetup.Place(ctx, new Vector3(0, 0, 1));
            _swordRest = Sword(ctx).Transform;
            _shieldRest = Shield(ctx).Transform;
        }, "move the dummy aside, place the player, note the rest pose")
        .Tap(20, InputActions.Holster)
        .Check(21, "holstered, weapons stowed on the back", ctx =>
            DodgeSetup.Player(ctx).Motor.Holstered && Shield(ctx).Transform.IsEqualApprox(HolsterPose.ShieldStowed))
        .Press(Guard, InputActions.Guard)
        .Check(Guard + 1, "Q drew and raised the guard on the same tick", ctx =>
            DodgeSetup.Player(ctx) is { Motor: { Holstered: false, IsGuarding: true } } p && p.LastEvents.HasFlag(MotorEvents.GuardStarted))
        .Check(Guard + 1, "the shield is in the guard pose, the sword at rest", ctx =>
            Shield(ctx).Transform.IsEqualApprox(GuardPose.RaisedShield) && Sword(ctx).Transform.IsEqualApprox(_swordRest))
        .Screenshot(Guard + 4, "drawn_guard")
        .Tap(HWhileGuarding, InputActions.Holster)
        .Release(Release, InputActions.Guard)
        .Check(LastFrame, "after the release: still drawn, the H made while guarding didn't holster, weapons at rest", ctx =>
            DodgeSetup.Player(ctx).Motor is { Holstered: false, IsGuarding: false }
            && Sword(ctx).Transform.IsEqualApprox(_swordRest) && Shield(ctx).Transform.IsEqualApprox(_shieldRest))
        .End(LastFrame);

    private static Node3D Sword(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/WeaponSocket");

    private static Node3D Shield(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/ShieldSocket");
}
