using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Watches the launcher and the dummy frame by frame for the launch scenarios:
/// launcher starts, the dummy's state changes on its own clock, how high it
/// got, and the player's hits on it. Keys are tapped in reaction to what it saw.
/// </summary>
internal sealed class LaunchWatch
{
    /// <summary>The player 1.0 m in front of the dummy (which stands at z = -3): within the launcher's and L1's reach.</summary>
    public static readonly Vector3 Start = new(0, 0, -2f);

    /// <summary>A launcher start: on which frame, and the attack and its tick it cut short (null and -1 when free).</summary>
    public readonly record struct Launched(int Frame, ChainStep? Previous, int PreviousTick);

    public readonly AttackWatch Attacks = new();
    public List<Launched> Launches { get; } = [];

    /// <summary>The player's hits on the dummy, with the dummy's state when each was applied (before the hit).</summary>
    public List<(HitEvent Hit, TargetState Before)> Hits { get; } = [];

    /// <summary>Every change of the dummy's state, with the dummy's own tick it was first seen on.</summary>
    public List<(TargetState State, long OwnTick)> Changes { get; } = [];

    /// <summary>The dummy's own tick when the launch landed on it, and when it landed downed.</summary>
    public long? LaunchOwnTick;
    public long? LandOwnTick;

    /// <summary>The same two moments in world ticks (physics frames), which hit-stop doesn't pause.</summary>
    public long? LaunchWorldTick;
    public long? LandWorldTick;

    /// <summary>Hit-stop ticks of the player's landed hits from the launch hit to the landing: the most hit-stop can add to the airtime in world ticks.</summary>
    public int HitStopInAirtime => LaunchWorldTick is { } up && LandWorldTick is { } down
        ? Hits.Where(h => h.Hit.Outcome == HitOutcome.Hit && h.Hit.Tick >= up && h.Hit.Tick <= down).Sum(h => h.Hit.Reaction.HitStopTicks)
        : 0;

    /// <summary>Highest the dummy's feet got while airborne, above where it stood.</summary>
    public float MaxRise;

    private float _floorY;
    private TargetState _state = TargetState.Standing;
    private ChainStep? _step;
    private int _tick = -1;
    private bool _launcher;
    private int _releaseBackAt = -1;

    public static PlayerController Player(ScenarioContext ctx) => AttackWatch.Player(ctx);
    public static TrainingDummy Dummy(ScenarioContext ctx) => AttackWatch.Dummy(ctx);

    /// <summary>Places the player at <paramref name="at"/> facing <paramref name="yaw"/> (camera looking -Z), quiets the sparring post and listens to the dummy.</summary>
    public void Setup(ScenarioContext ctx, Vector3? at = null, float yaw = 0f)
    {
        DodgeSetup.Place(ctx, at ?? Start);
        Player(ctx).Teleport(at ?? Start, yaw);
        SparringSetup.Quiet(ctx);
        var player = Player(ctx);
        var dummy = Dummy(ctx);
        _floorY = dummy.GlobalPosition.Y;
        dummy.HitReceived += hit =>
        {
            if (hit.AttackerId != player.GetInstanceId()) return;
            Hits.Add((hit, _state));
            if (hit.Kind != AttackKind.Launcher || dummy.State.State != TargetState.Airborne) return;
            LaunchOwnTick = dummy.State.Tick;
            LaunchWorldTick = hit.Tick;
        };
    }

    /// <summary>Records this frame's launches, attack starts and dummy state. Call once per frame, first.</summary>
    public void Observe(ScenarioContext ctx)
    {
        Attacks.Observe(ctx);
        if (ctx.Frame == _releaseBackAt) ctx.SendNextFrame(InputActions.MoveBack, false);
        var player = Player(ctx);
        var chain = player.Motor.Chain;
        if (player.LastEvents.HasFlag(MotorEvents.LauncherStarted)) Launches.Add(new Launched(ctx.Frame, _launcher ? null : _step, _launcher ? -1 : _tick));
        _step = chain.Step;
        _tick = chain.Tick;
        _launcher = chain.IsLauncher;

        var dummy = Dummy(ctx);
        var state = dummy.State.State;
        if (state == TargetState.Airborne) MaxRise = Mathf.Max(MaxRise, dummy.GlobalPosition.Y - _floorY);
        if (state != _state)
        {
            Changes.Add((state, dummy.State.Tick));
            if (_state == TargetState.Airborne && state == TargetState.Downed)
            {
                LandOwnTick = dummy.State.Tick;
                LandWorldTick = (long)Engine.GetPhysicsFrames();
            }
        }
        _state = state;
    }

    /// <summary>S held and LMB pressed on the same frame, both for one frame: gameplay sees S+LMB <see cref="AttackWatch.InputLatency"/> ticks after the observed one.</summary>
    public void TapLaunch(ScenarioContext ctx)
    {
        ctx.SendNextFrame(InputActions.MoveBack, true);
        Attacks.Tap(ctx, InputActions.AttackLeft);
        _releaseBackAt = ctx.Frame + 1;
    }

