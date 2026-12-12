using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Launch, then L1, L2 and L3 from the ground, each clicked on its chain window's
/// first tick: each pop peaks lower than the one before, none comes back within
/// 5 cm of the launch peak, and the dummy spends fewer frames near the top than
/// the 41 measured when every pop aimed back at the launch peak.
/// </summary>
public sealed class JugglePopsStepDownScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 220;
    private const int Clicks = 3;

    /// <summary>Frames at or above 90% of the launch height when every pop returned to the launch peak.</summary>
    private const int NearTopBefore = 41;

    private const float PeakMargin = 0.05f;

    private readonly LaunchWatch _w = new();
    private readonly List<float> _peaks = [];
    private float _floorY;
    private int _clicks;
    private int _lastTap = -100;
    private int _nearTop;

    public override string Name => "juggle_pops_step_down";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                _floorY = LaunchWatch.Dummy(ctx).GlobalPosition.Y;
            }, "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "one launch, then L1, L2 and L3 each popped the airborne dummy, and it landed downed", ctx =>
            {
                var p = LaunchWatch.Player(ctx);
                ctx.Log($"hits: {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId}/{h.Hit.Outcome}/{h.Before}@{h.Hit.Tick}"))}");
                var ids = _w.Hits.Where(h => h.Hit.Outcome == HitOutcome.Hit).Select(h => h.Hit.AttackId);
                var steps = Enumerable.Range(1, Clicks).Select(i => p.AttackId(new ChainStep(AttackButton.Left, i)));
                return ids.SequenceEqual(steps.Prepend(p.LauncherAttackId))
                    && _w.Hits.Skip(1).All(h => h.Before == TargetState.Airborne)
                    && _w.LandWorldTick is not null && _peaks.Count == Clicks + 1;
            })
            .Check(Last, "each pop peaks lower than the one before, and none within 5 cm of the launch peak", ctx =>
            {
                var top = LaunchWatch.Dummy(ctx).State.Tuning.LaunchHeight;
                ctx.Log($"launch peak {top:0.000}, peaks after the launch and each pop {string.Join(", ", _peaks.Select(h => h.ToString("0.000")))}");
                var pops = _peaks.Skip(1).ToList();
                return pops.Count == Clicks
                    && pops.Zip(pops.Skip(1)).All(pair => pair.Second < pair.First)
                    && pops.All(h => h < top - PeakMargin);
            })
            .Check(Last, "fewer frames near the top than when pops returned to the launch peak", ctx =>
            {
                ctx.Log($"frames at or above 90% of the launch height: {_nearTop} (before: {NearTopBefore}); "
                    + $"airtime {_w.LandWorldTick - _w.LaunchWorldTick} world ticks, {_w.LandOwnTick - _w.LaunchOwnTick} own ticks");
                return _nearTop > 0 && _nearTop < NearTopBefore;
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var dummy = LaunchWatch.Dummy(ctx);
        if (_w.LaunchWorldTick is not null && _w.LandWorldTick is null && dummy.State.State == TargetState.Airborne)
        {
            var pops = _w.Hits.Count(h => h.Before == TargetState.Airborne && h.Hit.Outcome == HitOutcome.Hit);
            var height = dummy.GlobalPosition.Y - _floorY;
            if (_peaks.Count == 0) _peaks.Add(float.MinValue);
            if (pops >= _peaks.Count)
            {
                // The body moved before the hit landed this tick: that height still belongs to the flight before.
                _peaks[^1] = Mathf.Max(_peaks[^1], height);
                while (_peaks.Count <= pops) _peaks.Add(float.MinValue);
            }
            else if (!dummy.State.Frozen)
            {
                // Hit-stop holds the body at the hit height, which is also the flight before's.
                _peaks[pops] = Mathf.Max(_peaks[pops], height);
            }
            if (height >= 0.9f * dummy.State.Tuning.LaunchHeight) _nearTop++;
        }

        if (ctx.Frame == Begin)
        {
            _w.TapLaunch(ctx);
            _lastTap = ctx.Frame;
            return;
        }
        if (_clicks >= Clicks || _w.Launches.Count == 0 || ctx.Frame - _lastTap < 3) return;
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
        _clicks++;
    }
}
