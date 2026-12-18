using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Damage;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The Warrior's branch B skills (fast blade, sword only), as the tree and the scenarios name them.</summary>
internal static class BranchBSkills
{
    public const string RapidCutsId = "warrior.rapid_cuts";
    public const string TwinCrossId = "warrior.twin_cross";
    public const string DashCutId = "warrior.dash_cut";
}

/// <summary>
/// A branch B skill on the training dummy (the base checks: it fires from its key, pays its MP, and each hit lands once with its
/// data damage), and the shield stays on the back on every frame the skill runs: branch B's skills are sword only.
/// </summary>
public abstract class SwordOnlyBranchSkillScenario : KeySkillOnDummyScenario
{
    private int _skillFrames;
    private int _shieldOffBackFrames;

    protected override void Each(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        if (player.Motor.Chain.Skill?.Id == SkillId)
        {
            _skillFrames++;
            var shield = player.GetNodeOrNull<Node3D>(player.ShieldSocketPath) ?? throw new ScenarioFailure("no shield socket");
            if (!player.ShieldOnBack || !shield.Transform.IsEqualApprox(Characters.HolsterPose.ShieldStowed)) _shieldOffBackFrames++;
        }
        EachFrame(ctx);
    }

    /// <summary>Called on every frame after the watch has observed it.</summary>
    protected virtual void EachFrame(ScenarioContext ctx) { }

    /// <summary>The checks that the skill's own effect showed, on the last frame.</summary>
    protected abstract void CheckSkillEffect(ScenarioScript s);

    protected override void CheckEffect(ScenarioScript s)
    {
        s.Check(Last, "the shield stayed on the back on every frame of the skill", ctx =>
        {
            ctx.Log($"skill frames {_skillFrames}, shield off the back on {_shieldOffBackFrames}");
            return _skillFrames > 0 && _shieldOffBackFrames == 0;
        });
        CheckSkillEffect(s);
    }
}

/// <summary>Rapid cuts 1 m from the dummy: its three rank 1 cuts land as three attacks, each at least 3 ticks after the one before.</summary>
public sealed class RapidCutsHitsDummyScenario : SwordOnlyBranchSkillScenario
{
    public override string Name => "rapid_cuts_hits_dummy";
    protected override string SkillId => BranchBSkills.RapidCutsId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "three cuts landed, with three attack ids, spread over the skill", ctx =>
    {
        var landed = Hits.Where(h => h.Outcome == HitOutcome.Hit).OrderBy(h => h.Tick).ToList();
        ctx.Log($"hits: {string.Join(", ", landed.Select(h => $"{h.AttackId}@{h.Tick}"))}");
        return landed.Count == 3 && landed.Select(h => h.AttackId).Distinct().Count() == 3
            && landed.Zip(landed.Skip(1), (a, b) => b.Tick - a.Tick).All(gap => gap >= 3);
    });
}

/// <summary>Rapid cuts at rank 5 (wide, then heavy) 1 m from the dummy: all five cuts land, the ranks' 4th and 5th included.</summary>
public sealed class RapidCutsRank5HitsDummyScenario : SwordOnlyBranchSkillScenario
{
    public override string Name => "rapid_cuts_rank5_hits_dummy";
    protected override string SkillId => BranchBSkills.RapidCutsId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void Prepare(ScenarioContext ctx) => KeySkills.RankTo(ctx, SkillId, 5, "wide", "heavy");

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "the rank 5 use has five cuts and all five landed, with five attack ids", ctx =>
    {
        var use = KeySkills.Use(ctx, SkillId);
        var landed = Hits.Where(h => h.Outcome == HitOutcome.Hit).OrderBy(h => h.Tick).ToList();
        ctx.Log($"use {use.Name}, {use.Hits.Count} hits; landed: {string.Join(", ", landed.Select(h => $"{h.AttackId}@{h.Tick} {h.Damage}"))}");
        return use.Hits.Count == 5 && landed.Count == 5 && landed.Select(h => h.AttackId).Distinct().Count() == 5;
    });
}

/// <summary>
/// Rapid cuts at rank 5 on the dummy: the sword swings once per cut. On each cut's first live tick the sword socket's yaw differs
/// from the one before by at least 60 degrees (the cuts sweep back and forth).
/// </summary>
public sealed class RapidCutsRank5SwingsPerCutScenario : SwordOnlyBranchSkillScenario
{
    private readonly SortedDictionary<int, float> _yawAt = [];