    /// <summary>Own ticks the dummy spent in <paramref name="state"/> the first time, or null when it never left it.</summary>
    public long? TicksIn(TargetState state)
    {
        var i = Changes.FindIndex(c => c.State == state);
        return i < 0 || i + 1 >= Changes.Count ? null : Changes[i + 1].OwnTick - Changes[i].OwnTick;
    }

    public static void EveryFrame(ScenarioScript s, LaunchWatch watch, int from, int to, System.Action<ScenarioContext> each)
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                watch.Observe(ctx);
                each(ctx);
            }, "watch the launch");
    }
}

/// <summary>
/// The player faces away from the camera's forward with the dummy in front of
/// the camera, holds S for 3 ticks (still facing away), then clicks: the
/// launcher faces the camera's forward and launches the dummy.
/// </summary>
public sealed class LauncherHitsTargetInFrontScenario : Scenario
{
    private const int HoldS = 20;
    private const int Click = HoldS + 3;
    private const int Last = 90;

    private readonly LaunchWatch _w = new();

    public override string Name => "launcher_hits_target_in_front";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx, yaw: Mathf.Pi), "player 1 m in front of the dummy, facing away from it and the camera's forward")
            .Check(HoldS - 1, "the player stands facing +Z, the camera looks -Z at the dummy, the launcher is ready", ctx =>
                LaunchWatch.Player(ctx) is { Motor: { State: MotorState.Grounded, LauncherCooldownLeft: 0 } } p
                && Mathf.Abs(Mathf.AngleDifference(p.Motor.Yaw, Mathf.Pi)) < 0.01f
                && Mathf.Abs(PlayerMovementScenario.Camera(ctx).Yaw) < 0.01f)
            .Press(HoldS, InputActions.MoveBack)
            .Tap(Click, InputActions.AttackLeft)
            .Release(Click + 2, InputActions.MoveBack)
            .Check(Click, "after 3 ticks of S the body still faces away from the dummy", ctx =>
                Mathf.Abs(Mathf.AngleDifference(LaunchWatch.Player(ctx).Motor.Yaw, Mathf.Pi)) < 0.01f);
        LaunchWatch.EveryFrame(s, _w, Click, Last, _ => { });
        s.Check(Click + 2, "the launcher started on the click's tick, facing the camera's forward", ctx =>
                _w.Launches.Count == 1 && _w.Launches[0].Frame == Click + 1
                && Mathf.Abs(Mathf.AngleDifference(LaunchWatch.Player(ctx).Motor.Yaw, 0f)) < 0.01f)
            .Check(Last, "one launcher hit on the dummy, with the launcher's id and kind", ctx =>
                _w.Hits.Count == 1 && _w.Hits[0].Hit is { Outcome: HitOutcome.Hit, Kind: AttackKind.Launcher } h
                && h.AttackId == LaunchWatch.Player(ctx).LauncherAttackId)
            .Check(Last, "the dummy was launched", _ => _w.LaunchOwnTick is not null && _w.MaxRise > 1f)
            .End(Last);
    }
}

