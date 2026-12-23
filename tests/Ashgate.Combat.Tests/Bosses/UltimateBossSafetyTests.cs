using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Items;
using Ashgate.Combat.Tests.Skills;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Bosses;

/// <summary>
/// Ultimates are left out of the bosses' commit lock, so each must keep its player safe on its own: whenever a shipped boss
/// zone appears while it runs (from its tick 1 to its end, hit-stops included), the player is super armored when it lands or
/// could have dodged it.
/// </summary>
public class UltimateBossSafetyTests(ITestOutputHelper output)
{
    private static readonly string[] BossFiles = ["midboss.tres", "boss.tres"];

    /// <param name="withGear">With the shipped gear at its strongest (<see cref="ShippedItems.StrongestGear"/>) on every use.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_boss_zone_appearing_during_an_ultimate_leaves_the_player_armored_or_able_to_dodge(bool withGear)
    {
        Check(ShippedSkills.Load(out _), withGear ? ShippedItems.StrongestGearEffects() : [], "");
    }

    /// <summary>
    /// Kept as a guard, though no rune shape can fail it: <see cref="BossAvoidabilityRules.SafeDuringSkill"/> reads only the ultimate,
    /// the dodge and the base reaction time, and a rune on an ultimate is refused (<see cref="Ashgate.Combat.Items.RuneSkills"/>), so there is no break test.
    /// </summary>
    [Fact]
    public void With_every_rune_at_each_rarity_and_the_caps_a_boss_zone_during_an_ultimate_leaves_the_player_safe()
    {
        var skills = ShippedSkills.Load(out _);
        var runes = ShippedItems.RuneSkills();
        foreach (var rarity in Ashgate.Combat.Items.Rarities.All)
            Check(ShippedRunes.AtRarity(skills, rarity, runes), ShippedRunes.CapEffects(), $"runes {rarity}: ");
    }

    private void Check(IReadOnlyList<SkillData> skills, IReadOnlyList<SkillEffect> effects, string label)
    {
        var ultimates = skills.Where(s => s.Role == SkillRole.Ultimate).ToList();
        Assert.Equal(2, ultimates.Count);
        var unsafeCases = new List<string>();
        var checkedCases = 0;
        foreach (var file in BossFiles)
        {
            var (tuning, radius) = ShippedBossData.LoadBoss(file);
            var rules = ShippedBossData.Rules(radius, skills, effects).Sanitized(out _);
            foreach (var attack in tuning.Sanitized(rules, out _).Brain.Attacks)
                foreach (var ultimate in ultimates.SelectMany(u => u.AllVariants(effects)))
                    foreach (var hitsLand in new[] { true, false })
                        for (var zoneAt = 1; zoneAt <= ultimate.Frames.TotalTicks + ultimate.TotalHitStopTicks; zoneAt++)
                        {
                            checkedCases++;
                            if (!rules.SafeDuringSkill(ultimate, zoneAt, zoneAt + attack.WindupTicks, hitsLand))
                                unsafeCases.Add($"{ultimate.Name} vs {file} {attack.Id} (zone on {zoneAt}, windup {attack.WindupTicks}, hits {(hitsLand ? "land" : "miss")})");
                        }
        }
        output.WriteLine($"{label}{checkedCases} cases");
        Assert.True(checkedCases >= 400 * BossFiles.Length, $"{label}only {checkedCases} cases");
        Assert.True(unsafeCases.Count == 0, $"{label}{unsafeCases.Count} unsafe: " + string.Join("; ", unsafeCases.Take(8)));
    }

    /// <summary>An 8 + 40 + 18 tick ultimate, dodge-cancellable from <paramref name="cancelStart"/>, with one hit.</summary>
    private static ResolvedSkill Skill(TickWindow armor, int cancelStart, SkillHit hit)
    {
        var plain = SkillSamples.Plain("warrior.ult", 8, 40, 18, 0, 0, hit);
        var data = (plain with
        {
            Role = SkillRole.Ultimate, Section = SkillSection.BranchA, SuperArmorWindow = armor,
            Frames = plain.Frames with { CancelWindow = new TickWindow(cancelStart, 65) },
        }).Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.True(data.TryResolve(1, [], out var skill, out var reason), reason);
        return skill;
    }

    private static ResolvedSkill Skill(TickWindow armor, int cancelStart) => Skill(armor, cancelStart, SkillSamples.Hit(8, 9, 10));

    [Fact]
    public void A_gap_between_the_armor_and_a_covering_dodge_is_unsafe()
    {
        var rules = new BossAvoidabilityRules();
        // Dodge startup 3 by default: a dodge from tick 52 is invulnerable from 55.
        var gap = Skill(new TickWindow(0, 47), 52);
        Assert.True(rules.SafeDuringSkill(gap, 1, 47, hitsLand: false));
        Assert.False(rules.SafeDuringSkill(gap, 1, 48, hitsLand: false));
        Assert.False(rules.SafeDuringSkill(gap, 1, 54, hitsLand: false));
        Assert.True(rules.SafeDuringSkill(gap, 1, 55, hitsLand: false));
        var covered = Skill(new TickWindow(0, 54), 52);
        Assert.All(Enumerable.Range(2, 80), land => Assert.True(rules.SafeDuringSkill(covered, 1, land, hitsLand: false), $"{land}"));
    }

    [Fact]
    public void Landed_hits_freeze_the_skill_clock_and_move_the_armor_and_the_dodge_later()
    {
        var rules = new BossAvoidabilityRules();
        var hit = SkillSamples.Hit(10, 11, 5) with { HitStopTicks = 6 };
        var gap = Skill(new TickWindow(0, 47), 52, hit);
        // Frozen 6 ticks after tick 10: the armor reaches world tick 53, the dodge frees on 58 and covers from 61.
        Assert.True(rules.SafeDuringSkill(gap, 1, 53, hitsLand: true));
        Assert.False(rules.SafeDuringSkill(gap, 1, 54, hitsLand: true));
        Assert.True(rules.SafeDuringSkill(gap, 1, 61, hitsLand: true));
        Assert.False(rules.SafeDuringSkill(gap, 1, 48, hitsLand: false));
    }
}
