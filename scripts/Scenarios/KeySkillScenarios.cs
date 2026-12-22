using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The Warrior's shipped skills without a sequence, learned and bound to skillbar keys the way the skill window will.</summary>
internal static class KeySkills
{
    public const string LungeId = "warrior.lunge";
    public const string WhirlId = "warrior.whirl";
    public const string HookId = "warrior.hook";
    public const string RisingSlashId = "warrior.rising_slash";

    /// <summary>
    /// Learns <paramref name="id"/> at rank 1 in the player's own record (its prerequisite first, level out of the way,
    /// points spent as usual; a branch skill's branch chosen first) and binds it to <paramref name="slot"/>.
    /// </summary>
    public static void Learn(ScenarioContext ctx, string id, int slot)
    {
        LearnUnbound(ctx, id);
        if (SkillBench.Progress(ctx).Bar.Assign(slot, id) != SkillbarResult.Done) throw new ScenarioFailure($"binding '{id}' to slot {slot}");
    }

    /// <summary>Learns <paramref name="id"/> at rank 1 as <see cref="Learn"/> does, without binding it to a key.</summary>
    public static void LearnUnbound(ScenarioContext ctx, string id)
    {
        var record = SkillBench.Progress(ctx);
        var entry = record.Tree.Data.Entries.SingleOrDefault(e => e.SkillId == id) ?? throw new ScenarioFailure($"no tree entry for '{id}'");
        var section = record.Tree.SkillOf(id)?.Section ?? SkillSection.Base;
        if (section != SkillSection.Base && record.Tree.Branch != section && record.Tree.ChooseBranch(section, int.MaxValue) is var chose and not SkillTreeResult.Done)
            throw new ScenarioFailure($"choosing {section} for '{id}': {chose}");
        if (entry.Prerequisite is { } pre) LearnTo(record.Tree, pre.SkillId, pre.Rank);
        LearnTo(record.Tree, id, 1);
    }

    private static void LearnTo(SkillTree tree, string id, int rank)
    {
        while ((tree.Find(id)?.Rank ?? 0) < rank)
        {
            var points = tree.PointsSpent + tree.Data.PointsPerRank;
            var result = tree.IsLearned(id) ? tree.RankUp(id, int.MaxValue, points) : tree.Unlock(id, int.MaxValue, points);
            if (result != SkillTreeResult.Done) throw new ScenarioFailure($"learning '{id}' to rank {rank}: {result}");
        }
    }

    /// <summary>
    /// Raises the learned <paramref name="id"/> to <paramref name="rank"/>, taking <paramref name="picks"/> in order at each
    /// milestone that needs one (points and level out of the way).
    /// </summary>
    public static void RankTo(ScenarioContext ctx, string id, int rank, params string[] picks)
    {
        var tree = SkillBench.Progress(ctx).Tree;
        var left = new Queue<string>(picks);
        while (true)
        {
            if (tree.NeedsPick(id) && left.Count > 0)
            {
                var pick = left.Dequeue();
                if (tree.Pick(id, pick) is var picked and not SkillTreeResult.Done) throw new ScenarioFailure($"picking '{pick}' for '{id}': {picked}");
                continue;
            }
            if ((tree.Find(id)?.Rank ?? 0) >= rank) break;
            var up = tree.RankUp(id, int.MaxValue, tree.PointsSpent + tree.Data.PointsPerRank);
            if (up != SkillTreeResult.Done) throw new ScenarioFailure($"raising '{id}' to rank {rank}: {up}");
        }
        if (left.Count > 0) throw new ScenarioFailure($"'{id}' at rank {rank} had no milestone left for {string.Join(", ", left)}");
    }

    /// <summary>The use the player's tree resolves for <paramref name="id"/> now (its rank and picks).</summary>
    public static ResolvedSkill Use(ScenarioContext ctx, string id) =>
        SkillBench.Progress(ctx).Tree.TryResolve(id, out var use) ? use : throw new ScenarioFailure($"'{id}' doesn't resolve");
}

/// <summary>
/// A sequence-less skill learned at rank 1 on key 3 and fired once in front of the training dummy: it starts on the key's
/// tick, pays its MP and starts its cooldown, and each of its hits lands on the dummy once with its data damage. Subclasses
/// add the check that its effect shows.
/// </summary>
public abstract class KeySkillOnDummyScenario : Scenario
{
    protected const int Slot = 3;
    protected const int Press = 10;
    protected const int Last = 150;

    private protected readonly LaunchWatch Watch = new();
    private int _startFrame = -1;
    private int _mpAtStart = -1;
    private int _cooldownAtStart = -1;
    private bool _shot;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    protected abstract string SkillId { get; }

