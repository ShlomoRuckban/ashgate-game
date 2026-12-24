using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

public class SkillTreeSanitizeTests
{
    private static IReadOnlyList<SkillData> Skills => SkillTreeTests.Skills;

    private static SkillTreeData Fix(SkillTreeData data, out List<string> problems) => data.Sanitized(Skills, out problems);

    private static readonly SkillTreeEntry[] BasicSet = [new() { SkillId = "warrior.rise" }, new() { SkillId = "warrior.bulwark" }];

    /// <summary>A tree of <paramref name="entries"/> plus the basic set at the end, so indices stay put.</summary>
    private static SkillTreeData Only(params SkillTreeEntry[] entries) => new() { Entries = [.. entries, .. BasicSet] };

    private static SkillTreeData With(params SkillTreeEntry[] extra) => SkillTreeTests.Data with { Entries = [.. SkillTreeTests.Data.Entries, .. extra] };

    [Fact]
    public void The_sample_tree_is_clean_and_sanitizing_it_again_finds_nothing()
    {
        var once = Fix(SkillTreeTests.Data, out var problems);
        Assert.Empty(problems);
        Assert.Equal(SkillTreeTests.Data.Entries, once.Entries);
        Fix(once, out var again);
        Assert.Empty(again);
    }

    [Fact]
    public void Branch_infos_drop_bad_entries_fix_bad_names_and_a_missing_branch_gets_its_default_name()
    {
        var data = SkillTreeTests.Data with
        {
            Branches =
            [
                new SkillBranchInfo { Section = SkillSection.BranchA, Name = "  Wall  ", Description = "hold", ShieldOnBack = false },
                null!,
                new SkillBranchInfo { Section = SkillSection.Base, Name = "Base" },
                new SkillBranchInfo { Section = SkillSection.BranchA, Name = "Again" },
            ],
        };
        var fixedData = Fix(data, out var problems);
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("branch 2 is empty"));
        Assert.Contains(problems, p => p.Contains("branch 3") && p.Contains("Base"));
        Assert.Contains(problems, p => p.Contains("described twice"));
        Assert.Equal("Wall", Assert.Single(fixedData.Branches).Name);
        Assert.Equal("hold", fixedData.BranchInfo(SkillSection.BranchA).Description);
        Assert.Equal(("Branch B", false), (fixedData.BranchInfo(SkillSection.BranchB).Name, fixedData.BranchInfo(SkillSection.BranchB).ShieldOnBack));
        Fix(fixedData, out var again);
        Assert.Empty(again);

