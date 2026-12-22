using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Bosses;
using Ashgate.Combat.Tests.Skills;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// The hard limits and the feel targets' one-sided bounds with the shipped gear at its strongest
/// (<see cref="ShippedItems.StrongestGear"/>: every slot's best at Mythic, summed, the caps applied) and the passives at max rank;
/// MP sustain over every gear mix instead (<see cref="MpSustainSearch"/>), since the strongest gear isn't its worst case.
/// The freeze budget's search (<c>SoloFreezeDensityTests</c>), the ultimate safety check (<c>UltimateBossSafetyTests</c>) and the
/// Wrath bound (<c>WrathFeelDataTests</c>) run with gear in their own files. The feel targets themselves stay measured without gear.
/// </summary>
public class GearDataCheckTests(ITestOutputHelper output)
{
    [Fact]
    public void The_strongest_gear_changes_every_number_the_checks_take_from_it()
    {
        // A check run with gear that changes nothing would pass without testing anything.
        var gear = ShippedItems.StrongestGear().Stats;
        output.WriteLine($"strongest gear at +{ShippedItems.CheckedGearLevel}: {gear}");
        Assert.True(gear.MaxMp > 0 && gear.SkillDamagePercent > 0 && gear.SkillMpCostCutPercent > 0 && gear.SkillCooldownCutPercent > 0
            && gear.WrathRollMinAdd > 0 && gear.WrathRollMaxAdd > 0, $"{gear}");
        var catalog = ShippedItems.Catalog();
        // The plan's strongest case: every item at the max enhancement level.
        Assert.Equal(catalog.Enhancement.MaxLevel, ShippedItems.CheckedGearLevel);
        var common = ShippedItems.StrongestGearSum(catalog, Rarity.Common);
        var mythic = ShippedItems.StrongestGearSum(catalog, Rarity.Mythic);
        Assert.True(mythic.IsAtLeast(common) && mythic != common, $"Mythic {mythic} should be above Common {common}");
        var launcher = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.launcher");
        var plain = launcher.Resolve(1);
        var geared = launcher.Resolve(1, ShippedItems.StrongestGearEffects());
        Assert.True(geared.CooldownTicks < plain.CooldownTicks && geared.MpCost < plain.MpCost && geared.TotalDamage > plain.TotalDamage,
            $"cooldown {plain.CooldownTicks} -> {geared.CooldownTicks}, MP {plain.MpCost} -> {geared.MpCost}, damage {plain.TotalDamage} -> {geared.TotalDamage}");
    }

