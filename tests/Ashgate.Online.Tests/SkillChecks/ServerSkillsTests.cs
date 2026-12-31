using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.SkillChecks;
using static Ashgate.Online.Tests.SkillChecks.SkillWorld;

namespace Ashgate.Online.Tests.SkillChecks;

public class ServerSkillsTests
{
    private static ReportedStart Start(string skillId, long tick) => new(tick, StartKind.Skill, skillId);

    private static JudgedStart Judged(ReportedStart start, long? gapTick = null) => new(start, gapTick ?? start.OwnTick);

    private static SkillRefusalReason? Check(ServerSkills skills, string skillId, long tick = 1000, RequestGate gate = RequestGate.Accept) =>
        skills.Check(skillId, tick, gate, out _);

    private static SkillUse Take(ServerSkills skills, string skillId, long tick)
    {
        var use = skills.Start(Start(skillId, tick), RequestGate.Accept, out var refusal);
        Assert.Null(refusal);
        return use!;
    }

    private static SkillWorld WithUltimate(SkillSection branch = SkillSection.BranchA)
    {
        var world = new SkillWorld();
        world.ChooseBranch(branch);
        world.Learn(branch == SkillSection.BranchA ? UltA : UltB);
        world.Skills.Sync();
        return world;
    }

    // Refusals, one per reason.

