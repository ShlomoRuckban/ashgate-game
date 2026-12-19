using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

public class SkillWindowViewTests
{
    private const string Rise = "warrior.rise";
    private const string Lunge = "warrior.lunge";
    private const string Stomp = "warrior.stomp";
    private const string Wall = "warrior.wall";

    private static Skillbar NewBar()
    {
        var tree = new SkillTree(SkillTreeTests.Data, SkillTreeTests.Skills);
        Assert.Empty(tree.Problems);
        return new Skillbar(tree);
    }

    private static SkillWindowRow RowOf(IReadOnlyList<SkillWindowSection> view, string id) =>
        view.SelectMany(s => s.Rows).Single(r => r.SkillId == id);

    [Fact]
    public void Sections_are_base_then_both_branches_with_the_branches_locked_until_chosen()
    {
        var bar = NewBar();
        var view = SkillWindowView.Build(bar, 1, 0);
        Assert.Equal([SkillSection.Base, SkillSection.BranchA, SkillSection.BranchB], view.Select(s => s.Section));
        Assert.Equal([true, false, false], view.Select(s => s.Open));
        Assert.Equal(["warrior.rise", "warrior.bulwark", "warrior.lunge", "warrior.stomp"], view[0].Rows.Select(r => r.SkillId));
        Assert.Equal([Wall], view[1].Rows.Select(r => r.SkillId));
        Assert.Equal(SkillTreeResult.BranchLocked, RowOf(SkillWindowView.Build(bar, 20, 19), Wall).Unlock);

        Assert.Equal(SkillTreeResult.Done, bar.Tree.ChooseBranch(SkillSection.BranchA, 10));
        view = SkillWindowView.Build(bar, 10, 9);
        Assert.Equal([true, true, false], view.Select(s => s.Open));
        Assert.Equal(SkillTreeResult.Done, RowOf(view, Wall).Unlock);
    }

    [Fact]
    public void A_branch_section_says_whether_it_can_be_chosen_now_and_which_one_is_chosen()
    {
        var bar = NewBar();
        var view = SkillWindowView.Build(bar, 9, 8);
        Assert.Null(view[0].Info);
        Assert.Equal(SkillTreeResult.NotABranch, view[0].Choose);
        Assert.Equal([SkillTreeResult.NotABranch, SkillTreeResult.LevelTooLow, SkillTreeResult.LevelTooLow], view.Select(s => s.Choose));
        Assert.Equal(["Branch A", "Branch B"], view.Skip(1).Select(s => s.Info!.Name));

        view = SkillWindowView.Build(bar, 10, 9);
        Assert.Equal([SkillTreeResult.NotABranch, SkillTreeResult.Done, SkillTreeResult.Done], view.Select(s => s.Choose));
        Assert.All(view, s => Assert.False(s.Chosen));

        Assert.Equal(SkillTreeResult.Done, bar.Tree.ChooseBranch(SkillSection.BranchB, 10));
        view = SkillWindowView.Build(bar, 10, 9);
        Assert.Equal([SkillTreeResult.NotABranch, SkillTreeResult.BranchAlreadyChosen, SkillTreeResult.BranchAlreadyChosen], view.Select(s => s.Choose));
        Assert.Equal([false, false, true], view.Select(s => s.Chosen));
    }

    [Fact]
    public void A_row_shows_the_rank_and_the_buttons_the_tree_would_allow()
    {
        var bar = NewBar();
        var view = SkillWindowView.Build(bar, 1, 0);
        var rise = RowOf(view, Rise);
        Assert.True(rise.Learned);
        Assert.Equal(1, rise.Rank);
        Assert.Equal(5, rise.MaxRank);
        Assert.Equal(SkillTreeResult.AlreadyLearned, rise.Unlock);
        Assert.Equal(SkillTreeResult.NotEnoughPoints, rise.RankUp);
        var stomp = RowOf(view, Stomp);
        Assert.False(stomp.Learned);
        Assert.Equal(5, stomp.RequiredLevel);
        Assert.Equal(SkillTreeResult.LevelTooLow, stomp.Unlock);
        Assert.Equal(SkillTreeResult.NotLearned, stomp.RankUp);
        Assert.Equal(SkillTreeResult.PrerequisiteMissing, RowOf(SkillWindowView.Build(bar, 3, 5), Lunge).Unlock);

        view = SkillWindowView.Build(bar, 5, 4);
        Assert.Equal(SkillTreeResult.Done, RowOf(view, Stomp).Unlock);
        Assert.Equal(SkillTreeResult.Done, RowOf(view, Rise).RankUp);
        Assert.Equal(1, RowOf(view, Stomp).PointCost);
    }

