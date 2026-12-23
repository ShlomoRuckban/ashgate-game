using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

public class SkillbarTests
{
    private const int Lots = 19;
    private const string Rise = "warrior.rise";
    private const string Bulwark = "warrior.bulwark";
    private const string Lunge = "warrior.lunge";
    private const string Stomp = "warrior.stomp";
    private const string Ultimate = "warrior.ultimate";

    private static SkillData UltimateData => SkillSamples.Plain(Ultimate, 10, 10, 20, 0, 0, SkillSamples.Hit(10, 19, 100)) with
    {
        Role = SkillRole.Ultimate, Section = SkillSection.BranchA, StartsOn = SkillStart.Both,
    };

    /// <summary>The tree tests' tree plus a branch A ultimate at level 10.</summary>
    private static SkillTree NewTree()
    {
        var data = SkillTreeTests.Data with
        {
            Entries = [.. SkillTreeTests.Data.Entries, new SkillTreeEntry { SkillId = Ultimate, RequiredLevel = 10 }],
        };
        var tree = new SkillTree(data, [.. SkillTreeTests.Skills, UltimateData.Sanitized(out _)]);
        Assert.Empty(tree.Problems);
        return tree;
    }

    /// <summary>Rise at rank 2, Lunge and Stomp learned.</summary>
    private static SkillTree Learned()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.RankUp(Rise, 5, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(Lunge, 5, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(Stomp, 5, Lots));
        return tree;
    }

    private static SkillUser NewUser(int maxMp = 100) => new(new MpTuning { MaxMp = maxMp });

    private static string?[] Contents(Skillbar bar) => Enumerable.Range(1, Skillbar.SlotCount).Select(bar.SkillAt).ToArray();

    private static void AssertSlots(Skillbar bar, params string?[] expected) =>
        Assert.Equal(string.Join(", ", expected.Select(s => s ?? "-")), string.Join(", ", Contents(bar).Select(s => s ?? "-")));

    [Fact]
    public void Nine_slots_start_empty()
    {
        var bar = new Skillbar(NewTree());
        Assert.Equal(9, Skillbar.SlotCount);
        Assert.All(Contents(bar), Assert.Null);
        Assert.Null(bar.SkillAt(0));
        Assert.Null(bar.SkillAt(10));
        Assert.Equal(0, bar.SlotOf(Rise));
    }