    public override string Name => "rapid_cuts_rank5_swings_per_cut";
    protected override string SkillId => BranchBSkills.RapidCutsId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void Prepare(ScenarioContext ctx) => KeySkills.RankTo(ctx, SkillId, 5, "wide", "heavy");

    protected override void EachFrame(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        if (player.Motor.Chain.Skill is not { } use || use.Id != SkillId) return;
        var tick = player.Motor.Chain.Tick;
        if (_yawAt.ContainsKey(tick) || !use.Hits.Any(h => h.Hit.Window.Start == tick)) return;
        var sword = player.GetNodeOrNull<Node3D>(player.WeaponSocketPath) ?? throw new ScenarioFailure("no sword socket");
        // The blade lies along the socket's +Y; its heading in the character's ground plane (Euler angles lock at the -90 pitch).
        var blade = sword.Transform.Basis.Y;
        _yawAt[tick] = Mathf.RadToDeg(Mathf.Atan2(blade.X, -blade.Z));
    }

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "five cuts, each swinging at least 60 degrees from the one before", ctx =>
    {
        var yaws = _yawAt.ToList();
        ctx.Log($"blade heading at each cut's first live tick: {string.Join(", ", yaws.Select(y => $"{y.Key}: {y.Value:0}"))}");
        return yaws.Count == 5 && yaws.Zip(yaws.Skip(1), (a, b) => Mathf.Abs(Mathf.Wrap(b.Value - a.Value, -180f, 180f))).All(d => d >= 60f);
    });
}

/// <summary>
/// Data check for the per-cut swing: every skill whose swing cuts once per hit starts its earliest hit on its first active tick
/// (<c>StartupTicks</c>) at every rank and pick, since the swing reaches its first strike pose there.
/// </summary>
public sealed class PerCutSwingsStartOnStartupScenario : Scenario
{
    public override string Name => "per_cut_swings_start_on_startup";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s.Check(1, "each per-cut skill's every use starts its first hit on StartupTicks", ctx =>
    {
        var tree = SkillBench.Progress(ctx).Tree;
        var ids = Characters.AttackSwing.PerCutSkillIds.ToList();
        var bad = new List<string>();
        var uses = 0;
        foreach (var id in ids)
        {
            var data = tree.SkillOf(id) ?? throw new ScenarioFailure($"'{id}' is not in the tree");
            foreach (var use in data.AllVariants())
            {
                uses++;
                var first = use.Hits.Min(h => h.Hit.Window.Start);
                if (first != use.Frames.StartupTicks) bad.Add($"{use.Name}: first hit {first}, startup {use.Frames.StartupTicks}");
            }
        }
        ctx.Log($"per-cut skills {string.Join(", ", ids)}; {uses} uses; wrong: {(bad.Count == 0 ? "none" : string.Join("; ", bad))}");
        return ids.Count > 0 && uses > 0 && bad.Count == 0;
    });
}

/// <summary>A branch B skill on the dummy, with the sword socket's pose (in the character's space) kept at each hit's first live tick.</summary>
public abstract class SwordAtEachCutScenario : SwordOnlyBranchSkillScenario
{
    protected readonly SortedDictionary<int, Transform3D> SwordAt = [];

    protected override void EachFrame(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        if (player.Motor.Chain.Skill is not { } use || use.Id != SkillId) return;
        var tick = player.Motor.Chain.Tick;
        if (SwordAt.ContainsKey(tick) || !use.Hits.Any(h => h.Hit.Window.Start == tick)) return;
        var sword = player.GetNodeOrNull<Node3D>(player.WeaponSocketPath) ?? throw new ScenarioFailure("no sword socket");
        SwordAt[tick] = sword.Transform;
    }

    protected string Describe() => string.Join(", ", SwordAt.Select(p => $"{p.Key}: at {p.Value.Origin.ToString("0.00")}, blade {p.Value.Basis.Y.ToString("0.00")}"));
}

