using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>The shipped ultimates (<c>config/skills/warrior_ultimate_*.tres</c>) and the buffs they give (design.md, Combat: resources).</summary>
public class UltimateDataTests(ITestOutputHelper output)
{
    private const string UltimateA = "warrior.ultimate_a";
    private const string UltimateB = "warrior.ultimate_b";

    private static List<SkillData> Skills()
    {
        var skills = ShippedSkills.Load(out var problems);
        Assert.Empty(problems);
        return skills;
    }

    [Fact]
    public void Each_branch_ships_one_ultimate_learned_at_the_advanced_level()
    {
        var skills = Skills();
        var tree = ShippedSkills.Tree();
        var ultimates = skills.Where(s => s.Role == SkillRole.Ultimate).ToList();
        Assert.Equal([UltimateA, UltimateB], ultimates.Select(s => s.Id).Order());
        Assert.Equal(SkillSection.BranchA, ultimates.Single(s => s.Id == UltimateA).Section);
        Assert.Equal(SkillSection.BranchB, ultimates.Single(s => s.Id == UltimateB).Section);
        foreach (var u in ultimates)
        {
            Assert.Equal((0, 0, 1, SkillStart.Ground), (u.MpCost, u.CooldownTicks, u.MaxRank, u.StartsOn));
            Assert.Equal(tree.AdvancedLevel, tree.Entries.Single(e => e.SkillId == u.Id).RequiredLevel);
            Assert.True(u.Slottable);
        }
        Assert.Empty(new SkillTree(tree, skills).Problems);
    }

    [Fact]
    public void Branch_a_gives_30_percent_resistance_and_branch_b_20_percent_damage_for_8_seconds()
    {
        var skills = Skills();
        Assert.Equal(new UltimateBuff { DamageResistancePercent = 30, DurationTicks = 480 }, skills.Single(s => s.Id == UltimateA).Buff);
        Assert.Equal(new UltimateBuff { DamagePercent = 20, DurationTicks = 480 }, skills.Single(s => s.Id == UltimateB).Buff);
    }

    [Fact]
    public void Branch_a_pulls_in_then_launches_and_a_hit_can_stop_its_startup()
    {
        var a = Skills().Single(s => s.Id == UltimateA);
        Assert.True(a.Hits.Count >= 2);
        Assert.Equal(KnockbackMode.PullIn, a.Hits[0].Mode);
        Assert.Equal(AttackKind.Launcher, a.Hits[^1].Kind);
        // The startup opens unprotected, so an early hit can interrupt it (the gauge is kept, see PlayerWrath); super armor
        // covers the rest of it, in the crowds the control branch is made for.
        var first = a.ActiveTicks.Start;
        foreach (var w in new[] { a.GuardWindow, a.InvulnerableWindow })
            Assert.True(w.IsEmpty || w.Start >= first, $"{w} protects the startup (first active tick {first})");
        Assert.InRange(a.SuperArmorWindow.Start, 8, first - 1);
        Assert.True(a.SuperArmorWindow.End >= a.Hits.Max(h => h.Window.End), $"the super armor {a.SuperArmorWindow} ends before the last hit");
    }

    [Fact]
    public void Branch_b_is_a_long_multi_hit_flurry_super_armored_from_its_first_cut_through_its_finisher()
    {
        var skills = Skills();
        var b = skills.Single(s => s.Id == UltimateB);
        Assert.True(b.Hits.Count >= 8, $"{b.Hits.Count} hits");
        Assert.False(b.SuperArmorWindow.IsEmpty);
        // Like A, its startup can be interrupted (no panic button; the gauge is kept), and the armor starts with the first cut.
        foreach (var w in new[] { b.GuardWindow, b.InvulnerableWindow })
            Assert.True(w.IsEmpty || w.Start >= b.ActiveTicks.Start, $"{w} protects the startup (first active tick {b.ActiveTicks.Start})");
        Assert.Equal(b.ActiveTicks.Start, b.SuperArmorWindow.Start);
        // Its text says nothing staggers it once the first cut lands: no hit may cut the flurry short and waste the spent gauge.
        Assert.True(b.SuperArmorWindow.End >= b.Hits.Max(h => h.Window.End), $"the super armor {b.SuperArmorWindow} ends before the last hit");
        // A hits everything around it; B hits only in front, so on one target it deals more.
        var a = skills.Single(s => s.Id == UltimateA);
        Assert.True(b.Resolve(1).TotalDamage > a.Resolve(1).TotalDamage, $"B {b.Resolve(1).TotalDamage}, A {a.Resolve(1).TotalDamage}");
    }

    [Fact]
    public void The_ultimates_hits_and_the_run_blasts_fill_no_wrath()
    {
        var skills = Skills();
        var ids = WrathFill.NonFillingAttackIds(skills);
        var expected = skills.Where(s => s.Role == SkillRole.Ultimate).SelectMany(s => s.HitDefinitions()).Select(h => h.AttackId)
            .Concat(skills.Where(s => s.HasRun).Select(s => s.RunBlastId));
        Assert.Equal(expected.Order(), ids.Order());
        Assert.Contains("warrior.shield_charge.h2", ids);
    }

    /// <summary>
    /// The branch B damage buff is rounded per hit (no attacker-side carry): every hit of every shipped skill at every rank
    /// and pick (run blasts aside: they keep a fixed 2 and fill nothing) and every basic attack must gain between half and one
    /// and a half times the buff's percent, so rounding neither swallows the buff nor doubles it.
    /// </summary>
    [Fact]
    public void The_damage_buff_raises_every_shipped_hit_by_about_its_percent()
    {
        var percent = Skills().Single(s => s.Id == UltimateB).Buff!.DamagePercent;
        var attacks = ShippedSkills.Attacks();
        var uses = Skills().Where(s => !s.IsPassive).SelectMany(s => s.AllVariants())
            .SelectMany(v => v.Hits.Select(h => (Name: $"{v.Name} {h.AttackId}", Plain: h.Hit.Damage, Buffed: DamageBonus.Apply(h.Hit.Damage, percent))))
            .Concat(attacks.Left.Concat(attacks.Right).Concat(attacks.Air).Append(attacks.DownAttack).Append(attacks.Slam)
                .Where(a => a is not null && a.Damage > 0)
                .Select(a => (Name: a.Id, Plain: a.Damage, Buffed: DamageBonus.Apply(a.Damage, percent))))
            .Where(u => u.Plain > 0)
            .ToList();
        Assert.NotEmpty(uses);
        var wrong = uses.Where(u =>
        {
            var gain = (u.Buffed - u.Plain) * 100.0 / u.Plain;
            return gain < percent / 2.0 || gain > percent * 1.5;
        }).ToList();
        foreach (var u in wrong) output.WriteLine($"{u.Name}: {u.Plain} -> {u.Buffed}");
        Assert.Empty(wrong);
    }
}