/// <summary>
/// S+LMB launches the dummy to the data height; it lands downed, lies for the
/// data ticks, gets up for the data ticks and stands. A second S+LMB inside
/// the cooldown starts nothing, no basic attack either. Screenshots at the top and downed.
/// </summary>
public sealed class LaunchLandsDownedScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 280;

    private readonly LaunchWatch _w = new();
    private int _secondAt = -1;
    private int _cooldownAtSecond = -1;
    private bool _secondSeen;
    private bool _shotPeak;
    private bool _shotDown;

    public override string Name => "launch_lands_downed";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "one launch; the dummy rose to the launch height", ctx =>
            {
                var height = LaunchWatch.Dummy(ctx).State.Tuning.LaunchHeight;
                ctx.Log($"rose {_w.MaxRise:0.000} m, launch height {height} m");
                return _w.Launches.Count == 1 && _w.LaunchOwnTick is not null && _w.MaxRise >= height - 0.05f && _w.MaxRise <= height + 0.01f;
            })
            .Check(Last, "it landed downed, lay for the downed ticks, got up for the get-up ticks and stands", ctx =>
            {
                var t = LaunchWatch.Dummy(ctx).State.Tuning;
                ctx.Log($"changes: {string.Join(", ", _w.Changes)}");
                var states = _w.Changes.Select(c => c.State).SkipWhile(st => st != TargetState.Airborne).ToList();
                return states.Take(4).SequenceEqual([TargetState.Airborne, TargetState.Downed, TargetState.GettingUp, TargetState.Standing])
                    && _w.TicksIn(TargetState.Downed) == t.DownedTicks && _w.TicksIn(TargetState.GettingUp) == t.GetUpTicks;
            })
            .Check(Last, "the second S+LMB, inside the cooldown, reached gameplay and started nothing: no launcher, no basic attack", _ =>
                _secondAt > 0 && _cooldownAtSecond > 0 && _secondSeen && _w.Launches.Count == 1 && _w.Attacks.Starts.Count == 0)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var dummy = LaunchWatch.Dummy(ctx);
        if (ctx.Frame == Begin) _w.TapLaunch(ctx);
        // A side view for the screenshots, once the launcher faced the camera's forward (-Z) at the dummy.
        if (ctx.Frame == Begin + AttackWatch.InputLatency)
            PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(100), Mathf.DegToRad(-10));
        if (!_shotPeak && dummy.State is { State: TargetState.Airborne, Velocity.Y: <= 0f })
        {
            _shotPeak = true;
            ctx.Screenshot("launch_peak");
        }
        if (!_shotDown && dummy.State.State == TargetState.Downed && dummy.State.StateTicksLeft < dummy.State.Tuning.DownedTicks - 5)
        {
            _shotDown = true;
            ctx.Screenshot("downed");
        }
        if (_secondAt < 0 && _w.Launches.Count == 1 && !player.Motor.Chain.IsAttacking)
        {
            _secondAt = ctx.Frame;
            _cooldownAtSecond = player.Motor.LauncherCooldownLeft;
            _w.TapLaunch(ctx);
        }
        if (_secondAt > 0 && ctx.Frame == _secondAt + AttackWatch.InputLatency)
            _secondSeen = AttackWatch.Pi(ctx).Frame.Presses.Any(p => p.Kind == CommandKind.AttackLeft && p.Direction == Direction.Back);
    }
}

/// <summary>The whole LMB chain on a standing dummy: three hits, and it never leaves the ground.</summary>
public sealed class LmbChainKeepsDummyGroundedScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 160;

    private readonly LaunchWatch _w = new();
    private float _maxY;

    public override string Name => "lmb_chain_keeps_dummy_grounded";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            _maxY = Mathf.Max(_maxY, LaunchWatch.Dummy(ctx).GlobalPosition.Y);
            var chain = LaunchWatch.Player(ctx).Motor.Chain;
            if (ctx.Frame == Begin) _w.Attacks.Tap(ctx, InputActions.AttackLeft);
            else if (chain is { Step: { } step, Attack: { } a } && !chain.Tuning.IsFinisher(step) && chain.Tick == a.ChainWindow.Start + 1 - AttackWatch.InputLatency)
                _w.Attacks.Tap(ctx, InputActions.AttackLeft);
        });
        s.Check(Last, "L1 L2 L3, three landed hits", _ =>
                AttackWatch.Names(_w.Attacks.Starts.Select(st => st.Step)) == "L1 L2 L3"
                && _w.Hits.Count == 3 && _w.Hits.All(h => h.Hit.Outcome == HitOutcome.Hit && h.Hit.Kind == AttackKind.Basic))
            .Check(Last, "the dummy was never airborne and stayed on the floor", ctx =>
            {
                ctx.Log($"highest dummy y {_maxY:0.0000}");
                return _w.Changes.All(c => c.State != TargetState.Airborne) && _maxY < 0.01f;
            })
            .End(Last);
    }
}

/// <summary>S+LMB reaching gameplay one tick into L1's cancel window cancels L1 into the launcher on that tick.</summary>
public sealed class LauncherCancelsLmbScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 120;

    private readonly LaunchWatch _w = new();
    private bool _sent;

    public override string Name => "launcher_cancels_lmb";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            var chain = LaunchWatch.Player(ctx).Motor.Chain;
            if (ctx.Frame == Begin) _w.Attacks.Tap(ctx, InputActions.AttackLeft);
            else if (!_sent && chain is { Step: { Step: 1 }, Attack: { } a } && chain.Tick == a.CancelWindow.Start + 1 - AttackWatch.InputLatency)
            {
                _sent = true;
                _w.TapLaunch(ctx);
            }
        });
        s.Check(Last, "L1, then the launcher cut it short one tick into its cancel window", ctx =>
            {
                var l1 = LaunchWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                ctx.Log($"launches: {string.Join(", ", _w.Launches)}");
                return _w.Attacks.Starts.Count == 1 && _w.Launches.Count == 1
                    && _w.Launches[0].Previous == new ChainStep(AttackButton.Left, 1)
                    && _w.Launches[0].PreviousTick + 1 == l1.CancelWindow.Start + 1
                    && l1.CancelledBy.HasFlag(AttackCancels.Skill);
            })
            .Check(Last, "L1 hit and the launcher launched", _ =>
                _w.Hits.Count == 2 && _w.Hits[1].Hit.Kind == AttackKind.Launcher && _w.LaunchOwnTick is not null)
            .End(Last);
    }
}

