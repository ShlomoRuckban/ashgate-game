using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>Restoring a stored skill tree (M8 plan, M8.2b): what fits is learned as stored, what doesn't is refused before any table is indexed.</summary>
public class SkillTreeRestoreTests
{
    private static SkillTree NewTree() => new(SkillTreeTests.Data, SkillTreeTests.Skills);

    [Fact]
    public void Stored_skills_with_ranks_picks_and_a_branch_are_learned_as_stored_and_cost_their_points()
    {
        var tree = NewTree();
        var stored = new[]
        {
            new LearnedSkill("warrior.rise", 3, ["high"]),
            new LearnedSkill("warrior.lunge", 5, ["wide", "cheap"]),
            new LearnedSkill("warrior.wall", 2),
        };
        var revision = tree.Revision;
        Assert.Empty(tree.Restore(SkillSection.BranchA, stored));

        Assert.Equal(SkillSection.BranchA, tree.Branch);
        Assert.Equal(stored.Append(new LearnedSkill("warrior.bulwark")).OrderBy(s => s.SkillId), tree.Learned.OrderBy(s => s.SkillId));
        Assert.Equal(2 + 5 + 2, tree.PointsSpent);
        Assert.True(tree.Revision > revision);
        Assert.True(tree.TryResolve("warrior.lunge", out _));
    }

    [Fact]
    public void A_new_character_with_nothing_stored_gets_the_basic_set_at_rank_1()
    {
        var tree = NewTree();
        Assert.Empty(tree.Restore(null, []));
        Assert.Equal(["warrior.bulwark", "warrior.rise"], tree.Learned.Select(l => l.SkillId).Order());
        Assert.All(tree.Learned, l => Assert.Equal(1, l.Rank));
        Assert.Equal(0, tree.PointsSpent);
    }

    public static TheoryData<string, LearnedSkill, string> Refused => new()
    {
        { "unknown skill", new LearnedSkill("warrior.gone", 2), "the class's tree has no such skill" },
        { "another branch's skill", new LearnedSkill("warrior.flurry", 1), "it is in BranchB, which isn't the chosen branch" },
        { "rank 0", new LearnedSkill("warrior.stomp", 0), "rank 0 must be 1 to 5" },
        { "rank above the max", new LearnedSkill("warrior.stomp", 6), "rank 6 must be 1 to 5" },
        { "unknown pick", new LearnedSkill("warrior.lunge", 3, ["nope"]), "'nope' is not one of its modifiers" },
        { "pick above the rank", new LearnedSkill("warrior.lunge", 3, ["fast"]), "'fast' is picked at rank 5, above rank 3" },
        { "two picks for one milestone", new LearnedSkill("warrior.lunge", 4, ["wide", "pull"]), "two picks for its rank 3 milestone" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_stored_skill_that_doesnt_fit_is_refused_with_its_reason_and_not_learned(string because, LearnedSkill skill, string reason)
    {
        var tree = NewTree();
        var refused = Assert.Single(tree.Restore(SkillSection.BranchA, [skill, new LearnedSkill("warrior.rise", 2)]));
        Assert.Same(skill, refused.Skill);
        Assert.Equal(reason, refused.Reason);
        Assert.False(tree.IsLearned(skill.SkillId), because);
        Assert.Equal(1, tree.PointsSpent);
    }

    [Fact]
    public void A_skill_listed_twice_keeps_the_first()
    {
        var tree = NewTree();
        var refused = Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.stomp", 2), new LearnedSkill("warrior.stomp", 4)]));
        Assert.Equal("it is listed twice", refused.Reason);
        Assert.Equal(2, tree.Find("warrior.stomp")!.Rank);
    }

    [Fact]
    public void A_refused_basic_set_skill_is_learned_at_rank_1_instead()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 9)]));
        Assert.Equal(1, tree.Find("warrior.rise")!.Rank);
    }
}
