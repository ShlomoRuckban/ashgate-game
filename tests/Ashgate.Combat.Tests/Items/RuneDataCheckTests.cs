using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Bosses;
using Ashgate.Combat.Tests.Skills;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// The shipped runes and rune sets (<c>config/items/</c>): their shape, and the hard limits and the feel targets' one-sided bounds
/// with every rarity of every shipped rune and the items at their caps (<see cref="ShippedRunes"/>). The freeze budget's search
/// (<c>SoloFreezeDensityTests</c>), the ultimate safety check (<c>UltimateBossSafetyTests</c>) and the Wrath bound
/// (<c>WrathFeelDataTests</c>) run with runes in their own files.
/// </summary>
public class RuneDataCheckTests(ITestOutputHelper output)
{
    [Fact]
    public void The_runes_and_sets_load_and_pass_the_rune_check_without_a_line()
    {
        ShippedItems.Catalog(out var problems);
        Assert.Empty(problems);
        var sets = ShippedItems.Sets();
        Assert.Empty(sets.Problems);
        Assert.Empty(ShippedItems.RuneSkills().Problems);
        Assert.Equal(2, sets.Sets.Count);
        Assert.Equal(ShippedItems.Tuning().RuneBoardSlots, ShippedItems.Runes().Count);
    }

    [Fact]
    public void Every_rune_names_a_real_skill_that_starts_and_a_shipped_set()
    {
        var skills = ShippedSkills.Load(out _).ToDictionary(s => s.Id);
        var sets = ShippedItems.Sets();
        var bySkill = new HashSet<string>();
        foreach (var rune in ShippedItems.Runes())
        {
            Assert.True(skills.TryGetValue(rune.Rune!.SkillId, out var skill), $"{rune.Id}: no skill {rune.Rune.SkillId}");
            // Decided here: passives (cheap set filler), ultimates (outside the commit lock) and the movement skill (its run) get no runes.
            Assert.True(skill.Role is SkillRole.Normal or SkillRole.BasicSet, $"{rune.Id}: {skill.Id} is {skill.Role}");
            Assert.True(sets.TryGet(rune.Rune.SetId, out _), $"{rune.Id}: no set {rune.Rune.SetId}");
            Assert.True(bySkill.Add(skill.Id), $"two runes for {skill.Id}");
        }
    }

    [Fact]
    public void Every_rune_has_an_effect_at_every_rarity_and_one_has_a_mythic_variant()
    {
        var runes = ShippedItems.RuneSkills();
        var variants = 0;
        foreach (var rune in ShippedItems.Runes())
        {
            var data = rune.Rune!;
            Assert.False(data.StatsAt(Rarity.Common).IsNone, $"{rune.Id} Common");
            Assert.True(data.StatsAt(Rarity.Uncommon).IsAtLeast(data.StatsAt(Rarity.Common)) && data.StatsAt(Rarity.Uncommon) != data.StatsAt(Rarity.Common), $"{rune.Id} Uncommon");
            foreach (var rarity in new[] { Rarity.Rare, Rarity.Epic, Rarity.Mythic })
                Assert.True(runes.SkillAt(rune.Id, rarity) is { Rune: not null }, $"{rune.Id} {rarity} changes no hits");
            Assert.NotEqual(runes.SkillAt(rune.Id, Rarity.Rare)!.Rune!.Change, runes.SkillAt(rune.Id, Rarity.Epic)!.Rune!.Change);
            if (runes.SkillAt(rune.Id, Rarity.Mythic)!.Rune!.Change is null) variants++;
        }
        Assert.True(variants >= 1, "no Mythic variant");
    }