/// <summary>
/// A scripted launcher puts the dummy down (so the player's launcher is still
/// ready); then LMB and S+LMB on the downed dummy hit nothing: no hit event,
/// while their swings did overlap it (the resolver passed over it).
/// </summary>
public sealed class DownedDummyPassedOverScenario : Scenario
{
    private const int LaunchAt = 10;
    private const int Last = 200;

    private readonly LaunchWatch _w = new();
    private Hitbox? _scripted;
    private int _lmbAt = -1;
    private bool _launchSent;
    private readonly Dictionary<string, int> _passedOver = [];
    private string? _live;
    private int _countAtLive;
    private bool _stoodUpEarly;

    public override string Name => "downed_dummy_passed_over";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                _scripted = new Hitbox
                {
                    Name = "ScenarioLauncher", AttackId = "scenario_launcher", Damage = 1, Kind = AttackKind.Launcher,
                    Team = Team.Players, Position = LaunchWatch.Dummy(ctx).GlobalPosition, StepsItself = true,
                };
                ctx.Scene.AddChild(_scripted);
            }, "player 1 m in front of the dummy, a scripted launcher hitbox on it")
            .At(LaunchAt, _ => _scripted!.Activate(1), "launch the dummy with the scripted hitbox");
        LaunchWatch.EveryFrame(s, _w, LaunchAt + 1, Last, Drive);
        s.Check(Last, "the dummy went down from the scripted launch, with the player's launcher ready", ctx =>
                _w.LandOwnTick is not null && _lmbAt > 0 && _launchSent)
            .Check(Last, "L1 then the launcher swung while it lay down", _ =>
                AttackWatch.Names(_w.Attacks.Starts.Select(st => st.Step)) == "L1" && _w.Launches.Count == 1 && !_stoodUpEarly)
            .Check(Last, "both swings overlapped it and were passed over, and neither made a hit event", ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                ctx.Log($"passed over: {string.Join(", ", _passedOver)}");
                return _w.Hits.Count == 0
                    && _passedOver.GetValueOrDefault(player.AttackId(new ChainStep(AttackButton.Left, 1))) > 0
                    && _passedOver.GetValueOrDefault(player.LauncherAttackId) > 0;
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var dummy = LaunchWatch.Dummy(ctx);
        var chain = player.Motor.Chain;
        var pipeline = HitPipeline.Instance!;

        // Count the claims passed over while each of the player's hitboxes is live.
        var live = chain.Phase == AttackPhase.Active
            ? chain.IsLauncher ? player.LauncherAttackId : chain.Step is { } st ? player.AttackId(st) : null
            : null;
        if (live != _live)
        {
            if (_live is not null) _passedOver[_live] = pipeline.PassedOverCount - _countAtLive;
            _live = live;
            _countAtLive = pipeline.PassedOverCount;
        }
        if (live is not null && dummy.State.State != TargetState.Downed) _stoodUpEarly = true;

        if (_lmbAt < 0 && dummy.State.State == TargetState.Downed)
        {
            if (player.Motor.LauncherCooldownLeft != 0) ScenarioContext.Fail("setup: the player's launcher should be ready");
            _lmbAt = ctx.Frame;
            _w.Attacks.Tap(ctx, InputActions.AttackLeft);
        }
        else if (!_launchSent && chain is { Step: { Step: 1 }, Attack: { } a } && chain.Tick == a.CancelWindow.Start + 1 - AttackWatch.InputLatency)
        {
            _launchSent = true;
            _w.TapLaunch(ctx);
        }
    }
}

/// <summary>
/// Launch once, then LMB in every chain window (and whenever free) for 5 s, with
/// no second launcher: the dummy lands downed no later than the airtime bound
/// from the shipped launch and pop data (plus the hits' hit-stop in world
/// ticks), and that bound is under 3 s. The airborne hits still count for the
/// combo and the dummy's HP.
/// </summary>
public sealed class LaunchThenSpamLmbLandsScenario : Scenario
{
    private const int Begin = 20;
    private const int Spam = 300;
    private const int Last = Begin + Spam + 10;

    private readonly LaunchWatch _w = new();
    private int _lastTap = -100;
    private int _hpBefore;