        foreach (var bad in new[] { "", " ", new string('x', SkillBranchInfo.MaxNameLength + 1) })
        {
            var named = Fix(SkillTreeTests.Data with { Branches = [new SkillBranchInfo { Section = SkillSection.BranchB, Name = bad, ShieldOnBack = true }] }, out var lines);
            Assert.Single(lines);
            Assert.Equal(("Branch B", true), (named.BranchInfo(SkillSection.BranchB).Name, named.BranchInfo(SkillSection.BranchB).ShieldOnBack));
        }
    }

    [Fact]
    public void An_entry_that_is_no_skill_is_refused_stats_come_from_passive_skills()
    {
        var fixedData = Fix(With(new SkillTreeEntry { SkillId = "warrior.stat.strength", RequiredLevel = 2 }), out var problems);
        Assert.DoesNotContain(fixedData.Entries, e => e.SkillId == "warrior.stat.strength");
        Assert.Equal(SkillTreeTests.Data.Entries.Count, fixedData.Entries.Count);
        var line = Assert.Single(problems);
        Assert.Contains("warrior.stat.strength", line);
        Assert.Contains("stat bonuses are passive skills", line);
    }

    [Fact]
    public void A_passive_skill_entry_is_kept()
    {
        var passive = SkillSamples.Toughness.Sanitized(out var skillProblems);
        Assert.Empty(skillProblems);
        var data = SkillTreeTests.Data with { Entries = [.. SkillTreeTests.Data.Entries, new SkillTreeEntry { SkillId = passive.Id, RequiredLevel = 2 }] };
        var fixedData = data.Sanitized([.. SkillTreeTests.Skills, passive], out var problems);
        Assert.Empty(problems);
        Assert.Contains(fixedData.Entries, e => e.SkillId == passive.Id && e.RequiredLevel == 2);
    }

    [Fact]
    public void Empty_and_missing_entries_are_dropped()
    {
        var fixedData = Fix(With(null!, new SkillTreeEntry { SkillId = null! }, new SkillTreeEntry()), out var problems);
        Assert.Equal(SkillTreeTests.Data.Entries.Count, fixedData.Entries.Count);
        Assert.Equal(3, problems.Count);
        Assert.Equal(BasicSet, Fix(SkillTreeTests.Data with { Entries = null! }, out _).Entries);
    }

    [Fact]
    public void A_skill_of_another_class_is_dropped()
    {
        var shamanBolt = SkillSamples.Plain("shaman.bolt", 4, 2, 10, 120, 10, SkillSamples.Hit(4, 5, 8)) with { ClassId = "shaman" };
        var fixedData = Only(new SkillTreeEntry { SkillId = "shaman.bolt" }).Sanitized([.. Skills, shamanBolt], out var problems);
        Assert.Equal(BasicSet, fixedData.Entries);
        Assert.Contains("shaman", Assert.Single(problems));
    }

    [Fact]
    public void A_repeated_skill_keeps_its_first_entry()
    {
        var fixedData = Fix(With(new SkillTreeEntry { SkillId = "warrior.stomp", RequiredLevel = 8 }), out var problems);
        Assert.Equal(5, Assert.Single(fixedData.Entries, e => e.SkillId == "warrior.stomp").RequiredLevel);
        Assert.Contains("twice", Assert.Single(problems));
    }

    [Fact]
    public void A_basic_set_skill_outside_the_base_section_is_dropped()
    {
        var branchRise = SkillSamples.Rise.Sanitized(out _) with { Section = SkillSection.BranchA };
        var skills = Skills.Select(s => s.Id == "warrior.rise" ? branchRise : s).ToArray();
        var tree = new SkillTree(SkillTreeTests.Data, skills);
        Assert.DoesNotContain(tree.Data.Entries, e => e.SkillId == "warrior.rise");
        Assert.False(tree.IsLearned("warrior.rise"));
        Assert.Contains(tree.Problems, p => p.Contains("warrior.rise") && p.Contains("basic-set"));
    }

    [Fact]
    public void A_basic_set_entry_needs_level_1_and_no_prerequisite()
    {
        var data = SkillTreeTests.Data with
        {
            Entries =
            [
                new() { SkillId = "warrior.rise", RequiredLevel = 4, Prerequisite = new("warrior.stomp") },
                new() { SkillId = "warrior.stomp" },
                new() { SkillId = "warrior.bulwark" },
            ],
        };
        var rise = Fix(data, out var problems).Entries[0];
        Assert.Equal(1, rise.RequiredLevel);
        Assert.Null(rise.Prerequisite);
        Assert.Equal(2, problems.Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(21, 20)]
    public void The_required_level_stays_within_1_to_20(int level, int expected)
    {
        var data = Only(new SkillTreeEntry { SkillId = "warrior.stomp", RequiredLevel = level });
        Assert.Equal(expected, Fix(data, out var problems).Entries[0].RequiredLevel);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(21)]
    public void A_bad_advanced_level_falls_back_to_10(int level)
    {
        Assert.Equal(10, Fix(new SkillTreeData { AdvancedLevel = level, Entries = BasicSet }, out var problems).AdvancedLevel);
        Assert.Single(problems);
    }

    [Fact]
    public void An_advanced_level_of_10_is_kept_without_a_line()
    {
        Assert.Equal(10, Fix(new SkillTreeData { AdvancedLevel = 10, Entries = BasicSet }, out var problems).AdvancedLevel);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void Bad_points_per_rank_fall_back_to_1(int points)
    {
        Assert.Equal(1, Fix(new SkillTreeData { PointsPerRank = points, Entries = BasicSet }, out var problems).PointsPerRank);
        Assert.Single(problems);
    }

    [Fact]
    public void An_empty_class_id_falls_back()
    {
        var fixedData = Fix(new SkillTreeData { ClassId = " ", Entries = BasicSet }, out var problems);
        Assert.Equal("warrior", fixedData.ClassId);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData("warrior.stomp", "itself")]
    [InlineData("warrior.nothing", "not in the tree")]
    [InlineData("warrior.flurry", "BranchB")]
    public void A_prerequisite_that_cant_be_met_is_dropped(string prerequisite, string reason)
    {
        var data = SkillTreeTests.Data with
        {
            Entries =
            [
                new() { SkillId = "warrior.stomp", Prerequisite = new(prerequisite) },
                new() { SkillId = "warrior.wall", RequiredLevel = 10, Prerequisite = new(prerequisite) },
                new() { SkillId = "warrior.flurry", RequiredLevel = 10 },
                .. BasicSet,
            ],
        };
        var fixedData = Fix(data, out var problems);
        Assert.Null(fixedData.Entries[0].Prerequisite);
        Assert.Contains(problems, p => p.StartsWith("warrior.stomp") && p.Contains(reason));
    }

    [Fact]
    public void A_branch_skill_may_rely_on_a_base_skill_or_its_own_branch_but_not_the_other_branch()
    {
        var data = SkillTreeTests.Data with
        {
            Entries =
            [
                new() { SkillId = "warrior.stomp" },
                new() { SkillId = "warrior.wall", RequiredLevel = 10, Prerequisite = new("warrior.stomp") },
                new() { SkillId = "warrior.flurry", RequiredLevel = 10, Prerequisite = new("warrior.wall") },
                .. BasicSet,
            ],
        };
        var fixedData = Fix(data, out var problems);
        Assert.Equal(new SkillPrerequisite("warrior.stomp"), fixedData.Entries[1].Prerequisite);
        Assert.Null(fixedData.Entries[2].Prerequisite);
        Assert.Single(problems);
    }

    [Fact]
    public void A_loop_of_prerequisites_is_broken_where_it_closes()
    {
        var data = SkillTreeTests.Data with
        {
            Entries =
            [
                new() { SkillId = "warrior.stomp", Prerequisite = new("warrior.lunge") },
                new() { SkillId = "warrior.lunge", Prerequisite = new("warrior.stomp") },
                .. BasicSet,
            ],
        };
        var fixedData = Fix(data, out var problems);
        Assert.Equal(new SkillPrerequisite("warrior.lunge"), fixedData.Entries[0].Prerequisite);
        Assert.Null(fixedData.Entries[1].Prerequisite);
        Assert.Contains("loop", Assert.Single(problems));

        var tree = new SkillTree(data, Skills);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.lunge", 1, 2));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 1, 2));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(9, 5)]
    public void A_prerequisite_rank_stays_within_that_skills_ranks(int rank, int expected)
    {
        var data = SkillTreeTests.Data with
        {
            Entries = [new() { SkillId = "warrior.stomp" }, new() { SkillId = "warrior.lunge", Prerequisite = new("warrior.stomp", rank) }, .. BasicSet],
        };
        Assert.Equal(expected, Fix(data, out var problems).Entries[1].Prerequisite!.Rank);
        Assert.Single(problems);
    }

    [Fact]
    public void The_tree_sanitizes_its_data_and_skills_outside_the_tree_cant_be_learned()
    {
        var entries = SkillTreeTests.Data.Entries.Where(e => e.SkillId != "warrior.stomp").Append(new() { SkillId = "warrior.stat.vitality" });
        var tree = new SkillTree(SkillTreeTests.Data with { Entries = [.. entries] }, Skills);
        Assert.Single(tree.Problems);
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Unlock("warrior.stat.vitality", 20, 19));
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Unlock("warrior.stomp", 20, 19));
    }

    [Fact]
    public void A_basic_set_skill_missing_from_the_tree_is_added_at_level_1_and_reported()
    {
        var entries = SkillTreeTests.Data.Entries.Where(e => e.SkillId != "warrior.bulwark");
        var tree = new SkillTree(SkillTreeTests.Data with { Entries = [.. entries] }, Skills);
        Assert.Equal(new SkillTreeEntry { SkillId = "warrior.bulwark" }, Assert.Single(tree.Data.Entries, e => e.SkillId == "warrior.bulwark"));
        Assert.Contains("warrior.bulwark", Assert.Single(tree.Problems));
        Assert.Equal(new LearnedSkill("warrior.bulwark"), tree.Find("warrior.bulwark"));
        Fix(tree.Data, out var again);
        Assert.Empty(again);
    }

    [Fact]
    public void A_basic_set_skill_of_another_class_is_not_added()
    {
        var shamanWard = SkillSamples.Bulwark.Sanitized(out _) with { Id = "shaman.ward", ClassId = "shaman" };
        var fixedData = SkillTreeTests.Data.Sanitized([.. Skills, shamanWard], out var problems);
        Assert.DoesNotContain(fixedData.Entries, e => e.SkillId == "shaman.ward");
        Assert.Empty(problems);
    }

    [Fact]
    public void An_ultimate_in_the_base_section_is_dropped()
    {
        var skills = Skills.Select(s => s.Id == "warrior.stomp" ? s with { Role = SkillRole.Ultimate, MpCost = 0, CooldownTicks = 0 } : s).ToArray();
        var tree = new SkillTree(SkillTreeTests.Data, skills);
        Assert.DoesNotContain(tree.Data.Entries, e => e.SkillId == "warrior.stomp");
        Assert.Contains(tree.Problems, p => p.Contains("warrior.stomp") && p.Contains("ultimate"));
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Unlock("warrior.stomp", 5, 19));
    }

    [Fact]
    public void An_ultimate_in_a_branch_is_kept()
    {
        var skills = Skills.Select(s => s.Id == "warrior.wall" ? s with { Role = SkillRole.Ultimate, MpCost = 0, CooldownTicks = 0 } : s).ToArray();
        var tree = new SkillTree(SkillTreeTests.Data, skills);
        Assert.Empty(tree.Problems);
        Assert.Equal(SkillTreeResult.BranchLocked, tree.Unlock("warrior.wall", 10, 19));
    }

    [Fact]
    public void A_branch_skill_below_the_advanced_level_is_raised_to_it()
    {
        var data = Only(new SkillTreeEntry { SkillId = "warrior.wall", RequiredLevel = 4 }, new SkillTreeEntry { SkillId = "warrior.flurry", RequiredLevel = 12 });
        var fixedData = Fix(data, out var problems);
        Assert.Equal(10, fixedData.Entries[0].RequiredLevel);
        Assert.Equal(12, fixedData.Entries[1].RequiredLevel);
        Assert.Contains("warrior.wall", Assert.Single(problems));
    }
}