/// <summary>Dash cut from 2 m: every one of its three cuts is a thrust, the sword socket in front of the body (z &lt; -0.5) on each hit's first live tick.</summary>
public sealed class DashCutSwingsPerCutScenario : SwordAtEachCutScenario
{
    public override string Name => "dash_cut_swings_per_cut";
    protected override string SkillId => BranchBSkills.DashCutId;
    protected override Vector3 Start => new(0, 0, -1f);

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "three cuts, the sword in front of the body on each", ctx =>
    {
        ctx.Log($"sword at each cut's first live tick: {Describe()}");
        return SwordAt.Count == 3 && SwordAt.Values.All(t => t.Origin.Z < -0.5f);
    });
}

/// <summary>Twin cross from 2 m: its second (heavy) cut lands with the blade pointing forward and down, the other diagonal, not raised.</summary>
public sealed class TwinCrossSwingsPerCutScenario : SwordAtEachCutScenario
{
    public override string Name => "twin_cross_swings_per_cut";
    protected override string SkillId => BranchBSkills.TwinCrossId;
    protected override Vector3 Start => new(0, 0, -1f);

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "two cuts; on the second the blade points forward and down", ctx =>
    {
        ctx.Log($"sword at each cut's first live tick: {Describe()}");
        if (SwordAt.Count != 2) return false;
        // The blade lies along the socket's +Y; forward is -Z.
        var blade = SwordAt.Values.Last().Basis.Y;
        return blade.Z < -0.3f && blade.Y < -0.3f;
    });
}

/// <summary>Twin cross from 2 m: both cuts land, and the second knocks the dummy back at least 1 m.</summary>
public sealed class TwinCrossHitsDummyScenario : SwordOnlyBranchSkillScenario
{
    private float _dummyStartZ = float.NaN;

    public override string Name => "twin_cross_hits_dummy";
    protected override string SkillId => BranchBSkills.TwinCrossId;
    protected override Vector3 Start => new(0, 0, -1f);

    protected override void EachFrame(ScenarioContext ctx)
    {
        if (ctx.Frame == Press) _dummyStartZ = LaunchWatch.Dummy(ctx).GlobalPosition.Z;
    }

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "the second cut knocked the dummy back at least 1 m", ctx =>
    {
        var z = LaunchWatch.Dummy(ctx).GlobalPosition.Z;
        ctx.Log($"dummy z {_dummyStartZ:0.00} -> {z:0.00}");
        return _dummyStartZ - z >= 1f;
    });
}

/// <summary>
/// Rapid cuts on key 1, then dash cut's key 2 seen by gameplay on rapid cuts' tick 16, before its cancel window (18): the press
/// waits, and dash cut cuts rapid cuts short on tick 18 exactly, before its end. The dummy stands aside.
/// </summary>
public sealed class RapidCutsCancelsIntoDashCutScenario : Scenario
{
    private const int Last = 100;
    // A key sent while a step sees tick T reaches gameplay on tick T + 2.
    private const int SendAtTick = 14;

    private int _sentAtTick = -1;
    private int _sentFrame = -1;
    private int _lastRapidTick = -1;
    private int _dashFrame = -1;

    public override string Name => "rapid_cuts_cancels_into_dash_cut";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DummySetup.MoveAside(ctx);
                SparringSetup.Quiet(ctx);
                DodgeSetup.Place(ctx, new Vector3(2f, 0, 2f));
                KeySkills.Learn(ctx, BranchBSkills.RapidCutsId, 1);
                KeySkills.Learn(ctx, BranchBSkills.DashCutId, 2);
            }, "dummy aside; rapid cuts on key 1, dash cut on key 2")
            .Tap(10, InputActions.Skill(1));
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "watch the chain");
        s.Check(Last, "dash cut's key reached gameplay on rapid cuts tick 16, and dash cut started on tick 18, before rapid cuts' end", ctx =>
        {
            var rapid = KeySkills.Use(ctx, BranchBSkills.RapidCutsId);
            var window = rapid.Frames.CancelWindow;
            ctx.Log($"key sent at rapid cuts tick {_sentAtTick} (frame {_sentFrame}), last rapid cuts tick {_lastRapidTick}, dash cut from frame {_dashFrame}; "
                + $"cancel window {window.Start}-{window.End}, rapid cuts {rapid.TotalTicks} ticks");
            // The step on a frame sees the tick before the one the motor runs next: dash cut started on the tick after the last one seen.
            return _sentAtTick == SendAtTick && window.Start == 18 && _dashFrame > 0 && _lastRapidTick + 1 == 18 && 18 < rapid.TotalTicks;
        });
        s.End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var chain = LaunchWatch.Player(ctx).Motor.Chain;
        if (_sentFrame >= 0 && ctx.Frame == _sentFrame + 1) ctx.SendNextFrame(InputActions.Skill(2), false);
        if (chain.Skill?.Id == BranchBSkills.RapidCutsId)
        {
            _lastRapidTick = chain.Tick;
            if (_sentFrame < 0 && chain.Tick == SendAtTick)
            {
                _sentFrame = ctx.Frame;
                _sentAtTick = chain.Tick;
                ctx.SendNextFrame(InputActions.Skill(2), true);
            }
        }
        if (_dashFrame < 0 && chain.Skill?.Id == BranchBSkills.DashCutId) _dashFrame = ctx.Frame;
    }
}