    public override string Name => "launch_then_spam_lmb_lands";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                _hpBefore = LaunchWatch.Dummy(ctx).Health.Hp;
            }, "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "the bound from the shipped data is under 3 s", ctx =>
            {
                var bound = JuggleMath.AirtimeBoundTicks(LaunchWatch.Dummy(ctx).State.Tuning);
                ctx.Log($"airtime bound {bound} ticks");
                return bound < 180;
            })
            .Check(Last, "one launcher, and LMB kept hitting it in the air", ctx =>
            {
                var air = _w.Hits.Count(h => h.Before == TargetState.Airborne);
                ctx.Log($"hits: {_w.Hits.Count}, in the air: {air}");
                return _w.Launches.Count == 1 && air >= 2;
            })
            .Check(Last, "it landed downed within the bound: on its own clock, and in world ticks with the hits' hit-stop added", ctx =>
            {
                var bound = JuggleMath.AirtimeBoundTicks(LaunchWatch.Dummy(ctx).State.Tuning);
                var hitStop = _w.HitStopInAirtime;
                ctx.Log($"airtime {_w.LandOwnTick - _w.LaunchOwnTick} own ticks, {_w.LandWorldTick - _w.LaunchWorldTick} world ticks; "
                    + $"bound {bound} + hit-stop {hitStop} = {bound + hitStop}");
                return _w.LaunchOwnTick is { } up && _w.LandOwnTick is { } down && down - up <= bound
                    && _w.LaunchWorldTick is { } upWorld && _w.LandWorldTick is { } downWorld && downWorld - upWorld <= bound + hitStop;
            })
            .Check(Last, "airborne hits count for the combo and the dummy's HP", ctx =>
            {
                var landed = _w.Hits.Where(h => h.Hit.Outcome == HitOutcome.Hit).ToList();
                var firstGroundAfter = _w.Hits.FindIndex(h => h.Before != TargetState.Airborne && h.Hit.Kind == AttackKind.Basic);
                var juggle = firstGroundAfter < 0 ? _w.Hits.Count : firstGroundAfter;
                var tracker = ctx.Get<ComboTracker>("ComboTracker");
                ctx.Log($"combo max {tracker.Max}, juggle hits {juggle}, hp {_hpBefore} -> {LaunchWatch.Dummy(ctx).Health.Hp}");
                return tracker.Max >= juggle && LaunchWatch.Dummy(ctx).Health.Hp == _hpBefore - landed.Sum(h => h.Hit.Damage);
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        if (ctx.Frame == Begin)
        {
            _w.TapLaunch(ctx);
            _lastTap = ctx.Frame;
            return;
        }
        if (ctx.Frame > Begin + Spam || ctx.Frame - _lastTap < 3) return;
        var chain = LaunchWatch.Player(ctx).Motor.Chain;
        var tap = chain switch
        {
            { Attack: { } a } when chain.Step is not { } step || !chain.Tuning.IsFinisher(step) => chain.Tick == a.ChainWindow.Start + 1 - AttackWatch.InputLatency,
            { IsAttacking: false } => true,
            _ => false,
        };
        if (!tap) return;
        _w.Attacks.Tap(ctx, InputActions.AttackLeft);
        _lastTap = ctx.Frame;
    }
}

/// <summary>
/// Launch with no juggle, then S+LMB every 3 ticks for 10 s from the tick the
/// launcher's cooldown reaches 0: between every landing and the next launch the
/// dummy is upright (standing or flinching from the blocked relaunches) and
/// vulnerable for at least the relaunch guard's ticks of its own clock, so
/// launch, land, get up, relaunch can't lock it.
/// </summary>
public sealed class LaunchWakeRelaunchLoopReleasesScenario : Scenario
{
    private const int Begin = 20;
    private const int Loop = 600;
    private const int MinGuard = 45;
    // Room for the launch, the observed cooldown (120 ticks shipped, stretched by hit-stop), the loop and a last landing.
    private const int Last = Begin + 300 + Loop + 60;

    private readonly LaunchWatch _w = new();
    private int _loopFrom = -1;
    private int _lastTap = -100;
    private TargetState _prev = TargetState.Standing;
    private long _prevOwnTick = -1;
    private int? _upright;
    private readonly List<int> _gaps = [];

    public override string Name => "launch_wake_relaunch_loop_releases";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "the 10 s loop ran in full and relaunched the dummy at least twice", ctx =>
            {
                ctx.Log($"loop from frame {_loopFrom}, launches {_w.Launches.Count}, upright vulnerable own ticks before each relaunch: {string.Join(", ", _gaps)}");
                return _loopFrom > 0 && _loopFrom + Loop < Last && _gaps.Count >= 2;
            })
            .Check(Last, "between every landing and the next launch it stood vulnerable for at least the guard", _ =>
                _gaps.All(g => g >= MinGuard))
            .Check(Last, "the shipped relaunch guard is the one this checks", ctx =>
                LaunchWatch.Dummy(ctx).State.Tuning.RelaunchGuardTicks == MinGuard)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var dummy = LaunchWatch.Dummy(ctx);
        var state = dummy.State.State;
        var ownTick = dummy.State.Tick;
        if (_prev == TargetState.Airborne && state == TargetState.Downed) _upright = 0;
        if (_upright is { } n)
        {
            if (state == TargetState.Airborne)
            {
                _gaps.Add(n);
                _upright = null;
            }
            else if (ownTick != _prevOwnTick && state is TargetState.Standing or TargetState.Flinch && !dummy.State.IsInvulnerable)
            {
                _upright = n + 1;
            }
        }
        _prev = state;
        _prevOwnTick = ownTick;

        if (ctx.Frame == Begin)
        {
            _w.TapLaunch(ctx);
            return;
        }
        if (_loopFrom < 0 && _w.Launches.Count == 1 && player.Motor.LauncherCooldownLeft == 0) _loopFrom = ctx.Frame;
        if (_loopFrom < 0 || ctx.Frame > _loopFrom + Loop || ctx.Frame - _lastTap < 3) return;
        _w.TapLaunch(ctx);
        _lastTap = ctx.Frame;
    }
}

