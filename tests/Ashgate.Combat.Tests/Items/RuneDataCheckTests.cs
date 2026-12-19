using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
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
/// with every rarity of every shipped rune and the items at their caps (<see cref="ShippedRunes"/>). Each check also runs once on
/// rune data shaped to break it and must fail there. The freeze budget's search (<c>SoloFreezeDensityTests</c>), the ultimate
/// safety check (<c>UltimateBossSafetyTests</c>) and the Wrath bound (<c>WrathFeelDataTests</c>) run with runes in their own files.
/// </summary>
public class RuneDataCheckTests(ITestOutputHelper output)
{
    private const string StormRune = "rune.whirl_storm";
    private const string FlurryRune = "rune.cuts_flurry";

    [Fact]
    public void The_runes_and_sets_load_and_pass_the_rune_check_without_a_line()
    {
        ShippedItems.Catalog(out var problems);
        Assert.Empty(problems);
        var sets = ShippedItems.Sets();
        Assert.Empty(sets.Problems);
        Assert.Empty(ShippedItems.RuneSkills().Problems);
        Assert.Equal(2, sets.Sets.Count);
        Assert.NotEmpty(ShippedItems.Runes());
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

    /// <summary>Every rarity does something; a Mythic without a variant has stats above its Epic, so it is never a copy.</summary>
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
            else
                Assert.True(data.StatsAt(Rarity.Mythic).IsAtLeast(data.StatsAt(Rarity.Epic)) && data.StatsAt(Rarity.Mythic) != data.StatsAt(Rarity.Epic),
                    $"{rune.Id}: a Mythic without a variant must have stats above its Epic");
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

    /// <summary>The branch choice is final, so a set whose runes are split over the base and both branches may never reach a bonus.</summary>
    [Fact]
    public void Every_set_reaches_at_least_its_three_piece_bonus_in_some_branchs_skill_set()
    {
        foreach (var line in SetReachProblems(ShippedItems.Runes(), ShippedItems.Sets(), output.WriteLine)) Assert.Fail(line);
    }

    [Fact]
    public void A_set_split_over_the_base_and_both_branches_fails_the_reach_check()
    {
        var split = ShippedItems.Runes().Where(r => r.Rune!.SetId != "set.ember_vow"
            || r.Rune.SkillId is "warrior.side_swing" or "warrior.heaving_stomp" or "warrior.rapid_cuts").ToList();
        Assert.Contains(SetReachProblems(split, ShippedItems.Sets(), _ => { }), l => l.StartsWith("set.ember_vow"));
    }

    private static List<string> SetReachProblems(IReadOnlyList<ItemData> runes, RuneSetCatalog sets, Action<string> log)
    {
        var branches = ShippedSkills.BranchSets(ShippedSkills.Load(out _));
        var problems = new List<string>();
        foreach (var set in sets.Sets)
        {
            var counts = branches.Select(b => runes.Count(r => r.Rune!.SetId == set.Id && b.Any(s => s.Id == r.Rune.SkillId))).ToList();
            log($"{set.Id}: {string.Join(", ", counts)} pieces per branch");
            if (counts.Max() < RuneSetData.Pieces[0]) problems.Add($"{set.Id}: at most {counts.Max()} pieces in any branch, under {RuneSetData.Pieces[0]}");
        }
        return problems;
    }

    /// <summary>
    /// A set's bonuses plus its strongest Common or Uncommon stat rune stay at or under the rune cap per kind, so
    /// the rune still moves the number; and with its strongest rune at any rarity (a Mythic's 1 to 2 points above Epic included).
    /// </summary>
    [Fact]
    public void Each_sets_bonuses_plus_its_strongest_rune_stay_under_the_rune_cap()
    {
        // Per set only, by choice: a full 9-rune board (6 Iron Oath + 3 Ember Vow, base + A) gives set damage 8, and with a Mythic
        // damage rune (8) caps at 15, losing 1 point. Accepted: the Mythic still adds 7.
        foreach (var line in SetCapProblems(ShippedItems.Sets(), ShippedItems.Runes(), output.WriteLine)) Assert.Fail(line);
    }

    [Fact]
    public void A_set_bonus_that_leaves_its_runes_no_room_fails_the_set_cap_check()
    {
        var sets = ShippedItems.LoadSetsRaw().Select(s => s.Id != "set.iron_oath" ? s
            : s with { Bonuses = [.. s.Bonuses.Take(2), new ItemStats { SkillDamagePercent = 9 }, .. s.Bonuses.Skip(3)] });
        Assert.Contains(SetCapProblems(new RuneSetCatalog(sets), ShippedItems.Runes(), _ => { }), l => l.StartsWith("set.iron_oath damage"));
    }

    private static List<string> SetCapProblems(RuneSetCatalog sets, IReadOnlyList<ItemData> runeItems, Action<string> log)
    {
        var cap = ShippedItems.Tuning().RunePercentCap;
        var problems = new List<string>();
        foreach (var set in sets.Sets)
        {
            var bonus = set.BonusFor(RuneSetData.Pieces[^1]);
            var runes = runeItems.Where(r => r.Rune!.SetId == set.Id).ToList();
            if (runes.Count == 0) problems.Add($"{set.Id} has no runes");
            foreach (var (kind, pick) in new (string, Func<ItemStats, int>)[]
                     { ("damage", s => s.SkillDamagePercent), ("MP cost cut", s => s.SkillMpCostCutPercent), ("cooldown cut", s => s.SkillCooldownCutPercent) })
            {
                var low = runes.Select(r => pick(r.Rune!.StatsAt(Rarity.Uncommon))).DefaultIfEmpty(0).Max();
                var any = runes.SelectMany(r => Rarities.All.Select(x => pick(r.Rune!.StatsAt(x)))).DefaultIfEmpty(0).Max();
                log($"{set.Id} {kind}: bonuses {pick(bonus)} + strongest low-tier rune {low} = {pick(bonus) + low}, + strongest rune {any} = {pick(bonus) + any} (cap {cap})");
                if (pick(bonus) + any > cap) problems.Add($"{set.Id} {kind}: bonuses {pick(bonus)} + rune {any} over the rune cap {cap}");
            }
        }
        return problems;
    }

    /// <summary>
    /// Runes have their own rarity weights wherever they drop, with Mythic above 0 and at 1% or less, so Mythic runes stay very
    /// rare (design.md) yet can drop wherever runes do; and every rune drops somewhere.
    /// </summary>
    [Fact]
    public void Runes_drop_with_their_own_rarity_weights_and_mythic_runes_stay_very_rare()
    {
        var tables = DropTables();
        foreach (var line in DropProblems(tables, output.WriteLine)) Assert.Fail(line);
        // The bosses and the chests are where runes drop.
        Assert.Contains(tables, t => t.Name is "boss" && t.Table.Entries.Any(e => e!.ItemId.StartsWith("rune.")));
        Assert.Contains(tables, t => t.Name is "dungeon_chests" && t.Table.Entries.Any(e => e!.ItemId.StartsWith("rune.")));
    }

    [Fact]
    public void A_boss_dropping_mythic_runes_over_one_percent_fails_the_drop_check()
    {
        var tables = DropTables().Select(t => t.Name != "boss" ? t : (t.Name, t.Table with { RuneRarityWeights = [30, 35, 24, 10, 2] })).ToList();
        Assert.Contains(DropProblems(tables, _ => { }), l => l.StartsWith("boss: Mythic"));
    }

    [Fact]
    public void A_boss_that_never_drops_mythic_runes_fails_the_drop_check()
    {
        var tables = DropTables().Select(t => t.Name != "boss" ? t : (t.Name, t.Table with { RuneRarityWeights = [30, 35, 24, 10, 0] })).ToList();
        Assert.Contains(DropProblems(tables, _ => { }), l => l == "boss: Mythic runes can't drop (weight 0)");
    }

    private static List<(string Name, DropTable Table)> DropTables() =>
        [.. ShippedItems.EnemyTables().Where(t => t.Value is not null).Select(t => (t.Key, t.Value!)), .. ShippedItems.ChestTables().Select(t => (t.Key, t.Value))];

    private static List<string> DropProblems(List<(string Name, DropTable Table)> tables, Action<string> log)
    {
        var catalog = ShippedItems.Catalog();
        var problems = new List<string>();
        var dropped = new HashSet<string>();
        foreach (var (name, raw) in tables)
        {
            var table = raw.Sanitized(catalog, name, out var lines);
            problems.AddRange(lines);
            var runes = table.Entries.Where(e => e!.Weight > 0 && catalog.TryGet(e.ItemId, out var item) && item.Kind == ItemKind.Rune).Select(e => e!.ItemId).ToList();
            if (runes.Count == 0) continue;
            dropped.UnionWith(runes);
            if (table.RuneRarityWeights.Count != Rarities.Count)
            {
                problems.Add($"{name}: runes drop without their own rarity weights");
                continue;
            }
            var share = (double)table.RuneRarityWeights[(int)Rarity.Mythic] / table.RuneRarityWeights.Sum();
            log($"{name}: {runes.Count} runes, Mythic share {share:P1}");
            if (share > 0.01) problems.Add($"{name}: Mythic runes are {share:P1} of rune drops, over 1%");
            if (table.RuneRarityWeights[(int)Rarity.Mythic] <= 0) problems.Add($"{name}: Mythic runes can't drop (weight 0)");
        }
        foreach (var rune in ShippedItems.Runes().Where(r => !dropped.Contains(r.Id))) problems.Add($"{rune.Id} drops nowhere");
        return problems;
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
        Assert.True(checkedVersions >= 3 * ShippedItems.Runes().Count, $"only {checkedVersions} versions checked");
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

    /// <summary>
    /// A higher tier never loses a lower tier's change: Epic's change holds Rare's (hitbox scale and launch at least as big, a
    /// pull kept and at least as far, every extra hit kept), and so does a Mythic without a variant over Epic.
    /// </summary>
    [Fact]
    public void Rune_tiers_never_lose_a_lower_tiers_change()
    {
        foreach (var line in TierProblems(ShippedItems.RuneSkills(), ShippedItems.Runes())) Assert.Fail(line);
    }

    [Fact]
    public void An_epic_that_swaps_rares_change_for_another_fails_the_tier_check()
    {
        var (_, runes, items) = ShippedRunes.WithRunes(i => i.Id != "rune.lunge_reach" ? i
            : i with { Rune = i.Rune! with { Changes = [null, null, i.Rune.Changes[2], new SkillModifier { Id = "rune", PullIn = new PullInChange(1f, 1.5f) }] } });
        Assert.Contains(TierProblems(runes, items), l => l.StartsWith("rune.lunge_reach Epic"));
    }

    private static List<string> TierProblems(RuneSkills runes, IReadOnlyList<ItemData> items)
    {
        var problems = new List<string>();
        foreach (var rune in items)
        {
            var steps = new[] { Rarity.Rare, Rarity.Epic, Rarity.Mythic }.Select(r => (Rarity: r, Change: runes.SkillAt(rune.Id, r)?.Rune?.Change))
                .Where(s => s.Change is not null).ToList();
            for (var i = 1; i < steps.Count; i++)
            {
                var (low, high) = (steps[i - 1].Change!, steps[i].Change!);
                var name = $"{rune.Id} {steps[i].Rarity}";
                if (high.HitboxScale < low.HitboxScale) problems.Add($"{name}: hitbox scale {high.HitboxScale} under {steps[i - 1].Rarity}'s {low.HitboxScale}");
                if (high.LaunchHeightFactorAdd < low.LaunchHeightFactorAdd) problems.Add($"{name}: launch {high.LaunchHeightFactorAdd} under {low.LaunchHeightFactorAdd}");
                if (low.PullIn is { } pull && (high.PullIn is not { } kept || kept.Distance < pull.Distance)) problems.Add($"{name}: loses the lower tier's pull");
                var left = high.ExtraHits.ToList();
                if (low.ExtraHits.Any(h => !left.Remove(h))) problems.Add($"{name}: loses an extra hit of the lower tier");
            }
        }
        return problems;
    }

    /// <summary>
    /// A Mythic variant is a major change and at least as strong as Epic: at every rank and pick, each of its hits is at least as
    /// big as Epic's hit of the same number, and pulls at least as far wherever Epic's pulls.
    /// </summary>
    [Fact]
    public void A_mythic_variants_hitboxes_and_pulls_are_at_least_epics_at_every_rank_and_pick()
    {
        foreach (var line in MythicProblems(ShippedItems.RuneSkills(), ShippedItems.Runes())) Assert.Fail(line);
    }

    [Fact]
    public void A_mythic_variant_with_smaller_hitboxes_than_epic_fails_the_mythic_check()
    {
        var (_, runes, items) = ShippedRunes.WithRunes(i => i.Id != StormRune ? i : i with
        {
            Rune = i.Rune! with { Variant = i.Rune.Variant! with { Hits = i.Rune.Variant.Hits.Select(h => h with { HitboxSize = h.HitboxSize * 0.8f }).ToList() } },
        });
        Assert.Contains(MythicProblems(runes, items), l => l.StartsWith(StormRune));
    }

    private static List<string> MythicProblems(RuneSkills runes, IReadOnlyList<ItemData> items)
    {
        static string Number(string attackId) => attackId[(attackId.LastIndexOf(".h", StringComparison.Ordinal) + 2)..];
        var problems = new List<string>();
        var variants = 0;
        foreach (var rune in items)
        {
            if (runes.SkillAt(rune.Id, Rarity.Mythic) is not { Rune.Change: null } mythic || runes.SkillAt(rune.Id, Rarity.Epic) is not { } epic) continue;
            variants++;
            var epicUses = epic.AllVariants().ToDictionary(v => v.Name);
            foreach (var use in mythic.AllVariants())
            {
                if (!epicUses.TryGetValue(use.Name, out var epicUse))
                {
                    problems.Add($"{rune.Id}: Epic has no use {use.Name}");
                    continue;
                }
                if (use.Hits.Count < epicUse.Hits.Count) problems.Add($"{rune.Id} {use.Name}: {use.Hits.Count} hits, Epic {epicUse.Hits.Count}");
                var byNumber = use.Hits.GroupBy(h => Number(h.AttackId)).ToDictionary(g => g.Key, g => g.First().Hit);
                foreach (var hit in epicUse.Hits.Where(h => !h.AttackId.Contains(SkillRune.Separator)))
                {
                    if (!byNumber.TryGetValue(Number(hit.AttackId), out var mine))
                    {
                        problems.Add($"{rune.Id} {use.Name}: no hit for Epic's {hit.AttackId}");
                        continue;
                    }
                    var (a, b) = (mine.HitboxSize, hit.Hit.HitboxSize);
                    if (a.X < b.X - 1e-4f || a.Y < b.Y - 1e-4f || a.Z < b.Z - 1e-4f) problems.Add($"{rune.Id} {use.Name}: hit {Number(hit.AttackId)} hitbox {a}, Epic's {b}");
                    if (hit.Hit.Mode == KnockbackMode.PullIn && (mine.Mode != KnockbackMode.PullIn || mine.KnockbackDistance < hit.Hit.KnockbackDistance - 1e-4f))
                        problems.Add($"{rune.Id} {use.Name}: hit {Number(hit.AttackId)} pulls less than Epic's");
                }
            }
        }
        if (variants == 0) problems.Add("no Mythic variant to compare");
        return problems;
    }

    /// <summary>Items shorten cooldowns up to their caps, and a Mythic variant brings its own windows: the chain search runs with each rarity's board.</summary>
    [Fact]
    public void With_every_rune_at_each_rarity_and_the_caps_no_chain_of_skills_and_the_dodge_passes_the_protected_ticks_cap()
    {
        foreach (var line in ProtectedChainProblems(ShippedItems.RuneSkills(), ShippedItems.Runes(), output.WriteLine)) Assert.Fail(line);
    }

    [Fact]
    public void A_mythic_variant_guarded_for_its_whole_use_fails_the_protected_chain_check()
    {
        var (_, runes, items) = ShippedRunes.WithRunes(i => i.Id != StormRune ? i
            : i with { Rune = i.Rune! with { Variant = i.Rune.Variant! with { GuardWindow = new TickWindow(0, i.Rune.Variant.Frames.TotalTicks - 1) } } });
        Assert.NotEmpty(ProtectedChainProblems(runes, items, _ => { }));
    }

    private static List<string> ProtectedChainProblems(RuneSkills runes, IReadOnlyList<ItemData> items, Action<string> log)
    {
        var feel = ShippedSkills.Feel();
        var problems = new List<string>();
        foreach (var set in ShippedSkills.BranchSets(ShippedSkills.Load(out _)))
            foreach (var rarity in Rarities.All)
            {
                var normal = ShippedRunes.AtRarity(set, rarity, runes, items).Where(s => !s.IsPassive).ToList();
                var run = SkillFeel.LongestProtected(normal, feel.MaxProtectedTicks * 2, ShippedSkills.Dodge(), feel.MaxSearchStates,
                    longPressTicks: ShippedSkills.Input().LongPressTicks, effects: ShippedRunes.CapEffects());
                log($"{Name(set)}, runes {rarity}: {run}");
                if (run.Ticks > feel.MaxProtectedTicks) problems.Add($"{Name(set)}, runes {rarity}: {run}, over the cap of {feel.MaxProtectedTicks}");
            }
        return problems;
    }

    [Fact]
    public void With_every_rune_version_and_the_caps_every_protected_run_stays_under_the_cap_in_world_ticks()
    {
        foreach (var line in ProtectedRunProblems(ShippedItems.RuneSkills(), ShippedItems.Runes())) Assert.Fail(line);
    }

    [Fact]
    public void A_long_mythic_variant_guarded_throughout_fails_the_protected_run_check()
    {
        var (_, runes, items) = ShippedRunes.WithRunes(i =>
        {
            if (i.Id != StormRune) return i;
            var variant = i.Rune!.Variant!;
            var frames = variant.Frames with { RecoveryTicks = variant.Frames.RecoveryTicks + 40 };
            return i with { Rune = i.Rune with { Variant = variant with { Frames = frames, GuardWindow = new TickWindow(0, frames.TotalTicks - 1) } } };
        });
        Assert.Contains(ProtectedRunProblems(runes, items), l => l.Contains("warrior.whirl"));
    }

    private static List<string> ProtectedRunProblems(RuneSkills runes, IReadOnlyList<ItemData> items)
    {
        var cap = ShippedSkills.Feel().MaxProtectedTicks;
        var effects = ShippedRunes.CapEffects();
        var problems = new List<string>();
        foreach (var (rarity, skill) in ShippedRunes.HitVersions(runes, items))
        {
            var windows = new[] { skill.GuardWindow, skill.ProtectedSuperArmorWindow, skill.InvulnerableWindow }.Where(w => !w.IsEmpty).ToList();
            if (windows.Count == 0) continue;
            var span = new TickWindow(windows.Min(w => w.Start), windows.Max(w => w.End));
            foreach (var use in skill.AllVariants(effects))
            {
                var stretch = use.Hits.Where(h => h.Hit.Window.Start <= span.End && h.Hit.Window.End >= span.Start).Sum(h => h.Hit.HitStopTicks);
                var world = span.End - span.Start + 1 + stretch;
                if (world > cap) problems.Add($"{use.Name} with its {rarity} rune: {world} world ticks protected, over the cap of {cap}");
            }
        }
        return problems;
    }

    [Theory]
    [InlineData("midboss.tres")]
    [InlineData("boss.tres")]
    public void With_every_rune_at_each_rarity_and_the_caps_every_boss_attack_can_be_dodged(string file)
    {
        foreach (var line in BossDodgeProblems(file, ShippedItems.RuneSkills(), ShippedItems.Runes(), output.WriteLine)) Assert.Fail(line);
    }

    /// <summary>A rune hit that freezes the player long enough eats the reaction time a boss attack leaves.</summary>
    [Theory]
    [InlineData("midboss.tres")]
    [InlineData("boss.tres")]
    public void A_rune_extra_hit_with_a_long_hit_stop_fails_the_boss_dodge_check(string file)
    {
        var (_, runes, items) = ShippedRunes.WithRunes(i => i.Id != FlurryRune ? i : i with
        {
            Rune = i.Rune! with
            {
                Changes = [null, null, i.Rune.Changes[2], i.Rune.Changes[3]! with { ExtraHits = i.Rune.Changes[3]!.ExtraHits.Select(h => h with { HitStopTicks = 20 }).ToList() }],
            },
        });
        Assert.NotEmpty(BossDodgeProblems(file, runes, items, _ => { }));
    }

    private static List<string> BossDodgeProblems(string file, RuneSkills runes, IReadOnlyList<ItemData> items, Action<string> log)
    {
        var (tuning, radius) = ShippedBossData.LoadBoss(file);
        var skills = ShippedSkills.Load(out _);
        var problems = new List<string>();
        foreach (var rarity in Rarities.All)
        {
            var rules = ShippedBossData.Rules(radius, ShippedRunes.AtRarity(skills, rarity, runes, items), ShippedRunes.CapEffects());
            var sanitized = tuning.Sanitized(rules, out var lines);
            problems.AddRange(lines.Select(l => $"{file} runes {rarity}: {l}"));
            var clean = rules.Sanitized(out _);
            log($"{file} runes {rarity}: reaction {clean.EffectiveReactionTicks} ticks (dealt hit-stop {clean.DealtHitStopTicks}, commit lock {clean.CommitLockTicks})");
            foreach (var attack in sanitized.Brain.Attacks.Where(a => a.Zones.Count == 1))
            {
                var result = BossAvoidability.Check(attack, clean);
                if (!result.IFrameable) problems.Add($"{file} {attack.Id} with runes {rarity}: {BossAvoidability.Describe(attack, result, clean)}");
            }
        }
        return problems;
    }

    /// <summary>
    /// MP sustain's one-sided bound over every item mix with runes and sets (<see cref="MpSustainSearch"/>): any gear per slot,
    /// every subset of the branch's runes (so every set piece count it can reach) at each rarity that could last longest, through
    /// the caps; the pool takes both max MP caps (gear's and the sets', one shared budget).
    /// </summary>
    [Fact]
    public void Mp_sustain_any_gear_subset_with_runes_and_sets_lasts_at_most_the_level_caps_bound()
    {
        foreach (var line in MpSustainProblems(ShippedItems.Catalog(), ShippedItems.Sets(), output.WriteLine)) Assert.Fail(line);
    }

    /// <summary>A rune that cuts MP costs without cutting cooldowns makes a pool last too long, and the search finds it.</summary>
    [Fact]
    public void A_rune_cutting_mp_costs_without_cooldowns_fails_the_mp_sustain_search()
    {
        var (catalog, _, _) = ShippedRunes.WithRunes(i => i with
        {
            Rune = i.Rune! with { Stats = Rarities.All.Select(_ => (ItemStats?)new ItemStats { SkillMpCostCutPercent = 15 }).ToList() },
        });
        Assert.NotEmpty(MpSustainProblems(catalog, ShippedItems.Sets(), output.WriteLine));
    }

    private static List<string> MpSustainProblems(ItemCatalog catalog, RuneSetCatalog sets, Action<string> log)
    {
        var bound = ShippedSkills.Feel().MaxSustainedSecondsAtCap;
        var problems = new List<string>();
        foreach (var set in ShippedSkills.BranchSets(ShippedSkills.Load(out _)))
        {
            // The rotation plays the skills' own data: rune versions keep their skill's MP costs, cooldowns and frames
            // (SanitizedVariant refuses other costs, and the freeze dominance test pins frames, MP and cooldown).
            var worst = MpSustainSearch.Search(set, withRunes: true, catalog, sets);
            log($"{Name(set)}, {worst.Mixes} item mixes; longest: {worst.Mix}, rotation at {worst.Drain.Name}: {worst.Drain.DrainPerSecond:F1} MP/s, "
                + $"a full pool of {worst.Pool} lasts {worst.Drain.FullPoolSeconds:F2} s (bound {bound} s)");
            if (worst.Drain.FullPoolSeconds > bound)
                problems.Add($"{Name(set)} with {worst.Mix}, rotation at {worst.Drain.Name}: a full pool of {worst.Pool} MP lasts {worst.Drain.FullPoolSeconds:F2} s, over {bound} s; "
                    + MpSustainSearch.PoolCause(catalog.Tuning, withRunes: true));
        }
        return problems;
    }

    /// <summary>
    /// The freeze search plays one board per branch, each runed skill at its version with the most hit-stop
    /// (<see cref="ShippedRunes.SoloFreezeVersions"/>). That stands for every other version only when it holds all of their freezing
    /// hits on the same ticks, with the same frames and windows: hits without hit-stop freeze nothing, and items change MP and
    /// cooldowns alike for every version.
    /// </summary>
    [Fact]
    public void The_freeze_searchs_rune_version_of_each_skill_holds_every_other_versions_freezing_hits()
    {
        foreach (var line in DominanceProblems(ShippedItems.RuneSkills(), ShippedItems.Runes())) Assert.Fail(line);
    }

    [Fact]
    public void A_mythic_variant_freezing_on_other_ticks_than_its_skill_fails_the_dominance_check()
    {
        var (_, runes, items) = ShippedRunes.WithRunes(i => i.Id != StormRune ? i : i with
        {
            Rune = i.Rune! with { Variant = i.Rune.Variant! with { Hits = [i.Rune.Variant.Hits[0] with { HitStopTicks = 2 }, .. i.Rune.Variant.Hits.Skip(1)] } },
        });
        Assert.Contains(DominanceProblems(runes, items), l => l.StartsWith("warrior.whirl"));
    }

    private static List<string> DominanceProblems(RuneSkills runes, IReadOnlyList<ItemData> items)
    {
        var skills = ShippedSkills.Load(out _);
        var chosen = ShippedRunes.SoloFreezeVersions(skills, runes, items);
        var problems = new List<string>();
        foreach (var rune in items)
        {
            var own = skills.Single(s => s.Id == rune.Rune!.SkillId);
            var pick = chosen[own.Id];
            var picked = pick.AllVariants().MaxBy(v => v.TotalHitStopTicks)!;
            foreach (var version in Rarities.All.Select(r => runes.SkillAt(rune.Id, r) ?? own))
            {
                var name = $"{version.Id} {version.Rune?.Tag ?? "(no rune)"}";
                var use = version.AllVariants().MaxBy(v => v.TotalHitStopTicks)!;
                if (use.Frames != picked.Frames) problems.Add($"{name}: other frames than the searched version");
                if ((version.GuardWindow, version.SuperArmorWindow, version.InvulnerableWindow) != (pick.GuardWindow, pick.SuperArmorWindow, pick.InvulnerableWindow))
                    problems.Add($"{name}: other protected windows than the searched version");
                if ((use.MpCost, use.CooldownTicks, use.Rank) != (picked.MpCost, picked.CooldownTicks, picked.Rank)) problems.Add($"{name}: other MP, cooldown or rank");
                var left = picked.Hits.Where(h => h.Hit.HitStopTicks > 0).Select(h => (h.Hit.Window.Start, h.Hit.HitStopTicks)).ToList();
                foreach (var hit in use.Hits.Where(h => h.Hit.HitStopTicks > 0))
                    if (!left.Remove((hit.Hit.Window.Start, hit.Hit.HitStopTicks))) problems.Add($"{name}: {hit.AttackId} isn't in the searched version");
            }
        }
        return problems;
    }

    private static string Name(IEnumerable<SkillData> set) =>
        set.Any(s => s.Section == SkillSection.BranchA) ? "base + branch A" : set.Any(s => s.Section == SkillSection.BranchB) ? "base + branch B" : "base";
}