/// <summary>
/// The branch's chain on the dummy: rapid cuts, twin cross pressed during it, dash cut pressed during twin cross. Each next skill
/// cuts the one before short (its cancels), and at least <see cref="MinDashHits"/> of dash cut's cuts land after twin cross's
/// knockback.
/// </summary>
public abstract class BranchBChainScenarioBase : Scenario
{
    private const int Last = 160;

    /// <summary>Where the player starts (the dummy stands at z = -3).</summary>
    protected abstract Vector3 Start { get; }

    /// <summary>The skill tick, as observed, on which the next key is sent (gameplay sees it 2 ticks later).</summary>
    protected virtual int SendAtTick(string skillId) => 12;

    protected abstract int MinDashHits { get; }

    /// <summary>True when dash cut's key is sent late: twin cross must then run until the tick before the key reaches gameplay.</summary>
    protected virtual bool LateDash => false;

    private static readonly string[] EarlierCuts =
        [.. Enumerable.Range(1, 3).Select(i => $"{BranchBSkills.RapidCutsId}.h{i}"), .. Enumerable.Range(1, 2).Select(i => $"{BranchBSkills.TwinCrossId}.h{i}")];

    private readonly LaunchWatch _watch = new();
    private readonly List<string> _order = [];
    private readonly Dictionary<string, int> _lastTick = [];
    private readonly HashSet<string> _sentFrom = [];
    private int _releaseFrame = -1;
    private int _releaseSlot;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _watch.Setup(ctx, Start);
                KeySkills.Learn(ctx, BranchBSkills.RapidCutsId, 1);
                KeySkills.Learn(ctx, BranchBSkills.TwinCrossId, 2);
                KeySkills.Learn(ctx, BranchBSkills.DashCutId, 3);
            }, "player in front of the dummy; rapid cuts, twin cross, dash cut on keys 1 to 3")
            .Tap(10, InputActions.Skill(1));
        LaunchWatch.EveryFrame(s, _watch, 1, Last, Watch);
        s.Check(Last, $"the three skills ran in order, each cut short by the next, every rapid cuts and twin cross cut landed, {(LateDash ? "twin cross ran until the late key, " : "")}and at least {MinDashHits} of dash cut's cuts landed", ctx =>
        {
            var rapid = KeySkills.Use(ctx, BranchBSkills.RapidCutsId);
            var twin = KeySkills.Use(ctx, BranchBSkills.TwinCrossId);
            var dash = KeySkills.Use(ctx, BranchBSkills.DashCutId);
            var dashHits = _watch.Hits.Count(h => h.Hit.Outcome == HitOutcome.Hit && h.Hit.AttackId.StartsWith(BranchBSkills.DashCutId + ".", System.StringComparison.Ordinal));
            ctx.Log($"order {string.Join(" > ", _order)}; last ticks {string.Join(", ", _lastTick.Select(t => $"{t.Key} {t.Value}"))}; "
                + $"rapid cuts {rapid.TotalTicks} ticks, twin cross {twin.TotalTicks}; dash cut hits {dashHits} of {dash.Hits.Count}; "
                + $"hits: {string.Join(", ", _watch.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome}"))}");
            var missed = EarlierCuts.Where(id => !_watch.Hits.Any(h => h.Hit.Outcome == HitOutcome.Hit && h.Hit.AttackId == id)).ToList();
            if (missed.Count > 0) ctx.Log($"cuts that didn't land: {string.Join(", ", missed)}");
            var twinLast = _lastTick.GetValueOrDefault(BranchBSkills.TwinCrossId, -1);
            return _order.SequenceEqual([BranchBSkills.RapidCutsId, BranchBSkills.TwinCrossId, BranchBSkills.DashCutId])
                && _lastTick[BranchBSkills.RapidCutsId] + 1 < rapid.TotalTicks && twinLast + 1 < twin.TotalTicks
                && (!LateDash || twinLast == SendAtTick(BranchBSkills.TwinCrossId) + 1)
                && missed.Count == 0 && dashHits >= MinDashHits;
        });
        s.End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        if (ctx.Frame == _releaseFrame) ctx.SendNextFrame(InputActions.Skill(_releaseSlot), false);
        var chain = LaunchWatch.Player(ctx).Motor.Chain;
        if (chain.Skill?.Id is not { } id) return;
        if (_order.Count == 0 || _order[^1] != id) _order.Add(id);
        _lastTick[id] = chain.Tick;
        var next = id == BranchBSkills.RapidCutsId ? 2 : id == BranchBSkills.TwinCrossId ? 3 : 0;
        if (next > 0 && chain.Tick == SendAtTick(id) && _sentFrom.Add(id))
        {
            ctx.SendNextFrame(InputActions.Skill(next), true);
            _releaseFrame = ctx.Frame + 1;
            _releaseSlot = next;
        }
    }
}

