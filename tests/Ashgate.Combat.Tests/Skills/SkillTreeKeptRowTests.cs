using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>
/// Stored rows a server load kept as stored (M8 plan, M8.2e2b2): learned as stored once they fit, the points they hold, a
/// branch closed for good, a reset, a prerequisite's rank-up, and a client showing the server's held points.
/// </summary>
public class SkillTreeKeptRowTests
{
    private static SkillTree NewTree() => new(SkillTreeTests.Data, SkillTreeTests.Skills);

    private static List<(string Id, bool Restored)> Released(SkillTree tree)
    {
        var released = new List<(string, bool)>();
        tree.KeptRowReleased += (id, restored) => released.Add((id, restored));
        return released;
    }

    [Fact]
    public void A_row_kept_for_the_level_is_learned_as_stored_once_the_level_reaches_it()
    {
        var tree = NewTree();
        // Lunge needs level 3: at level 2 its stored rank 4 with a pick is kept, holding 4 points.
        var lunge = new LearnedSkill("warrior.lunge", 4, ["wide"]);
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 2), lunge], level: 2));
        var released = Released(tree);

        Assert.Empty(tree.RestoreKept(2, 10));
        Assert.False(tree.IsLearned("warrior.lunge"));

        var revision = tree.Revision;
        Assert.Equal(["warrior.lunge"], tree.RestoreKept(3, 10));
        Assert.Equal(lunge, tree.Find("warrior.lunge"));
        Assert.Equal(1 + 4, tree.PointsSpent);
        Assert.Equal(0, tree.ReservedPoints);
        Assert.Equal(5, tree.AvailablePoints(10));
        Assert.True(tree.Revision > revision);
        Assert.Equal([("warrior.lunge", true)], released);
        // Learned now, so a later check has nothing left to learn.
        Assert.Empty(tree.RestoreKept(3, 10));
    }

    [Fact]
    public void Before_its_level_a_kept_row_refuses_Unlock_so_its_stored_rank_isnt_replaced_by_rank_1()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 2), new LearnedSkill("warrior.lunge", 4)], level: 2));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.CanUnlock("warrior.lunge", 2, 10));
    }

    [Fact]
    public void A_row_kept_for_its_prerequisite_is_learned_once_the_prerequisite_ranks_up()
    {
        var tree = NewTree();
        // Lunge needs Rise at rank 2; Rise was stored at rank 1.
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.lunge", 3)], level: 10));
        Assert.Equal(3, tree.ReservedPoints);

        Assert.Empty(tree.RestoreKept(10, 9));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, 9));
        Assert.Equal(["warrior.lunge"], tree.RestoreKept(10, 9));
        Assert.Equal(3, tree.Find("warrior.lunge")!.Rank);
        Assert.Equal(1 + 3, tree.PointsSpent);
        Assert.Equal(0, tree.ReservedPoints);
    }

    [Fact]
    public void A_prerequisite_can_rank_up_with_the_points_a_kept_row_needing_it_holds_and_that_row_goes()
    {
        var tree = NewTree();
        // Earned 5, Rise at rank 1 (free), Lunge stored at rank 5 needing Rise at rank 2: every point is held.
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 1), new LearnedSkill("warrior.lunge", 5)], level: 10));
        var released = Released(tree);
        Assert.Equal(0, tree.AvailablePoints(5));

        Assert.Equal(SkillTreeResult.Done, tree.CanRankUp("warrior.rise", 10, 5));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, 5));

        Assert.Equal([("warrior.lunge", false)], released);
        Assert.Equal(0, tree.ReservedPoints);
        Assert.Equal(4, tree.AvailablePoints(5));
        // Dropped for good: the next check doesn't bring it back.
        Assert.Empty(tree.RestoreKept(10, 5));
        Assert.False(tree.IsLearned("warrior.lunge"));
    }

    /// <summary>The test tree with Stomp needing Rise at <paramref name="stompNeeds"/> (Lunge needs Rise at rank 2).</summary>
    private static SkillTree StompNeedsRise(int stompNeeds) => new(SkillTreeTests.Data with
    {
        Entries = [.. SkillTreeTests.Data.Entries.Select(e => e.SkillId == "warrior.stomp" ? e with { Prerequisite = new("warrior.rise", stompNeeds) } : e)],
    }, SkillTreeTests.Skills);

    [Fact]
    public void A_rank_up_lets_go_a_row_whose_prerequisite_is_still_unmet_before_one_it_now_meets()
    {
        // 6 earned, all held: Lunge 5 needs Rise 2, Stomp 1 needs Rise 3. Rise to 2 overspends by 1.
        var tree = StompNeedsRise(3);
        Assert.Empty(tree.Problems);
        Assert.Equal(2, tree.Restore(null, [new LearnedSkill("warrior.lunge", 5), new LearnedSkill("warrior.stomp", 1)], level: 10).Count);
        var released = Released(tree);
        Assert.Equal(0, tree.AvailablePoints(6));

        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, 6));
        Assert.Equal([("warrior.stomp", false)], released);
        Assert.Equal(["warrior.lunge"], tree.RestoreKept(10, 6));
        Assert.Equal(5, tree.Find("warrior.lunge")!.Rank);
        Assert.False(tree.IsLearned("warrior.stomp"));
    }

    [Fact]
    public void Among_rows_the_rank_meets_the_smallest_one_that_covers_the_overspend_goes()
    {
        // 4 earned, all held: Lunge 3 and Stomp 1 both need Rise 2. Rise to 2 overspends by 1, which Stomp alone covers.
        var tree = StompNeedsRise(2);
        Assert.Equal(2, tree.Restore(null, [new LearnedSkill("warrior.lunge", 3), new LearnedSkill("warrior.stomp", 1)], level: 10).Count);
        var released = Released(tree);

        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, 4));
        Assert.Equal([("warrior.stomp", false)], released);
        Assert.Equal(["warrior.lunge"], tree.RestoreKept(10, 4));
    }

    [Fact]
    public void When_no_single_row_covers_the_overspend_the_largest_goes_first()
    {
        // 1 earned, but Lunge 2 and Stomp 1 (both needing Rise 2) hold 3, as a data change can leave a load. Rise to 2 is then
        // over by 3: neither covers it, so Lunge (the larger) goes, and Stomp covers the 1 left.
        var tree = StompNeedsRise(2);
        tree.Restore(null, [new LearnedSkill("warrior.lunge", 2), new LearnedSkill("warrior.stomp", 1)], level: 10);
        var released = Released(tree);
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, 1));
        Assert.Equal([("warrior.lunge", false), ("warrior.stomp", false)], released);
        Assert.Equal(0, tree.AvailablePoints(1));
    }

    [Fact]
    public void With_free_points_the_prerequisite_ranks_up_without_them_and_the_kept_row_is_learned()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 1), new LearnedSkill("warrior.lunge", 5)], level: 10));
        var released = Released(tree);

        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 10, 6));
        Assert.Empty(released);
        Assert.Equal(["warrior.lunge"], tree.RestoreKept(10, 6));
        Assert.Equal(5, tree.Find("warrior.lunge")!.Rank);
        Assert.Equal(0, tree.AvailablePoints(6));
    }

    [Fact]
    public void Another_skills_rank_up_cant_use_a_kept_rows_points()
    {
        var tree = NewTree();
        // Lunge kept for its prerequisite (Rise) holds 5 of the 5 earned; Lunge doesn't need Stomp.
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.lunge", 5)], level: 10));
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.CanUnlock("warrior.stomp", 10, 5));
        Assert.Equal(SkillTreeResult.Done, tree.CanRankUp("warrior.rise", 10, 5));
    }

    [Fact]
    public void A_row_in_the_branch_not_chosen_holds_no_points()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(SkillSection.BranchA, [new LearnedSkill("warrior.flurry", 3)], level: 10));
        Assert.Equal(0, tree.ReservedPoints);
        Assert.Equal(9, tree.AvailablePoints(9));
        Assert.Empty(tree.RestoreKept(10, 9));
    }

    [Fact]
    public void Before_the_branch_is_chosen_a_branch_row_holds_its_points_and_the_choice_settles_them()
    {
        var chosen = NewTree();
        Assert.Single(chosen.Restore(null, [new LearnedSkill("warrior.wall", 2)], level: 10));
        Assert.Equal(2, chosen.ReservedPoints);
        Assert.Equal(SkillTreeResult.Done, chosen.ChooseBranch(SkillSection.BranchA, 10));
        Assert.Equal(["warrior.wall"], chosen.RestoreKept(10, 9));
        Assert.Equal(2, chosen.Find("warrior.wall")!.Rank);

        var other = NewTree();
        Assert.Single(other.Restore(null, [new LearnedSkill("warrior.wall", 2)], level: 10));
        Assert.Equal(SkillTreeResult.Done, other.ChooseBranch(SkillSection.BranchB, 10));
        Assert.Equal(0, other.ReservedPoints);
        Assert.Empty(other.RestoreKept(10, 9));
    }

    [Fact]
    public void A_reset_keeps_the_kept_rows_and_their_points()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.rise", 2), new LearnedSkill("warrior.lunge", 4)], level: 2));
        var released = Released(tree);

        Assert.Equal(SkillTreeResult.Done, tree.Reset(false, out _));
        Assert.Equal(4, tree.ReservedPoints);
        Assert.Equal(0, tree.PointsSpent);
        Assert.Empty(released);
        // Rise went back to rank 1, so Lunge's prerequisite is gone again until it ranks up.
        Assert.Empty(tree.RestoreKept(3, 10));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 3, 10));
        Assert.Equal(["warrior.lunge"], tree.RestoreKept(3, 10));
    }

    [Fact]
    public void A_kept_row_its_held_points_dont_cover_stays_kept()
    {
        var tree = NewTree();
        // An id the data doesn't have holds every earned point and more, so Lunge's own 2 aren't enough at 3 earned.
        tree.Restore(null, [new LearnedSkill("warrior.rise", 2), new LearnedSkill("warrior.lunge", 2), new LearnedSkill("warrior.gone", 5)], level: 2);
        Assert.Empty(tree.RestoreKept(3, 3));
        Assert.False(tree.IsLearned("warrior.lunge"));
        Assert.Equal(["warrior.lunge"], tree.RestoreKept(3, 8));
    }

    [Fact]
    public void A_row_refused_for_its_shape_is_never_learned_by_a_later_check()
    {
        var tree = NewTree();
        Assert.Single(tree.Restore(null, [new LearnedSkill("warrior.stomp", 6)], level: 10));
        Assert.Empty(tree.RestoreKept(20, 99));
        Assert.False(tree.IsLearned("warrior.stomp"));
    }

    [Fact]
    public void A_client_showing_the_servers_held_points_offers_what_the_server_allows()
    {
        // Earned 10, 5 spent, Stomp's kept row holds 5: no point left, but Stomp itself can be learned with its own points.
        var tree = NewTree();
        Assert.Empty(tree.Restore(null, [new LearnedSkill("warrior.rise", 5), new LearnedSkill("warrior.bulwark", 2)], level: 11));
        Assert.Equal(5, tree.PointsSpent);

        tree.ShowReserved(new Dictionary<string, int> { ["warrior.stomp"] = 5, ["warrior.nothing"] = 9 }, 0);
        Assert.Equal(5, tree.ReservedPoints);
        Assert.Equal(0, tree.AvailablePoints(10));
        Assert.Equal(SkillTreeResult.Done, tree.CanUnlock("warrior.stomp", 11, 10));
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.CanUnlock("warrior.lunge", 11, 10));

        // Points held for skills the tree doesn't know count for every skill.
        tree.ShowReserved(new Dictionary<string, int>(), 5);
        Assert.Equal(5, tree.ReservedPoints);
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.CanUnlock("warrior.stomp", 11, 10));
    }
}
