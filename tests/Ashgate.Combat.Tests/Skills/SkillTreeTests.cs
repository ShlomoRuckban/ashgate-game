using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

public class SkillTreeTests
{
    private const int Lots = 19;

    private static SkillData Sanitized(SkillData skill) => skill.Sanitized(out _);

    private static SkillData Wall => Sanitized(SkillSamples.Plain("warrior.wall", 6, 4, 20, 300, 20, SkillSamples.Hit(6, 9, 10)) with { Section = SkillSection.BranchA });

    private static SkillData Flurry => Sanitized(SkillSamples.Plain("warrior.flurry", 4, 6, 20, 300, 20, SkillSamples.Hit(4, 9, 10)) with { Section = SkillSection.BranchB });

    private static SkillData Stomp => Sanitized(SkillSamples.Plain("warrior.stomp", 6, 4, 20, 300, 20, SkillSamples.Hit(6, 9, 10)));

    /// <summary>Rise and Bulwark (basic set), Lunge (level 3, needs Rise at rank 2), Stomp (level 5), Wall (branch A), Flurry (branch B).</summary>
    public static IReadOnlyList<SkillData> Skills =>
        [Sanitized(SkillSamples.Lunge), Sanitized(SkillSamples.Rise), Sanitized(SkillSamples.Bulwark), Stomp, Wall, Flurry];

    public static SkillTreeData Data => new()
    {
        Entries =
        [
            new() { SkillId = "warrior.rise" },
            new() { SkillId = "warrior.bulwark" },
            new() { SkillId = "warrior.lunge", RequiredLevel = 3, Prerequisite = new("warrior.rise", 2) },
            new() { SkillId = "warrior.stomp", RequiredLevel = 5 },
            new() { SkillId = "warrior.wall", RequiredLevel = 10 },
            new() { SkillId = "warrior.flurry", RequiredLevel = 10 },
        ],
    };

    private static SkillTree NewTree()
    {
        var tree = new SkillTree(Data, Skills);
        Assert.Empty(tree.Problems);
        return tree;
    }

