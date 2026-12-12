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
/// Watches the down attack on top of a <see cref="LaunchWatch"/>: when it starts (and what it cut
/// short), whether the player was holstered just before, the claims passed over while its
/// hitbox is live, and the dummy's states during those live ticks.
/// </summary>
internal sealed class DownAttackWatch
{
    /// <summary>A down attack start: on which frame, the chain step and tick it cut short (null and -1 when free), and the holster state the frame before.</summary>
    public readonly record struct Started(int Frame, ChainStep? Previous, int PreviousTick, bool HolsteredBefore, bool HolsteredNow);

    public readonly LaunchWatch Launch = new();
    public List<Started> Starts { get; } = [];

    /// <summary>Claims passed over while the down attack's hitbox was live.</summary>
    public int PassedOverWhileLive;

    /// <summary>The dummy's state on every frame the down attack's hitbox was live.</summary>
    public HashSet<TargetState> DummyWhileLive { get; } = [];

    /// <summary>Whether the dummy was invulnerable on every live frame (false once a live frame saw it vulnerable).</summary>
    public bool InvulnerableWhileLive = true;

    public int LiveFrames;

    private ChainStep? _step;
    private int _tick = -1;
    private bool _holstered;
    private int _passedOverBefore;

    public static PlayerController Player(ScenarioContext ctx) => LaunchWatch.Player(ctx);
    public static TrainingDummy Dummy(ScenarioContext ctx) => LaunchWatch.Dummy(ctx);

    /// <summary>The player's hits on the dummy that came from the down attack.</summary>
    public List<(HitEvent Hit, TargetState Before)> DownHits => Launch.Hits.Where(h => h.Hit.Kind == AttackKind.DownAttack).ToList();

    public void Observe(ScenarioContext ctx)
    {
        Launch.Observe(ctx);
        var player = Player(ctx);
        var chain = player.Motor.Chain;
        if (player.LastEvents.HasFlag(MotorEvents.DownAttackStarted))
            Starts.Add(new Started(ctx.Frame, _step, _step is null ? -1 : _tick, _holstered, player.Motor.Holstered));

        var passed = HitPipeline.Instance!.PassedOverCount;
        if (chain.IsDownAttack && chain.Phase == AttackPhase.Active)
        {
            LiveFrames++;
            PassedOverWhileLive += passed - _passedOverBefore;
            DummyWhileLive.Add(Dummy(ctx).State.State);
            InvulnerableWhileLive &= Dummy(ctx).IsInvulnerable;
        }
        _passedOverBefore = passed;
        _step = chain.Step;
        _tick = chain.Tick;
        _holstered = player.Motor.Holstered;
    }

    public void TapDown(ScenarioContext ctx) => Launch.Attacks.Tap(ctx, InputActions.DownAttack);

    public static void EveryFrame(ScenarioScript s, DownAttackWatch watch, int from, int to, System.Action<ScenarioContext> each)
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                watch.Observe(ctx);
                each(ctx);
            }, "watch the down attack");
    }
}

