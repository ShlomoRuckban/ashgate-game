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
    public void At_a_level_a_skill_needing_a_higher_one_is_refused_and_the_rest_cost_their_points()
    {
        var tree = NewTree();
        var stomp = new LearnedSkill("warrior.stomp", 2);
        var refused = Assert.Single(tree.Restore(null, [stomp, new LearnedSkill("warrior.rise", 2), new LearnedSkill("warrior.lunge", 1)], level: 4));

        Assert.Same(stomp, refused.Skill);
        Assert.Equal("it needs level 5, above level 4", refused.Reason);
        Assert.False(tree.IsLearned("warrior.stomp"));
        Assert.True(tree.IsLearned("warrior.lunge"));
        Assert.Equal(1 + 1, tree.PointsSpent);
        Assert.Empty(tree.Restore(null, [stomp], level: 5));
    }

    [Fact]
    public void At_a_level_a_skill_whose_prerequisite_isnt_learned_is_refused_with_its_points()
    {
        var tree = NewTree();
        var lunge = new LearnedSkill("warrior.lunge", 3);
        var refused = Assert.Single(tree.Restore(null, [lunge], level: 10));

        Assert.Same(lunge, refused.Skill);
        Assert.Equal("its prerequisite warrior.rise at rank 2 isn't learned", refused.Reason);
        Assert.False(tree.IsLearned("warrior.lunge"));
        Assert.Equal(0, tree.PointsSpent);
    }

    [Fact]
    public void A_refused_prerequisite_takes_the_skill_needing_it_with_it()
    {
        var tree = NewTree();
        // Rise above its max rank is refused and learned at rank 1, so lunge's rank 2 prerequisite is gone too.
        var refused = tree.Restore(null, [new LearnedSkill("warrior.rise", 9), new LearnedSkill("warrior.lunge", 1)], level: 10);

        Assert.Equal(["warrior.lunge", "warrior.rise"], refused.Select(r => r.Skill.SkillId).Order());
        Assert.Equal(1, tree.Find("warrior.rise")!.Rank);
        Assert.False(tree.IsLearned("warrior.lunge"));
        Assert.Equal(0, tree.PointsSpent);
    }

    [Fact]
    public void A_refused_prerequisite_takes_a_skill_checked_before_it_too()
    {
        // Lunge needs Stomp, which needs Rise at rank 2: Lunge is checked first, so only a second pass finds it.
        var data = SkillTreeTests.Data with
        {
            Entries =
            [
                new() { SkillId = "warrior.rise" },
                new() { SkillId = "warrior.bulwark" },
                new() { SkillId = "warrior.lunge", RequiredLevel = 3, Prerequisite = new("warrior.stomp") },
                new() { SkillId = "warrior.stomp", RequiredLevel = 5, Prerequisite = new("warrior.rise", 2) },
                new() { SkillId = "warrior.wall", RequiredLevel = 10 },
                new() { SkillId = "warrior.flurry", RequiredLevel = 10 },
            ],
        };
        var tree = new SkillTree(data, SkillTreeTests.Skills);
        Assert.Empty(tree.Problems);

        var refused = tree.Restore(null, [new LearnedSkill("warrior.rise", 9), new LearnedSkill("warrior.stomp", 1), new LearnedSkill("warrior.lunge", 1)], level: 10);

        Assert.Equal(["warrior.lunge", "warrior.rise", "warrior.stomp"], refused.Select(r => r.Skill.SkillId).Order());
        Assert.False(tree.IsLearned("warrior.stomp"));
        Assert.False(tree.IsLearned("warrior.lunge"));
        Assert.Equal(0, tree.PointsSpent);
    }

    [Fact]
    public void A_skill_kept_as_stored_holds_its_points_until_the_player_changes_it()
    {
        var tree = NewTree();
        // Lunge needs level 3: at level 2 its stored rank 2 is kept as stored, and its 2 points can't be spent elsewhere.
        var refused = tree.Restore(null, [new LearnedSkill("warrior.rise", 2), new LearnedSkill("warrior.lunge", 2)], level: 2);

        Assert.Equal("warrior.lunge", Assert.Single(refused).Skill.SkillId);
        Assert.Equal(1, tree.PointsSpent);
        Assert.Equal(2, tree.ReservedPoints);
        Assert.Equal(1, tree.AvailablePoints(4));
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.RankUp("warrior.rise", 2, 3));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 2, 4));
        Assert.Equal(0, tree.AvailablePoints(4));

        // Learning Lunge anew replaces its kept row, so its own reservation goes with that change.
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.lunge", 3, 4));
        Assert.Equal(0, tree.ReservedPoints);
        Assert.Equal(3, tree.PointsSpent);
    }

    [Fact]
    public void A_refused_basic_set_skill_holds_its_ranks_above_1_up_to_its_max()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 9)], level: 10));

        Assert.Equal(1, tree.Find("warrior.rise")!.Rank);
        // Stored at rank 9, but Rise can cost no more than its max rank 5: ranks 2 to 5.
        Assert.Equal(4, tree.ReservedPoints);
        Assert.Equal(6, tree.AvailablePoints(10));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, 10));
        Assert.Equal(0, tree.ReservedPoints);
        Assert.Equal(9, tree.AvailablePoints(10));
    }

    [Fact]
    public void Changing_a_skill_frees_only_its_own_share_even_when_the_reservations_reach_the_cap()
    {
        var tree = NewTree();
        // Lunge kept for the level (5 points); an id the data doesn't have at a huge rank takes the reservation to its cap.
        tree.Restore(null, [new LearnedSkill("warrior.rise", 2), new LearnedSkill("warrior.lunge", 5), new LearnedSkill("warrior.retired", int.MaxValue)], level: 2);
        var capped = tree.ReservedPoints;
        Assert.True(capped > 5);

        // The other row alone holds more than is earned, so Lunge can't be learned with those points.
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.CanUnlock("warrior.lunge", 3, capped - 1));
    }

    [Fact]
    public void A_skill_listed_twice_reserves_nothing_for_its_second_row()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.stomp", 2), new LearnedSkill("warrior.stomp", 3)], level: 10));
        Assert.Equal(2, tree.PointsSpent);
        Assert.Equal(0, tree.ReservedPoints);
    }

    [Fact]
    public void Without_a_level_the_level_and_prerequisite_checks_stay_off()
    {
        var tree = NewTree();
        Assert.Empty(tree.Restore(null, [new LearnedSkill("warrior.stomp", 1), new LearnedSkill("warrior.lunge", 1)]));
        Assert.True(tree.IsLearned("warrior.lunge"));
    }

    [Fact]
    public void A_refused_basic_set_skill_is_learned_at_rank_1_instead()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 9)]));
        Assert.Equal(1, tree.Find("warrior.rise")!.Rank);
    }
}
