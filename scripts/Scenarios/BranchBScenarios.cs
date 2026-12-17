using System.Linq;
using Ashgate.Combat.Damage;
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