/// <summary>
/// A scripted launcher launches the dummy, then a scripted basic hitbox hits it
/// every 6 ticks while it is airborne (no hit-stop): it lands downed within the
/// airtime bound. Hits that can't lift it by the minimum pop lift aren't pops,
/// so with the shipped data it lands having used all but its last pop.
/// </summary>
public sealed class JugglePopsDecayLandsScenario : Scenario
{
    private const int LaunchAt = 10;
    private const int HitEvery = 6;
    private const int Last = 400;

    private readonly LaunchWatch _w = new();
    private Hitbox? _launcher;
    private Hitbox? _basic;
    private long? _launchOwnTick;
    private long? _landOwnTick;
    private int _popsAtLanding = -1;
    private int _lastHit = -100;
    private int _airborneHits;
    private int _popsSeen;
    private float _lastPeakAfterLastPop = float.NaN;
    private float _lowestHitAfterLastPop = float.MaxValue;
    private int _downedFramesChecked;
    private float _worstOffDowned;
    private bool _wasDowned;
    private int _joltLeftAtLanding = -1;

    public override string Name => "juggle_pops_decay_lands";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                var dummy = LaunchWatch.Dummy(ctx);
                _launcher = new Hitbox
                {
                    Name = "ScenarioLauncher", AttackId = "scenario_launcher", Damage = 1, Kind = AttackKind.Launcher,
                    Team = Team.Players, Position = dummy.GlobalPosition, StepsItself = true,
                };
                _basic = new Hitbox
                {
                    Name = "ScenarioBasic", AttackId = "scenario_basic", Damage = 1, Kind = AttackKind.Basic,
                    Team = Team.Players, Position = dummy.GlobalPosition, StepsItself = true,
                };
                ctx.Scene.AddChild(_launcher);
                ctx.Scene.AddChild(_basic);
                dummy.HitReceived += hit =>
                {
                    if (hit.Outcome != HitOutcome.Hit) return;
                    if (hit.Kind == AttackKind.Launcher) _launchOwnTick = dummy.State.Tick;
                    else if (dummy.State.State == TargetState.Airborne)
                    {
                        _airborneHits++;
                        var lastPop = dummy.State.Tuning.PopCount - 1;
                        if (_popsSeen == lastPop) _lowestHitAfterLastPop = Mathf.Min(_lowestHitAfterLastPop, dummy.State.Height);
                        else if (dummy.State.PopsUsed == lastPop) _lastPeakAfterLastPop = dummy.State.LastPeak;
                        _popsSeen = dummy.State.PopsUsed;
                    }
                };
            }, "scripted launcher and basic hitboxes on the dummy")
            .At(LaunchAt, _ => _launcher!.Activate(1), "launch the dummy");
        for (var f = LaunchAt + 1; f <= Last; f++) s.At(f, Drive, "hit it every 6 ticks while airborne");
        s.Check(Last, "it was launched and hit in the air more often than it has pops", ctx =>
            {
                ctx.Log($"airborne hits {_airborneHits}, pops used at landing {_popsAtLanding}");
                return _launchOwnTick is not null && _airborneHits > LaunchWatch.Dummy(ctx).State.Tuning.PopCount;
            })
            .Check(Last, "it landed downed within the airtime bound after all but the last pop", ctx =>
            {
                var t = LaunchWatch.Dummy(ctx).State.Tuning;
                var bound = JuggleMath.AirtimeBoundTicks(t);
                ctx.Log($"airtime {_landOwnTick - _launchOwnTick} ticks, bound {bound}");
                return _launchOwnTick is { } up && _landOwnTick is { } down && down - up <= bound
                    && _popsAtLanding == t.PopCount - 1;
            })
            .Check(Last, "why the last pop never came: after the third pop the last peak is under 0.5 m, and every later hit "
                + "was too high for the last pop's peak (the drop lower) to lift it the minimum pop lift", ctx =>
            {
                var t = LaunchWatch.Dummy(ctx).State.Tuning;
                var highestPoppable = _lastPeakAfterLastPop - t.PopPeakDrop - t.MinPopLift;
                ctx.Log($"last peak after the third pop {_lastPeakAfterLastPop:0.000} m, lowest later hit "
                    + $"{_lowestHitAfterLastPop:0.000} m, a pop needs a hit at or below {highestPoppable:0.000} m");
                return _lastPeakAfterLastPop < 0.5f && _lowestHitAfterLastPop < float.MaxValue
                    && _lowestHitAfterLastPop > highestPoppable;
            })
            .At(Last, ctx =>
            {
                ctx.Log($"jolt frames left on the last airborne frame {_joltLeftAtLanding}");
                if (_joltLeftAtLanding <= 1)
                    ScenarioContext.Fail($"setup: no jolt was running when the dummy landed (frames left {_joltLeftAtLanding}), so the downed pose check proves nothing");
            }, "a jolt is still running when the dummy lands")
            .Check(Last, "while downed, from the frame after landing, the meshes show the plain downed pose (no jolt on top)", ctx =>
            {
                ctx.Log($"downed frames checked {_downedFramesChecked}, worst off the downed pose {_worstOffDowned:0.000} deg");
                return _downedFramesChecked > 0 && _worstOffDowned < 0.05f;
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var dummy = LaunchWatch.Dummy(ctx);
        var state = dummy.State.State;
        // The pose is set before the move that lands the dummy, so it shows Downed from the next frame.
        if (state == TargetState.Downed && _wasDowned)
        {
            _downedFramesChecked++;
            _worstOffDowned = Mathf.Max(_worstOffDowned, DummyPose.OffDownedDegrees(dummy));
        }
        _wasDowned = state == TargetState.Downed;
        if (state == TargetState.Airborne)
        {
            // Landing resets the pops, so keep the count from the last airborne frame.
            _popsAtLanding = dummy.State.PopsUsed;
            _joltLeftAtLanding = dummy.JoltTicksLeft;
            if (ctx.Frame - _lastHit >= HitEvery)
            {
                _basic!.GlobalPosition = dummy.GlobalPosition;
                _basic.Activate(1);
                _lastHit = ctx.Frame;
            }
        }
        else if (state == TargetState.Downed && _launchOwnTick is not null && _landOwnTick is null)
        {
            _landOwnTick = dummy.State.Tick;
        }
    }
}