/// <summary>
/// S+LMB launches the dummy; once it lies downed, F hits it: one hit event, which
/// counts for the combo and the HP. It stays downed for exactly its downed ticks
/// (not extended) and is not launched again.
/// </summary>
public sealed class DownAttackHitsDownedDummyScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 240;

    private readonly DownAttackWatch _w = new();
    private int _hpBefore;
    private int _sentAt = -1;
    private bool _shot;

    public override string Name => "down_attack_hits_downed_dummy";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Launch.Setup(ctx);
                _hpBefore = DownAttackWatch.Dummy(ctx).Health.Hp;
            }, "player 1 m in front of the dummy");
        DownAttackWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            var dummy = DownAttackWatch.Dummy(ctx);
            if (ctx.Frame == Begin) _w.Launch.TapLaunch(ctx);
            if (_sentAt < 0 && dummy.State.State == TargetState.Downed)
            {
                _sentAt = ctx.Frame;
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(100), Mathf.DegToRad(-10));
                _w.TapDown(ctx);
            }
            if (!_shot && _w.DownHits.Count > 0)
            {
                _shot = true;
                ctx.Screenshot("down_attack_hit");
            }
        });
        s.Check(Last, "one launch, the dummy landed downed, then F started one down attack", _ =>
                _w.Launch.Launches.Count == 1 && _w.Launch.LandOwnTick is not null && _sentAt > 0
                && _w.Starts.Count == 1 && _w.Starts[0].Frame == _sentAt + AttackWatch.InputLatency)
            .Check(Last, "the down attack hit the downed dummy once, with its id and kind", ctx =>
            {
                ctx.Log($"hits: {string.Join(", ", _w.Launch.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} on {h.Before}"))}");
                var down = _w.DownHits;
                return down.Count == 1 && down[0] is { Hit.Outcome: HitOutcome.Hit, Before: TargetState.Downed } h
                    && h.Hit.AttackId == DownAttackWatch.Player(ctx).DownAttackId && _w.Launch.Hits.Count == 2;
            })
            .Check(Last, "it stayed downed for exactly its downed ticks and was never launched again", ctx =>
            {
                var t = DownAttackWatch.Dummy(ctx).State.Tuning;
                ctx.Log($"changes: {string.Join(", ", _w.Launch.Changes)}");
                return _w.Launch.TicksIn(TargetState.Downed) == t.DownedTicks
                    && _w.Launch.Changes.Count(c => c.State == TargetState.Airborne) == 1
                    && _w.DummyWhileLive.SetEquals([TargetState.Downed]);
            })
            .Check(Last, "the down attack hit counts for the combo and the HP", ctx =>
            {
                var tracker = ctx.Get<ComboTracker>("ComboTracker");
                var dealt = _w.Launch.Hits.Sum(h => h.Hit.Damage);
                ctx.Log($"combo max {tracker.Max}, hp {_hpBefore} -> {DownAttackWatch.Dummy(ctx).Health.Hp}, dealt {dealt}");
                return tracker.Max == 2 && DownAttackWatch.Dummy(ctx).Health.Hp == _hpBefore - dealt && _w.DownHits[0].Hit.Damage > 0;
            })
            .End(Last);
    }
}

/// <summary>
/// Holstered, F on a standing dummy: the press draws and down-attacks on the same
/// tick, the swing overlaps the dummy and is passed over, and no hit event follows.
/// </summary>
public sealed class DownAttackMissesStandingDummyScenario : Scenario
{
    private const int Holster = 10;
    private const int Press = 20;
    private const int Last = 70;

    private readonly DownAttackWatch _w = new();

    public override string Name => "down_attack_misses_standing_dummy";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Launch.Setup(ctx), "player 1 m in front of the dummy")
            .Tap(Holster, InputActions.Holster)
            .Check(Press - 1, "holstered, the dummy stands", ctx =>
                DownAttackWatch.Player(ctx).Motor.Holstered && DownAttackWatch.Dummy(ctx).State.State == TargetState.Standing);
        DownAttackWatch.EveryFrame(s, _w, Press, Last, ctx =>
        {
            if (ctx.Frame == Press) _w.TapDown(ctx);
        });
        s.Check(Last, "F drew the weapon and started the down attack on the same tick", _ =>
                _w.Starts.Count == 1 && _w.Starts[0] is { HolsteredBefore: true, HolsteredNow: false, Previous: null }
                && _w.Starts[0].Frame == Press + AttackWatch.InputLatency)
            .Check(Last, "its hitbox overlapped the standing dummy and was passed over", ctx =>
            {
                ctx.Log($"live frames {_w.LiveFrames}, passed over {_w.PassedOverWhileLive}, dummy states {string.Join(" ", _w.DummyWhileLive)}");
                return _w.LiveFrames > 0 && _w.PassedOverWhileLive > 0 && _w.DummyWhileLive.SetEquals([TargetState.Standing]);
            })
            .Check(Last, "no hit event", _ => _w.Launch.Hits.Count == 0)
            .End(Last);
    }
}