    [Fact]
    public void Assign_puts_a_learned_skill_in_a_slot_with_or_without_a_sequence()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        Assert.Equal(SkillbarResult.Done, bar.Assign(3, Rise));
        Assert.Equal(SkillbarResult.Done, bar.Assign(9, Stomp));
        Assert.Equal(SkillbarResult.Done, bar.Assign(1, Lunge));
        AssertSlots(bar, Lunge, null, Rise, null, null, null, null, null, Stomp);
        Assert.Equal(3, bar.SlotOf(Rise));
        Assert.Equal(9, bar.SlotOf(Stomp));
        Assert.Equal(1, bar.SlotOf(Lunge));
    }

    [Fact]
    public void Assigning_a_skill_to_another_slot_moves_it()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(2, Stomp);
        Assert.Equal(SkillbarResult.Done, bar.Assign(5, Stomp));
        AssertSlots(bar, null, null, null, null, Stomp, null, null, null, null);
        Assert.Equal(5, bar.SlotOf(Stomp));
    }

    [Fact]
    public void A_skill_is_never_in_two_slots()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        string[] ids = [Rise, Bulwark, Lunge, Stomp];
        var rng = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            Assert.Equal(SkillbarResult.Done, bar.Assign(rng.Next(1, 10), ids[rng.Next(ids.Length)]));
            foreach (var id in ids) Assert.True(Contents(bar).Count(s => s == id) <= 1, $"{id} in two slots after step {i}");
        }
    }

    [Fact]
    public void Assigning_into_a_filled_slot_takes_the_old_skill_off_the_bar()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(4, Rise);
        bar.Assign(6, Stomp);
        Assert.Equal(SkillbarResult.Done, bar.Assign(4, Stomp));
        AssertSlots(bar, null, null, null, Stomp, null, null, null, null, null);
        Assert.Equal(0, bar.SlotOf(Rise));
    }

    [Fact]
    public void Clear_empties_a_slot()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(7, Lunge);
        Assert.True(bar.Clear(7));
        Assert.Null(bar.SkillAt(7));
        Assert.Equal(0, bar.SlotOf(Lunge));
        Assert.False(bar.Clear(7));
        Assert.False(bar.Clear(0));
        Assert.False(bar.Clear(10));
    }

    [Fact]
    public void An_unlearned_skill_cant_be_assigned()
    {
        var tree = NewTree();
        var bar = new Skillbar(tree);
        Assert.Equal(SkillbarResult.NotLearned, bar.Assign(1, Stomp));
        Assert.Equal(SkillbarResult.NotLearned, bar.Assign(1, Ultimate));
        Assert.Equal(SkillbarResult.NotLearned, bar.Assign(1, "warrior.nothing"));
        Assert.Equal(SkillbarResult.NotLearned, bar.Assign(1, null!));
        Assert.All(Contents(bar), Assert.Null);
    }

    [Fact]
    public void A_skill_that_is_not_slottable_is_refused_in_every_slot_and_leaves_the_bar_as_it_was()
    {
        const string sideSwing = "warrior.side_swing";
        var swing = (SkillSamples.Plain(sideSwing, 6, 4, 20, 240, 15, SkillSamples.Hit(6, 9, 20)) with
        {
            Role = SkillRole.BasicSet, Sequence = Ashgate.Combat.Input.InputSequence.Parse("A+L"), LongPress = true, Slottable = false,
        }).Sanitized(out var problems);
        Assert.Empty(problems);
        var tree = new SkillTree(SkillTreeTests.Data, [.. SkillTreeTests.Skills, swing]);
        Assert.True(tree.IsLearned(sideSwing));
        var bar = new Skillbar(tree);
        Assert.Equal(SkillbarResult.Done, bar.Assign(2, Rise));
        var revision = bar.Revision;

        for (var slot = 1; slot <= Skillbar.SlotCount; slot++) Assert.Equal(SkillbarResult.NotSlottable, bar.Assign(slot, sideSwing));
        AssertSlots(bar, null, Rise, null, null, null, null, null, null, null);
        Assert.Equal(revision, bar.Revision);
        Assert.Equal(0, bar.SlotOf(sideSwing));
        // An out-of-range slot is still a bad slot first.
        Assert.Equal(SkillbarResult.BadSlot, bar.Assign(0, sideSwing));
    }

    [Fact]
    public void Only_slots_1_to_9_take_a_skill()
    {
        var tree = NewTree();
        var bar = new Skillbar(tree);
        Assert.Equal(SkillbarResult.BadSlot, bar.Assign(0, Rise));
        Assert.Equal(SkillbarResult.BadSlot, bar.Assign(10, Rise));
        Assert.Equal(SkillbarResult.BadSlot, bar.Assign(-1, Rise));
        Assert.All(Contents(bar), Assert.Null);
    }

    [Fact]
    public void A_tree_reset_clears_the_slots_of_the_skills_it_unlearned()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(1, Lunge);
        bar.Assign(2, Rise);
        bar.Assign(5, Stomp);
        Assert.Equal(SkillTreeResult.Done, tree.Reset(runActive: false, out var unlearned));
        Assert.Equal([Lunge, Stomp], unlearned);
        AssertSlots(bar, null, Rise, null, null, null, null, null, null, null);
    }

    [Fact]
    public void A_skill_learned_again_after_a_reset_doesnt_come_back_to_its_old_slot()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(4, Stomp);
        Assert.Equal(SkillTreeResult.Done, tree.Reset(runActive: false, out _));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(Stomp, 5, Lots));

        Assert.Null(bar.SkillAt(4));
        Assert.Equal(0, bar.SlotOf(Stomp));
        Assert.Equal(SkillSlotStatus.Empty, bar.View(4, NewUser(), wrathFull: false).Status);
        Assert.Equal(SkillbarResult.Done, bar.Assign(4, Stomp));
        Assert.Equal(Stomp, bar.SkillAt(4));
    }

    [Fact]
    public void Rank_ups_and_picks_keep_the_skill_in_its_slot()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(1, Lunge);
        bar.Assign(2, Rise);
        Assert.Equal(SkillTreeResult.Done, tree.RankUp(Lunge, 5, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp(Lunge, 5, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Pick(Lunge, "pull"));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp(Rise, 5, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Reset(runActive: false, out _));
        AssertSlots(bar, null, Rise, null, null, null, null, null, null, null);
    }

    [Fact]
    public void A_reset_refused_in_a_run_clears_nothing()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(1, Lunge);
        Assert.Equal(SkillTreeResult.RunActive, tree.Reset(runActive: true, out _));
        Assert.Equal(Lunge, bar.SkillAt(1));
    }

    [Fact]
    public void Revision_goes_up_on_every_change_only()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        var r = bar.Revision;
        bar.Assign(1, Lunge);
        Assert.Equal(++r, bar.Revision);
        bar.Assign(1, Lunge);
        bar.Assign(0, Lunge);
        bar.Assign(2, "warrior.nothing");
        bar.Clear(3);
        Assert.Equal(r, bar.Revision);
        bar.Assign(2, Lunge);
        Assert.Equal(++r, bar.Revision);
        bar.Clear(2);
        Assert.Equal(++r, bar.Revision);
        bar.Assign(2, Lunge);
        Assert.Equal(++r, bar.Revision);
        tree.RankUp(Rise, 5, Lots);
        Assert.Equal(r, bar.Revision);
        tree.Reset(false, out _);
        Assert.Equal(++r, bar.Revision);
    }

    [Fact]
    public void An_empty_slot_shows_empty_and_doesnt_dim()
    {
        var view = new Skillbar(NewTree()).View(4, NewUser(), wrathFull: false);
        Assert.Equal(new SkillSlotView(4, null, SkillSlotStatus.Empty, 0f), view);
        Assert.False(view.Dimmed);
    }

    [Fact]
    public void A_ready_skill_shows_ready_and_doesnt_dim()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(2, Lunge);
        var view = bar.View(2, NewUser(), wrathFull: false);
        Assert.Equal(new SkillSlotView(2, Lunge, SkillSlotStatus.Ready, 0f), view);
        Assert.False(view.Dimmed);
    }

    [Fact]
    public void A_cooling_down_slot_dims_with_the_fraction_left_until_the_exact_tick_it_is_ready()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        var user = NewUser();
        bar.Assign(2, Lunge);
        Assert.True(tree.TryResolve(Lunge, out var lunge));
        Assert.True(user.TryStart(lunge, false, false, out _));

        var view = bar.View(2, user, wrathFull: false);
        Assert.Equal(SkillSlotStatus.CoolingDown, view.Status);
        Assert.True(view.Dimmed);
        Assert.Equal(1f, view.CooldownFraction);

        for (var i = 0; i < 150; i++) user.Tick();
        Assert.Equal(0.5f, bar.View(2, user, wrathFull: false).CooldownFraction);
        for (var i = 0; i < 149; i++) user.Tick();
        Assert.Equal(SkillSlotStatus.CoolingDown, bar.View(2, user, wrathFull: false).Status);
        user.Tick();
        Assert.Equal(new SkillSlotView(2, Lunge, SkillSlotStatus.Ready, 0f), bar.View(2, user, wrathFull: false));
    }

    [Fact]
    public void A_slot_short_of_mp_dims_and_lights_again_once_mp_covers_the_cost()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        var user = NewUser();
        bar.Assign(2, Stomp);
        Assert.True(user.Mp.TrySpend(81));

        var view = bar.View(2, user, wrathFull: false);
        Assert.Equal(new SkillSlotView(2, Stomp, SkillSlotStatus.ShortMp, 0f), view);
        Assert.True(view.Dimmed);

        for (var i = 0; i < 12; i++) user.Tick();
        Assert.Equal(20, user.Mp.Current);
        Assert.Equal(SkillSlotStatus.Ready, bar.View(2, user, wrathFull: false).Status);
    }

    [Fact]
    public void Cooldown_shows_before_short_mp()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        var user = NewUser();
        bar.Assign(2, Lunge);
        Assert.True(tree.TryResolve(Lunge, out var lunge));
        Assert.True(user.TryStart(lunge, false, false, out _));
        user.Mp.TrySpend(user.Mp.Current);
        Assert.Equal(SkillSlotStatus.CoolingDown, bar.View(2, user, wrathFull: false).Status);
    }

    [Fact]
    public void An_ultimate_dims_until_the_wrath_gauge_is_full_and_lights_the_tick_it_fills()
    {
        var tree = NewTree();
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(Ultimate, 10, Lots));
        var bar = new Skillbar(tree);
        Assert.Equal(SkillbarResult.Done, bar.Assign(9, Ultimate));
        var user = NewUser();
        var gauge = new WrathGauge(new WrathTuning { Max = 100, DealtPerHp = 1 });
        gauge.Unlock();

        gauge.OnHitDealt(99);
        var dim = bar.View(9, user, gauge.IsFull);
        Assert.Equal(new SkillSlotView(9, Ultimate, SkillSlotStatus.WrathNotFull, 0f), dim);
        Assert.True(dim.Dimmed);

        Assert.True(gauge.OnHitDealt(1));
        var lit = bar.View(9, user, gauge.IsFull);
        Assert.Equal(new SkillSlotView(9, Ultimate, SkillSlotStatus.Ready, 0f), lit);
        Assert.False(lit.Dimmed);
    }

    [Fact]
    public void A_ground_skill_shows_the_same_in_the_air()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        var user = NewUser();
        bar.Assign(2, Stomp);
        Assert.True(tree.TryResolve(Stomp, out var stomp));
        Assert.Equal(SkillRefusal.WrongPlace, user.CanFire(stomp, airborne: true, wrathFull: false));
        Assert.Equal(SkillSlotStatus.Ready, bar.View(2, user, wrathFull: false).Status);
    }

    [Fact]
    public void A_slot_whose_skill_the_tree_unlearned_shows_empty()
    {
        var tree = Learned();
        var bar = new Skillbar(tree);
        bar.Assign(2, Stomp);
        tree.Reset(false, out _);
        Assert.Equal(new SkillSlotView(2, null, SkillSlotStatus.Empty, 0f), bar.View(2, NewUser(), wrathFull: false));
    }

    [Fact]
    public void A_slot_outside_1_to_9_shows_empty() =>
        Assert.Equal(SkillSlotStatus.Empty, new Skillbar(NewTree()).View(10, NewUser(), wrathFull: false).Status);
}