    /// <summary>Where the player starts, facing the dummy (which stands at z = -3).</summary>
    protected abstract Vector3 Start { get; }

    /// <summary>Called on every frame after the watch has observed it.</summary>
    protected virtual void Each(ScenarioContext ctx) { }

    /// <summary>Called on frame 0 after the skill is learned at rank 1 and bound, to raise its rank or pick modifiers.</summary>
    protected virtual void Prepare(ScenarioContext ctx) { }

    /// <summary>The checks that the skill's own effect showed, on the last frame.</summary>
    protected abstract void CheckEffect(ScenarioScript s);

    /// <summary>The player's hits on the dummy.</summary>
    private protected List<HitEvent> Hits => Watch.Hits.Select(h => h.Hit).ToList();

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                Watch.Setup(ctx, Start);
                KeySkills.Learn(ctx, SkillId, Slot);
                Prepare(ctx);
            }, $"player in front of the dummy, {SkillId} learned on key {Slot}")
            .Tap(Press, InputActions.Skill(Slot));
        LaunchWatch.EveryFrame(s, Watch, 1, Last, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            if (_startFrame < 0 && player.Motor.Chain.Skill?.Id == SkillId)
            {
                _startFrame = ctx.Frame;
                _mpAtStart = SkillBench.Mp(ctx);
                _cooldownAtStart = SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(SkillId);
            }
            if (!_shot && Watch.Hits.Count > 0)
            {
                // Taken on the next frame, inside the first hit's hit-stop.
                _shot = true;
                ctx.Screenshot($"{SkillId.Split('.')[1]}_hit");
            }
            Each(ctx);
        });
        s.Check(Last, "it started on the key's tick, paid its MP and started its cooldown", ctx =>
            {
                var use = KeySkills.Use(ctx, SkillId);
                var max = SkillBench.Progress(ctx).User.Mp.Max;
                ctx.Log($"start frame {_startFrame}, MP {_mpAtStart} of {max} (cost {use.MpCost}), cooldown {_cooldownAtStart} (data {use.CooldownTicks})");
                return _startFrame == Press + 1 && _mpAtStart == max - use.MpCost && _cooldownAtStart == use.CooldownTicks;
            })
            .Check(Last, "each of its hits landed on the dummy once, with its data damage, and nothing else hit it", ctx =>
            {
                var use = KeySkills.Use(ctx, SkillId);
                ctx.Log($"hits: {string.Join(", ", Hits.Select(h => $"{h.AttackId} {h.Outcome} {h.Damage}"))}; data: "
                    + string.Join(", ", use.Hits.Select(h => $"{h.AttackId} {h.Hit.Damage}")));
                return Hits.Count == use.Hits.Count
                    && use.Hits.All(h => Hits.Count(x => x.AttackId == h.AttackId && x.Outcome == HitOutcome.Hit && x.Damage == h.Hit.Damage) == 1);
            });
        CheckEffect(s);
        s.End(Last);
    }
}

/// <summary>The lunge from 4 m away: it closes the gap (at least 2 m forward) and its hit lands for 5.</summary>
public sealed class LungeHitsDummyScenario : KeySkillOnDummyScenario
{
    private float _startZ = float.NaN;
    private float _minZ = float.MaxValue;

    public override string Name => "lunge_hits_dummy";
    protected override string SkillId => KeySkills.LungeId;
    protected override Vector3 Start => new(0, 0, 1f);

    protected override void Each(ScenarioContext ctx)
    {
        var z = LaunchWatch.Player(ctx).GlobalPosition.Z;
        if (ctx.Frame == Press) _startZ = z;
        _minZ = Mathf.Min(_minZ, z);
    }

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the lunge carried the player at least 2 m toward the dummy", ctx =>
    {
        ctx.Log($"start z {_startZ:0.00}, closest z {_minZ:0.00}, moved {_startZ - _minZ:0.00} m");
        return _startZ - _minZ >= 2f;
    });
}

/// <summary>
/// The lunge from 0.9 m in front of the dummy and 0.3 m to its side: the player stops at the dummy instead of sliding
/// around it, and the hit lands once.
/// </summary>
public sealed class LungePointBlankOffAxisScenario : KeySkillOnDummyScenario
{
    private float _minGap = float.MaxValue;

    public override string Name => "lunge_point_blank_off_axis";
    protected override string SkillId => KeySkills.LungeId;
    protected override Vector3 Start => new(0.3f, 0, -2.1f);