/// <summary>
/// S+LMB launches the dummy; on the first tick it is getting up, F: the swing is live
/// only while the dummy is getting up and invulnerable, it is passed over, and only the launch hit.
/// </summary>
public sealed class DownAttackMissesGettingUpDummyScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 240;

    private readonly DownAttackWatch _w = new();
    private int _sentAt = -1;

    public override string Name => "down_attack_misses_getting_up_dummy";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Launch.Setup(ctx), "player 1 m in front of the dummy");
        DownAttackWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            if (ctx.Frame == Begin) _w.Launch.TapLaunch(ctx);
            if (_sentAt < 0 && DownAttackWatch.Dummy(ctx).State.State == TargetState.GettingUp)
            {
                _sentAt = ctx.Frame;
                _w.TapDown(ctx);
            }
        });
        s.Check(Last, "the dummy was launched, lay down and got up; F started one down attack", _ =>
                _w.Launch.Launches.Count == 1 && _sentAt > 0 && _w.Starts.Count == 1)
            .Check(Last, "the swing was live only while the dummy got up, invulnerable, and was passed over", ctx =>
            {
                ctx.Log($"live frames {_w.LiveFrames}, passed over {_w.PassedOverWhileLive}, dummy states {string.Join(" ", _w.DummyWhileLive)}");
                return _w.LiveFrames > 0 && _w.PassedOverWhileLive > 0 && _w.InvulnerableWhileLive
                    && _w.DummyWhileLive.SetEquals([TargetState.GettingUp]);
            })
            .Check(Last, "no down attack hit event; only the launch hit", _ =>
                _w.DownHits.Count == 0 && _w.Launch.Hits.Count == 1)
            .End(Last);
    }
}

/// <summary>F reaching gameplay one tick into L1's cancel window cancels L1 into the down attack on that tick.</summary>
public sealed class DownAttackCancelsLmbScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 100;

    private readonly DownAttackWatch _w = new();
    private bool _sent;

    public override string Name => "down_attack_cancels_lmb";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Launch.Setup(ctx), "player 1 m in front of the dummy");
        DownAttackWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            var chain = DownAttackWatch.Player(ctx).Motor.Chain;
            if (ctx.Frame == Begin) _w.Launch.Attacks.Tap(ctx, InputActions.AttackLeft);
            else if (!_sent && chain is { Step: { Step: 1 }, Attack: { } a } && chain.Tick == a.CancelWindow.Start + 1 - AttackWatch.InputLatency)
            {
                _sent = true;
                _w.TapDown(ctx);
            }
        });
        s.Check(Last, "L1, then the down attack cut it short one tick into its cancel window", ctx =>
            {
                var l1 = DownAttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                ctx.Log($"down attack starts: {string.Join(", ", _w.Starts)}");
                return _w.Launch.Attacks.Starts.Count == 1 && _w.Starts.Count == 1
                    && _w.Starts[0].Previous == new ChainStep(AttackButton.Left, 1)
                    && _w.Starts[0].PreviousTick == l1.CancelWindow.Start
                    && l1.CancelledBy.HasFlag(AttackCancels.DownAttack);
            })
            .End(Last);
    }
}

/// <summary>
/// F pressed 3 ticks before a dodge ends, then the menu or console takes input away
/// on the next tick: the buffered F never fires, not behind the menu, not once it closes.
/// </summary>
public sealed class DownAttackDroppedWhenInputOffScenario : Scenario
{
    private const int Dodge = 20;
    private const int OffFrames = 40;
    private const int Last = Dodge + 90;

    private int _pressFrame = -1;
    private bool _pressSeen;
    private bool _dodged;
    private bool _everDownAttacked;

