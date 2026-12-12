using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Launch, then a number of LMB clicks from the ground, each on its chain window's
/// first tick (the first one on the launcher's, unless a scenario waits for the dummy).
/// Records, for every basic hit on the airborne dummy, its height, its vertical speed
/// right after the hit and whether it popped; a pop's peak is the highest the dummy
/// got until the next pop or the landing (hit-stop frames hold the hit height, so they don't count).
/// </summary>
public abstract class LaunchThenClicksScenario : Scenario
{
    protected const int Begin = 20;
    protected const int Last = 220;

    /// <summary>A basic hit on the airborne dummy: where it was, its vertical speed right after the hit, and for a pop the highest it got after.</summary>
    protected sealed class AirHit
    {
        public float Height = float.NaN;

        /// <summary>Vertical speed at the start of the hit's tick.</summary>
        public float SpeedBefore;

        public float SpeedAfter;
        public float Peak = float.MinValue;
        public bool Popped;

        /// <summary>The dummy started a hit jolt for this hit.</summary>
        public bool Jolted;

        /// <summary>The frame the hit was first seen on.</summary>
        public int Frame = int.MaxValue;

        /// <summary>The hit popped the dummy and it rose above where it was hit (a hit that doesn't pop leaves a running launch alone).</summary>
        public bool Lifted => Popped && Peak > Height + 0.01f;
    }

    private int _popsSeen;
    private int _joltsSeen;
    private bool _shotJolt;
    private float _lastVy;
    private int _joltsTracked;
    private int _joltFrame = -1;
    private bool _joltPeakPending;
    private bool _joltSettlePending;

    /// <summary>Jolts replaced by a newer one before their settle frame, so they have no settled sample.</summary>
    protected int JoltsRestartedBeforeSettling;

    /// <summary>Jolts whose settle frame came after the dummy left the air, so they have no settled sample.</summary>
    protected int JoltsLandedBeforeSettling;

    /// <summary>For each jolt, how far the meshes were turned from rest on the first frame it showed.</summary>
    protected readonly List<float> JoltPeakDegrees = [];

    /// <summary>How far the meshes were turned from rest JoltTicks + 1 frames after a jolt, when still airborne with no newer jolt.</summary>
    protected readonly List<float> SettledDegrees = [];

    private protected readonly LaunchWatch W = new();
    protected readonly List<AirHit> AirHits = [];
    protected int NearTop;

    /// <summary>Highest the dummy got after the first hit that lifted it.</summary>
    protected float HighestAfterFirstLift = float.MinValue;

    private float _floorY;
    private int _clicks;
    private int _lastTap = -100;