/// <summary>The chain from 1 m, each next key sent on the observed tick 12: all 3 of dash cut's cuts land.</summary>
public sealed class BranchBChainScenario : BranchBChainScenarioBase
{
    public override string Name => "branch_b_chain_hits_dummy";
    protected override Vector3 Start => LaunchWatch.Start;
    protected override int MinDashHits => 3;
}

/// <summary>
/// The chain from 2 m (the dummy's centre 2 m away, well inside rapid cuts' box, which reaches 2.2 m plus the dummy's radius): at
/// least 2 of dash cut's 3 cuts land.
/// </summary>
public sealed class BranchBChainFrom2mScenario : BranchBChainScenarioBase
{
    public override string Name => "branch_b_chain_from_2m";
    protected override Vector3 Start => new(0, 0, -1f);
    protected override int MinDashHits => 2;
}

/// <summary>
/// The chain from 1 m with dash cut's key reaching gameplay late in twin cross's cancel window (its tick 24 of 15 to 29), after
/// the knockback has carried the dummy away: at least 2 of dash cut's 3 cuts land.
/// </summary>
public sealed class BranchBChainLateDashScenario : BranchBChainScenarioBase
{
    public override string Name => "branch_b_chain_late_dash";
    protected override Vector3 Start => LaunchWatch.Start;
    protected override int SendAtTick(string skillId) => skillId == BranchBSkills.TwinCrossId ? 22 : 12;
    protected override bool LateDash => true;
    protected override int MinDashHits => 2;
}

/// <summary>The chain from 2 m with dash cut's key reaching gameplay on twin cross's tick 24: at least 2 of dash cut's 3 cuts land.</summary>
public sealed class BranchBChainFrom2mLateDashScenario : BranchBChainScenarioBase
{
    public override string Name => "branch_b_chain_from_2m_late_dash";
    protected override Vector3 Start => new(0, 0, -1f);
    protected override int SendAtTick(string skillId) => skillId == BranchBSkills.TwinCrossId ? 22 : 12;
    protected override bool LateDash => true;
    protected override int MinDashHits => 2;
}

/// <summary>
/// Dash cut in open space, 4 m to the side of the dummy's lane: the dash carries the player its data distance (3 m at rank 1,
/// 4 m with the rank 3 "far" pick) within 0.2 m, and hits nothing.
/// </summary>
public abstract class DashCutOpenSpaceScenario : Scenario
{
    private const int Slot = 3;
    private const int Press = 10;
    private const int Last = 90;
    private static readonly Vector3 At = new(-4f, 0f, 4f);

    private readonly LaunchWatch _watch = new();
    private float _startZ = float.NaN;
    private bool _started;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    protected abstract float Distance { get; }