    /// <summary>The plan: at least one set covers 6 or more skills one character can learn (base plus one branch), so all its bonuses can be reached.</summary>
    [Fact]
    public void A_set_reaches_its_six_piece_bonus_with_six_runes_for_skills_of_base_plus_one_branch()
    {
        var skills = ShippedSkills.Load(out _);
        var catalog = ShippedItems.Catalog();
        var sets = ShippedItems.Sets();
        var reached = 0;
        foreach (var branch in ShippedSkills.BranchSets(skills))
        {
            var learnable = branch.Select(s => s.Id).ToHashSet();
            foreach (var set in sets.Sets)
            {
                var runes = ShippedItems.Runes().Where(r => r.Rune!.SetId == set.Id && learnable.Contains(r.Rune.SkillId)).Take(6).ToList();
                if (runes.Count < 6) continue;
                var board = new RuneBoard(new Inventory(catalog, new ItemIdAuthority()), sets, LevelTuning.LevelCap);
                foreach (var rune in runes)
                {
                    var item = board.Inventory.Ids.Issue(rune, Rarity.Common);
                    Assert.True(board.Inventory.TryAdd(item).Done);
                    Assert.Equal(ItemRefusal.None, board.TryPlace(board.Inventory.Slots.ToList().FindIndex(s => s?.Id == item.Id), false, out _));
                }
                var effects = board.Effects(learnable.Contains);
                Assert.Equal(6, effects.SetCounts[set.Id]);
                Assert.Equal(set.BonusFor(6), effects.Sets);
                Assert.True(board.Preview(learnable.Contains).Single().Bonuses.All(b => b.Reached));
                reached++;
            }
        }
        Assert.True(reached >= 1, "no set reaches its 6-piece bonus with shipped data");
    }

    /// <summary>M6.5a hand-off: a set's bonuses plus its strongest Common or Uncommon stat rune stay at or under the rune cap per kind, so the rune still moves the number.</summary>
    [Fact]
    public void Each_sets_bonuses_plus_its_strongest_low_tier_rune_stay_under_the_rune_cap()
    {
        var cap = ShippedItems.Tuning().RunePercentCap;
        foreach (var set in ShippedItems.Sets().Sets)
        {
            var bonus = set.BonusFor(RuneSetData.Pieces[^1]);
            var runes = ShippedItems.Runes().Where(r => r.Rune!.SetId == set.Id).Select(r => r.Rune!.StatsAt(Rarity.Uncommon)).ToList();
            Assert.NotEmpty(runes);
            foreach (var (kind, pick) in new (string, Func<ItemStats, int>)[]
                     { ("damage", s => s.SkillDamagePercent), ("MP cost cut", s => s.SkillMpCostCutPercent), ("cooldown cut", s => s.SkillCooldownCutPercent) })
            {
                var total = pick(bonus) + runes.Max(pick);
                output.WriteLine($"{set.Id} {kind}: bonuses {pick(bonus)} + strongest rune {runes.Max(pick)} = {total} (cap {cap})");
                Assert.True(total <= cap, $"{set.Id} {kind}: {total} over the rune cap {cap}");
            }
        }
    }

    /// <summary>
    /// Runes have their own rarity weights wherever they drop, with Mythic at 1% or less on the bosses and in chests (M6.1c
    /// hand-off, on #52), and every rune drops somewhere.
    /// </summary>
    [Fact]
    public void Runes_drop_with_their_own_rarity_weights_and_mythic_runes_stay_very_rare()
    {
        var catalog = ShippedItems.Catalog();
        var tables = ShippedItems.EnemyTables().Where(t => t.Value is not null).Select(t => (t.Key, Table: t.Value!))
            .Concat(ShippedItems.ChestTables().Select(t => (t.Key, Table: t.Value))).ToList();
        var dropped = new HashSet<string>();
        foreach (var (name, raw) in tables)
        {
            var table = raw.Sanitized(catalog, name, out var problems);
            Assert.Empty(problems);
            var runes = table.Entries.Where(e => e!.Weight > 0 && catalog.TryGet(e.ItemId, out var item) && item.Kind == ItemKind.Rune).Select(e => e!.ItemId).ToList();
            if (runes.Count == 0) continue;
            dropped.UnionWith(runes);
            Assert.Equal(Rarities.Count, table.RuneRarityWeights.Count);
            var share = (double)table.RuneRarityWeights[(int)Rarity.Mythic] / table.RuneRarityWeights.Sum();
            output.WriteLine($"{name}: {runes.Count} runes, Mythic share {share:P1}");
            Assert.True(share <= 0.01, $"{name}: Mythic runes are {share:P1} of rune drops, over 1%");
        }
        Assert.Equal(ShippedItems.Runes().Select(r => r.Id).Order(), dropped.Order());
        // The bosses and the chests are where runes drop.
        Assert.Contains(tables, t => t.Key is "boss" && t.Table.Entries.Any(e => e!.ItemId.StartsWith("rune.")));
        Assert.Contains(tables, t => t.Key is "dungeon_chests" && t.Table.Entries.Any(e => e!.ItemId.StartsWith("rune.")));
    }