    protected abstract int Clicks { get; }

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                W.Setup(ctx);
                var dummy = LaunchWatch.Dummy(ctx);
                _floorY = dummy.GlobalPosition.Y;
                dummy.HitReceived += hit =>
                {
                    if (hit.Kind != AttackKind.Basic || hit.Outcome != HitOutcome.Hit || dummy.State.State != TargetState.Airborne) return;
                    AirHits.Add(new AirHit
                    {
                        SpeedBefore = _lastVy, SpeedAfter = dummy.State.Velocity.Y, Popped = dummy.State.PopsUsed > _popsSeen, Jolted = dummy.Jolts > _joltsSeen,
                    });
                    _popsSeen = dummy.State.PopsUsed;
                    _joltsSeen = dummy.Jolts;
                };
            }, "player 1 m in front of the dummy");
        LaunchWatch.EveryFrame(s, W, Begin, Last, Drive);
        s.Check(Last, $"one launch, then {Clicks} LMB hits on the airborne dummy, and it landed downed", ctx =>
            {
                var p = LaunchWatch.Player(ctx);
                ctx.Log($"hits: {string.Join(", ", W.Hits.Select(h => $"{h.Hit.AttackId}/{h.Hit.Outcome}/{h.Before}@{h.Hit.Tick}"))}");
                ctx.Log("air hits (height, speed after, pop peak): "
                    + string.Join("; ", AirHits.Select(h => $"{h.Height:0.000} m, {h.SpeedAfter:0.000} m/s, {(h.Popped ? $"{h.Peak:0.000} m" : "no pop")}{(h.Jolted ? ", jolt" : "")}")));
                var ids = W.Hits.Where(h => h.Hit.Outcome == HitOutcome.Hit).Select(h => h.Hit.AttackId);
                var steps = Enumerable.Range(1, Clicks).Select(i => p.AttackId(new ChainStep(AttackButton.Left, i)));
                return ids.SequenceEqual(steps.Prepend(p.LauncherAttackId))
                    && W.Hits.Skip(1).All(h => h.Before == TargetState.Airborne)
                    && AirHits.Count == Clicks && W.LandOwnTick is not null;
            });
        BuildChecks(s);
        s.End(Last);
    }

    protected abstract void BuildChecks(ScenarioScript s);

    /// <summary>Whether L1 may be clicked yet (from the launcher's chain window on by default).</summary>
    protected virtual bool ReadyForFirstClick(TrainingDummy dummy, float height) => true;

    /// <summary>Turns the camera to a side view after the launcher starts (screenshots); clicks carry no direction, so the attacks keep their facing.</summary>
    protected virtual bool SideView => false;

    /// <summary>L1 is clicked on the first ready tick inside the launcher's chain window, not only on its first tick.</summary>
    protected virtual bool LateFirstClick => false;

    /// <summary>Own ticks of a launch from the floor with no follow-up, from the shipped data (lands within a tick of it).</summary>
    protected static int LaunchAloneTicks(ScenarioContext ctx) =>
        (int)Math.Round(JuggleMath.LaunchAirtimeSeconds(LaunchWatch.Dummy(ctx).State.Tuning) * GameTime.BaseTicksPerSecond);

    protected long? OwnAirtime => W.LandOwnTick - W.LaunchOwnTick;

    private void Drive(ScenarioContext ctx)
    {
        var dummy = LaunchWatch.Dummy(ctx);
        _lastVy = dummy.State.Velocity.Y;
        if (dummy.Jolts > _joltsTracked)
        {
            if (_joltSettlePending) JoltsRestartedBeforeSettling++;
            JoltsRestartedBeforeSettling += dummy.Jolts - _joltsTracked - 1;
            _joltsTracked = dummy.Jolts;
            _joltFrame = ctx.Frame;
            _joltPeakPending = true;
            _joltSettlePending = true;
        }
        if (_joltPeakPending && dummy.JoltTicksLeft == dummy.JoltTicks - 1)
        {
            JoltPeakDegrees.Add(DummyPose.TurnDegrees(dummy));
            _joltPeakPending = false;
        }
        if (_joltSettlePending && ctx.Frame == _joltFrame + dummy.JoltTicks + 1)
        {
            if (dummy.State.State == TargetState.Airborne) SettledDegrees.Add(DummyPose.TurnDegrees(dummy));
            else JoltsLandedBeforeSettling++;
            _joltSettlePending = false;
        }
        if (!_shotJolt && dummy.JoltTicksLeft > 0 && dummy.JoltTicksLeft <= dummy.JoltTicks - 2)
        {
            ctx.Screenshot("jolt");
            _shotJolt = true;
        }
        if (W.LaunchWorldTick is not null && W.LandWorldTick is null && dummy.State.State == TargetState.Airborne)
        {
            var height = dummy.GlobalPosition.Y - _floorY;
            if (height >= 0.9f * dummy.State.Tuning.LaunchHeight) NearTop++;
            // A hit that didn't pop leaves the motion alone, so what follows still belongs to the latest pop.
            var flight = AirHits.LastOrDefault(h => h.Popped);
            // A hit not seen yet: the body moved before it landed that tick, so this is the hit height.
            if (AirHits.Count > 0 && float.IsNaN(AirHits[^1].Height))
            {
                AirHits[^1].Height = height;
                AirHits[^1].Frame = ctx.Frame;
                if (flight is not null && flight != AirHits[^1]) flight.Peak = Mathf.Max(flight.Peak, height);
            }
            else if (flight is not null && !dummy.State.Frozen)
            {
                flight.Peak = Mathf.Max(flight.Peak, height);
            }
            if (AirHits.Any(h => h.Lifted && h.Frame < ctx.Frame)) HighestAfterFirstLift = Mathf.Max(HighestAfterFirstLift, height);
        }

        if (ctx.Frame == Begin)
        {
            W.TapLaunch(ctx);
            _lastTap = ctx.Frame;
            return;
        }
        // A side view for the screenshots, once the launcher has faced the camera's forward.
        if (SideView && ctx.Frame == Begin + AttackWatch.InputLatency + 1)
            PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(100), Mathf.DegToRad(-10));
        if (_clicks >= Clicks || W.Launches.Count == 0 || ctx.Frame - _lastTap < 3) return;
        if (_clicks == 0 && !ReadyForFirstClick(dummy, dummy.GlobalPosition.Y - _floorY)) return;
        var chain = LaunchWatch.Player(ctx).Motor.Chain;
        var tap = chain switch
        {
            { Attack: { } a } when _clicks == 0 && LateFirstClick => chain.Tick + AttackWatch.InputLatency >= a.ChainWindow.Start && chain.Tick + AttackWatch.InputLatency <= a.ChainWindow.End,
            { Attack: { } a } when chain.Step is not { } step || !chain.Tuning.IsFinisher(step) => chain.Tick == a.ChainWindow.Start + 1 - AttackWatch.InputLatency,
            { IsAttacking: false } => true,
            _ => false,
        };
        if (!tap) return;
        W.Attacks.Tap(ctx, InputActions.AttackLeft);
        _lastTap = ctx.Frame;
        _clicks++;
    }
}