    protected override void Each(ScenarioContext ctx) =>
        _minGap = Mathf.Min(_minGap, LaunchWatch.Player(ctx).GlobalPosition.Z - LaunchWatch.Dummy(ctx).GlobalPosition.Z);

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the player never got past the dummy's z + 0.5", ctx =>
    {
        ctx.Log($"smallest player z - dummy z {_minGap:0.00}");
        return _minGap >= 0.5f;
    });
}

/// <summary>
/// The lunge from 1.2 m in front of the dummy and 0.9 m to its side, beside the body but inside the hit's sideways reach:
/// the hit lands once for 5 (the base checks) instead of the lunge carrying the player past before its hit goes live.
/// </summary>
public sealed class LungeCloseSideTargetScenario : KeySkillOnDummyScenario
{
    public override string Name => "lunge_close_side_target";
    protected override string SkillId => KeySkills.LungeId;
    protected override Vector3 Start => new(0.9f, 0, -1.8f);

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the lunge's one hit landed for 5", _ =>
        Hits.Count(h => h.AttackId == "warrior.lunge.h1" && h.Outcome == HitOutcome.Hit && h.Damage == 5) == 1);
}

/// <summary>The whirl next to the dummy: all three of its rank 1 hits land, each its own attack.</summary>
public sealed class WhirlHitsDummyScenario : KeySkillOnDummyScenario
{
    public override string Name => "whirl_hits_dummy";
    protected override string SkillId => KeySkills.WhirlId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the multi-hit landed its 3 hits, with 3 different attack ids", ctx =>
    {
        var landed = Hits.Where(h => h.Outcome == HitOutcome.Hit).ToList();
        ctx.Log($"landed {landed.Count}, ids {landed.Select(h => h.AttackId).Distinct().Count()}");
        return landed.Count == 3 && landed.Select(h => h.AttackId).Distinct().Count() == 3;
    });
}

/// <summary>
/// The whirl keeps one sweep across its hits (no cut per hit): on each hit's first live tick the blade's heading has turned further
/// the same way than on the hit before.
/// </summary>
public sealed class WhirlSweepsOnceScenario : KeySkillOnDummyScenario
{
    private readonly SortedDictionary<int, float> _headingAt = [];

    public override string Name => "whirl_sweeps_once";
    protected override string SkillId => KeySkills.WhirlId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void Each(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        if (player.Motor.Chain.Skill is not { } use || use.Id != SkillId) return;
        var tick = player.Motor.Chain.Tick;
        if (_headingAt.ContainsKey(tick) || !use.Hits.Any(h => h.Hit.Window.Start == tick)) return;
        var sword = player.GetNodeOrNull<Node3D>(player.WeaponSocketPath) ?? throw new ScenarioFailure("no sword socket");
        // The blade lies along the socket's +Y; its heading in the character's ground plane.
        var blade = sword.Transform.Basis.Y;
        _headingAt[tick] = Mathf.RadToDeg(Mathf.Atan2(blade.X, -blade.Z));
    }

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "three hits, the blade turning the same way at each", ctx =>
    {
        var headings = _headingAt.ToList();
        ctx.Log($"blade heading at each hit's first live tick: {string.Join(", ", headings.Select(h => $"{h.Key}: {h.Value:0}"))}");
        var turns = headings.Zip(headings.Skip(1), (a, b) => Mathf.Wrap(b.Value - a.Value, -180f, 180f)).ToList();
        return headings.Count == 3 && (turns.All(t => t > 0f) || turns.All(t => t < 0f));
    });
}

/// <summary>The hook from 3 m away: its hit pulls the dummy in to about its 1 m stop distance in front of the player.</summary>
public sealed class HookPullsDummyScenario : KeySkillOnDummyScenario
{
    private float _before = float.NaN;
    private float _after = float.NaN;

    public override string Name => "hook_pulls_dummy";
    protected override string SkillId => KeySkills.HookId;
    protected override Vector3 Start => new(0, 0, 0f);

    protected override void Each(ScenarioContext ctx)
    {
        var gap = Gap(ctx);
        if (ctx.Frame == Press) _before = gap;
        if (ctx.Frame == Last - 1) _after = gap;
    }

    private static float Gap(ScenarioContext ctx)
    {
        var d = LaunchWatch.Dummy(ctx).GlobalPosition - LaunchWatch.Player(ctx).GlobalPosition;
        return new Vector2(d.X, d.Z).Length();
    }

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the dummy was pulled from 3 m to about 1 m in front of the player", ctx =>
    {
        var dummy = LaunchWatch.Dummy(ctx);
        ctx.Log($"gap before {_before:0.00} m, after {_after:0.00} m; dummy at {dummy.GlobalPosition}");
        return Mathf.Abs(_before - 3f) < 0.05f && _after is > 0.9f and < 1.3f && dummy.GlobalPosition.Z < LaunchWatch.Player(ctx).GlobalPosition.Z;
    });
}