    /// <summary>Every rune version that changes hits, as its own skill data and gear-free, stays inside the damage share band.</summary>
    [Fact]
    public void Each_rune_version_that_changes_hits_deals_a_damage_share_inside_the_band()
    {
        var skills = ShippedSkills.Load(out _);
        var chains = ShippedSkills.Attacks();
        var feel = ShippedSkills.Feel();
        var checkedVersions = 0;
        foreach (var (rarity, version) in ShippedRunes.HitVersions())
            foreach (var set in ShippedSkills.BranchSets(skills).Where(s => s.Any(k => k.Id == version.Id)))
            {
                var lines = SkillFeel.DamageShareProblems(set.Select(s => s.Id == version.Id ? version : s).ToList(), chains, feel)
                    .Where(l => l.StartsWith(version.Id + ".")).ToList();
                Assert.True(lines.Count == 0, $"{version.Id} {rarity}: {string.Join("; ", lines)}");
                checkedVersions++;
            }
        Assert.True(checkedVersions >= 27, $"only {checkedVersions} versions checked");
    }

    [Fact]
    public void A_mythic_variant_at_three_times_the_lmb_chains_damage_per_tick_fails_the_damage_share_check()
    {
        var skills = ShippedSkills.Load(out _);
        var chains = ShippedSkills.Attacks();
        var variant = ShippedRunes.HitVersions().First(v => v.Skill.Rune!.Change is null).Skill;
        var basic = AttackChainBalance.DamagePerTick(chains, AttackChainBalance.Plain(chains, AttackButton.Left));
        double Share(SkillData s) => s.AllVariants().Max(v => SkillFeel.DamagePerTick(v, false)) / basic;
        SkillData Scaled(double factor) => variant with
        {
            Hits = variant.Hits.Select(h => h with { Damage = (int)Math.Round(h.Damage * factor) }).ToList(),
            Ranks = variant.Ranks.Select(r => r with
            {
                HitDamage = r.HitDamage.Select(d => d is { } v ? (int?)(int)Math.Round(v * factor) : null).ToList(),
                ExtraHits = r.ExtraHits.Select(h => h with { Damage = (int)Math.Round(h.Damage * factor) }).ToList(),
            }).ToList(),
        };
        var share = Share(variant);
        var factor = 3.0 / share;
        // Whole damage numbers move the share in steps: the first step at or above 3.
        while (Share(Scaled(factor)) < 3.0) factor *= 1.01;
        var strong = Scaled(factor);
        var strongShare = Share(strong);
        output.WriteLine($"variant share {share:F2}, scaled {strongShare:F2}");
        Assert.InRange(strongShare, 3.0, 3.6);
        var set = ShippedSkills.BranchSets(skills).First(s => s.Any(k => k.Id == variant.Id));
        Assert.Contains(SkillFeel.DamageShareProblems(set.Select(s => s.Id == variant.Id ? strong : s).ToList(), chains, ShippedSkills.Feel()),
            l => l.StartsWith(variant.Id + "."));
    }

