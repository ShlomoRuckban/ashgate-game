using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Items;

/// <summary>Runes that change a skill's hits (M6 plan, assumption 12): Rare and Epic changes, Mythic variants, their attack ids and the load-time rune check.</summary>
public class RuneEffectTests
{
    private const int Lots = 100;

    private static SkillData Clean(SkillData raw)
    {
        var skill = raw.Sanitized(out var problems);
        Assert.Empty(problems);
        return skill;
    }

    private static readonly SkillData Lunge = Clean(SkillSamples.Lunge);
    private static readonly SkillData Rise = Clean(SkillSamples.Rise);
    private static readonly SkillData Bulwark = Clean(SkillSamples.Bulwark);

    private static readonly SkillHit ExtraHit = SkillSamples.Hit(13, 13, 7);

    private static readonly SkillModifier ExtraHitChange = new() { ExtraHits = [ExtraHit] };

    /// <summary>The Rise's variant: its own frames and two launcher hits, same id, role, sequence and picks.</summary>
    private static SkillData RiseVariant => SkillSamples.Rise with
    {
        Frames = SkillSamples.Rise.Frames with { StartupTicks = 6, ActiveTicks = 8, RecoveryTicks = 20 },
        Hits = [SkillSamples.Hit(6, 8, 12, AttackKind.Launcher), SkillSamples.Hit(10, 13, 14, AttackKind.Launcher)],
    };

    private static ItemData RuneItem(string id, string skillId, SkillModifier? rare = null, SkillModifier? epic = null, SkillData? variant = null) => new()
    {
        Id = id, Name = id, Kind = ItemKind.Rune,
        Rune = new RuneData
        {
            SkillId = skillId, SetId = "set.test", Stats = [new ItemStats { SkillDamagePercent = 5 }],
            Changes = [null, null, rare, epic], Variant = variant,
        },
    };

    private static readonly ItemData[] Runes =
    [
        RuneItem("rune.lunge_edge", "warrior.lunge", rare: ExtraHitChange, epic: new SkillModifier { ExtraHits = [ExtraHit], HitboxScale = 1.5f }),
        RuneItem("rune.rise_storm", "warrior.rise", rare: new SkillModifier { LaunchHeightFactorAdd = 0.2f }, variant: RiseVariant),
    ];

    private sealed record Setup(RuneBoard Board, SkillTree Tree, RuneSkills Runes)
    {
        public int Place(string definitionId, Rarity rarity)
        {
            Assert.True(Board.Inventory.Catalog.TryGet(definitionId, out var definition));
            var item = Board.Inventory.Ids.Issue(definition, rarity);
            Assert.True(Board.Inventory.TryAdd(item).Done);
            var slot = Board.Inventory.Slots.ToList().FindIndex(s => s?.Id == item.Id);
            Assert.Equal(ItemRefusal.None, Board.TryPlace(slot, runActive: false, out var boardSlot));
            return boardSlot;
        }

        /// <summary>What the player will do on every board, tree or level change.</summary>
        public void Apply() => Tree.SetRunes(Runes.For(Board.Effects(Tree.IsLearned)));

        public ResolvedSkill Use(string skillId)
        {
            Assert.True(Tree.TryResolve(skillId, out var use));
            return use;
        }
    }