/// <summary>
/// Shift and S+LMB on the same tick: the dodge wins and the launcher doesn't
/// fire. Shift reaching gameplay on the launcher's tick 2 dodges on its cancel
/// window's first tick when that is within the dodge buffer, else it is
/// dropped; Shift inside the window dodges on that tick.
/// </summary>
public sealed class LauncherDodgeCancelScenario : Scenario
{
    private const int Begin = 20;
    private const int SecondLaunch = 80;
    private const int Last = 360;

    private readonly LaunchWatch _w = new();
    private int _thirdAt = -1;
    private int _earlySentFor = -1;
    private int _insideSentFor = -1;

    public override string Name => "launcher_dodge_cancel";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(SecondLaunch - 1, "Shift with S+LMB: a dodge, no launcher, no attack, the launcher still ready", ctx =>
                _w.Attacks.Dodges.Count == 1 && _w.Attacks.Dodges[0].Frame == Begin + AttackWatch.InputLatency
                && _w.Launches.Count == 0 && _w.Attacks.Starts.Count == 0 && LaunchWatch.Player(ctx).Motor.LauncherCooldownLeft == 0)
            .Check(Last, "Shift on the launcher's tick 2: dodged on its cancel window's first tick if within the dodge buffer, else dropped", ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                var launcher = player.LaunchSkill!.Frames;
                var withinBuffer = launcher.CancelWindow.Start - 2 <= player.Motor.Dodge.BufferTicks;
                var during = DodgesDuring(_w.Launches[0].Frame, launcher.TotalTicks);
                ctx.Log($"first launcher dodges: {string.Join(", ", during)}; within buffer: {withinBuffer}");
                return withinBuffer
                    ? during.Count == 1 && during[0].AttackTick + 1 == launcher.CancelWindow.Start
                    : during.Count == 0;
            })
            .Check(Last, "Shift two ticks into the launcher's cancel window dodged on that tick", ctx =>
            {
                var launcher = LaunchWatch.Player(ctx).LaunchSkill!.Frames;
                if (_w.Launches.Count != 2) return false;
                var during = DodgesDuring(_w.Launches[1].Frame, launcher.TotalTicks);
                ctx.Log($"second launcher dodges: {string.Join(", ", during)}");
                return during.Count == 1 && during[0].AttackTick + 1 == launcher.CancelWindow.Start + 2;
            })
            .End(Last);
    }

    private List<AttackWatch.Dodged> DodgesDuring(int frame, int ticks) =>
        _w.Attacks.Dodges.Where(d => d.Frame > frame && d.Frame <= frame + ticks).ToList();

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var chain = player.Motor.Chain;
        if (ctx.Frame == Begin)
        {
            _w.Attacks.Tap(ctx, InputActions.Dodge);
            _w.TapLaunch(ctx);
            return;
        }
        if (ctx.Frame == SecondLaunch) _w.TapLaunch(ctx);
        if (_w.Launches.Count == 1 && _thirdAt < 0 && !chain.IsAttacking && player.Motor.State == MotorState.Grounded && player.Motor.LauncherCooldownLeft == 0)
        {
            _thirdAt = ctx.Frame;
            _w.TapLaunch(ctx);
        }
        if (!chain.IsLauncher) return;
        var launcher = chain.Attack!;
        if (_w.Launches.Count == 1 && _thirdAt < 0 && _earlySentFor < 0 && chain.Tick == 2 - AttackWatch.InputLatency)
        {
            _earlySentFor = ctx.Frame;
            _w.Attacks.Tap(ctx, InputActions.Dodge);
        }
        if (_w.Launches.Count == 2 && _insideSentFor < 0 && chain.Tick == launcher.CancelWindow.Start + 2 - AttackWatch.InputLatency)
        {
            _insideSentFor = ctx.Frame;
            _w.Attacks.Tap(ctx, InputActions.Dodge);
        }
    }
}

