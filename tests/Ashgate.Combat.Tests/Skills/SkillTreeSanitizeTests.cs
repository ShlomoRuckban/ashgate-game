using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

public class SkillTreeSanitizeTests
{
    private static IReadOnlyList<SkillData> Skills => SkillTreeTests.Skills;

    private static SkillTreeData Fix(SkillTreeData data, out List<string> problems) => data.Sanitized(Skills, out problems);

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
    public void A_stat_node_entry_is_refused()
    {
        var fixedData = Fix(With(new SkillTreeEntry { SkillId = "warrior.stat.strength", RequiredLevel = 2 }), out var problems);
        Assert.DoesNotContain(fixedData.Entries, e => e.SkillId == "warrior.stat.strength");
        Assert.Equal(SkillTreeTests.Data.Entries.Count, fixedData.Entries.Count);
        var line = Assert.Single(problems);
        Assert.Contains("warrior.stat.strength", line);
        Assert.Contains("no stat nodes", line);
    }

    [Fact]
    public void Empty_and_missing_entries_are_dropped()
    {
        var fixedData = Fix(With(null!, new SkillTreeEntry { SkillId = null! }, new SkillTreeEntry()), out var problems);
        Assert.Equal(SkillTreeTests.Data.Entries.Count, fixedData.Entries.Count);
        Assert.Equal(3, problems.Count);
        Assert.Empty(Fix(SkillTreeTests.Data with { Entries = null! }, out _).Entries);
    }

    [Fact]
    public void A_skill_of_another_class_is_dropped()
    {
        var shamanBolt = SkillSamples.Plain("shaman.bolt", 4, 2, 10, 120, 10, SkillSamples.Hit(4, 5, 8)) with { ClassId = "shaman" };
        var fixedData = new SkillTreeData { Entries = [new() { SkillId = "shaman.bolt" }] }.Sanitized([.. Skills, shamanBolt], out var problems);
        Assert.Empty(fixedData.Entries);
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
        var data = new SkillTreeData { Entries = [new() { SkillId = "warrior.stomp", RequiredLevel = level }] };
        Assert.Equal(expected, Fix(data, out var problems).Entries[0].RequiredLevel);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public void A_bad_advanced_level_falls_back_to_10(int level)
    {
        Assert.Equal(10, Fix(new SkillTreeData { AdvancedLevel = level }, out var problems).AdvancedLevel);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void Bad_points_per_rank_fall_back_to_1(int points)
    {
        Assert.Equal(1, Fix(new SkillTreeData { PointsPerRank = points }, out var problems).PointsPerRank);
        Assert.Single(problems);
    }

    [Fact]
    public void An_empty_class_id_falls_back()
    {
        var fixedData = Fix(new SkillTreeData { ClassId = " " }, out var problems);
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
                new() { SkillId = "warrior.wall", Prerequisite = new(prerequisite) },
                new() { SkillId = "warrior.flurry" },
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
                new() { SkillId = "warrior.wall", Prerequisite = new("warrior.stomp") },
                new() { SkillId = "warrior.flurry", Prerequisite = new("warrior.wall") },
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
            Entries = [new() { SkillId = "warrior.stomp" }, new() { SkillId = "warrior.lunge", Prerequisite = new("warrior.stomp", rank) }],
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
}