    public override string Name => "down_attack_dropped_when_input_off";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => { DummySetup.MoveAside(ctx); DodgeSetup.Place(ctx, new Vector3(0, 0, 1)); }, "move the dummy aside, place the player")
            .Check(Dodge - 1, "standing", ctx => DownAttackWatch.Player(ctx).Motor.State == MotorState.Grounded)
            .Tap(Dodge, InputActions.Dodge);
        for (var f = Dodge + 1; f < Last; f++)
            s.At(f, ctx =>
            {
                var player = DownAttackWatch.Player(ctx);
                var m = player.Motor;
                _dodged |= m.State == MotorState.Dodging;
                if (_pressFrame < 0 && m.State == MotorState.Dodging && m.DodgeTick == m.Dodge.TotalTicks - 5)
                {
                    _pressFrame = ctx.Frame + 1;
                    ctx.SendNextFrame(InputActions.DownAttack, true);
                }
                else if (_pressFrame >= 0 && ctx.Frame == _pressFrame + 1)
                {
                    _pressSeen = Pi(ctx).Frame.Presses.Any(c => c.Kind == CommandKind.DownAttack);
                    ctx.SendNextFrame(InputActions.DownAttack, false);
                    // As the system menu and the dev console do; the next tick reads no input.
                    PlayerInput.SetEnabledInTree(ctx.Tree, false);
                }
                else if (_pressFrame >= 0 && ctx.Frame == _pressFrame + 1 + OffFrames)
                {
                    PlayerInput.SetEnabledInTree(ctx.Tree, true);
                }
                _everDownAttacked |= player.LastEvents.HasFlag(MotorEvents.DownAttackStarted) || m.Chain.IsDownAttack;
            }, "press F late in the dodge, then switch input off and back on");
        s.Check(Last, "F reached gameplay during the dodge, input went off and came back", ctx => _dodged && _pressSeen && Pi(ctx).Enabled)
            .Check(Last, "the dodge ended", ctx => DownAttackWatch.Player(ctx).Motor.State == MotorState.Grounded)
            .Check(Last, "the buffered F was dropped: never down-attacked", _ => !_everDownAttacked)
            .End(Last);
    }

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");
}