    [Fact]
    public void The_numbers_follow_the_rank_and_an_unlearned_skill_shows_rank_1()
    {
        var bar = NewBar();
        var lunge = RowOf(SkillWindowView.Build(bar, 20, 19), Lunge);
        Assert.Equal((20, 300, 35), (lunge.MpCost, lunge.CooldownTicks, lunge.Damage));

        Assert.Equal(SkillTreeResult.Done, bar.Tree.RankUp(Rise, 20, 19));
        Assert.Equal(SkillTreeResult.Done, bar.Tree.Unlock(Lunge, 20, 19));
        Assert.Equal(SkillTreeResult.Done, bar.Tree.RankUp(Lunge, 20, 19));
        Assert.Equal(SkillTreeResult.Done, bar.Tree.RankUp(Lunge, 20, 19));
        lunge = RowOf(SkillWindowView.Build(bar, 20, 19), Lunge);
        Assert.Equal(3, lunge.Rank);
        Assert.Equal((20, 270, 39), (lunge.MpCost, lunge.CooldownTicks, lunge.Damage));
    }

    [Fact]
    public void A_milestone_rank_without_a_pick_offers_its_two_modifiers_and_blocks_the_rank_up()
    {
        var bar = NewBar();
        Assert.Equal(SkillTreeResult.Done, bar.Tree.RankUp(Rise, 20, 19));
        var rise = RowOf(SkillWindowView.Build(bar, 20, 19), Rise);
        Assert.Null(rise.PickNeeded);
        Assert.Equal(SkillTreeResult.Done, bar.Tree.RankUp(Rise, 20, 19));

        rise = RowOf(SkillWindowView.Build(bar, 20, 19), Rise);
        Assert.Equal(3, rise.PickNeeded?.Rank);
        Assert.Equal(["high", "pull"], rise.PickNeeded!.Options.Select(o => o.Id));
        Assert.Equal(SkillTreeResult.PickNeeded, rise.RankUp);

        Assert.Equal(SkillTreeResult.Done, bar.Tree.Pick(Rise, "pull"));
        rise = RowOf(SkillWindowView.Build(bar, 20, 19), Rise);
        Assert.Null(rise.PickNeeded);
        Assert.Equal(["pull"], rise.Picks);
        Assert.Equal(SkillTreeResult.Done, rise.RankUp);
    }

    [Fact]
    public void A_row_shows_its_slot_and_whether_it_can_be_slotted()
    {
        var bar = NewBar();
        Assert.Equal(SkillbarResult.Done, bar.Assign(5, Rise));
        var view = SkillWindowView.Build(bar, 1, 0);
        Assert.Equal(5, RowOf(view, Rise).Slot);
        Assert.Equal(0, RowOf(view, "warrior.bulwark").Slot);
        Assert.All(view.SelectMany(s => s.Rows), r => Assert.True(r.Slottable));

        var swing = (SkillSamples.Plain("warrior.swing", 6, 4, 20, 300, 6, SkillSamples.Hit(6, 9, 10)) with
        {
            Role = SkillRole.BasicSet, Sequence = Ashgate.Combat.Input.InputSequence.Parse("A+L"), LongPress = true, Slottable = false,
        }).Sanitized(out var problems);
        Assert.Empty(problems);
        var tree = new SkillTree(new SkillTreeData { Entries = [new() { SkillId = swing.Id }] }, [swing]);
        Assert.False(RowOf(SkillWindowView.Build(new Skillbar(tree), 1, 0), swing.Id).Slottable);
    }

    [Fact]
    public void Reset_is_offered_only_outside_a_run()
    {
        Assert.True(SkillWindowView.CanReset(runActive: false));
        Assert.False(SkillWindowView.CanReset(runActive: true));
    }

    [Fact]
    public void A_modifier_line_lists_what_it_changes()
    {
        Assert.Equal("damage +20%, cooldown -60 ticks", SkillWindowView.Describe(new SkillModifier { Id = "a", DamagePercent = 20, CooldownTicks = -60 }));
        Assert.Equal("pulls in from 3 m", SkillWindowView.Describe(new SkillModifier { Id = "b", PullIn = new PullInChange(1.5f, 3f) }));
        Assert.Equal("launch height +30%, MP -5, hitbox x1.5", SkillWindowView.Describe(new SkillModifier
        {
            Id = "c", LaunchHeightFactorAdd = 0.3f, MpCost = -5, HitboxScale = 1.5f,
        }));
        Assert.Equal("1 extra hit, lunge +0.5 m", SkillWindowView.Describe(new SkillModifier
        {
            Id = "d", ExtraHits = [SkillSamples.Hit(10, 11, 5)], LungeDistance = 0.5f,
        }));
        Assert.Equal("no change", SkillWindowView.Describe(new SkillModifier { Id = "e" }));
    }
}