    /// <summary>A tree with Lunge learned at rank 1 (Rise at rank 2), 3 points spent.</summary>
    private static SkillTree WithLunge()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.lunge", 3, Lots));
        Assert.Equal(2, tree.PointsSpent);
        return tree;
    }

    [Fact]
    public void The_basic_set_starts_learned_at_rank_1_and_nothing_else()
    {
        var tree = NewTree();
        Assert.Equal(["warrior.bulwark", "warrior.rise"], tree.Learned.Select(l => l.SkillId).Order());
        Assert.All(tree.Learned, l => Assert.Equal(new LearnedSkill(l.SkillId), l));
        Assert.Equal(0, tree.PointsSpent);
        Assert.Null(tree.Branch);
        Assert.False(tree.IsLearned("warrior.stomp"));
    }

    [Fact]
    public void Available_points_are_points_earned_minus_points_spent()
    {
        var tree = NewTree();
        Assert.Equal(4, tree.AvailablePoints(4));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 5, 4));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.stomp", 5, 4));
        Assert.Equal(2, tree.PointsSpent);
        Assert.Equal(2, tree.AvailablePoints(4));
        Assert.Equal(0, tree.AvailablePoints(1));
    }

    [Fact]
    public void Unlock_learns_rank_1_for_one_point()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 5, 1));
        Assert.Equal(new LearnedSkill("warrior.stomp"), tree.Find("warrior.stomp"));
        Assert.Equal(1, tree.PointsSpent);
    }

    [Fact]
    public void Unlock_is_refused_without_points()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.Unlock("warrior.stomp", 5, 0));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 5, 1));
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.RankUp("warrior.stomp", 5, 1));
        Assert.Equal(1, tree.Find("warrior.stomp")!.Rank);
        Assert.Equal(1, tree.PointsSpent);
    }

    [Fact]
    public void Unlock_is_refused_below_the_required_level()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.Unlock("warrior.stomp", 4, Lots));
        Assert.False(tree.IsLearned("warrior.stomp"));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 5, Lots));
    }

    [Fact]
    public void Rank_up_is_refused_below_the_required_level()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 5, Lots));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.RankUp("warrior.stomp", 4, Lots));
        Assert.Equal(1, tree.Find("warrior.stomp")!.Rank);
    }

    [Fact]
    public void Unlock_is_refused_without_the_prerequisite_at_its_rank()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.PrerequisiteMissing, tree.Unlock("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.lunge", 3, Lots));
    }

    [Fact]
    public void Rank_up_raises_one_rank_for_one_point_and_stops_at_max_rank()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 5, Lots));
        for (var rank = 2; rank <= 5; rank++)
        {
            Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.stomp", 5, Lots));
            Assert.Equal(rank, tree.Find("warrior.stomp")!.Rank);
            Assert.Equal(rank, tree.PointsSpent);
        }
        Assert.Equal(SkillTreeResult.MaxRank, tree.RankUp("warrior.stomp", 5, Lots));
        Assert.Equal(5, tree.PointsSpent);
    }

    [Fact]
    public void Rank_up_needs_the_skill_learned()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.NotLearned, tree.RankUp("warrior.stomp", 5, Lots));
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.RankUp("warrior.nothing", 5, Lots));
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Unlock("warrior.nothing", 5, Lots));
        Assert.Equal(0, tree.PointsSpent);
    }

    [Fact]
    public void Unlocking_twice_is_refused()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.AlreadyLearned, tree.Unlock("warrior.rise", 1, Lots));
        Assert.Equal(0, tree.PointsSpent);
    }

    [Fact]
    public void Branch_skills_are_refused_until_their_branch_is_chosen_and_the_other_branch_never()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.BranchLocked, tree.Unlock("warrior.wall", 10, Lots));
        Assert.Equal(SkillTreeResult.BranchLocked, tree.Unlock("warrior.flurry", 10, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, 10));
        Assert.True(tree.IsSectionOpen(SkillSection.BranchA));
        Assert.False(tree.IsSectionOpen(SkillSection.BranchB));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.wall", 10, Lots));
        Assert.Equal(SkillTreeResult.BranchLocked, tree.Unlock("warrior.flurry", 20, Lots));
    }

    [Fact]
    public void Dropping_below_level_10_clears_the_branch_and_refunds_its_skills()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.wall", 10, Lots));
        Assert.True(tree.PointsSpent > 0);
        var revision = tree.Revision;
        Assert.True(tree.KeepBranchFor(9));
        Assert.Null(tree.Branch);
        Assert.False(tree.IsLearned("warrior.wall"));
        Assert.Equal(0, tree.PointsSpent);
        Assert.True(tree.Revision > revision);
        Assert.False(tree.KeepBranchFor(9));
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchB, 10));
    }

    [Fact]
    public void The_console_branch_change_forgets_the_old_branchs_skills_and_needs_the_advanced_level_outside_a_run()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.ChangeBranch(SkillSection.BranchA, 9, runActive: false, out _));
        Assert.Equal(SkillTreeResult.NotABranch, tree.ChangeBranch(SkillSection.Base, 10, runActive: false, out _));
        Assert.Equal(SkillTreeResult.RunActive, tree.ChangeBranch(SkillSection.BranchA, 10, runActive: true, out _));
        Assert.Null(tree.Branch);

        Assert.Equal(SkillTreeResult.Done, tree.ChangeBranch(SkillSection.BranchA, 10, runActive: false, out var none));
        Assert.Empty(none);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.wall", 10, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 10, Lots));
        var revision = tree.Revision;
        Assert.Equal(SkillTreeResult.Done, tree.ChangeBranch(SkillSection.BranchB, 10, runActive: false, out var forgotten));
        Assert.Equal(["warrior.wall"], forgotten);
        Assert.Equal(SkillSection.BranchB, tree.Branch);
        Assert.False(tree.IsLearned("warrior.wall"));
        Assert.True(tree.IsLearned("warrior.stomp"));
        Assert.Equal(1, tree.PointsSpent);
        Assert.True(tree.Revision > revision);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.flurry", 10, Lots));

        // Clearing it needs no level; the game's own choice is then open again.
        Assert.Equal(SkillTreeResult.Done, tree.ChangeBranch(null, 1, runActive: false, out forgotten));
        Assert.Equal(["warrior.flurry"], forgotten);
        Assert.Null(tree.Branch);
        Assert.Equal(SkillTreeResult.Done, tree.CanChooseBranch(SkillSection.BranchA, 10));
    }

    [Fact]
    public void Dropping_to_level_10_or_above_keeps_the_branch()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, 12));
        var revision = tree.Revision;
        Assert.False(tree.KeepBranchFor(10));
        Assert.Equal(SkillSection.BranchA, tree.Branch);
        Assert.Equal(revision, tree.Revision);
        Assert.False(NewTree().KeepBranchFor(1));
    }

    [Fact]
    public void The_branch_can_be_chosen_once_and_only_from_level_10()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.ChooseBranch(SkillSection.BranchB, 9));
        Assert.Null(tree.Branch);
        Assert.Equal(SkillTreeResult.NotABranch, tree.ChooseBranch(SkillSection.Base, 10));
        Assert.Equal(SkillTreeResult.NotABranch, tree.ChooseBranch((SkillSection)7, 10));
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchB, 10));
        Assert.Equal(SkillTreeResult.BranchAlreadyChosen, tree.ChooseBranch(SkillSection.BranchA, 20));
        Assert.Equal(SkillTreeResult.BranchAlreadyChosen, tree.ChooseBranch(SkillSection.BranchB, 20));
        Assert.Equal(SkillSection.BranchB, tree.Branch);
    }

    [Fact]
    public void The_advanced_level_stays_at_the_level_the_backend_stores_a_branch_from()
    {
        var tree = new SkillTree(Data with { AdvancedLevel = 12 }, Skills);
        Assert.Contains(tree.Problems, p => p.Contains(nameof(SkillTreeData.AdvancedLevel)));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.ChooseBranch(SkillSection.BranchA, SkillTreeData.StoredAdvancedLevel - 1));
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, SkillTreeData.StoredAdvancedLevel));
    }

    [Fact]
    public void Points_per_rank_are_data()
    {
        var tree = new SkillTree(Data with { PointsPerRank = 2 }, Skills);
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.Unlock("warrior.stomp", 5, 1));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.stomp", 5, 3));
        Assert.Equal(2, tree.PointsSpent);
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.RankUp("warrior.stomp", 5, 3));
    }

    [Fact]
    public void A_milestone_rank_needs_its_pick_before_the_next_rank()
    {
        var tree = WithLunge();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.True(tree.NeedsPick("warrior.lunge"));
        Assert.Equal(SkillTreeResult.PickNeeded, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(3, tree.Find("warrior.lunge")!.Rank);

        Assert.Equal(SkillTreeResult.Done, tree.Pick("warrior.lunge", "wide"));
        Assert.False(tree.NeedsPick("warrior.lunge"));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.MaxRank, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.True(tree.NeedsPick("warrior.lunge"));
        Assert.Equal(SkillTreeResult.Done, tree.Pick("warrior.lunge", "cheap"));
        Assert.Equal(new LearnedSkill("warrior.lunge", 5, ["wide", "cheap"]), tree.Find("warrior.lunge"));
    }

    [Fact]
    public void A_pick_is_free_and_must_be_one_of_its_milestones_two()
    {
        var tree = WithLunge();
        Assert.Equal(SkillTreeResult.MilestoneNotReached, tree.Pick("warrior.lunge", "pull"));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        var spent = tree.PointsSpent;

        Assert.Equal(SkillTreeResult.UnknownModifier, tree.Pick("warrior.lunge", "high"));
        Assert.Equal(SkillTreeResult.UnknownModifier, tree.Pick("warrior.lunge", "nothing"));
        Assert.Equal(SkillTreeResult.MilestoneNotReached, tree.Pick("warrior.lunge", "fast"));
        Assert.Equal(SkillTreeResult.Done, tree.Pick("warrior.lunge", "pull"));
        Assert.Equal(SkillTreeResult.AlreadyPicked, tree.Pick("warrior.lunge", "wide"));
        Assert.Equal(SkillTreeResult.AlreadyPicked, tree.Pick("warrior.lunge", "pull"));
        Assert.Equal(["pull"], tree.Find("warrior.lunge")!.Modifiers);
        Assert.Equal(spent, tree.PointsSpent);
        Assert.Equal(SkillTreeResult.NotLearned, tree.Pick("warrior.stomp", "pull"));
    }

    [Fact]
    public void A_rank_up_while_the_skill_runs_leaves_the_running_skill_and_applies_from_its_next_start()
    {
        var tree = NewTree();
        Assert.True(tree.TryResolve("warrior.rise", out var running));

        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 1, Lots));
        Assert.Equal(2, tree.Find("warrior.rise")!.Rank);

        Assert.Equal(1, running.Rank);
        Assert.Equal("warrior.rise.r1", running.Name);

        Assert.True(tree.TryResolve("warrior.rise", out var next));
        Assert.Equal(2, next.Rank);
        Assert.Equal("warrior.rise.r2", next.Name);
        // The same hit keeps its id across the ranks.
        Assert.Equal(running.Hits.Select(h => h.AttackId), next.Hits.Select(h => h.AttackId));
    }

    [Fact]
    public void A_use_snapshot_keeps_its_numbers_when_the_rank_changes_before_it_ends()
    {
        var tree = WithLunge();
        Assert.True(tree.TryResolve("warrior.lunge", out var running));
        var before = (string.Join(",", running.Hits.Select(h => h.Hit.Damage)), running.MpCost, running.CooldownTicks, running.Hits.Count);
        // Ranks 2 to 4 raise the damage, lower the cooldown and add a hit (the lunge sample's rows).
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Pick("warrior.lunge", "wide"));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(before, (string.Join(",", running.Hits.Select(h => h.Hit.Damage)), running.MpCost, running.CooldownTicks, running.Hits.Count));
        Assert.Equal("20,15", before.Item1);

        Assert.True(tree.TryResolve("warrior.lunge", out var next));
        Assert.Equal(4, next.Rank);
        Assert.Equal([22, 17, 10], next.Hits.Select(h => h.Hit.Damage));
        Assert.Equal(270, next.CooldownTicks);
        Assert.Equal(running.Hits[0].Hit.HitboxSize * 1.5f, next.Hits[0].Hit.HitboxSize);
    }

    private sealed record Plus5 : SkillEffect
    {
        public override SkillHit Hit(SkillData skill, SkillHit hit) => hit with { Damage = hit.Damage + 5 };
    }

    [Fact]
    public void Effects_reach_the_next_start_and_leave_a_running_snapshot()
    {
        var tree = WithLunge();
        Assert.True(tree.TryResolve("warrior.lunge", out var running));
        var revision = tree.Revision;
        tree.SetEffects([new Plus5()]);
        Assert.True(tree.Revision > revision);
        Assert.Equal([20, 15], running.Hits.Select(h => h.Hit.Damage));
        Assert.True(tree.TryResolve("warrior.lunge", out var next));
        Assert.Equal([25, 20], next.Hits.Select(h => h.Hit.Damage));
        tree.SetEffects([]);
        Assert.True(tree.TryResolve("warrior.lunge", out var plain));
        Assert.Equal([20, 15], plain.Hits.Select(h => h.Hit.Damage));
    }

    [Fact]
    public void A_rank_that_lowers_the_cooldown_leaves_the_running_skills_cooldown_and_reaches_the_next_start()
    {
        var tree = WithLunge();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.True(tree.TryResolve("warrior.lunge", out var running));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.True(tree.TryResolve("warrior.lunge", out var next));
        Assert.Equal(300, running.CooldownTicks);
        Assert.Equal(270, next.CooldownTicks);
    }

    [Fact]
    public void A_pick_while_the_skill_runs_applies_from_its_next_start()
    {
        var tree = WithLunge();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.True(tree.TryResolve("warrior.lunge", out var running));
        Assert.Equal(SkillTreeResult.Done, tree.Pick("warrior.lunge", "pull"));
        Assert.Empty(running.Modifiers);
        Assert.True(tree.TryResolve("warrior.lunge", out var next));
        Assert.Equal(["pull"], next.Modifiers);
    }

    [Fact]
    public void Resolving_an_unchanged_skill_gives_the_same_instance()
    {
        var tree = NewTree();
        Assert.True(tree.TryResolve("warrior.rise", out var first));
        Assert.True(tree.TryResolve("warrior.rise", out var second));
        Assert.Same(first, second);
        Assert.False(tree.TryResolve("warrior.stomp", out _));
        Assert.False(tree.TryResolve("warrior.nothing", out _));
    }

    [Fact]
    public void Every_change_moves_the_revision()
    {
        var tree = WithLunge();
        var revision = tree.Revision;
        Assert.Equal(SkillTreeResult.NotEnoughPoints, tree.RankUp("warrior.lunge", 3, tree.PointsSpent));
        Assert.Equal(revision, tree.Revision);
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(++revision, tree.Revision);
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, 10));
        Assert.Equal(++revision, tree.Revision);
        Assert.Equal(SkillTreeResult.Done, tree.Reset(runActive: false, out _));
        Assert.Equal(++revision, tree.Revision);
    }

    [Fact]
    public void Reset_refunds_every_point_clears_picks_and_keeps_the_basic_set_at_rank_1_and_the_branch()
    {
        var tree = WithLunge();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Pick("warrior.lunge", "pull"));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.bulwark", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Pick("warrior.rise", "high"));
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.wall", 10, Lots));
        Assert.True(tree.TryResolve("warrior.rise", out var before));

        Assert.Equal(SkillTreeResult.Done, tree.Reset(runActive: false, out var unlearned));

        Assert.Equal(0, tree.PointsSpent);
        Assert.Equal(Lots, tree.AvailablePoints(Lots));
        Assert.Equal(["warrior.lunge", "warrior.wall"], unlearned);
        Assert.Equal(
            [new LearnedSkill("warrior.bulwark"), new LearnedSkill("warrior.rise")],
            tree.Learned.OrderBy(l => l.SkillId, StringComparer.Ordinal));
        Assert.Equal(SkillSection.BranchA, tree.Branch);
        Assert.True(tree.TryResolve("warrior.rise", out var after));
        Assert.NotSame(before, after);
        Assert.Equal(1, after.Rank);
        Assert.Empty(after.Modifiers);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.wall", 10, Lots));
    }

    [Fact]
    public void Reset_is_refused_during_a_run()
    {
        var tree = WithLunge();
        var revision = tree.Revision;
        Assert.Equal(SkillTreeResult.RunActive, tree.Reset(runActive: true, out var unlearned));
        Assert.Empty(unlearned);
        Assert.Equal(2, tree.PointsSpent);
        Assert.True(tree.IsLearned("warrior.lunge"));
        Assert.Equal(2, tree.Find("warrior.rise")!.Rank);
        Assert.Equal(revision, tree.Revision);
    }

    [Fact]
    public void The_can_checks_match_the_actions_and_change_nothing()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.CanUnlock("warrior.stomp", 4, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.CanUnlock("warrior.stomp", 5, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.CanRankUp("warrior.rise", 1, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.CanChooseBranch(SkillSection.BranchA, 10));
        Assert.Equal(SkillTreeResult.MilestoneNotReached, tree.CanPick("warrior.rise", "high"));
        Assert.False(tree.IsLearned("warrior.stomp"));
        Assert.Equal(1, tree.Find("warrior.rise")!.Rank);
        Assert.Null(tree.Branch);
        Assert.Equal(0, tree.PointsSpent);
        Assert.Equal(0, tree.Revision);
    }

    [Fact]
    public void Refusals_come_in_a_fixed_order()
    {
        var tree = NewTree();
        // Branch locked, level too low and no points at once: the branch is reported first.
        Assert.Equal(SkillTreeResult.BranchLocked, tree.CanUnlock("warrior.wall", 1, 0));
        // Level too low, prerequisite missing and no points: the level first, then the prerequisite.
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.CanUnlock("warrior.lunge", 1, 0));
        Assert.Equal(SkillTreeResult.PrerequisiteMissing, tree.CanUnlock("warrior.lunge", 3, 0));
    }

    [Fact]
    public void A_null_skill_id_is_an_unknown_skill()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Unlock(null!, 20, Lots));
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.RankUp(null!, 20, Lots));
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Pick(null!, "high"));
        Assert.False(tree.TryResolve(null!, out _));
        Assert.Null(tree.Find(null!));
        Assert.False(tree.IsLearned(null!));
        Assert.False(tree.NeedsPick(null!));
        Assert.Equal(0, tree.PointsSpent);
    }

    [Fact]
    public void Forget_unlearns_one_skill_and_refunds_its_ranks()
    {
        var tree = WithLunge();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.lunge", 3, Lots));
        Assert.Equal(3, tree.PointsSpent);
        var stamp = tree.LearnedStamp("warrior.lunge");
        var revision = tree.Revision;

        Assert.Equal(SkillTreeResult.Done, tree.Forget("warrior.lunge"));
        Assert.False(tree.IsLearned("warrior.lunge"));
        Assert.False(tree.TryResolve("warrior.lunge", out _));
        Assert.Equal(0, tree.LearnedStamp("warrior.lunge"));
        Assert.Equal(1, tree.PointsSpent);
        Assert.True(tree.Revision > revision);
        // Rise, its prerequisite, stays at rank 2.
        Assert.Equal(2, tree.Find("warrior.rise")!.Rank);

        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.lunge", 3, Lots));
        Assert.NotEqual(stamp, tree.LearnedStamp("warrior.lunge"));
        Assert.Equal(1, tree.Find("warrior.lunge")!.Rank);
    }

    [Fact]
    public void Forget_puts_a_basic_set_skill_back_at_rank_1_and_refunds_only_the_paid_ranks()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 3, Lots));
        var stamp = tree.LearnedStamp("warrior.rise");
        var revision = tree.Revision;

        Assert.Equal(SkillTreeResult.Done, tree.Forget("warrior.rise"));

        Assert.Equal(0, tree.PointsSpent);
        Assert.Equal(new LearnedSkill("warrior.rise"), tree.Find("warrior.rise"));
        Assert.True(tree.TryResolve("warrior.rise", out var resolved));
        Assert.Equal(1, resolved.Rank);
        Assert.Equal(stamp, tree.LearnedStamp("warrior.rise"));
        Assert.True(tree.Revision > revision);
    }

    [Fact]
    public void Forgetting_and_relearning_a_basic_set_skill_leaks_no_points()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 3, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rise", 3, Lots));
        Assert.Equal(2, tree.PointsSpent);

        for (var round = 0; round < 3; round++)
        {
            Assert.Equal(SkillTreeResult.Done, tree.Forget("warrior.rise"));
            Assert.Equal(SkillTreeResult.AlreadyLearned, tree.Unlock("warrior.rise", 3, Lots));
            Assert.Equal(0, tree.PointsSpent);
            Assert.Equal(1, tree.Find("warrior.rise")!.Rank);
        }
    }

    [Fact]
    public void Forget_refuses_an_unknown_or_unlearned_skill_and_changes_nothing()
    {
        var tree = NewTree();
        var revision = tree.Revision;
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Forget("warrior.nothing"));
        Assert.Equal(SkillTreeResult.UnknownSkill, tree.Forget(null!));
        Assert.Equal(SkillTreeResult.NotLearned, tree.Forget("warrior.stomp"));
        Assert.Equal(revision, tree.Revision);
    }

    [Fact]
    public void A_forgotten_skill_leaves_the_skillbar_by_itself()
    {
        var tree = WithLunge();
        var bar = new Skillbar(tree);
        Assert.Equal(SkillbarResult.Done, bar.Assign(4, "warrior.lunge"));
        tree.Forget("warrior.lunge");
        Assert.Null(bar.SkillAt(4));
    }
}