/// <summary>
/// Hit-stop from down attack hits doesn't keep a target down longer. A: S+LMB launches the
/// dummy and F is pressed on every free tick while it lies down; it gets up exactly its downed
/// ticks of world time after landing. B: once it is up and relaunchable, a scripted launcher puts
/// it down again and four scripted down attacks (four attackers, hit-stop 5) land 7 world ticks
/// apart; it still gets up within its downed ticks plus 5 world ticks.
/// </summary>
public sealed class DownAttackHitStopDoesNotExtendDownedScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 520;
    private const int Strikes = 4;
    private const int StrikeGap = 7;
    private const int StrikeHitStop = 5;

    private readonly DownAttackWatch _w = new();
    private readonly long[] _landed = [-1, -1];
    private readonly long[] _gotUp = [-1, -1];
    private TargetState _seen = TargetState.Standing;
    private int _phase;
    private int _lastTap = -100;
    private int _relaunchAt = -1;
    private Hitbox? _launcher;
    private readonly List<Hitbox> _strikes = [];
    private readonly List<HitEvent> _scriptedHits = [];

    public override string Name => "down_attack_hitstop_does_not_extend_downed";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Launch.Setup(ctx);
                var dummy = DownAttackWatch.Dummy(ctx);
                _launcher = Scripted(ctx, "ScenarioRelaunch", "scenario_relaunch", AttackKind.Launcher, 0);
                for (var i = 0; i < Strikes; i++)
                    _strikes.Add(Scripted(ctx, $"ScenarioDownStrike{i}", "scenario_down_strike", AttackKind.DownAttack, StrikeHitStop));
                var ids = _strikes.Select(h => h.GetInstanceId()).ToHashSet();
                dummy.HitReceived += hit => { if (ids.Contains(hit.AttackerId)) _scriptedHits.Add(hit); };
            }, "player 1 m in front of the dummy; a scripted launcher and four scripted down attackers on the dummy");
        DownAttackWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "A: the player's down attacks landed on the downed dummy with hit-stop", ctx =>
            {
                ctx.Log($"A: {_w.DownHits.Count} down attack hits, hit-stop {DownAttackWatch.Player(ctx).Motor.Chain.Tuning.DownAttack.HitStopTicks}");
                return _w.DownHits.Count >= 2 && _w.DownHits.All(h => h.Hit.Outcome == HitOutcome.Hit && h.Hit.Reaction.HitStopTicks > 0);
            })
            .Check(Last, "A: it got up exactly its downed ticks of world time after landing", ctx =>
            {
                var downed = DownAttackWatch.Dummy(ctx).State.Tuning.DownedTicks;
                ctx.Log($"A: landed world tick {_landed[0]}, got up {_gotUp[0]}: {_gotUp[0] - _landed[0]} world ticks, downed ticks {downed}");
                return _landed[0] > 0 && _gotUp[0] - _landed[0] == downed;
            })
            .Check(Last, "B: four scripted down attacks from four attackers landed while it lay down", _ =>
                _relaunchAt > 0 && _scriptedHits.Count == Strikes
                && _scriptedHits.All(h => h is { Outcome: HitOutcome.Hit, Kind: AttackKind.DownAttack })
                && _scriptedHits.Select(h => h.AttackerId).Distinct().Count() == Strikes)
            .Check(Last, "B: it started getting up within its downed ticks plus 5 world ticks of landing", ctx =>
            {
                var downed = DownAttackWatch.Dummy(ctx).State.Tuning.DownedTicks;
                ctx.Log($"B: landed world tick {_landed[1]}, got up {_gotUp[1]}: {_gotUp[1] - _landed[1]} world ticks, downed ticks {downed}");
                return _landed[1] > 0 && _gotUp[1] > 0 && _gotUp[1] - _landed[1] <= downed + 5;
            })
            .End(Last);
    }

    private static Hitbox Scripted(ScenarioContext ctx, string name, string attackId, AttackKind kind, int hitStop)
    {
        var hitbox = new Hitbox
        {
            Name = name, AttackId = attackId, Damage = 1, Kind = kind, HitStopTicks = hitStop,
            Team = Team.Players, Position = DownAttackWatch.Dummy(ctx).GlobalPosition, StepsItself = true,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    private void Drive(ScenarioContext ctx)
    {
        var dummy = DownAttackWatch.Dummy(ctx);
        var state = dummy.State.State;
        var world = (long)Engine.GetPhysicsFrames();
        if (state != _seen && _phase < 2)
        {
            if (state == TargetState.Downed) _landed[_phase] = world;
            if (state == TargetState.GettingUp && _landed[_phase] > 0)
            {
                _gotUp[_phase] = world;
                _phase++;
            }
        }
        _seen = state;

        if (ctx.Frame == Begin) _w.Launch.TapLaunch(ctx);
        // A: F on every free tick while it lies down (a tap every other frame keeps a fresh press waiting).
        if (_phase == 0 && state == TargetState.Downed && ctx.Frame - _lastTap >= 2)
        {
            _lastTap = ctx.Frame;
            _w.TapDown(ctx);
        }
        // B: relaunch once it stands, vulnerable and past the relaunch guard; then four down attacks after it lands.
        if (_phase == 1 && _relaunchAt < 0 && state == TargetState.Standing && !dummy.IsInvulnerable && dummy.State.RelaunchGuardTicksLeft == 0)
        {
            _relaunchAt = ctx.Frame;
            _launcher!.Activate(1);
        }
        if (_phase == 1 && _landed[1] > 0)
        {
            var since = world - _landed[1];
            for (var i = 0; i < Strikes; i++)
                if (since == 1 + i * StrikeGap) _strikes[i].Activate(1);
        }
    }
}