    /// <summary>Gear shortens cooldowns, so a protected skill may come round sooner: the chain search runs with the geared cooldowns.</summary>
    [Fact]
    public void With_the_strongest_gear_no_chain_of_skills_and_the_dodge_passes_the_protected_ticks_cap()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        var effects = ShippedItems.StrongestGearEffects();
        foreach (var set in ShippedSkills.BranchSets(skills))
        {
            var normal = set.Where(s => !s.IsPassive).ToList();
            var plain = SkillFeel.LongestProtected(normal, feel.MaxProtectedTicks * 2, ShippedSkills.Dodge(), feel.MaxSearchStates,
                longPressTicks: ShippedSkills.Input().LongPressTicks);
            var run = SkillFeel.LongestProtected(normal, feel.MaxProtectedTicks * 2, ShippedSkills.Dodge(), feel.MaxSearchStates,
                longPressTicks: ShippedSkills.Input().LongPressTicks, effects: effects);
            output.WriteLine($"{Name(set)}: without gear {plain}; with gear {run}");
            Assert.True(run.Ticks <= feel.MaxProtectedTicks, $"{Name(set)} with gear: {run}, over the cap of {feel.MaxProtectedTicks}");
        }
    }

    [Fact]
    public void With_the_strongest_gear_every_protected_run_stays_under_the_cap_in_world_ticks()
    {
        var cap = ShippedSkills.Feel().MaxProtectedTicks;
        var effects = ShippedItems.StrongestGearEffects();
        foreach (var skill in ShippedSkills.Load(out _).Where(s => s.Role != SkillRole.Ultimate))
        {
            var windows = new[] { skill.GuardWindow, skill.ProtectedSuperArmorWindow, skill.InvulnerableWindow }.Where(w => !w.IsEmpty).ToList();
            if (windows.Count == 0) continue;
            var span = new TickWindow(windows.Min(w => w.Start), windows.Max(w => w.End));
            foreach (var use in skill.AllVariants(effects))
            {
                var stretch = use.Hits.Where(h => h.Hit.Window.Start <= span.End && h.Hit.Window.End >= span.Start).Sum(h => h.Hit.HitStopTicks);
                var world = span.End - span.Start + 1 + stretch;
                Assert.True(world <= cap, $"{use.Name} with gear: {world} world ticks protected, over the cap of {cap}");
            }
        }
    }

    /// <summary>
    /// The boss checks read the player only through these rules (dealt hit-stop, commit lock, dodge, body), so equal rules mean
    /// every boss check gives with gear what it gives without; both bosses are checked with the geared rules too.
    /// </summary>
    [Theory]
    [InlineData("midboss.tres")]
    [InlineData("boss.tres")]
    public void With_the_strongest_gear_the_boss_rules_are_unchanged_and_every_attack_can_be_dodged(string file)
    {
        var (tuning, radius) = ShippedBossData.LoadBoss(file);
        var geared = ShippedBossData.Rules(radius, effects: ShippedItems.StrongestGearEffects());
        Assert.Equal(ShippedBossData.Rules(radius), geared);
        var sanitized = tuning.Sanitized(geared, out var problems);
        Assert.Empty(problems);
        var rules = geared.Sanitized(out _);
        foreach (var attack in sanitized.Brain.Attacks.Where(a => a.Zones.Count == 1))
        {
            var result = BossAvoidability.Check(attack, rules);
            Assert.True(result.IFrameable, $"{file} {attack.Id}: {BossAvoidability.Describe(attack, result, rules)}");
        }
    }

    /// <summary>
    /// Gear raises max MP and cuts MP costs and cooldowns: at the level cap with every passive at max rank, a full pool still
    /// empties within <see cref="SkillFeelTuning.MaxSustainedSecondsAtCap"/> at each rotation's sustained drain, whatever gear
    /// is worn (<see cref="MpSustainSearch"/>: nothing or any item per slot, since a cooldown cut lowers the drain's time and
    /// the strongest gear is not the worst case). The pool takes the most max MP gear may ever add
    /// (<see cref="ItemTuning.GearMaxMpCapPercent"/>), so stronger gear can't break the bound.
    /// </summary>
    [Fact]
    public void Mp_sustain_any_gear_subset_lasts_at_most_the_level_caps_bound()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        var gearMpCap = ShippedSkills.Mp().MaxMp * ShippedItems.Tuning().GearMaxMpCapPercent / 100;
        Assert.True(ShippedItems.StrongestGear().Stats.MaxMp <= gearMpCap, $"gear max MP over its cap +{gearMpCap}");
        foreach (var set in ShippedSkills.BranchSets(skills))
        {
            var worst = MpSustainSearch.Search(set, withRunes: false);
            output.WriteLine($"{Name(set)}, {worst.Mixes} gear mixes; longest: {worst.Mix}, rotation at {worst.Drain.Name}: {worst.Drain.DrainPerSecond:F1} MP/s, "
                + $"a full pool of {worst.Pool} lasts {worst.Drain.FullPoolSeconds:F2} s (bound {feel.MaxSustainedSecondsAtCap} s)");
            Assert.True(worst.Drain.FullPoolSeconds <= feel.MaxSustainedSecondsAtCap,
                $"{Name(set)} with {worst.Mix}, rotation at {worst.Drain.Name}: a full pool of {worst.Pool} MP lasts {worst.Drain.FullPoolSeconds:F2} s, over {feel.MaxSustainedSecondsAtCap} s; "
                + MpSustainSearch.PoolCause(ShippedItems.Tuning(), withRunes: false));
        }
    }

    /// <summary>
    /// The data rule that keeps MP sustain safe for any mix: no item at any rarity and no set at any piece count cuts MP costs more
    /// than cooldowns, so items never make the pool last longer than it does without them (only max MP moves it). Gear is checked
    /// at every enhancement level from +0 to the max, since each level adds the item's own flat amounts.
    /// </summary>
    [Fact]
    public void Every_item_and_set_step_cuts_mp_costs_no_more_than_cooldowns()
    {
        var catalog = ShippedItems.Catalog();
        var checkedLevels = 0;
        foreach (var item in catalog.Items.Where(i => i.Kind is ItemKind.Gear or ItemKind.Rune))
            foreach (var rarity in Rarities.All)
                for (var level = 0; level <= (item.Kind == ItemKind.Gear ? catalog.Enhancement.MaxLevel : 0); level++)
                {
                    var stats = item.Kind == ItemKind.Rune ? item.Rune!.StatsAt(rarity) : catalog.Enhancement.Scaled(item, rarity, level);
                    checkedLevels += level > 0 ? 1 : 0;
                    Assert.True(stats.SkillMpCostCutPercent <= stats.SkillCooldownCutPercent,
                        $"{item.Id} {rarity} +{level}: MP cut {stats.SkillMpCostCutPercent}% over cooldown cut {stats.SkillCooldownCutPercent}%");
                }
        Assert.True(checkedLevels > 0, "no gear level above +0 was checked");
        foreach (var set in ShippedItems.Sets().Sets)
            foreach (var pieces in RuneSetData.Pieces)
            {
                var bonus = set.BonusFor(pieces);
                Assert.True(bonus.SkillMpCostCutPercent <= bonus.SkillCooldownCutPercent,
                    $"{set.Id} at {pieces} pieces: MP cut {bonus.SkillMpCostCutPercent}% over cooldown cut {bonus.SkillCooldownCutPercent}%");
            }
    }

    private static string Name(IEnumerable<SkillData> set) =>
        set.Any(s => s.Section == SkillSection.BranchA) ? "base + branch A" : set.Any(s => s.Section == SkillSection.BranchB) ? "base + branch B" : "base";
}