    /// <summary>Raises the rank or picks modifiers after the skill is learned.</summary>
    protected virtual void Prepare(ScenarioContext ctx) { }

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _watch.Setup(ctx, At);
                KeySkills.Learn(ctx, BranchBSkills.DashCutId, Slot);
                Prepare(ctx);
            }, $"player at {At} facing -z, the dummy's lane 4 m away; dash cut on key {Slot}")
            .Tap(Press, InputActions.Skill(Slot));
        LaunchWatch.EveryFrame(s, _watch, 1, Last, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            if (ctx.Frame == Press) _startZ = player.GlobalPosition.Z;
            _started |= player.Motor.Chain.Skill?.Id == BranchBSkills.DashCutId;
        });
        s.Check(Last, $"the dash carried the player {Distance} m (± 0.2) and hit nothing", ctx =>
        {
            var use = KeySkills.Use(ctx, BranchBSkills.DashCutId);
            var p = LaunchWatch.Player(ctx).GlobalPosition;
            ctx.Log($"use {use.Name} (lunge {use.Frames.LungeDistance} m), started {_started}, z {_startZ:0.00} -> {p.Z:0.00}, "
                + $"moved {_startZ - p.Z:0.00} m, x {p.X:0.00}, hits {_watch.Hits.Count}");
            return _started && Mathf.IsEqualApprox(use.Frames.LungeDistance, Distance) && Mathf.Abs(_startZ - p.Z - Distance) <= 0.2f
                && Mathf.Abs(p.X - At.X) <= 0.05f && _watch.Hits.Count == 0;
        });
        s.End(Last);
    }
}

public sealed class DashCutCoversItsDistanceScenario : DashCutOpenSpaceScenario
{
    public override string Name => "dash_cut_covers_its_distance";
    protected override float Distance => 3f;
}

public sealed class DashCutFarCoversItsDistanceScenario : DashCutOpenSpaceScenario
{
    public override string Name => "dash_cut_far_covers_its_distance";
    protected override float Distance => 4f;
    protected override void Prepare(ScenarioContext ctx) => KeySkills.RankTo(ctx, BranchBSkills.DashCutId, 3, "far");
}

/// <summary>Twin cross at rank 3 with the pull pick, from 2 m: both cuts land, and the dummy ends nearer the player instead of knocked back.</summary>
public sealed class TwinCrossPullDrawsDummyInScenario : SwordOnlyBranchSkillScenario
{
    private float _gapAtPress = float.NaN;

    public override string Name => "twin_cross_pull_draws_dummy_in";
    protected override string SkillId => BranchBSkills.TwinCrossId;
    protected override Vector3 Start => new(0, 0, -1f);

    protected override void Prepare(ScenarioContext ctx) => KeySkills.RankTo(ctx, SkillId, 3, "pull");

    private static float Gap(ScenarioContext ctx) => LaunchWatch.Player(ctx).GlobalPosition.DistanceTo(LaunchWatch.Dummy(ctx).GlobalPosition);

    protected override void EachFrame(ScenarioContext ctx)
    {
        if (ctx.Frame == Press) _gapAtPress = Gap(ctx);
    }

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "the pull pick drew the dummy at least 0.5 m nearer", ctx =>
    {
        var gap = Gap(ctx);
        ctx.Log($"use {KeySkills.Use(ctx, SkillId).Name}; gap {_gapAtPress:0.00} -> {gap:0.00} m");
        return _gapAtPress - gap >= 0.5f;
    });
}

/// <summary>Dash cut from 2 m: the dash carries the player toward the dummy, and its three cuts land on the way.</summary>
public sealed class DashCutHitsDummyScenario : SwordOnlyBranchSkillScenario
{
    private float _startZ = float.NaN;
    private float _minZ = float.MaxValue;

    public override string Name => "dash_cut_hits_dummy";
    protected override string SkillId => BranchBSkills.DashCutId;
    protected override Vector3 Start => new(0, 0, -1f);

    protected override void EachFrame(ScenarioContext ctx)
    {
        var z = LaunchWatch.Player(ctx).GlobalPosition.Z;
        if (ctx.Frame == Press) _startZ = z;
        _minZ = Mathf.Min(_minZ, z);
    }

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "the dash carried the player at least 1.5 m toward the dummy", ctx =>
    {
        ctx.Log($"start z {_startZ:0.00}, closest z {_minZ:0.00}, moved {_startZ - _minZ:0.00} m");
        return _startZ - _minZ >= 1.5f;
    });
}