/// <summary>
/// Launch, then L1 as the dummy falls through 1.3 m and L2, L3 each on its chain
/// window's first tick, from the ground: at least two of the hits lift the
/// dummy, each lift peaks lower than the one before, after the first lift it never
/// comes within 5 cm of the launch peak, it stays up longer than a launch alone, and
/// it spends fewer frames near the top than the 41 this same input gave when every
/// pop aimed back at the launch peak.
/// </summary>
public sealed class JugglePopsStepDownScenario : LaunchThenClicksScenario
{
    /// <summary>Frames at or above 90% of the launch height with this input when every pop returned to the launch peak (measured).</summary>
    private const int NearTopBefore = 41;

    /// <summary>Own ticks the juggle must add to a launch alone (assumption: enough to show the lifts kept it up).</summary>
    private const int LongerThanLaunchBy = 10;

    private const float PeakMargin = 0.05f;

    public override string Name => "juggle_pops_step_down";
    protected override int Clicks => 3;

    /// <summary>Height the falling dummy passes when L1 is clicked.</summary>
    private const float FirstClickBelow = 1.3f;

    protected override bool LateFirstClick => true;

    protected override bool ReadyForFirstClick(TrainingDummy dummy, float height) =>
        dummy.State.State == TargetState.Airborne && dummy.State.Velocity.Y < 0f && height < FirstClickBelow;

    protected override void BuildChecks(ScenarioScript s) => s
        .Check(Last, "at least two of the three hits lift the dummy above its hit height, each lift lower than the one before", ctx =>
        {
            var lifts = AirHits.Where(h => h.Lifted).Select(h => h.Peak).ToList();
            ctx.Log($"lift peaks {string.Join(", ", lifts.Select(h => h.ToString("0.000")))}");
            return lifts.Count >= 2 && lifts.Zip(lifts.Skip(1)).All(pair => pair.Second < pair.First);
        })
        .Check(Last, "after the first lift it never comes within 5 cm of the launch peak", ctx =>
        {
            var top = LaunchWatch.Dummy(ctx).State.Tuning.LaunchHeight;
            ctx.Log($"launch peak {top:0.000}, highest after the first lift {HighestAfterFirstLift:0.000}");
            return HighestAfterFirstLift > float.MinValue && HighestAfterFirstLift < top - PeakMargin;
        })
        .Check(Last, "it stays up longer than a launch alone", ctx =>
        {
            ctx.Log($"airtime {OwnAirtime} own ticks, {W.LandWorldTick - W.LaunchWorldTick} world ticks; launch alone {LaunchAloneTicks(ctx)} own ticks");
            return OwnAirtime >= LaunchAloneTicks(ctx) + LongerThanLaunchBy;
        })
        .Check(Last, "fewer frames near the top than when pops returned to the launch peak", ctx =>
        {
            ctx.Log($"frames at or above 90% of the launch height: {NearTop} (before: {NearTopBefore})");
            return NearTop > 0 && NearTop < NearTopBefore;
        });
}

/// <summary>
/// Launch, then L1 on the first tick of its chain window, while the dummy is still
/// rising: the hit must not stop the rise, and the dummy stays up at least as long as
/// after a launch with no follow-up.
/// </summary>
public sealed class LaunchThenL1WhileRisingNotShorterScenario : LaunchThenClicksScenario
{
    public override string Name => "launch_then_l1_while_rising_not_shorter";
    protected override int Clicks => 1;

    protected override void BuildChecks(ScenarioScript s) => s
        .Check(Last, "L1 hit the dummy while it was still rising and didn't zero its vertical speed", ctx =>
        {
            if (AirHits.Count != 1) return false;
            ctx.Log($"vertical speed before L1 {AirHits[0].SpeedBefore:0.000} m/s, after {AirHits[0].SpeedAfter:0.000} m/s");
            return AirHits[0].SpeedBefore > 0.01f && AirHits[0].SpeedAfter > 0.01f;
        })
        .Check(Last, "its airtime is at least a launch alone's", ctx =>
        {
            ctx.Log($"airtime {OwnAirtime} own ticks; launch alone {LaunchAloneTicks(ctx)} own ticks");
            return OwnAirtime >= LaunchAloneTicks(ctx);
        });
}

