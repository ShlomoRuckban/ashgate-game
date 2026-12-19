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
    public void The_run_goes_at_the_charge_speed_and_blasts_aside_over_a_wide_front_with_no_hit_stop_at_every_rank()
    {
        var charge = Charge();
        Assert.True(charge.HasRun);
        Assert.Equal(charge.Moves[0].PerTick, charge.RunPerTick);
        var blast = charge.RunBlast!;
        output.WriteLine($"blast {blast.Damage} every {charge.RunBlastIntervalTicks} ticks, box {blast.HitboxSize} at {blast.HitboxOffset}, live {blast.Window.Start}-{blast.Window.End}");
        Assert.Equal(KnockbackMode.Aside, blast.Reaction.Mode);
        Assert.True(blast.Reaction.HasKnockback);
        Assert.False(blast.Reaction.KnocksDown);
        Assert.True(blast.Damage > 0);
        Assert.InRange(charge.RunBlastIntervalTicks, 1, 60);
        // Wider than the charge's own box and in front of the body only: an enemy off the line is pushed, one behind isn't.
        Assert.True(blast.HitboxSize.X / 2f >= 1.5f, $"half width {blast.HitboxSize.X / 2f} m");
        Assert.True(blast.HitboxSize.X > charge.Hits[0].HitboxSize.X);
        Assert.True(blast.HitboxOffset.Z + blast.HitboxSize.Z / 2f <= 0f, "the box doesn't reach behind the body's centre");
        // Its own attack id, after the charge's hits, and never one of a use's hits.
        Assert.Equal(SkillData.HitId(ChargeId, 2), charge.RunBlastId);
        Assert.Contains(charge.RunBlastId, charge.HitDefinitions().Select(h => h.AttackId));
        Assert.All(charge.AllVariants(), v =>
        {
            Assert.Equal(charge.RunBlastId, v.RunBlast?.AttackId);
            Assert.Equal(0, v.RunBlast!.Hit.HitStopTicks);
            Assert.DoesNotContain(v.Hits, h => h.AttackId == charge.RunBlastId);
        });
    }

    /// <summary>
    /// The run's exits wait for the charge's recovery (8 ticks after its 20 armored ones), so a skill with 45 armored ticks from
    /// its start never follows the charge's armor without a gap: the longest stretch is that skill's 45 alone. The halt's kept
    /// super armor is off here: a halted charge has no run, and its kept armor alone reaches 28 + 45.
    /// </summary>
    /// <summary>The blast's id follows the defined hits, so a hit added to the charge would move it; docs and the M5.6b Wrath decision name it.</summary>
    [Fact]
    public void The_shipped_run_blast_id_is_pinned()
    {
        Assert.Equal("warrior.shield_charge.h2", Charge().RunBlastId);
    }

    [Fact]
    public void The_protected_ticks_search_finds_no_flow_through_the_run()
    {
        var armored = (SkillSamples.Plain("armored", 6, 3, 41, 600, 10, SkillSamples.Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 44) }).Sanitized(out _);
        var run = SkillFeel.LongestProtected([Charge() with { KeepsSuperArmorWhenHalted = false }, armored], 3600);
        output.WriteLine($"{run}");
        Assert.Equal(45, run.Ticks);
    }

    [Fact]
    public void The_runs_damage_share_check_passes_on_the_shipped_data_and_fails_on_a_blast_that_out_damages_its_share()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        var mp = ShippedSkills.Mp();
        var chains = ShippedSkills.Attacks();
        var basic = AttackChainBalance.DamagePerTick(chains, AttackChainBalance.Plain(chains, AttackButton.Left), withHitStop: false);
        var worst = Charge().AllVariants().Max(v => SkillFeel.RunDamagePerTick(v, withHitStop: false));
        output.WriteLine($"run {worst * 60:F2}/s vs the LMB chain's {basic * 60:F2}/s: share {worst / basic:F3}, cap {feel.MaxRunDamageShare}");
        Assert.Equal(0.25, feel.MaxRunDamageShare);
        Assert.DoesNotContain(SkillFeel.Problems(skills, chains, mp, feel, ShippedSkills.Dodge()), line => line.Contains("'s run deals"));

        // Every blast landing for a damage per tick just above the cap.
        var charge = Charge();
        var damage = (int)Math.Floor(feel.MaxRunDamageShare * basic * charge.RunBlastIntervalTicks) + 1;
        var broken = skills.Select(s => s.Id == ChargeId ? s with { RunBlast = s.RunBlast! with { Damage = damage } } : s).ToList();
        var lines = SkillFeel.Problems(broken, chains, mp, feel, ShippedSkills.Dodge()).Where(line => line.Contains("'s run deals")).ToList();
        output.WriteLine(string.Join("\n", lines));
        Assert.Contains(lines, line => line.StartsWith($"{ChargeId}.r1's run deals", StringComparison.Ordinal));
    }

    [Fact]
    public void The_movement_skill_takes_no_part_in_the_mp_rotation()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        var mp = ShippedSkills.Mp();
        var fighting = skills.Where(s => s.Role != SkillRole.Movement).ToList();
        Assert.DoesNotContain(SkillFeel.RotationSet(skills, feel.RotationSlots), s => s.Id == ChargeId);
        var with = SkillFeel.RotationDrains(skills, mp.MaxMp, mp.RegenPerSecond, feel);
        var without = SkillFeel.RotationDrains(fighting, mp.MaxMp, mp.RegenPerSecond, feel);
        // The same data as a plain skillbar skill drains MP faster, so the role alone keeps it out.
        var asNormal = SkillFeel.RotationDrains([.. fighting, Charge() with { Role = SkillRole.Normal }], mp.MaxMp, mp.RegenPerSecond, feel);
        output.WriteLine($"rank 1 drain: {without[0].DrainPerSecond:F2} MP/s without, {with[0].DrainPerSecond:F2} with the charge, {asNormal[0].DrainPerSecond:F2} with it as a normal skill");
        Assert.Equal(without, with);
        Assert.All(asNormal.Zip(without), p => Assert.True(p.First.DrainPerSecond > p.Second.DrainPerSecond, p.First.Name));
        // Passives never start, so only the active skills are resolved for the simulated rotation.
        var active = fighting.Where(s => !s.IsPassive).Select(s => s.Resolve(1)).ToList();
        Assert.Equal(SkillFeel.RotationEmptySeconds(active, mp.MaxMp, mp.RegenPerSecond, 7200, ShippedSkills.Attacks()),
            SkillFeel.RotationEmptySeconds([.. active, Charge().Resolve(1)], mp.MaxMp, mp.RegenPerSecond, 7200, ShippedSkills.Attacks()));
    }
}