/// <summary>The rising slash 1 m from the dummy: its launcher hit launches the dummy.</summary>
public sealed class RisingSlashLaunchesDummyScenario : KeySkillOnDummyScenario
{
    public override string Name => "rising_slash_launches_dummy";
    protected override string SkillId => KeySkills.RisingSlashId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the dummy was launched by the hit and rose more than 1 m", ctx =>
    {
        ctx.Log($"launch tick {Watch.LaunchOwnTick}, rose {Watch.MaxRise:0.00} m, states {string.Join(" ", Watch.Changes.Select(c => c.State))}");
        return Watch.LaunchOwnTick is not null && Watch.MaxRise > 1f && Watch.Changes.Any(c => c.State == TargetState.Airborne);
    });
}

/// <summary>
/// Skill into skill: the lunge on key 1, then the whirl's key 2 pressed while the lunge is still before its cancel window.
/// The press waits, and the whirl cuts the lunge short on the first tick of the lunge's cancel window (the lunge lists the
/// whirl in its cancels), long before the lunge's end. Both pay their MP. The dummy stands aside.
/// </summary>
public sealed class LungeCancelsIntoWhirlScenario : Scenario
{
    private const int Last = 120;
    private const int SendAtLungeTick = 12;

    private int _sentFrame = -1;
    private int _lastLungeTick = -1;
    private int _whirlFrame = -1;
    private int _sentAtTick = -1;
    private int _mpBeforeWhirl = -1;
    private int _mpAtWhirl = -1;

    public override string Name => "lunge_cancels_into_whirl";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DummySetup.MoveAside(ctx);
                SparringSetup.Quiet(ctx);
                DodgeSetup.Place(ctx, new Vector3(2f, 0, 2f));
                KeySkills.Learn(ctx, KeySkills.LungeId, 1);
                KeySkills.Learn(ctx, KeySkills.WhirlId, 2);
            }, "dummy aside; lunge on key 1, whirl on key 2")
            .Tap(10, InputActions.Skill(1));
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "watch the chain");
        s.Check(Last, "the whirl's key went in before the lunge's cancel window, and the whirl cut the lunge short on that window's first tick", ctx =>
            {
                var lunge = KeySkills.Use(ctx, KeySkills.LungeId);
                var window = lunge.Frames.CancelWindow;
                ctx.Log($"key sent at lunge tick {_sentAtTick} (frame {_sentFrame}), last lunge tick {_lastLungeTick}, whirl from frame {_whirlFrame}; "
                    + $"cancel window {window.Start}-{window.End}, lunge {lunge.TotalTicks} ticks, cancels into {string.Join(",", lunge.Data.CancelInto)}");
                // The step on a frame sees the tick before the one the motor runs next: the whirl started on the tick after the last lunge tick seen.
                return _sentAtTick == SendAtLungeTick && _sentAtTick + 2 < window.Start && _whirlFrame > 0
                    && _lastLungeTick + 1 == window.Start && _lastLungeTick + 1 < lunge.TotalTicks;
            })
            .Check(Last, "the whirl paid its MP when it cut in", ctx =>
            {
                var cost = KeySkills.Use(ctx, KeySkills.WhirlId).MpCost;
                ctx.Log($"MP {_mpBeforeWhirl} before the whirl, {_mpAtWhirl} on its first frame (cost {cost})");
                // Regen may add its next whole point on the same tick.
                return _mpBeforeWhirl - _mpAtWhirl is var paid && (paid == cost || paid == cost - 1);
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var chain = LaunchWatch.Player(ctx).Motor.Chain;
        if (_sentFrame >= 0 && ctx.Frame == _sentFrame + 1) ctx.SendNextFrame(InputActions.Skill(2), false);
        if (chain.Skill?.Id == KeySkills.LungeId)
        {
            _lastLungeTick = chain.Tick;
            _mpBeforeWhirl = SkillBench.Mp(ctx);
            if (_sentFrame < 0 && chain.Tick == SendAtLungeTick)
            {
                _sentFrame = ctx.Frame;
                _sentAtTick = chain.Tick;
                ctx.SendNextFrame(InputActions.Skill(2), true);
            }
        }
        if (_whirlFrame < 0 && chain.Skill?.Id == KeySkills.WhirlId)
        {
            _whirlFrame = ctx.Frame;
            _mpAtWhirl = SkillBench.Mp(ctx);
        }
    }
}