/// <summary>
/// Launch, then L1, L2 and L3 each on the first tick of its chain window (L1 on the
/// launcher's), with no wait for height: the dummy lands within the airtime bound and
/// no sooner than after a launch alone, and every hit on it that didn't pop jolted it.
/// </summary>
public sealed class JuggleNaturalChainScenario : LaunchThenClicksScenario
{
    /// <summary>Least turn that counts as a visible jolt (assumption).</summary>
    private const float VisibleJoltDegrees = 1f;

    public override string Name => "juggle_natural_chain";
    protected override int Clicks => 3;
    protected override bool SideView => true;

    protected override void BuildChecks(ScenarioScript s) => s
        .Check(Last, "it landed within the airtime bound: own ticks, and world ticks with the hits' hit-stop added", ctx =>
        {
            var bound = JuggleMath.AirtimeBoundTicks(LaunchWatch.Dummy(ctx).State.Tuning);
            var world = W.LandWorldTick - W.LaunchWorldTick;
            ctx.Log($"airtime {OwnAirtime} own, {world} world ticks; bound {bound}, hit-stop {W.HitStopInAirtime}");
            return OwnAirtime <= bound && world <= bound + W.HitStopInAirtime;
        })
        .Check(Last, "no hit shortened the airtime below a launch alone's", ctx =>
        {
            ctx.Log($"airtime {OwnAirtime} own ticks; launch alone {LaunchAloneTicks(ctx)}");
            return OwnAirtime >= LaunchAloneTicks(ctx);
        })
        .Check(Last, "every hit that didn't pop jolted the dummy, and no pop did", ctx =>
        {
            ctx.Log($"popped: {string.Join(", ", AirHits.Select((h, i) => $"L{i + 1} {(h.Popped ? "pop" : "no pop")}{(h.Jolted ? " + jolt" : "")}"))}; "
                + $"jolts {LaunchWatch.Dummy(ctx).Jolts}");
            return AirHits.Count == Clicks && AirHits.All(h => h.Jolted == !h.Popped) && AirHits.Any(h => !h.Popped);
        })
        .Check(Last, "each jolt visibly turned the meshes, by about JoltDegrees from rest on its first frame, and they were back at rest JoltTicks + 1 frames later", ctx =>
        {
            var dummy = LaunchWatch.Dummy(ctx);
            ctx.Log($"jolt peaks {string.Join(", ", JoltPeakDegrees.Select(d => d.ToString("0.00")))} deg (JoltDegrees {dummy.JoltDegrees}); "
                + $"settled {string.Join(", ", SettledDegrees.Select(d => d.ToString("0.000")))} deg; "
                + $"restarted before settling {JoltsRestartedBeforeSettling}, landed before settling {JoltsLandedBeforeSettling}");
            return dummy.Jolts > 0 && JoltPeakDegrees.Count == dummy.Jolts
                && JoltPeakDegrees.All(d => d > VisibleJoltDegrees && Mathf.Abs(d - dummy.JoltDegrees) < 0.5f)
                && SettledDegrees.Count == dummy.Jolts && SettledDegrees.All(d => d < 0.05f);
        });
}

/// <summary>Reads the training dummy's placeholder pose from its meshes.</summary>
internal static class DummyPose
{
    /// <summary>The largest angle, in degrees, any mesh is turned from its rest transform.</summary>
    public static float TurnDegrees(TrainingDummy dummy) =>
        dummy.PoseMeshes.Select(m => AngleDegrees(m.Mesh.Transform.Basis * m.RestTransform.Basis.Inverse())).DefaultIfEmpty(0f).Max();

    /// <summary>The largest angle, in degrees, any mesh is off the plain downed pose (tipped toward -Z, no jolt).</summary>
    public static float OffDownedDegrees(TrainingDummy dummy)
    {
        var downed = new Basis(Vector3.Right, -Mathf.DegToRad(TrainingDummy.DownedTiltDegrees));
        return dummy.PoseMeshes.Select(m => AngleDegrees(m.Mesh.Transform.Basis * (downed * m.RestTransform.Basis).Inverse())).DefaultIfEmpty(0f).Max();
    }

    private static float AngleDegrees(Basis turn) => Mathf.RadToDeg(turn.Orthonormalized().GetRotationQuaternion().GetAngle());
}
