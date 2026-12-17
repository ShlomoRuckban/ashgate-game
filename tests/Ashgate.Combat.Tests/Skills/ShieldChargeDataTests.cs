using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>
/// The shipped shield charge (<c>config/skills/warrior_shield_charge.tres</c>) and its tree entry: the Warrior's movement
/// skill, learned from level 5, a fast ground charge with super armor over its whole distance that pushes enemies aside.
/// </summary>
public class ShieldChargeDataTests(ITestOutputHelper output)
{
    private const string ChargeId = "warrior.shield_charge";

    private static SkillData Charge() => ShippedSkills.Load(out _).Single(s => s.Id == ChargeId);

    [Fact]
    public void The_shield_charge_takes_no_point_below_level_5_and_does_at_level_5()
    {
        var skills = ShippedSkills.Load(out _);
        var tree = new SkillTree(ShippedSkills.Tree(), skills);
        Assert.Empty(tree.Problems);
        Assert.False(tree.IsLearned(ChargeId));
        Assert.Equal(5, tree.Data.Entries.Single(e => e.SkillId == ChargeId).RequiredLevel);

        Assert.Equal(SkillTreeResult.LevelTooLow, tree.Unlock(ChargeId, 4, 99));
        Assert.False(tree.IsLearned(ChargeId));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(ChargeId, 5, 99));
        Assert.Equal(1, tree.Find(ChargeId)?.Rank);
    }

    [Fact]
    public void The_shield_charge_is_the_warriors_one_movement_skill_on_the_ground_with_a_cost_and_cooldown_at_every_rank()
    {
        var skills = ShippedSkills.Load(out var problems);
        Assert.Empty(problems);
        var charge = Assert.Single(skills, s => s.Role == SkillRole.Movement);
        Assert.Equal(ChargeId, charge.Id);
        Assert.Equal(SkillSection.Base, charge.Section);
        Assert.Equal(SkillStart.Ground, charge.StartsOn);
        Assert.Null(charge.Sequence);
        Assert.True(charge.Slottable);
        Assert.All(charge.AllVariants(), v =>
        {
            Assert.True(v.MpCost > 0, $"{v.Name} costs MP");
            Assert.True(v.CooldownTicks >= v.Data.TotalTicks, $"{v.Name} has a cooldown");
        });
    }

    [Fact]
    public void The_charge_covers_its_distance_fast_with_super_armor_over_all_of_it_and_no_turning()
    {
        var charge = Charge();
        // A halt (a target that doesn't move) keeps the super armor through the recovery.
        Assert.True(charge.KeepsSuperArmorWhenHalted);
        var move = Assert.Single(charge.Moves);
        var ticks = move.Ticks.End - move.Ticks.Start + 1;
        var speed = move.PerTick * 60f;
        output.WriteLine($"{move.Distance} m over ticks {move.Ticks.Start}-{move.Ticks.End}: {speed:0.0} m/s; super armor {charge.SuperArmorWindow.Start}-{charge.SuperArmorWindow.End}");
        Assert.Equal(0, move.Ticks.Start);
        Assert.True(move.Distance > 0f);
        // Faster than the holstered sprint (a working assumption: a charge, not a run).
        Assert.True(speed > new Ashgate.Combat.Movement.MovementTuning().SprintSpeed, $"{speed} m/s");
        // Super armor over every tick it moves (SR answer to question 12: the charge phase), and not past it.
        Assert.Equal(move.Ticks, charge.SuperArmorWindow);
        Assert.True(charge.InvulnerableWindow.IsEmpty && charge.GuardWindow.IsEmpty);
        Assert.Equal(0f, charge.Frames.LungeDistance);
        Assert.Equal(0f, charge.Frames.TurnSpeedFactor);
        Assert.Equal(0f, charge.Frames.MoveSpeedFactor);
        Assert.Equal(ticks, move.Ticks.End + 1);
    }

    [Fact]
    public void The_charge_hit_reaches_ahead_of_the_body_and_knocks_aside_with_no_hit_stop_at_every_rank()
    {
        var charge = Charge();
        var hit = Assert.Single(charge.Hits);
        // Live over the whole move from its first tick, so each enemy in the path is pushed once by one activation, and one
        // standing right in front is hit (and pushed) before the bodies meet.
        Assert.Equal(charge.Moves[0].Ticks, hit.Window);
        Assert.Equal(0, hit.Window.Start);
        Assert.Equal(KnockbackMode.Aside, hit.Reaction.Mode);
        Assert.True(hit.Reaction.HasKnockback);
        Assert.False(hit.Reaction.KnocksDown);
        // The box reaches ahead of the body (the front of a 0.4 m capsule), so a movable enemy starts aside before it is touched.
        var front = -hit.HitboxOffset.Z + hit.HitboxSize.Z / 2f;
        Assert.True(front >= 1.5f, $"box front {front} m ahead");
        // No hit-stop at any rank or pick: the charge doesn't stutter, and it adds no freeze to the solo freeze search.
        Assert.All(charge.AllVariants(), v => Assert.All(v.Hits, h => Assert.Equal(0, h.Hit.HitStopTicks)));
    }

    [Fact]
    public void The_movement_skill_takes_no_part_in_the_mp_rotation()
    {
        var skills = ShippedSkills.Load(out _);
        var fighting = skills.Where(s => s.Role != SkillRole.Movement).Select(s => s.Resolve(1)).ToList();
        var mp = ShippedSkills.Mp();
        var with = SkillFeel.RotationEmptySeconds([.. fighting, Charge().Resolve(1)], mp.MaxMp, mp.RegenPerSecond, 7200, ShippedSkills.Attacks());
        var without = SkillFeel.RotationEmptySeconds(fighting, mp.MaxMp, mp.RegenPerSecond, 7200, ShippedSkills.Attacks());
        // The same data as a plain skillbar skill drains MP sooner, so the role alone keeps it out.
        var asNormal = SkillFeel.RotationEmptySeconds([.. fighting, (Charge() with { Role = SkillRole.Normal }).Resolve(1)], mp.MaxMp, mp.RegenPerSecond, 7200,
            ShippedSkills.Attacks());
        output.WriteLine($"rotation: {without} s without, {with} s with the charge, {asNormal} s with it as a normal skill");
        Assert.Equal(without, with);
        Assert.True(asNormal < without);
    }
}