/// <summary>
/// The game's own loading of the sequence-less skill files carries the fields they are the first to use: skill-to-skill
/// cancels, milestone modifiers (pull-in, lunge, launch height, hitbox scale, damage, cooldown and MP changes), a pull-in hit
/// and extra hits per rank.
/// </summary>
public sealed class KeySkillFieldsLoadScenario : Scenario
{
    public override string Name => "key_skill_fields_load";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static SkillModifier Pick(SkillData skill, string id) =>
        skill.FindModifier(id)?.Modifier ?? throw new ScenarioFailure($"{skill.Id} has no modifier '{id}'");

    public override void Build(ScenarioScript s) => s
        .Check(1, "the lunge's cancels, numbers per rank and modifiers arrived", ctx =>
        {
            var l = BaseSkills.Data(KeySkills.LungeId);
            var pull = Pick(l, "pull");
            ctx.Log($"cancel into {string.Join(",", l.CancelInto)}, lunge {l.Frames.LungeDistance}, pull {pull.PullIn}, far {Pick(l, "far").LungeDistance}, "
                + $"heavy {Pick(l, "heavy").DamagePercent}, quick {Pick(l, "quick").CooldownTicks}");
            var r5 = l.Resolve(5);
            return l.CancelInto.SequenceEqual([KeySkills.WhirlId, KeySkills.RisingSlashId]) && Mathf.IsEqualApprox(l.Frames.LungeDistance, 3f)
                && pull.PullIn == new PullInChange(1f, 1.5f) && Mathf.IsEqualApprox(Pick(l, "far").LungeDistance, 1f)
                && Pick(l, "heavy").DamagePercent == 25 && Pick(l, "quick").CooldownTicks == -300
                && (r5.MpCost, r5.CooldownTicks, r5.Hits[0].Hit.Damage) == (20, 1560, 20);
        })
        .Check(1, "the lunge and the hook carry their own damage-share floors; the whirl and the rising slash use the feel tuning's", ctx =>
        {
            var floors = new[] { KeySkills.LungeId, KeySkills.HookId, KeySkills.WhirlId, KeySkills.RisingSlashId }
                .Select(id => (Id: id, Floor: BaseSkills.Data(id).MinDamageShare)).ToList();
            ctx.Log(string.Join(", ", floors.Select(f => $"{f.Id} {f.Floor}")));
            return Mathf.IsEqualApprox(floors[0].Floor, 0.3) && Mathf.IsEqualApprox(floors[1].Floor, 0.4) && floors.Skip(2).All(f => f.Floor < 0);
        })
        .Check(1, "the whirl's extra hits per rank and its MP and hitbox picks arrived", ctx =>
        {
            var w = BaseSkills.Data(KeySkills.WhirlId);
            var counts = Enumerable.Range(1, 5).Select(r => w.Resolve(r).Hits.Count).ToList();
            ctx.Log($"hits per rank {string.Join(",", counts)}, cheap {Pick(w, "cheap").MpCost}, wide {Pick(w, "wide").HitboxScale}");
            return counts.SequenceEqual([3, 3, 4, 4, 5]) && Pick(w, "cheap").MpCost == -5 && Mathf.IsEqualApprox(Pick(w, "wide").HitboxScale, 1.3f)
                && w.Resolve(2).Hits.All(h => h.Hit.Damage == 6);
        })
        .Check(1, "the hook's pull-in hit arrived", ctx =>
        {
            var h = BaseSkills.Data(KeySkills.HookId).Hits[0];
            ctx.Log($"mode {h.Mode}, stop {h.PullStopDistance}, distance {h.KnockbackDistance}");
            return h.Mode == KnockbackMode.PullIn && Mathf.IsEqualApprox(h.PullStopDistance, 1f) && Mathf.IsEqualApprox(h.KnockbackDistance, 2.5f);
        })
        .Check(1, "the rising slash's launcher hit and its launch-higher pick arrived", ctx =>
        {
            var r = BaseSkills.Data(KeySkills.RisingSlashId);
            var higher = r.Resolve(3, "higher").Hits[0].Hit;
            ctx.Log($"kind {r.Hits[0].Kind}, factor with 'higher' {higher.LaunchHeightFactor}");
            return r.Hits[0].Kind == AttackKind.Launcher && Mathf.IsEqualApprox(higher.LaunchHeightFactor, 1.3f);
        })
        .End(2);
}