    /// <summary>Items shorten cooldowns up to their caps, and a Mythic variant brings its own windows: the chain search runs with each rarity's board.</summary>
    [Fact]
    public void With_every_rune_at_each_rarity_and_the_caps_no_chain_of_skills_and_the_dodge_passes_the_protected_ticks_cap()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        var effects = ShippedRunes.CapEffects();
        var runes = ShippedItems.RuneSkills();
        foreach (var set in ShippedSkills.BranchSets(skills))
            foreach (var rarity in Rarities.All)
            {
                var normal = ShippedRunes.AtRarity(set, rarity, runes).Where(s => !s.IsPassive).ToList();
                var run = SkillFeel.LongestProtected(normal, feel.MaxProtectedTicks * 2, ShippedSkills.Dodge(), feel.MaxSearchStates,
                    longPressTicks: ShippedSkills.Input().LongPressTicks, effects: effects);
                output.WriteLine($"{Name(set)}, runes {rarity}: {run}");
                Assert.True(run.Ticks <= feel.MaxProtectedTicks, $"{Name(set)}, runes {rarity}: {run}, over the cap of {feel.MaxProtectedTicks}");
            }
    }

    [Fact]
    public void With_every_rune_version_and_the_caps_every_protected_run_stays_under_the_cap_in_world_ticks()
    {
        var cap = ShippedSkills.Feel().MaxProtectedTicks;
        var effects = ShippedRunes.CapEffects();
        foreach (var (rarity, skill) in ShippedRunes.HitVersions())
        {
            var windows = new[] { skill.GuardWindow, skill.ProtectedSuperArmorWindow, skill.InvulnerableWindow }.Where(w => !w.IsEmpty).ToList();
            if (windows.Count == 0) continue;
            var span = new TickWindow(windows.Min(w => w.Start), windows.Max(w => w.End));
            foreach (var use in skill.AllVariants(effects))
            {
                var stretch = use.Hits.Where(h => h.Hit.Window.Start <= span.End && h.Hit.Window.End >= span.Start).Sum(h => h.Hit.HitStopTicks);
                var world = span.End - span.Start + 1 + stretch;
                Assert.True(world <= cap, $"{use.Name} with its {rarity} rune: {world} world ticks protected, over the cap of {cap}");
            }
        }
    }

    [Theory]
    [InlineData("midboss.tres")]
    [InlineData("boss.tres")]
    public void With_every_rune_at_each_rarity_and_the_caps_every_boss_attack_can_be_dodged(string file)
    {
        var (tuning, radius) = ShippedBossData.LoadBoss(file);
        var skills = ShippedSkills.Load(out _);
        var runes = ShippedItems.RuneSkills();
        foreach (var rarity in Rarities.All)
        {
            var rules = ShippedBossData.Rules(radius, ShippedRunes.AtRarity(skills, rarity, runes), ShippedRunes.CapEffects());
            var sanitized = tuning.Sanitized(rules, out var problems);
            Assert.Empty(problems);
            var clean = rules.Sanitized(out _);
            output.WriteLine($"{file} runes {rarity}: reaction {clean.EffectiveReactionTicks} ticks (dealt hit-stop {clean.DealtHitStopTicks}, commit lock {clean.CommitLockTicks})");
            foreach (var attack in sanitized.Brain.Attacks.Where(a => a.Zones.Count == 1))
            {
                var result = BossAvoidability.Check(attack, clean);
                Assert.True(result.IFrameable, $"{file} {attack.Id} with runes {rarity}: {BossAvoidability.Describe(attack, result, clean)}");
            }
        }
    }

    /// <summary>
    /// MP sustain's one-sided bound with the items at their caps, measured like the gear check (the strongest gear): the pool takes
    /// both max MP caps (gear's and the sets', one shared budget); the sets give all their bonuses or none, and each runed skill takes
    /// no rune or the rarity that lowers its drain the most, everything through the per-source caps. A full pool still empties
    /// within <see cref="SkillFeelTuning.MaxSustainedSecondsAtCap"/>.
    /// </summary>
    [Fact]
    public void With_runes_sets_and_gear_at_their_caps_a_full_pool_lasts_at_most_the_level_caps_bound()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        var mp = ShippedSkills.Mp();
        var catalog = ShippedItems.Catalog();
        var tuning = catalog.Tuning;
        var gear = ShippedItems.StrongestGearSum(catalog);
        var allSets = ShippedItems.Sets().Sets.Aggregate(ItemStats.None, (sum, set) => sum.Plus(set.BonusFor(RuneSetData.Pieces[^1])));
        foreach (var set in ShippedSkills.BranchSets(skills))
            foreach (var (setsName, sets) in new[] { ("no sets", ItemStats.None), ("every set", allSets) })
            {
                var runeStats = new Dictionary<string, ItemStats>(StringComparer.Ordinal);
                foreach (var rune in ShippedItems.Runes().Where(r => set.Any(s => s.Id == r.Rune!.SkillId)))
                {
                    var skillId = rune.Rune!.SkillId;
                    // Drain goes with (100 - MP cut) / (100 - cooldown cut): the choice with the lowest one lasts longest.
                    double Ratio(ItemStats stats)
                    {
                        var t = tuning.Capped(gear, sets, new Dictionary<string, ItemStats> { [skillId] = stats }, mp.MaxMp).For(skillId);
                        return (100.0 - t.SkillMpCostCutPercent) / (100.0 - t.SkillCooldownCutPercent);
                    }
                    runeStats[skillId] = Rarities.All.Select(rune.Rune.StatsAt).Prepend(ItemStats.None).MinBy(Ratio);
                }
                var totals = tuning.Capped(gear, sets, runeStats, mp.MaxMp);
                // One merged effect per skill, as SkillTree.UseEffectsFor merges them.
                var effects = set.Select(s => totals.For(s.Id) is var t
                    ? (SkillEffect)new ItemSkillEffect(t.SkillDamagePercent, t.SkillMpCostCutPercent, t.SkillCooldownCutPercent) { SkillId = s.Id } : null!).ToList();
                var pool = mp.MaxMp + ShippedSkills.Levels().MaxMpBonusAt(LevelTuning.LevelCap) + PassiveEffects.AtMaxRank(set).MaxMp + ShippedRunes.CapMaxMp();
                foreach (var r in SkillFeel.RotationDrains(set, pool, mp.RegenPerSecond, feel, effects))
                {
                    output.WriteLine($"{Name(set)}, {setsName}, rotation at {r.Name}: {r.DrainPerSecond:F1} MP/s - regen {mp.RegenPerSecond}, "
                        + $"a full pool of {pool} lasts {r.FullPoolSeconds:F2} s (bound {feel.MaxSustainedSecondsAtCap} s)");
                    Assert.True(r.FullPoolSeconds <= feel.MaxSustainedSecondsAtCap,
                        $"{Name(set)}, {setsName}, rotation at {r.Name}: a full pool of {pool} MP lasts {r.FullPoolSeconds:F2} s, over {feel.MaxSustainedSecondsAtCap} s");
                }
            }
    }

    /// <summary>
    /// The freeze search plays one board per branch, each runed skill at its version with the most hit-stop
    /// (<see cref="SoloFreezeVersions"/>). That stands for every other version only when it holds all of their freezing hits on the
    /// same ticks, with the same frames and windows: hits without hit-stop freeze nothing, and items change MP and cooldowns
    /// alike for every version.
    /// </summary>
    [Fact]
    public void The_freeze_searchs_rune_version_of_each_skill_holds_every_other_versions_freezing_hits()
    {
        var skills = ShippedSkills.Load(out _);
        var chosen = SoloFreezeVersions(skills);
        var runes = ShippedItems.RuneSkills();
        var compared = 0;
        foreach (var rune in ShippedItems.Runes())
        {
            var own = skills.Single(s => s.Id == rune.Rune!.SkillId);
            var pick = chosen[own.Id];
            var picked = pick.AllVariants().MaxBy(v => v.TotalHitStopTicks)!;
            foreach (var version in Rarities.All.Select(r => runes.SkillAt(rune.Id, r) ?? own))
            {
                var use = version.AllVariants().MaxBy(v => v.TotalHitStopTicks)!;
                Assert.Equal(use.Frames, picked.Frames);
                Assert.Equal((version.GuardWindow, version.SuperArmorWindow, version.InvulnerableWindow), (pick.GuardWindow, pick.SuperArmorWindow, pick.InvulnerableWindow));
                Assert.Equal((use.MpCost, use.CooldownTicks, use.Rank), (picked.MpCost, picked.CooldownTicks, picked.Rank));
                var left = picked.Hits.Where(h => h.Hit.HitStopTicks > 0).Select(h => (h.Hit.Window.Start, h.Hit.HitStopTicks)).ToList();
                foreach (var hit in use.Hits.Where(h => h.Hit.HitStopTicks > 0))
                    Assert.True(left.Remove((hit.Hit.Window.Start, hit.Hit.HitStopTicks)), $"{version.Id} {version.Rune?.Tag}: {hit.AttackId} isn't in the searched version");
                compared++;
            }
        }
        Assert.Equal(ShippedItems.Runes().Count * Rarities.Count, compared);
    }

    /// <summary>For each runed skill, the rune version whose use with the most hit-stop has the most (the highest rarity on a tie).</summary>
    public static Dictionary<string, SkillData> SoloFreezeVersions(IReadOnlyList<SkillData> skills)
    {
        var runes = ShippedItems.RuneSkills();
        var chosen = new Dictionary<string, SkillData>(StringComparer.Ordinal);
        foreach (var rune in ShippedItems.Runes())
        {
            var own = skills.Single(s => s.Id == rune.Rune!.SkillId);
            chosen[own.Id] = Rarities.All.Select(r => runes.SkillAt(rune.Id, r) ?? own)
                .Select((data, i) => (data, i, stop: data.AllVariants().Max(v => v.TotalHitStopTicks)))
                .OrderByDescending(x => x.stop).ThenByDescending(x => x.i).First().data;
        }
        return chosen;
    }

    private static string Name(IEnumerable<SkillData> set) =>
        set.Any(s => s.Section == SkillSection.BranchA) ? "base + branch A" : set.Any(s => s.Section == SkillSection.BranchB) ? "base + branch B" : "base";
}