    private static Setup New()
    {
        var catalog = new ItemCatalog(Runes);
        Assert.Empty(catalog.Problems);
        var sets = new RuneSetCatalog([new RuneSetData { Id = "set.test", Name = "Test", Bonuses = [null, null, null, null] }]);
        SkillData[] skills = [Lunge, Rise, Bulwark];
        var runes = new RuneSkills(catalog, sets, skills);
        Assert.Empty(runes.Problems);
        var tree = new SkillTree(new SkillTreeData { Entries = [.. skills.Select(s => new SkillTreeEntry { SkillId = s.Id })] }, skills);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(Lunge.Id, Lots, Lots));
        return new Setup(new RuneBoard(new Inventory(catalog, new ItemIdAuthority()), sets, 10), tree, runes);
    }

    [Fact]
    public void A_rare_rune_with_an_extra_hit_adds_exactly_that_hit_with_its_own_id_and_leaves_other_skills_alone()
    {
        var s = New();
        var before = s.Use(Lunge.Id);
        var rise = s.Use(Rise.Id);
        s.Place("rune.lunge_edge", Rarity.Rare);
        s.Apply();

        var after = s.Use(Lunge.Id);
        Assert.Equal(before.Hits, after.Hits.Take(before.Hits.Count));
        var added = Assert.Single(after.Hits.Skip(before.Hits.Count));
        Assert.Equal("warrior.lunge+rune.lunge_edge.rare.h1", added.AttackId);
        Assert.Equal(ExtraHit.Damage, added.Hit.Damage);
        Assert.Equal(ExtraHit.Window, added.Hit.Window);
        Assert.Equal((before.MpCost, before.CooldownTicks, before.Frames), (after.MpCost, after.CooldownTicks, after.Frames));
        // The other skill resolves as before: same hits, ids and numbers.
        Assert.Equal(rise.Hits, s.Use(Rise.Id).Hits);
        Assert.Equal((rise.MpCost, rise.CooldownTicks), (s.Use(Rise.Id).MpCost, s.Use(Rise.Id).CooldownTicks));
    }

    [Theory]
    [InlineData(Rarity.Common, false)]
    [InlineData(Rarity.Uncommon, false)]
    [InlineData(Rarity.Rare, true)]
    public void Only_rare_and_up_change_the_hits(Rarity rarity, bool changes)
    {
        var s = New();
        var plain = s.Use(Lunge.Id).Hits.Count;
        s.Place("rune.lunge_edge", rarity);
        s.Apply();
        Assert.Equal(plain + (changes ? 1 : 0), s.Use(Lunge.Id).Hits.Count);
    }

    [Fact]
    public void An_epic_change_replaces_the_rare_one_and_a_rune_change_applies_after_the_picks()
    {
        var change = new SkillModifier { ExtraHits = [ExtraHit], HitboxScale = 1.5f, LaunchHeightFactorAdd = 0.2f, PullIn = new PullInChange(1.2f, 2f) };
        var runed = Lunge.WithRune("rune.x.epic", Lunge.SanitizedRuneChange(change, "test", line => Assert.Fail(line)));
        var plain = Lunge.Resolve(3, "wide");
        var use = runed.Resolve(3, "wide");
        // The pick's 1.5 and the rune's 1.5 multiply; the rune's pull wins.
        Assert.Equal(plain.Hits[0].Hit.HitboxSize.X * 1.5f, use.Hits[0].Hit.HitboxSize.X, 3);
        Assert.Equal(KnockbackMode.PullIn, use.Hits[0].Hit.Mode);
        Assert.Equal(plain.Hits.Count + 1, use.Hits.Count);
        Assert.Equal("warrior.lunge+rune.x.epic.h1", use.Hits[^1].AttackId);
    }

    [Fact]
    public void A_mythic_rune_resolves_its_skill_from_the_variant_and_removing_it_restores_the_skill()
    {
        var s = New();
        var plain = s.Use(Rise.Id);
        var slot = s.Place("rune.rise_storm", Rarity.Mythic);
        s.Apply();

        var use = s.Use(Rise.Id);
        Assert.Equal(6, use.Frames.StartupTicks);
        Assert.Equal(["warrior.rise+rune.rise_storm.mythic.h1", "warrior.rise+rune.rise_storm.mythic.h2"], use.Hits.Select(h => h.AttackId));
        Assert.Equal((plain.MpCost, plain.CooldownTicks), (use.MpCost, use.CooldownTicks));
        Assert.Equal(Rise.Sequence, use.Data.Sequence);

        Assert.Equal(ItemRefusal.None, s.Board.TryRemove(slot, runActive: false));
        s.Apply();
        var back = s.Use(Rise.Id);
        Assert.Equal(plain.Hits, back.Hits);
        Assert.Equal(plain.Frames, back.Frames);
    }

    [Fact]
    public void A_rune_counts_only_while_its_skill_is_learned()
    {
        var s = New();
        var tree = new SkillTree(new SkillTreeData { Entries = [new SkillTreeEntry { SkillId = Lunge.Id }] }, [Lunge]);
        var setup = s with { Tree = tree };
        setup.Place("rune.lunge_edge", Rarity.Rare);
        setup.Apply();
        Assert.Empty(tree.Runes);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(Lunge.Id, Lots, Lots));
        setup.Apply();
        Assert.Single(tree.Runes);
    }

    [Fact]
    public void Setting_the_runes_drops_the_cached_snapshots_and_setting_them_again_changes_nothing()
    {
        var s = New();
        var plain = s.Use(Lunge.Id);
        s.Place("rune.lunge_edge", Rarity.Rare);
        var revision = s.Tree.Revision;
        s.Apply();
        Assert.Equal(revision + 1, s.Tree.Revision);
        var runed = s.Use(Lunge.Id);
        Assert.NotSame(plain, runed);
        s.Apply();
        Assert.Equal(revision + 1, s.Tree.Revision);
        Assert.Same(runed, s.Use(Lunge.Id));
    }

    [Fact]
    public void The_tree_leaves_out_rune_data_for_another_skill_or_a_skill_it_lacks()
    {
        var s = New();
        var runed = s.Runes.SkillAt("rune.lunge_edge", Rarity.Rare)!;
        s.Tree.SetRunes(new Dictionary<string, SkillData> { [Rise.Id] = runed, ["warrior.ghost"] = runed with { Id = "warrior.ghost" } });
        Assert.Empty(s.Tree.Runes);
    }

    [Fact]
    public void Ids_are_unique_and_stable_across_ranks_picks_and_runes()
    {
        var runes = New().Runes;
        foreach (var skill in new[] { Lunge, Rise })
        {
            var versions = new List<SkillData> { skill };
            foreach (var rarity in Rarities.All)
                foreach (var item in Runes)
                    if (runes.SkillAt(item.Id, rarity) is { } data && data.Id == skill.Id) versions.Add(data);
            Assert.True(versions.Count > 2, skill.Id);
            // Each id stands for one set of data, across every version of the skill.
            var definitions = versions.SelectMany(v => v.HitDefinitions()).GroupBy(h => h.AttackId).ToList();
            Assert.All(definitions, g => Assert.Single(g.Select(h => h.Hit).Distinct()));
            foreach (var version in versions)
            {
                var ids = version.HitDefinitions().Select(h => h.AttackId).ToList();
                Assert.Equal(ids.Count, ids.Distinct().Count());
                // Every use, at every rank and pick, uses only ids the version defines, with the definition's live ticks.
                var byId = version.HitDefinitions().ToDictionary(h => h.AttackId);
                foreach (var use in version.AllVariants())
                    Assert.All(use.Hits, h => Assert.Equal(byId[h.AttackId].Hit.Window, h.Hit.Window));
            }
        }
        // A rune's ids never look like a skill's own: skill and item ids can't hold the separator.
        Assert.False(SkillData.HitId("warrior.lunge", 1).Contains(SkillRune.Separator));
        Assert.False(ItemData.IsValidId("rune+x"));
        Assert.Equal(new SkillData().Id, (SkillSamples.Lunge with { Id = "warrior.a+b" }).Sanitized(out _).Id);
    }

    [Fact]
    public void A_variant_with_another_sequence_is_refused()
    {
        var lines = new List<string>();
        Assert.Null(Rise.SanitizedVariant(RiseVariant with { Sequence = InputSequence.Parse("W+L") }, "rune.x.mythic", "test", lines.Add));
        Assert.Contains(lines, l => l.Contains("sequence") && l.EndsWith("refused"));
    }

    public static TheoryData<string, SkillData, string> Refused => new()
    {
        { "another id", RiseVariant with { Id = "warrior.other" }, "id" },
        { "another role", RiseVariant with { Role = SkillRole.Normal, Sequence = null }, "role" },
        { "not slottable", RiseVariant with { Slottable = false }, "Slottable" },
        { "other picks", RiseVariant with { Milestones = [] }, "milestone picks" },
        { "another max rank", RiseVariant with { MaxRank = 4 }, "MaxRank" },
        { "another MP cost", RiseVariant with { MpCost = 5 }, "MP costs and cooldowns" },
        { "another cooldown at a rank", RiseVariant with { Ranks = [.. RiseVariant.Ranks, new SkillRank { CooldownTicks = 60 }] }, "MP costs and cooldowns" },
    };

    /// <summary>Rise's S+LMB sequence keeps it on the ground, so the start is checked on a skill without a sequence.</summary>
    [Fact]
    public void A_variant_with_another_start_is_refused()
    {
        var skill = Rise with { Role = SkillRole.Normal, Sequence = null };
        var lines = new List<string>();
        Assert.NotNull(skill.SanitizedVariant(RiseVariant with { Role = SkillRole.Normal, Sequence = null }, "rune.x.mythic", "test", _ => { }));
        Assert.Null(skill.SanitizedVariant(RiseVariant with { Role = SkillRole.Normal, Sequence = null, StartsOn = SkillStart.Air }, "rune.x.mythic", "test", lines.Add));
        Assert.Contains(lines, l => l.Contains("starts") && l.EndsWith("refused"));
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_variant_that_changes_what_the_skill_is_is_refused(string name, SkillData variant, string why)
    {
        var lines = new List<string>();
        Assert.Null(Rise.SanitizedVariant(variant, "rune.x.mythic", name, lines.Add));
        Assert.Contains(lines, l => l.Contains(why) && l.EndsWith("refused"));
    }

    [Fact]
    public void A_rune_change_keeps_only_hits_launch_pull_and_larger_hitboxes()
    {
        var lines = new List<string>();
        var change = Lunge.SanitizedRuneChange(new SkillModifier
        {
            DamagePercent = 50, CooldownTicks = -100, MpCost = -10, LungeDistance = 2f, LaunchHeightFactorAdd = -0.3f, HitboxScale = 0.5f,
            ExtraHits = [SkillSamples.Hit(30, 31, 5)],
        }, "test", lines.Add);
        Assert.Equal((0, 0, 0, 0f, 0f, 1f), (change.DamagePercent, change.CooldownTicks, change.MpCost, change.LungeDistance, change.LaunchHeightFactorAdd, change.HitboxScale));
        // The extra hit is moved inside the skill's active ticks (8 to 13).
        Assert.True(change.ExtraHits[0].Window.End <= Lunge.ActiveTicks.End, $"{change.ExtraHits[0].Window}");
        Assert.True(lines.Count >= 6, string.Join("\n", lines));
    }

    [Fact]
    public void A_rune_change_with_too_many_hits_is_cut_at_the_hit_limit()
    {
        var lines = new List<string>();
        var room = Lunge.Limits.MaxHits - Lunge.MostHits;
        var change = Lunge.SanitizedRuneChange(new SkillModifier { ExtraHits = [.. Enumerable.Repeat(ExtraHit, room + 3)] }, "test", lines.Add);
        Assert.Equal(room, change.ExtraHits.Count);
        Assert.Contains(lines, l => l.Contains($"keeping {room}"));
    }

    [Fact]
    public void The_rune_check_names_unknown_skills_and_sets_and_passives()
    {
        var catalog = new ItemCatalog(
        [
            RuneItem("rune.ghost", "warrior.ghost"),
            RuneItem("rune.tough", "warrior.toughness") ,
            RuneItem("rune.stray", "warrior.lunge") with { Rune = RuneItem("rune.stray", "warrior.lunge").Rune! with { SetId = "set.none" } },
            RuneItem("rune.ult", "warrior.ult", rare: ExtraHitChange),
            RuneItem("rune.dash", "warrior.dash", rare: ExtraHitChange),
        ]);
        var ultimate = Lunge with { Id = "warrior.ult", Role = SkillRole.Ultimate };
        var movement = Lunge with { Id = "warrior.dash", Role = SkillRole.Movement };
        var runes = new RuneSkills(catalog, new RuneSetCatalog([new RuneSetData { Id = "set.test", Bonuses = [null, null, null, null] }]),
            [Lunge, Clean(SkillSamples.Toughness), ultimate, movement]);
        Assert.Contains(runes.Problems, l => l.StartsWith("rune.ghost") && l.Contains("names no skill"));
        Assert.Contains(runes.Problems, l => l.StartsWith("rune.tough") && l.Contains("passive"));
        Assert.Contains(runes.Problems, l => l.StartsWith("rune.stray") && l.Contains("names no rune set"));
        Assert.Contains(runes.Problems, l => l.StartsWith("rune.ult") && l.Contains("ultimate skill"));
        Assert.Contains(runes.Problems, l => l.StartsWith("rune.dash") && l.Contains("movement skill"));
        Assert.Null(runes.SkillAt("rune.ult", Rarity.Rare));
        Assert.Null(runes.SkillAt("rune.dash", Rarity.Rare));
    }

    [Fact]
    public void A_mythic_rune_without_a_variant_keeps_the_epic_change_and_a_refused_variant_does_too()
    {
        var catalog = new ItemCatalog([RuneItem("rune.a", "warrior.lunge", rare: ExtraHitChange), RuneItem("rune.b", "warrior.rise", rare: new SkillModifier { LaunchHeightFactorAdd = 0.1f }, variant: RiseVariant with { Sequence = null })]);
        var runes = new RuneSkills(catalog, new RuneSetCatalog([new RuneSetData { Id = "set.test", Bonuses = [null, null, null, null] }]), [Lunge, Rise]);
        Assert.Equal(ExtraHitChange.ExtraHits.Count, runes.SkillAt("rune.a", Rarity.Mythic)!.Rune!.Change!.ExtraHits.Count);
        Assert.Equal(0.1f, runes.SkillAt("rune.b", Rarity.Mythic)!.Rune!.Change!.LaunchHeightFactorAdd);
        Assert.Contains(runes.Problems, l => l.StartsWith("rune.b") && l.EndsWith("refused"));
        Assert.Null(runes.SkillAt("rune.a", Rarity.Uncommon));
    }

    [Fact]
    public void Rune_changes_at_other_rarities_are_dropped_at_load()
    {
        var item = RuneItem("rune.a", "warrior.lunge") with { };
        item = item with { Rune = item.Rune! with { Changes = [ExtraHitChange, null, null, null, ExtraHitChange, ExtraHitChange] } };
        Assert.True(item.TrySanitize(null, out var clean, out var problems));
        Assert.All(clean.Rune!.Changes, c => Assert.Null(c));
        Assert.Equal(3, problems.Count);
    }
}