    [Fact]
    public void A_learned_skill_with_mp_and_no_cooldown_passes()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        Assert.Null(world.Skills.Check(Strike, 1000, RequestGate.Accept, out var skill));
        Assert.Equal(Strike, skill!.Id);
    }

    [Theory]
    [InlineData("test.unknown")]
    [InlineData(Strike)]
    [InlineData(Focus)]
    public void An_unknown_unlearned_or_passive_skill_is_refused_as_not_learned(string skillId)
    {
        var world = new SkillWorld();
        world.Learn(Focus);
        Assert.Equal(SkillRefusalReason.NotLearned, Check(world.Skills, skillId));
    }

    [Fact]
    public void A_skill_of_the_branch_not_chosen_is_refused_as_not_learned_also_after_a_branch_change()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        Assert.Null(Check(world.Skills, UltA));
        Assert.Equal(SkillRefusalReason.NotLearned, Check(world.Skills, UltB));
        Assert.Equal(SkillTreeResult.Done, world.Player.Tree.ChangeBranch(SkillSection.BranchB, 10, runActive: false, out _));
        Assert.Equal(SkillRefusalReason.NotLearned, Check(world.Skills, UltA));
    }

    [Fact]
    public void A_skill_on_cooldown_at_its_start_tick_is_refused_and_ready_on_the_cooldowns_last_tick()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        Take(world.Skills, Strike, 1000);
        world.Skills.Mp.Refill();
        Assert.Equal(SkillRefusalReason.Cooldown, Check(world.Skills, Strike, 1299));
        Assert.Null(Check(world.Skills, Strike, 1300));
    }

    [Fact]
    public void A_skill_short_of_mp_is_refused_and_the_items_cut_cost_is_what_counts()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        world.Skills.Mp.Set(19);
        Assert.Equal(SkillRefusalReason.ShortMp, Check(world.Skills, Strike));
        world.Wear(Helm);
        // The helm cuts the cost by 20%: 20 becomes 16.
        Assert.Null(world.Skills.Check(Strike, 1000, RequestGate.Accept, out var skill));
        Assert.Equal(16, skill!.MpCost);
        world.Skills.Mp.Set(15);
        Assert.Equal(SkillRefusalReason.ShortMp, Check(world.Skills, Strike));
    }

    [Fact]
    public void An_ultimate_without_a_full_gauge_is_refused()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(999);
        Assert.Equal(SkillRefusalReason.WrathNotFull, Check(world.Skills, UltA));
        world.Skills.Wrath.Gauge.DevSet(1000);
        Assert.Null(Check(world.Skills, UltA));
    }

    [Theory]
    [InlineData(RequestGate.Hold)]
    [InlineData(RequestGate.Refuse)]
    public void A_skill_stamped_inside_a_forced_states_window_is_refused(RequestGate gate)
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        Assert.Equal(SkillRefusalReason.ForcedState, Check(world.Skills, Strike, gate: gate));
        Assert.Null(world.Skills.Start(Start(Strike, 1000), gate, out var refusal));
        Assert.Equal(SkillRefusalReason.ForcedState, refusal);
        Assert.Equal(world.Skills.Mp.Max, world.Skills.Mp.Current);
    }

    [Fact]
    public void A_skill_pressed_while_its_forced_state_is_unacknowledged_is_refused_through_the_motion_gate()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        var motion = new DungeonMotion(new MotionTuning(), new Ashgate.Combat.Movement.DodgeTuning(), _ => null, _ => { });
        motion.Join(Me, new PresencePose(0, 0, 0, 0, PoseState.Moving, PoseFlags.None), 1000);
        var forced = motion.Force(Me, new PresencePose(1, 0, 0, 0, PoseState.Moving, PoseFlags.None), 1010, "test")!;
        Assert.Equal(SkillRefusalReason.ForcedState, Check(world.Skills, Strike, 1005, motion.JudgeRequest(Me, 1005, 1011)));
        Assert.Null(Check(world.Skills, Strike, forced.CancelFromTick - 1, motion.JudgeRequest(Me, forced.CancelFromTick - 1, forced.CancelFromTick)));
    }

    [Fact]
    public void Refusals_come_in_order_forced_state_then_learned_then_cooldown_then_wrath_then_mp()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        Take(world.Skills, Strike, 1000);
        world.Skills.Mp.Set(0);
        Assert.Equal(SkillRefusalReason.Cooldown, Check(world.Skills, Strike, 1001));
        Assert.Equal(SkillRefusalReason.ForcedState, Check(world.Skills, Strike, 1001, RequestGate.Refuse));
        var ult = WithUltimate();
        ult.Skills.Mp.Set(0);
        Assert.Equal(SkillRefusalReason.WrathNotFull, Check(ult.Skills, UltA));
    }

    // Taking a start.

    [Fact]
    public void A_taken_start_pays_this_uses_mp_and_starts_its_cooldown_from_its_own_tick()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        world.Wear(Helm);
        var max = world.Skills.Mp.Current;
        var use = Take(world.Skills, Strike, 995);
        Assert.Equal(max - 16, world.Skills.Mp.Current);
        Assert.Equal((16, 995L, (long?)1295), (use.MpPaid, use.StartTick, use.CooldownReadyAt));
        Assert.Equal(300, world.Skills.CooldownTicksLeft(Strike, 995));
        Assert.Equal(1, world.Skills.CooldownTicksLeft(Strike, 1294));
        Assert.Same(use, world.Skills.Running);
    }

    [Fact]
    public void CanStart_changes_nothing_and_lets_starts_that_are_not_skills_pass()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        Assert.True(world.Skills.CanStart(Judged(Start(Strike, 1000))));
        Assert.True(world.Skills.CanStart(Judged(Start(Strike, 1000))));
        Assert.Equal(world.Skills.Mp.Max, world.Skills.Mp.Current);
        Assert.False(world.Skills.CanStart(Judged(Start(Ward, 1000))));
        Assert.True(world.Skills.CanStart(Judged(new ReportedStart(1000, StartKind.Attack, "warrior.l1"))));
        Assert.True(world.Skills.CanStart(Judged(new ReportedStart(1000, StartKind.Dodge, ""))));
    }

    [Fact]
    public void CanStart_counts_the_mp_and_cooldowns_of_the_skill_starts_its_report_already_took()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        world.Learn(Ward);
        var first = Judged(Start(Strike, 1000));
        Assert.True(world.Skills.CanStart(first));
        Assert.False(world.Skills.CanStart(Judged(Start(Strike, 1011)), [first]));
        Assert.True(world.Skills.CanStart(Judged(Start(Strike, 1300)), [first]));

        world.Skills.Mp.Set(25);
        Assert.True(world.Skills.CanStart(Judged(Start(Ward, 1011)), []));
        Assert.False(world.Skills.CanStart(Judged(Start(Ward, 1011)), [first]));
        Assert.Equal(25, world.Skills.Mp.Current);
    }

    // CanStart asked first, then Start on the same state: the sync inside moves MP, and both must see the moved pool.
    private static void AssertCanStartAgreesWithStart(SkillWorld world, JudgedStart start, bool expected, IReadOnlyList<JudgedStart>? earlier = null)
    {
        var can = world.Skills.CanStart(start, earlier);
        foreach (var e in earlier ?? []) Assert.NotNull(world.Skills.Start(e, RequestGate.Accept, out _));
        var taken = world.Skills.Start(start, RequestGate.Accept, out _) is not null;
        Assert.Equal(taken, can);
        Assert.Equal(expected, taken);
    }

    private static SkillWorld StrikeAt19()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        world.Skills.Sync();
        world.Skills.Mp.Set(19);
        return world;
    }

    [Fact]
    public void A_level_up_since_the_last_sync_counts_its_mp_in_CanStart_and_Start_alike()
    {
        var world = StrikeAt19();
        Assert.True(world.Player.SetLevel(11, 0));
        AssertCanStartAgreesWithStart(world, Judged(Start(Strike, 100)), expected: true);

        // Start alone, with no CanStart before it to sync, sees the level's MP too.
        var alone = StrikeAt19();
        Assert.True(alone.Player.SetLevel(11, 0));
        Assert.NotNull(alone.Skills.Start(Start(Strike, 100), RequestGate.Accept, out _));
    }

    [Fact]
    public void A_passive_learned_since_the_last_sync_counts_its_mp_in_CanStart_and_Start_alike()
    {
        var world = StrikeAt19();
        world.Learn(Focus);
        AssertCanStartAgreesWithStart(world, Judged(Start(Strike, 100)), expected: true);
    }

    [Fact]
    public void Mp_gear_taken_off_since_the_last_sync_lowers_mp_in_CanStart_and_Start_alike()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        world.Wear(Helm);
        world.Skills.Sync();
        world.Skills.Mp.Refill();
        Assert.Equal(ItemRefusal.None, world.Player.Items.Equipment.TryUnequip(Helm.Slot!));
        // Five Strikes at 20 MP leave 28 of the helm's full pool, 18 of the pool without it.
        var earlier = Enumerable.Range(0, 5).Select(i => Judged(Start(Strike, 1000 + 300 * i))).ToList();
        AssertCanStartAgreesWithStart(world, Judged(Start(Strike, 2500)), expected: false, earlier);
    }

    [Fact]
    public void A_cooldown_counts_from_the_gap_tick_so_an_honest_press_after_a_stall_is_not_refused()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        // Stamped 1000, it arrived at 1060 after a stall: its own tick clamps to 1043, its gap tick stays 1000.
        var use = world.Skills.Start(Judged(Start(Strike, 1043), 1000), RequestGate.Accept, out _)!;
        Assert.Equal(1043, use.StartTick);
        Assert.Equal(1300, use.CooldownReadyAt);
        world.Skills.Mp.Refill();
        Assert.Equal(SkillRefusalReason.Cooldown, Check(world.Skills, Strike, 1299));
        Assert.Null(Check(world.Skills, Strike, 1300));
        Assert.Equal(240, world.Skills.Resources(1060).Cooldowns.Single().TicksLeft);
    }

    // The use snapshot.

    /// <summary>Solo's steps for a use snapshot (<c>PlayerController.SyncPassives</c>, <c>ApplyItems</c>, <c>SyncWrath</c>), on a player of its own.</summary>
    private static ResolvedSkill SoloSnapshot(SkillWorld world, ServerPlayer player, string skillId)
    {
        var tree = player.Tree;
        var pool = new MpPool(Mp);
        var wrath = new PlayerWrath(Wrath, (min, _) => min);
        pool.SetPassiveMax(tree.Passives.MaxMp);
        var equipment = player.Items.Equipment;
        var board = player.Items.RuneBoard;
        equipment.SetLevel(player.Level.Level);
        board.SetLevel(player.Level.Level);
        var runes = board.Effects(tree.IsLearned);
        var totals = player.Items.Inventory.Catalog.Tuning.Capped(equipment.Effects, runes, pool.Tuning.MaxMp);
        tree.SetEffects(totals.SkillEffects);
        tree.SetRunes(world.Runes.For(runes));
        wrath.SyncBranch(tree.Branch is not null);
        tree.SetBuffDamagePercent(wrath.DamagePercent);
        Assert.True(tree.TryResolve(skillId, out var skill));
        return skill;
    }

    private static void SameSnapshot(ResolvedSkill expected, ResolvedSkill actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Data.Id, actual.Data.Id);
        Assert.Equal(expected.Data.Rune?.Tag, actual.Data.Rune?.Tag);
        Assert.Equal(expected.MpCost, actual.MpCost);
        Assert.Equal(expected.CooldownTicks, actual.CooldownTicks);
        Assert.Equal(expected.PerfectGuardTicks, actual.PerfectGuardTicks);
        Assert.Equal(expected.Frames, actual.Frames);
        Assert.Equal(expected.Hits, actual.Hits);
        Assert.Equal(expected.RunBlast, actual.RunBlast);
    }

    [Fact]
    public void The_servers_snapshot_equals_solos_for_the_same_rank_items_and_runes()
    {
        var world = new SkillWorld();
        foreach (var p in new[] { world.Player, world.OtherPlayer })
        {
            world.Learn(Strike, 2, p);
            world.Learn(Focus, 1, p);
            world.Wear(Helm, player: p);
            world.Wear(StrikeRune, Rarity.Rare, p);
        }
        var use = Take(world.Skills, Strike, 1000);
        var solo = SoloSnapshot(world, world.OtherPlayer, Strike);
        SameSnapshot(solo, use.Skill);
        // The items and the rune count: cheaper, shorter, harder and with the rune's extra hit, against the bare rank-2 data.
        var bare = SkillList.Single(s => s.Id == Strike).Resolve(2);
        Assert.Equal(16, use.Skill.MpCost);
        Assert.True(use.Skill.CooldownTicks < bare.CooldownTicks);
        Assert.Equal(2, use.Skill.Hits.Count);
        Assert.True(use.Skill.Hits[0].Hit.Damage > bare.Hits[0].Hit.Damage);
    }

    [Fact]
    public void A_use_keeps_its_snapshot_while_the_next_start_takes_the_changed_record()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        var first = Take(world.Skills, Strike, 1000);
        world.Wear(Helm);
        world.Skills.Mp.Refill();
        var second = Take(world.Skills, Strike, 1300);
        Assert.Equal(20, first.Skill.MpCost);
        Assert.Equal(16, second.Skill.MpCost);
    }

    [Fact]
    public void Max_mp_takes_the_passives_and_the_items_and_the_first_sync_fills_it()
    {
        var world = new SkillWorld();
        world.Learn(Focus);
        world.Wear(Helm);
        world.Skills.Sync();
        Assert.True(world.Player.Level.MaxMpBonus > 0);
        Assert.Equal(SoloMaxMp(world), world.Skills.Mp.Max);
        // A fresh record (no item max set yet) starts full.
        var fresh = new ServerSkills(world.Player, world.Runes, Mp, Wrath, Guard, new ServerSkillTuning(), RunSeed);
        Assert.Equal(fresh.Mp.Max, fresh.Mp.Current);
        Assert.Equal(SoloMaxMp(world), fresh.Mp.Max);
    }

    [Fact]
    public void A_level_up_raises_max_mp_and_mp_by_the_levels_gain_at_the_next_sync()
    {
        var world = new SkillWorld();
        world.Skills.Mp.Set(50);
        var before = world.Skills.Mp.Max;
        Assert.True(world.Player.SetLevel(12, 0));
        world.Skills.Sync();
        Assert.Equal(SoloMaxMp(world), world.Skills.Mp.Max);
        Assert.True(world.Skills.Mp.Max > before);
        Assert.Equal(50 + world.Skills.Mp.Max - before, world.Skills.Mp.Current);
    }

    // Max MP as solo's PlayerController composes it: the level's gain, the learned passives and the equipped items.
    private static int SoloMaxMp(SkillWorld world)
    {
        var solo = new MpPool(Mp);
        solo.SetMaxBonus(world.Player.Level.MaxMpBonus);
        solo.SetPassiveMax(world.Player.Tree.Passives.MaxMp);
        solo.SetItemMax(world.Skills.Items.Stats.MaxMp);
        return solo.Max;
    }

    // MP, cooldowns and Wrath over server ticks.

    [Fact]
    public void Mp_regenerates_once_per_server_tick_and_a_gap_catches_up()
    {
        var world = new SkillWorld();
        world.Skills.Mp.Set(0);
        // 6 MP a second: one point every 10 ticks.
        world.Skills.Step(1000);
        for (var t = 1001; t <= 1010; t++) world.Skills.Step(t);
        Assert.Equal(1, world.Skills.Mp.Current);
        world.Skills.Step(1050);
        Assert.Equal(5, world.Skills.Mp.Current);
        world.Skills.Step(1050);
        world.Skills.Step(1040);
        Assert.Equal(5, world.Skills.Mp.Current);
    }

    [Fact]
    public void Two_players_roll_from_separate_streams_and_the_same_seeds_roll_the_same_again()
    {
        static List<int> Rolls(ServerSkills skills)
        {
            var rolls = new List<int>();
            for (var i = 0; i < 8; i++)
            {
                skills.Wrath.Gauge.DevSet(0);
                skills.OnHitTaken(HitOutcome.PerfectGuard, 0, killed: false, tick: 1000 + i);
                Assert.Equal(i + 1, skills.Wrath.Rolls);
                rolls.Add(skills.Wrath.LastRoll);
            }
            return rolls;
        }
        static SkillWorld Branched(ulong runSeed = RunSeed)
        {
            var world = new SkillWorld(runSeed: runSeed);
            world.ChooseBranch(SkillSection.BranchA);
            world.ChooseBranch(SkillSection.BranchA, world.OtherPlayer);
            return world;
        }
        var first = Branched();
        var again = Branched();
        var mine = Rolls(first.Skills);
        var theirs = Rolls(first.OtherSkills);
        Assert.NotEqual(mine, theirs);
        Assert.Equal(mine, Rolls(again.Skills));
        Assert.Equal(theirs, Rolls(again.OtherSkills));
        Assert.All(mine, r => Assert.InRange(r, 50, 100));
        Assert.NotEqual(mine, Rolls(Branched(RunSeed + 1).Skills));
        Assert.NotEqual(ServerSkills.RollSeed(RunSeed, Me), LootRng.Derive(RunSeed, Me, LootStream.Chest));
    }

    [Fact]
    public void An_ultimate_fires_on_its_first_active_tick_empties_the_gauge_and_its_buff_joins_the_next_snapshots()
    {
        var world = WithUltimate();
        world.Learn(Strike);
        world.Skills.Wrath.Gauge.DevSet(1000);
        var use = Take(world.Skills, UltA, 1000);
        for (var t = 1000; t < 1008; t++) Assert.Equal(WrathEvents.None, world.Skills.Advance(t));
        Assert.True(world.Skills.Wrath.Gauge.IsFull);
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, world.Skills.Advance(1008));
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.True(use.FiredWrath);
        Assert.Equal(20, world.Player.Tree.BuffDamagePercent);
        var bare = SkillList.Single(s => s.Id == Strike).Resolve(1);
        Assert.Null(world.Skills.Check(Strike, 1009, RequestGate.Accept, out var buffed));
        Assert.Equal(bare.Hits[0].Hit.Damage * 120 / 100, buffed!.Hits[0].Hit.Damage);
    }

    [Fact]
    public void An_ultimate_start_that_arrives_after_its_first_active_tick_fires_at_once()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        world.Skills.Advance(1009);
        Take(world.Skills, UltA, 1000);
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, world.Skills.Advance(1010));
    }

    [Fact]
    public void The_players_own_action_in_the_ultimates_startup_empties_the_gauge_and_a_hit_keeps_it()
    {
        var own = WithUltimate();
        own.Skills.Wrath.Gauge.DevSet(1000);
        Take(own.Skills, UltA, 1000);
        own.Skills.Advance(1002);
        own.Skills.Interrupt(1003, ownAction: true);
        Assert.Equal(WrathEvents.StartupCancelled, own.Skills.Advance(1003));
        Assert.Equal(0, own.Skills.Wrath.Gauge.Current);

        var hit = WithUltimate();
        hit.Skills.Wrath.Gauge.DevSet(1000);
        Take(hit.Skills, UltA, 1000);
        hit.Skills.Advance(1002);
        hit.Skills.Interrupt(1003, ownAction: false);
        Assert.Equal(WrathEvents.None, hit.Skills.Advance(1003));
        Assert.True(hit.Skills.Wrath.Gauge.IsFull);
        Assert.Null(hit.Skills.Running);
    }

    [Fact]
    public void An_ultimate_start_and_an_own_cancel_in_its_startup_in_one_arrival_empty_the_gauge()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        world.Skills.Advance(999);
        Take(world.Skills, UltA, 1000);
        world.Skills.Interrupt(1003, ownAction: true);
        var events = WrathEvents.None;
        for (var t = 1000; t < 1020; t++) events |= world.Skills.Advance(t);
        Assert.Equal(WrathEvents.StartupCancelled, events);
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
    }

    [Fact]
    public void An_ultimate_start_and_a_hit_in_its_startup_in_one_arrival_keep_the_gauge()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        world.Skills.Advance(999);
        Take(world.Skills, UltA, 1000);
        world.Skills.Interrupt(1003, ownAction: false);
        world.Skills.Interrupt(1004, ownAction: true);
        for (var t = 1000; t < 1020; t++) Assert.Equal(WrathEvents.None, world.Skills.Advance(t));
        Assert.True(world.Skills.Wrath.Gauge.IsFull);
    }

    [Fact]
    public void An_ultimate_start_and_an_own_cancel_past_its_first_active_tick_in_one_arrival_fire_it()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        world.Skills.Advance(999);
        var use = Take(world.Skills, UltA, 1000);
        world.Skills.Interrupt(1010, ownAction: true);
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, world.Skills.Advance(1000));
        Assert.True(use.FiredWrath);
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.Equal(20, world.Player.Tree.BuffDamagePercent);
    }

    [Fact]
    public void An_ultimate_fires_only_once_the_owners_reports_cover_its_first_active_tick_so_a_lagged_cancel_still_cancels()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        world.Skills.Advance(999);
        Take(world.Skills, UltA, 1000);
        // The server is far ahead (the start arrived at server 1010): only the owner's covered ticks count.
        world.Skills.Step(1013);
        Assert.Equal(WrathEvents.None, world.Skills.Advance(1003));
        Assert.True(world.Skills.Wrath.Gauge.IsFull);
        world.Skills.Interrupt(1004, ownAction: true);
        Assert.Equal(WrathEvents.StartupCancelled, world.Skills.Advance(1010));
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.Null(world.Skills.Wrath.Buff);
    }

    [Fact]
    public void An_ultimate_cancel_in_startup_arriving_after_it_fired_undoes_the_fire_and_gives_no_buff()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        world.Skills.Advance(999);
        var use = Take(world.Skills, UltA, 1000);
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, world.Skills.Advance(1010));
        world.Skills.Interrupt(1004, ownAction: true);
        Assert.Equal(WrathEvents.StartupCancelled, world.Skills.Advance(1011));
        Assert.False(use.FiredWrath);
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.Null(world.Skills.Wrath.Buff);
        Assert.Equal(0, world.Player.Tree.BuffDamagePercent);
    }

    [Fact]
    public void A_held_hit_before_an_own_cancel_that_already_emptied_the_gauge_gives_the_gauge_back()
    {
        var world = WithUltimate();
        world.Learn(Strike);
        world.Skills.Wrath.Gauge.DevSet(1000);
        var ult = Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1004; t++) world.Skills.Advance(t);
        Take(world.Skills, Strike, 1005);
        Assert.Equal(WrathEvents.StartupCancelled, world.Skills.Advance(1005));
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        world.Skills.Interrupt(1003, ownAction: false);
        world.Skills.Advance(1006);
        Assert.Equal(world.Skills.Wrath.Gauge.Max, world.Skills.Wrath.Gauge.Current);
        Assert.Equal(1003, ult.EndedTick);
        Assert.False(ult.CancelledByOwnAction);
    }

    [Fact]
    public void A_refund_of_an_ultimate_an_own_action_cancelled_in_its_startup_gives_the_gauge_back()
    {
        var world = WithUltimate();
        world.Learn(Strike);
        world.Skills.Wrath.Gauge.DevSet(1000);
        var ult = Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1004; t++) world.Skills.Advance(t);
        Take(world.Skills, Strike, 1005);
        world.Skills.Advance(1005);
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.True(world.Skills.Refund(ult));
        Assert.Equal(world.Skills.Wrath.Gauge.Max, world.Skills.Wrath.Gauge.Current);
    }

    [Fact]
    public void An_interrupt_stamped_before_the_running_start_leaves_it_running_and_it_still_fires()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        world.Skills.Advance(999);
        var use = Take(world.Skills, UltA, 1000);
        world.Skills.Interrupt(998, ownAction: true);
        Assert.Null(use.EndedTick);
        Assert.Same(use, world.Skills.UseAt(1005));
        var events = WrathEvents.None;
        for (var t = 1000; t <= 1020; t++) events |= world.Skills.Advance(t);
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, events);
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.True(use.FiredWrath);
    }

    [Fact]
    public void An_ultimate_whose_whole_length_one_catch_up_skipped_still_fires()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        var use = Take(world.Skills, UltA, 1000);
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, world.Skills.Advance(1100));
        Assert.True(use.FiredWrath);
        world.Skills.Wrath.Gauge.DevSet(1000);
        Assert.Null(Check(world.Skills, UltA, 1101));
    }

    [Fact]
    public void A_second_ultimate_while_the_first_has_not_fired_is_refused_and_CanStart_agrees()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        var first = Judged(Start(UltA, 1000));
        Assert.True(world.Skills.CanStart(first));
        Assert.False(world.Skills.CanStart(Judged(Start(UltA, 1010)), [first]));
        Take(world.Skills, UltA, 1000);
        Assert.Null(world.Skills.Start(Start(UltA, 1010), RequestGate.Accept, out var refusal));
        Assert.Equal(SkillRefusalReason.WrathNotFull, refusal);
    }

    // The owner's hit-stop holds the use and buff clocks, as it holds solo's gameplay clock.

    [Fact]
    public void Hit_stop_in_an_ultimates_startup_puts_its_fire_later()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        Take(world.Skills, UltA, 1000);
        world.Skills.Advance(1000);
        world.Skills.Advance(1004, frozenTicks: 2);
        Assert.Equal(WrathEvents.None, world.Skills.Advance(1009));
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, world.Skills.Advance(1010));
    }

    [Fact]
    public void Hit_stop_holds_the_buff_so_it_runs_as_long_in_gameplay_ticks_as_solos()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1008; t++) world.Skills.Advance(t);
        Assert.Equal(120, world.Skills.Wrath.BuffTicksLeft);
        // 92 own ticks, the last 50 held by hit-stop the server granted: 42 gameplay ticks.
        world.Skills.GrantHitStop(50);
        world.Skills.Advance(1100, frozenTicks: 50);
        Assert.Equal(78, world.Skills.Wrath.BuffTicksLeft);
    }

    [Fact]
    public void Hit_stop_lengthens_the_ultimate_for_a_hit_taken_while_it_runs()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1008; t++) world.Skills.Advance(t);
        world.Skills.GrantHitStop(10);
        world.Skills.Advance(1030, frozenTicks: 10);
        // Own tick 1035 is the ultimate's tick 25 of 30.
        Assert.False(world.Skills.OnHitTaken(HitOutcome.Hit, 50, killed: false, tick: 1035));
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
    }

    [Fact]
    public void Hit_stop_the_server_never_granted_holds_nothing_so_the_buff_and_a_skill_guard_end_on_time()
    {
        var world = new SkillWorld(new ServerSkillTuning { HitStopSlackTicks = 0 });
        world.ChooseBranch(SkillSection.BranchA);
        world.Learn(UltA);
        world.Learn(Ward);
        world.Skills.Sync();
        world.Skills.Wrath.Gauge.DevSet(1000);
        Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1008; t++) world.Skills.Advance(t);
        Assert.Equal(120, world.Skills.Wrath.BuffTicksLeft);
        for (var t = 1009; t <= 1128; t++) world.Skills.Advance(t, frozenTicks: 1);
        Assert.Equal(0, world.Skills.Wrath.BuffTicksLeft);
        Assert.Equal(0, world.Skills.Wrath.DamagePercent);

        Take(world.Skills, Ward, 1200);
        for (var t = 1129; t <= 1205; t++) world.Skills.Advance(t);
        // Ward's guard runs on its ticks 2 to 20: claimed hit-stop from its tick 5 on would hold it open.
        for (var t = 1206; t <= 1300; t++) world.Skills.Advance(t, frozenTicks: 1);
        Assert.Null(world.Skills.SkillGuardAt(1260));
        Assert.Null(world.Skills.Running);
    }

    [Fact]
    public void Granted_hit_stop_holds_the_buff_and_claims_past_it_get_only_the_slack()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1008; t++) world.Skills.Advance(t);
        world.Skills.GrantHitStop(30);
        for (var t = 1009; t <= 1038; t++) world.Skills.Advance(t, frozenTicks: 1);
        Assert.Equal(120, world.Skills.Wrath.BuffTicksLeft);
        // Nothing more granted: the default slack of 4 ticks holds, then every claimed tick counts.
        for (var t = 1039; t <= 1138; t++) world.Skills.Advance(t, frozenTicks: 1);
        Assert.Equal(120 - (100 - new ServerSkillTuning().HitStopSlackTicks), world.Skills.Wrath.BuffTicksLeft);
    }

    [Fact]
    public void Hit_stop_spans_stay_bounded_over_a_long_run_of_hits_without_skill_starts()
    {
        var world = new SkillWorld();
        for (var t = 1000; t <= 11000; t++)
        {
            if (t % 2 == 0) world.Skills.GrantHitStop(1);
            world.Skills.Advance(t, frozenTicks: t % 2 == 0 ? 1 : 0);
        }
        Assert.InRange(world.Skills.HitStopSpans, 1, ServerSkills.KeptUseTicks / 2 + 1);
    }

    // Rollbacks.

    [Fact]
    public void A_refund_gives_back_the_mp_and_the_cooldown_once()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        var before = world.Skills.Mp.Current;
        var use = Take(world.Skills, Strike, 1000);
        Assert.True(world.Skills.Refund(use));
        Assert.Equal(before, world.Skills.Mp.Current);
        Assert.Equal(0, world.Skills.CooldownTicksLeft(Strike, 1001));
        Assert.Null(world.Skills.Running);
        Assert.Null(world.Skills.UseAt(1005));
        Assert.False(world.Skills.Refund(use));
        Assert.Equal(before, world.Skills.Mp.Current);
    }

    [Fact]
    public void A_refund_of_an_older_use_keeps_the_cooldown_a_later_use_started()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        var first = Take(world.Skills, Strike, 1000);
        var second = Take(world.Skills, Strike, 1300);
        Assert.True(world.Skills.Refund(first));
        Assert.Equal(second.CooldownReadyAt - 1301, world.Skills.CooldownTicksLeft(Strike, 1301));
    }

    [Fact]
    public void A_refund_of_a_fired_ultimate_fills_the_gauge_and_ends_its_buff()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        var use = Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1008; t++) world.Skills.Advance(t);
        Assert.NotNull(world.Skills.Wrath.Buff);
        Assert.True(world.Skills.Refund(use));
        Assert.True(world.Skills.Wrath.Gauge.IsFull);
        Assert.Null(world.Skills.Wrath.Buff);
        Assert.Equal(0, world.Player.Tree.BuffDamagePercent);
        Assert.Equal(WrathEvents.None, world.Skills.Advance(1009));
        Assert.True(world.Skills.Wrath.Gauge.IsFull);
    }

    [Fact]
    public void A_refund_of_an_ultimate_still_in_its_startup_keeps_the_gauge()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        var use = Take(world.Skills, UltA, 1000);
        world.Skills.Advance(1003);
        Assert.True(world.Skills.Refund(use));
        for (var t = 1004; t <= 1012; t++) Assert.Equal(WrathEvents.None, world.Skills.Advance(t));
        Assert.True(world.Skills.Wrath.Gauge.IsFull);
    }

    [Fact]
    public void A_refunded_ultimate_in_its_startup_keeps_the_gauge_when_an_own_action_arrives_with_the_refund()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        var use = Take(world.Skills, UltA, 1000);
        world.Skills.Advance(1000);
        world.Skills.Advance(1001);
        Assert.True(world.Skills.Refund(use));
        world.Skills.Interrupt(1002, ownAction: true);
        Assert.Equal(WrathEvents.None, world.Skills.Advance(1002));
        Assert.True(world.Skills.Wrath.Gauge.IsFull);
    }

    [Fact]
    public void A_refund_keeps_the_partial_mp_point_toward_the_next()
    {
        var world = new SkillWorld();
        world.Learn(Strike);
        world.Learn(Ward);
        world.Skills.Step(999);
        Take(world.Skills, Ward, 990);
        var use = Take(world.Skills, Strike, 1000);
        // Six MP a second is a point per ten ticks: five ticks store half a point, which the refund keeps.
        for (var t = 1000; t <= 1004; t++) world.Skills.Step(t);
        var before = world.Skills.Mp.Current;
        Assert.True(world.Skills.Refund(use));
        Assert.Equal(before + 20, world.Skills.Mp.Current);
        for (var t = 1005; t <= 1009; t++) world.Skills.Step(t);
        Assert.Equal(before + 21, world.Skills.Mp.Current);
    }

    // Skill guards and the fresh-press budget.

    [Fact]
    public void A_skill_guard_counts_from_its_start_and_gets_its_perfect_window_with_a_fresh_budget()
    {
        var world = new SkillWorld();
        world.Learn(Ward);
        var use = Take(world.Skills, Ward, 1000);
        Assert.True(use.PerfectGuard);
        Assert.Null(world.Skills.SkillGuardAt(1001));
        var guard = world.Skills.SkillGuardAt(1002);
        Assert.Equal(new GuardSnapshot(1000, 6, Guard.ArcDegrees, HoldsGuardBreak: true), guard);
        Assert.NotNull(world.Skills.SkillGuardAt(1020));
        Assert.Null(world.Skills.SkillGuardAt(1021));
        // Two ticks of the owner's hit-stop hold the skill's clock: tick 1022 is its tick 20.
        world.Skills.Advance(1000);
        world.Skills.Advance(1012, frozenTicks: 2);
        Assert.NotNull(world.Skills.SkillGuardAt(1022));
    }

    [Fact]
    public void A_skill_started_with_q_held_inside_the_fresh_ticks_has_no_perfect_window_and_its_start_holds_the_budget()
    {
        var world = new SkillWorld();
        world.Learn(Ward);
        world.Skills.FreshPress.Frame(990, guardHeld: true, guardPressed: false);
        for (var t = 991; t <= 1000; t++) world.Skills.FreshPress.Frame(t, false, false);
        var use = Take(world.Skills, Ward, 1000);
        Assert.False(use.PerfectGuard);
        Assert.Equal(0, world.Skills.SkillGuardAt(1005)!.Value.PerfectGuardTicks);
        for (var t = 1001; t <= 1015; t++) world.Skills.FreshPress.Frame(t, false, false);
        Assert.False(world.Skills.FreshPress.Frame(1016, true, true));
    }

    [Fact]
    public void A_skill_ended_early_opens_no_guard_window_after_it()
    {
        var world = new SkillWorld();
        world.Learn(Ward);
        Take(world.Skills, Ward, 1000);
        world.Skills.Interrupt(1010, ownAction: true);
        Assert.NotNull(world.Skills.SkillGuardAt(1009));
        Assert.Null(world.Skills.SkillGuardAt(1010));
    }

    [Fact]
    public void An_own_cancel_that_arrives_after_the_owners_reports_passed_the_use_still_closes_its_guard_window()
    {
        var world = new SkillWorld();
        world.Learn(Ward);
        Take(world.Skills, Ward, 1000);
        world.Skills.Advance(1000);
        world.Skills.Advance(1050);
        Assert.Null(world.Skills.Running);
        world.Skills.Interrupt(1010, ownAction: true);
        Assert.NotNull(world.Skills.SkillGuardAt(1009));
        Assert.Null(world.Skills.SkillGuardAt(1010));
        Assert.Null(world.Skills.UseAt(1015));
    }

    // Party size, run start, hits.

    [Fact]
    public void The_party_size_multiplier_scales_wrath_fills_and_defaults_to_one()
    {
        var plain = new SkillWorld();
        plain.Skills.Wrath.SyncBranch(true);
        plain.Skills.SetPartySize(3);
        plain.Skills.OnHitDealt(40, fills: true);
        Assert.Equal(40, plain.Skills.Wrath.Gauge.Current);

        var scaled = new SkillWorld(new ServerSkillTuning { WrathFillByPartySize = [1.0, 1.5, 2.0] });
        scaled.Skills.Wrath.SyncBranch(true);
        scaled.Skills.SetPartySize(2);
        scaled.Skills.OnHitDealt(40, fills: true);
        Assert.Equal(60, scaled.Skills.Wrath.Gauge.Current);
        scaled.Skills.SetPartySize(4);
        scaled.Skills.OnHitDealt(10, fills: true);
        Assert.Equal(80, scaled.Skills.Wrath.Gauge.Current);
        scaled.Skills.SetPartySize(1);
        scaled.Skills.OnHitDealt(10, fills: true);
        Assert.Equal(90, scaled.Skills.Wrath.Gauge.Current);
    }

    [Fact]
    public void A_run_start_empties_the_gauge_and_refills_a_living_players_mp_only()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(500);
        world.Skills.Mp.Set(3);
        world.Skills.OnRunStart(living: true);
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.Equal(world.Skills.Mp.Max, world.Skills.Mp.Current);
        world.Skills.Mp.Set(3);
        world.Skills.OnRunStart(living: false);
        Assert.Equal(3, world.Skills.Mp.Current);
    }

    [Fact]
    public void A_hit_taken_while_the_players_own_ultimate_runs_fills_nothing()
    {
        var world = WithUltimate();
        world.Skills.Wrath.Gauge.DevSet(1000);
        Take(world.Skills, UltA, 1000);
        for (var t = 1000; t <= 1008; t++) world.Skills.Advance(t);
        Assert.False(world.Skills.OnHitTaken(HitOutcome.Hit, 50, killed: false, tick: 1010));
        Assert.Equal(0, world.Skills.Wrath.Gauge.Current);
        Assert.False(world.Skills.OnHitTaken(HitOutcome.Hit, 50, killed: false, tick: 1040));
        Assert.Equal(50, world.Skills.Wrath.Gauge.Current);
    }

    // The resources message.

    [Fact]
    public void The_resources_message_names_the_servers_mp_cooldowns_and_wrath_and_round_trips()
    {
        var world = WithUltimate();
        world.Learn(Strike);
        Take(world.Skills, Strike, 1000);
        world.Skills.Wrath.Gauge.DevSet(1000);
        Take(world.Skills, UltA, 1010);
        for (var t = 1010; t <= 1018; t++) world.Skills.Advance(t);
        var message = world.Skills.Resources(1020);
        Assert.Equal(world.Skills.Mp.Current, message.Mp);
        Assert.Equal(world.Skills.Mp.Max, message.MaxMp);
        Assert.True(message.WrathUnlocked);
        Assert.Equal(0, message.Wrath);
        Assert.Equal(1000, message.WrathMax);
        Assert.Equal(UltA, message.BuffSkillId);
        Assert.Equal(world.Skills.Wrath.BuffTicksLeft, message.BuffTicksLeft);
        Assert.Equal([new CooldownEntry(Strike, 280, 300)], message.Cooldowns);
        Assert.True(MessageCodec.TryEncode(message, out var packet, out _));
        Assert.Equal(message, MessageCodec.Decode(packet).Message);
        Assert.Empty(world.Skills.Resources(1300).Cooldowns);
    }

    [Fact]
    public void A_locked_gauge_is_sent_as_locked_and_empty()
    {
        var world = new SkillWorld();
        var message = world.Skills.Resources(0);
        Assert.False(message.WrathUnlocked);
        Assert.Equal(0, message.Wrath);
        Assert.Equal("", message.BuffSkillId);
        Assert.True(MessageCodec.TryEncode(message, out _, out _));
    }
}