/// <summary>
/// Data check on the shipped data: the attack and dummy data load without
/// problems, every ground LMB hitbox reaches a dummy at the top of its launch,
/// the dummy's hurtbox starts at its feet (what that check assumes), the
/// test room has headroom for a launch, and the launcher's hitbox carries its id and kind.
/// </summary>
public sealed class LaunchDataScenario : Scenario
{
    public override string Name => "launch_data";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(5, "the player's attack and skill data loaded without problems, with a launcher on a cooldown", ctx =>
            LaunchWatch.Player(ctx) is { AttackDataProblems.Count: 0, SkillDataProblems.Count: 0, LaunchSkill.CooldownTicks: > 0 })
        .Check(5, "every LMB hitbox reaches the dummy's feet at the launch height", ctx =>
        {
            var height = LaunchWatch.Dummy(ctx).State.Tuning.LaunchHeight;
            var problems = LaunchReach.Problems(height, LaunchWatch.Player(ctx).Motor.Chain.Tuning.Left);
            foreach (var p in problems) ctx.Log(p);
            return problems.Count == 0;
        })
        .Check(5, "every hit of the skillbar skills without a sequence reaches the dummy's feet at the launch height, at every rank and pick", ctx =>
        {
            var height = LaunchWatch.Dummy(ctx).State.Tuning.LaunchHeight;
            var skills = Skills.SkillCatalog.Current.Skills.Where(k => k.Sequence is null && k.Role == Combat.Skills.SkillRole.Normal).ToList();
            var problems = LaunchReach.SkillProblems(height, skills.SelectMany(k => k.AllVariants()));
            ctx.Log($"{skills.Count} skills checked");
            foreach (var p in problems) ctx.Log(p);
            return skills.Count >= 4 && problems.Count == 0;
        })
        .Check(5, "the dummy's hurtbox starts at its feet", ctx =>
        {
            var shape = LaunchWatch.Dummy(ctx).GetNode<CollisionShape3D>("Hurtbox/Shape");
            var cylinder = (CylinderShape3D)shape.Shape;
            return Mathf.Abs(shape.Position.Y - cylinder.Height / 2) < 0.01f;
        })
        .Check(5, "the room's ceiling is above the dummy at the top of its launch", ctx =>
        {
            var dummy = LaunchWatch.Dummy(ctx);
            var from = dummy.GlobalPosition + Vector3.Up * 0.1f;
            // What the dummy's body collides with: the ceiling is on player_blockers.
            using var query = PhysicsRayQueryParameters3D.Create(from, from + Vector3.Up * 20f, dummy.CollisionMask & ~TrainingDummy.PlayerLayer);
            var hit = dummy.GetWorld3D().DirectSpaceState.IntersectRay(query);
            var top = dummy.State.Tuning.LaunchHeight + 2.1f;
            if (hit.Count == 0) ScenarioContext.Fail("setup: no ceiling found above the dummy");
            var headroom = ((Vector3)hit["position"]).Y - dummy.GlobalPosition.Y;
            ctx.Log($"headroom {headroom:0.00} m, dummy top at the launch peak {top:0.00} m");
            return headroom > top;
        })
        .Check(5, "the launcher's hitbox has the launcher's id, kind, damage and team", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var box = player.LauncherHitbox;
            var spec = HitPipeline.Instance!.Attack(player.LauncherAttackId);
            return box is { Kind: AttackKind.Launcher, AttackTeam: Team.Players } && box.AttackId == player.LauncherAttackId
                && spec is { Kind: AttackKind.Launcher } && spec.Damage == player.LaunchSkill!.Hits[0].Hit.Damage;
        })
        .End(6);
}
