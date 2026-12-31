using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Players;

public class PlayerWrathTests
{
    private static readonly WrathTuning Tuning = new()
    {
        Max = 1000, DealtPerHp = 1, TakenPerHp = 1, PerfectGuardRollMin = 50, PerfectGuardRollMax = 100,
    };

    private static readonly UltimateBuff Buff = new() { DamageResistancePercent = 30, DurationTicks = 5 };

    /// <summary>An ultimate with a 10-tick startup (first active tick 10) and a 5-tick resistance buff.</summary>
    private static ResolvedSkill Ultimate(UltimateBuff? buff = null, string id = "warrior.ult")
    {
        var data = (SkillSamples.Plain(id, 10, 10, 20, 0, 0, SkillSamples.Hit(10, 19, 100)) with
        {
            Role = SkillRole.Ultimate, Section = SkillSection.BranchA, Buff = buff ?? Buff,
        }).Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.True(data.TryResolve(1, [], out var skill, out var reason), reason);
        return skill;
    }

    private static ResolvedSkill Normal()
    {
        var data = SkillSamples.Plain("warrior.poke", 4, 4, 10, 60, 0, SkillSamples.Hit(4, 7, 10)).Sanitized(out _);
        Assert.True(data.TryResolve(1, [], out var skill, out _));
        return skill;
    }

    /// <summary>Unlocked, with a roll that returns <paramref name="rolls"/> in turn (the low end once they run out).</summary>
    private static PlayerWrath Wrath(params int[] rolls)
    {
        var queue = new Queue<int>(rolls);
        var wrath = new PlayerWrath(Tuning, (min, _) => queue.Count > 0 ? queue.Dequeue() : min);
        wrath.SyncBranch(true);
        return wrath;
    }

    private static PlayerWrath FullWrath()
    {
        var wrath = Wrath();
        Assert.True(wrath.Gauge.DevSet(wrath.Gauge.Max));
        return wrath;
    }

    /// <summary>Runs <paramref name="skill"/> from its tick 0 to <paramref name="lastTick"/>, one step a tick; the events OR-ed.</summary>
    private static WrathEvents Run(PlayerWrath wrath, ResolvedSkill skill, int lastTick)
    {
        var events = WrathEvents.None;
        for (var t = 0; t <= lastTick; t++) events |= wrath.Step(skill, t, ownAction: t == 0);
        return events;
    }

    [Fact]
    public void Nothing_fills_or_rolls_before_a_branch_is_chosen()
    {
        var rolled = 0;
        var wrath = new PlayerWrath(Tuning, (min, _) => { rolled++; return min; });
        Assert.False(wrath.Gauge.IsUnlocked);
        wrath.OnHitDealt(500, fills: true);
        wrath.OnHitTaken(HitOutcome.Hit, 50, killed: false, duringOwnUltimate: false);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, killed: false, duringOwnUltimate: false);
        Assert.Equal((0, 0, 0), (wrath.Gauge.Current, wrath.Rolls, rolled));

        wrath.SyncBranch(true);
        Assert.True(wrath.Gauge.IsUnlocked);
        Assert.Equal(0, wrath.Gauge.Current);
    }

    [Fact]
    public void Three_perfect_guards_make_three_rolls_inside_the_range()
    {
        var asked = new List<(int Min, int Max)>();
        var random = new Random(7);
        var wrath = new PlayerWrath(Tuning, (min, max) => { asked.Add((min, max)); return random.Next(min, max + 1); });
        wrath.SyncBranch(true);
        var total = 0;
        for (var i = 0; i < 3; i++)
        {
            wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, killed: false, duringOwnUltimate: false);
            Assert.InRange(wrath.LastRoll, 50, 100);
            total += wrath.LastRoll;
        }
        Assert.Equal(3, wrath.Rolls);
        Assert.Equal(total, wrath.Gauge.Current);
        Assert.All(asked, a => Assert.Equal((50, 100), a));
    }

    [Fact]
    public void The_same_seed_rolls_the_same()
    {
        List<int> Rolls(int seed)
        {
            var random = new Random(seed);
            var wrath = new PlayerWrath(Tuning, (min, max) => random.Next(min, max + 1));
            wrath.SyncBranch(true);
            var rolls = new List<int>();
            for (var i = 0; i < 6; i++)
            {
                wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, killed: false, duringOwnUltimate: false);
                rolls.Add(wrath.LastRoll);
            }
            return rolls;
        }
        Assert.Equal(Rolls(42), Rolls(42));
    }

    [Fact]
    public void A_passive_changes_the_range_and_the_low_end_stays_at_or_above_zero()
    {
        var asked = new List<(int Min, int Max)>();
        var wrath = new PlayerWrath(Tuning, (min, max) => { asked.Add((min, max)); return min; });
        wrath.SyncBranch(true);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false, new PassiveEffects { WrathRollMaxAdd = 50 });
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false, new PassiveEffects { WrathRollMinAdd = -500 });
        Assert.Equal([(50, 150), (0, 100)], asked);
    }

    [Fact]
    public void Items_add_to_the_passives_ends_under_both_item_caps()
    {
        // Gauge 1000: the item caps are 10% (100) for the low end and 18% (180) for the high end.
        var caps = new ItemTuning { WrathRollLowCapPercent = 10, WrathRollHighCapPercent = 18 };
        var asked = new List<(int Min, int Max)>();
        var wrath = new PlayerWrath(Tuning, (min, max) => { asked.Add((min, max)); return max; });
        wrath.SyncBranch(true);
        var passives = new PassiveEffects { WrathRollMinAdd = 10, WrathRollMaxAdd = 20 };
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false, passives, new ItemStats { WrathRollMinAdd = 15, WrathRollMaxAdd = 30 }, caps);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false, passives, new ItemStats { WrathRollMinAdd = 500, WrathRollMaxAdd = 500 }, caps);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false, PassiveEffects.None, ItemStats.None, caps);
        Assert.Equal([(75, 150), (100, 180), (50, 100)], asked);
        Assert.Equal(100, wrath.LastRoll);
        Assert.Equal(3, wrath.Rolls);
        Assert.Equal(150 + 180 + 100, wrath.Gauge.Current);
    }

    [Fact]
    public void A_hit_taken_with_items_allocates_nothing()
    {
        var wrath = new PlayerWrath(Tuning with { Max = int.MaxValue / 2 }, static (min, _) => min);
        wrath.SyncBranch(true);
        var passives = new PassiveEffects { WrathRollMinAdd = 5 };
        var items = new ItemStats { WrathRollMinAdd = 5 };
        var tuning = new ItemTuning();
        Assert.Equal(0, Allocations.PerRun(() => wrath.OnHitTaken(HitOutcome.Blocked, 0, false, false, passives, items, tuning)));
        Assert.Equal(0, Allocations.PerRun(() => wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false, passives, items, tuning)));
    }

    [Fact]
    public void The_item_overload_rolls_nothing_where_the_plain_one_rolls_nothing()
    {
        var rolled = 0;
        var wrath = new PlayerWrath(Tuning, (min, _) => { rolled++; return min; });
        var items = new ItemStats { WrathRollMinAdd = 20 };
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false, PassiveEffects.None, items, new ItemTuning());
        wrath.SyncBranch(true);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, killed: true, duringOwnUltimate: false, PassiveEffects.None, items, new ItemTuning());
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, killed: false, duringOwnUltimate: true, PassiveEffects.None, items, new ItemTuning());
        wrath.OnHitTaken(HitOutcome.Blocked, 0, killed: false, duringOwnUltimate: false, PassiveEffects.None, items, new ItemTuning());
        Assert.Equal((0, 0), (rolled, wrath.Rolls));
    }

    [Fact]
    public void A_roll_outside_the_range_is_kept_inside_it()
    {
        var wrath = Wrath(5000, -5);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false);
        Assert.Equal(100, wrath.LastRoll);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, false, false);
        Assert.Equal(50, wrath.LastRoll);
    }

    [Fact]
    public void No_roll_for_a_perfect_guard_during_the_players_own_ultimate()
    {
        var wrath = Wrath(80);
        wrath.OnHitTaken(HitOutcome.PerfectGuard, 0, killed: false, duringOwnUltimate: true);
        Assert.Equal((0, 0), (wrath.Rolls, wrath.Gauge.Current));
    }

    [Fact]
    public void The_gauge_empties_on_the_first_active_tick_and_the_buff_starts()
    {
        var wrath = FullWrath();
        var ult = Ultimate();
        for (var t = 0; t < 10; t++)
        {
            Assert.Equal(WrathEvents.None, wrath.Step(ult, t, ownAction: t == 0));
            Assert.True(wrath.Gauge.IsFull);
        }
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, wrath.Step(ult, 10, ownAction: false));
        Assert.Equal(0, wrath.Gauge.Current);
        Assert.Equal((Buff, "warrior.ult", 5), (wrath.Buff, wrath.BuffSkillId, wrath.BuffTicksLeft));
        Assert.Equal(30, wrath.DamageResistancePercent);
    }

    [Fact]
    public void Undoing_a_fired_ultimate_fills_the_gauge_ends_its_buff_and_the_use_does_not_fire_again()
    {
        var wrath = FullWrath();
        var ult = Ultimate();
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, Run(wrath, ult, 10));
        wrath.OnHitDealt(30, fills: true);
        Assert.True(wrath.UndoUltimate());
        Assert.True(wrath.Gauge.IsFull);
        Assert.Equal((null, null, 0), (wrath.Buff, wrath.BuffSkillId, wrath.BuffTicksLeft));
        Assert.Equal(WrathEvents.None, wrath.Step(ult, 11, ownAction: false));
        Assert.True(wrath.Gauge.IsFull);
        // A new use fires again.
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, wrath.Step(ult, 10, ownAction: false, started: true));
    }

    [Fact]
    public void Ending_a_startup_empties_the_gauge_for_an_own_action_only_and_no_later_step_cancels_it()
    {
        var own = FullWrath();
        Run(own, Ultimate(), 3);
        Assert.Equal(WrathEvents.StartupCancelled, own.EndStartup(ownAction: true));
        Assert.Equal(0, own.Gauge.Current);

        var hit = FullWrath();
        Run(hit, Ultimate(), 3);
        Assert.Equal(WrathEvents.None, hit.EndStartup(ownAction: false));
        Assert.Equal(WrathEvents.None, hit.Step(null, 0, ownAction: true));
        Assert.True(hit.Gauge.IsFull);
    }

    [Fact]
    public void Firing_late_empties_the_gauge_starts_the_buff_and_the_use_does_not_fire_again()
    {
        var wrath = FullWrath();
        var ult = Ultimate();
        Run(wrath, ult, 3);
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, wrath.Fire(ult));
        Assert.Equal(0, wrath.Gauge.Current);
        Assert.Equal((Buff, ult.Id, Buff.DurationTicks), (wrath.Buff, wrath.BuffSkillId, wrath.BuffTicksLeft));
        wrath.Gauge.DevSet(wrath.Gauge.Max);
        Assert.Equal(WrathEvents.None, wrath.Step(ult, 11, ownAction: false));
        Assert.Equal(WrathEvents.None, wrath.Fire(Normal()));
        Assert.Equal(WrathEvents.UltimateRefused, FreshFire());

        static WrathEvents FreshFire() => Wrath().Fire(Ultimate());
    }

    [Fact]
    public void Undoing_an_ultimate_while_the_gauge_is_locked_changes_nothing()
    {
        var wrath = new PlayerWrath(Tuning, (min, _) => min);
        Assert.False(wrath.UndoUltimate());
        Assert.False(wrath.Gauge.IsFull);
    }

    [Fact]
    public void A_gauge_refilled_during_the_ultimate_is_not_spent_again_by_the_same_use()
    {
        var wrath = FullWrath();
        var ult = Ultimate(new UltimateBuff { DamagePercent = 20, DurationTicks = 600 });
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, Run(wrath, ult, 10));
        wrath.Gauge.DevSet(wrath.Gauge.Max);
        Assert.Equal(WrathEvents.None, Run(wrath, ult, 39) & WrathEvents.UltimateFired);
        Assert.True(wrath.Gauge.IsFull);
    }

    [Fact]
    public void A_hit_that_stops_the_startup_keeps_the_gauge()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 5);
        // A hit stun: no skill runs and the player pressed nothing.
        Assert.Equal(WrathEvents.None, wrath.Step(null, 0, ownAction: false));
        Assert.True(wrath.Gauge.IsFull);
        Assert.Null(wrath.Buff);
    }

    [Fact]
    public void The_players_own_cancel_in_the_startup_empties_the_gauge()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 5);
        // A dodge (no skill runs) the player pressed.
        Assert.Equal(WrathEvents.StartupCancelled, wrath.Step(null, 0, ownAction: true));
        Assert.Equal(0, wrath.Gauge.Current);
        Assert.Null(wrath.Buff);
    }

    [Fact]
    public void Another_skill_started_in_the_startup_empties_the_gauge()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 5);
        Assert.Equal(WrathEvents.StartupCancelled, wrath.Step(Normal(), 0, ownAction: true));
        Assert.Equal(0, wrath.Gauge.Current);
    }

    [Fact]
    public void A_second_use_of_the_same_resolved_ultimate_started_back_to_back_fires_again()
    {
        var wrath = FullWrath();
        var ult = Ultimate();
        Assert.Equal(WrathEvents.UltimateFired | WrathEvents.BuffStarted, Run(wrath, ult, 12) & (WrathEvents.UltimateFired | WrathEvents.BuffStarted));
        wrath.Gauge.DevSet(wrath.Gauge.Max);
        // The same object starts again with no step in between where nothing ran.
        var events = wrath.Step(ult, 0, ownAction: true, started: true);
        for (var t = 1; t <= 10; t++) events |= wrath.Step(ult, t, ownAction: false);
        Assert.True(events.HasFlag(WrathEvents.UltimateFired), $"{events}");
        Assert.Equal(0, wrath.Gauge.Current);
    }

    [Fact]
    public void A_new_body_forgets_the_old_bodys_ultimate_startup()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 5);
        wrath.OnNewBody();
        // The new body's first own action ends no startup: the gauge stays full.
        Assert.Equal(WrathEvents.None, wrath.Step(null, 0, ownAction: true));
        Assert.True(wrath.Gauge.IsFull);
    }

    [Fact]
    public void An_ultimate_reaching_its_first_active_tick_without_a_full_gauge_is_refused_once()
    {
        var wrath = FullWrath();
        var ult = Ultimate();
        Run(wrath, ult, 5);
        wrath.Gauge.DevSet(9);
        Assert.Equal(WrathEvents.None, wrath.Step(ult, 6, ownAction: false));
        Assert.Equal(WrathEvents.UltimateRefused, wrath.Step(ult, 10, ownAction: false));
        Assert.Equal(WrathEvents.None, wrath.Step(ult, 11, ownAction: false));
        Assert.Equal(9, wrath.Gauge.Current);
        Assert.Null(wrath.Buff);
    }

    [Fact]
    public void An_ultimate_that_ends_after_firing_is_no_startup_cancel()
    {
        var wrath = FullWrath();
        var ult = Ultimate();
        Run(wrath, ult, 20);
        wrath.Gauge.DevSet(500);
        Assert.Equal(WrathEvents.None, wrath.Step(null, 0, ownAction: true) & WrathEvents.StartupCancelled);
        Assert.Equal(500, wrath.Gauge.Current);
    }

    [Fact]
    public void The_buff_counts_down_and_ends()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 10);
        for (var left = 4; left >= 1; left--)
        {
            Assert.Equal(WrathEvents.None, wrath.Step(null, 0, ownAction: false));
            Assert.Equal(left, wrath.BuffTicksLeft);
        }
        Assert.Equal(WrathEvents.BuffEnded, wrath.Step(null, 0, ownAction: false));
        Assert.Equal((null, null, 0, 0), (wrath.Buff, wrath.BuffSkillId, wrath.BuffTicksLeft, wrath.DamageResistancePercent));
    }

    [Fact]
    public void Death_empties_the_gauge_and_ends_the_buff()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 10);
        wrath.Gauge.DevSet(700);
        wrath.OnHitTaken(HitOutcome.Hit, 50, killed: true, duringOwnUltimate: false);
        Assert.Equal((0, null), (wrath.Gauge.Current, wrath.Buff));
        Assert.True(wrath.Gauge.IsUnlocked);
    }

    [Fact]
    public void A_run_start_empties_the_gauge_and_ends_the_buff()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 10);
        wrath.Gauge.DevSet(700);
        wrath.OnRunStart();
        Assert.Equal((0, null, 0), (wrath.Gauge.Current, wrath.Buff, wrath.BuffTicksLeft));
    }

    [Fact]
    public void Clearing_the_branch_locks_the_gauge_and_ends_the_buff()
    {
        var wrath = FullWrath();
        Run(wrath, Ultimate(), 10);
        wrath.SyncBranch(false);
        Assert.False(wrath.Gauge.IsUnlocked);
        Assert.Null(wrath.Buff);
        // Choosing again starts empty.
        wrath.SyncBranch(true);
        Assert.Equal(0, wrath.Gauge.Current);
    }

    [Fact]
    public void Choosing_the_branch_again_keeps_the_gauge()
    {
        var wrath = Wrath();
        wrath.OnHitDealt(300, fills: true);
        wrath.SyncBranch(true);
        Assert.Equal(300, wrath.Gauge.Current);
    }

    [Fact]
    public void The_resistance_buff_multiplies_with_super_armor()
    {
        var world = new Dictionary<ulong, TargetSnapshot>
        {
            [100] = new(false, false, Team.Players, HpLeft: 500, SuperArmor: 30, BuffResistance: 30),
        };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("swing", 100));
        Assert.True(resolver.BeginActivation(1, "swing", 1, Team.Enemies));
        resolver.Submit(new HitClaim(1, 100, "swing", 1, 10, world[100]));
        // 30% and 30% leave 49%.
        Assert.Equal(49, Assert.Single(resolver.Resolve()).Damage);
    }

    [Fact]
    public void The_resistance_buff_multiplies_with_a_passive_resistance()
    {
        Assert.Equal(63, DamageBonus.Resisted(100, 10, 0, 0, out _, buffPercent: 30));
        Assert.Equal(70, DamageBonus.Resisted(100, 0, 0, 0, out _, buffPercent: 30));
    }

    [Fact]
    public void The_damage_buff_raises_a_skill_started_during_it_and_not_one_already_running_or_started_after()
    {
        var tree = new SkillTree(SkillTreeTests.Data, SkillTreeTests.Skills);
        Assert.True(tree.TryResolve("warrior.rise", out var before));
        var baseDamage = before.Hits[0].Hit.Damage;

        tree.SetBuffDamagePercent(20);
        Assert.True(tree.TryResolve("warrior.rise", out var during));
        Assert.Equal(DamageBonus.Apply(baseDamage, 20), during.Hits[0].Hit.Damage);
        Assert.True(during.Hits[0].Hit.Damage > baseDamage);
        // The use that started before keeps its snapshot.
        Assert.Equal(baseDamage, before.Hits[0].Hit.Damage);

        tree.SetBuffDamagePercent(0);
        Assert.True(tree.TryResolve("warrior.rise", out var after));
        Assert.Equal(baseDamage, after.Hits[0].Hit.Damage);
        Assert.Equal(DamageBonus.Apply(baseDamage, 20), during.Hits[0].Hit.Damage);
    }

    [Fact]
    public void The_damage_buff_is_kept_in_range()
    {
        var tree = new SkillTree(SkillTreeTests.Data, SkillTreeTests.Skills);
        Assert.True(tree.TryResolve("warrior.rise", out var plain));
        var baseDamage = plain.Hits[0].Hit.Damage;
        tree.SetBuffDamagePercent(20);
        Assert.Equal(20, tree.BuffDamagePercent);
        tree.SetBuffDamagePercent(-5);
        Assert.Equal(0, tree.BuffDamagePercent);
        tree.SetBuffDamagePercent(int.MaxValue);
        Assert.Equal(SkillData.MaxDamagePercent, tree.BuffDamagePercent);
        Assert.True(tree.TryResolve("warrior.rise", out var capped));
        Assert.Equal(DamageBonus.Apply(baseDamage, SkillData.MaxDamagePercent), capped.Hits[0].Hit.Damage);
    }

    [Fact]
    public void Ultimate_hits_and_run_blasts_do_not_fill_and_other_hits_do()
    {
        var ultimate = Ultimate().Data;
        var charge = new SkillData
        {
            Id = "warrior.charge", Role = SkillRole.Movement, StartsOn = SkillStart.Ground, MpCost = 10, CooldownTicks = 30,
            Frames = new AttackData
            {
                StartupTicks = 2, ActiveTicks = 18, RecoveryTicks = 8, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None,
                CancelledBy = AttackCancels.None, LungeDistance = 0f, Damage = 0,
            },
            Moves = [new SkillMove { Ticks = new(0, 19), Distance = 5f }],
            RunBlast = new SkillHit { Window = new(0, 0), Damage = 2, KnockbackDistance = 2f, Mode = KnockbackMode.Aside },
            RunBlastIntervalTicks = 10,
        }.Sanitized(out _);
        Assert.True(charge.HasRun);
        var poke = Normal().Data;

        var ids = WrathFill.NonFillingAttackIds([ultimate, charge, poke]);
        Assert.Equal(ultimate.HitDefinitions().Select(h => h.AttackId).Append(charge.RunBlastId).Order(), ids.Order());
        Assert.DoesNotContain(poke.HitDefinitions().Single().AttackId, ids);
    }

    [Fact]
    public void A_buff_on_a_skill_that_is_no_ultimate_is_dropped()
    {
        var data = SkillSamples.Plain("warrior.poke", 4, 4, 10, 60, 0, SkillSamples.Hit(4, 7, 10)) with { Buff = Buff };
        var clean = data.Sanitized(out var problems);
        Assert.Null(clean.Buff);
        Assert.Contains(problems, p => p.Contains(nameof(SkillData.Buff), StringComparison.Ordinal));
    }

    [Fact]
    public void A_buffs_numbers_are_kept_in_range_and_one_that_changes_nothing_is_dropped()
    {
        UltimateBuff? Clean(UltimateBuff buff, out List<string> problems) =>
            (SkillSamples.Plain("warrior.ult", 10, 10, 20, 0, 0, SkillSamples.Hit(10, 19, 100)) with
            {
                Role = SkillRole.Ultimate, Section = SkillSection.BranchA, Buff = buff,
            }).Sanitized(out problems).Buff;

        var wild = Clean(new UltimateBuff { DamagePercent = 500, DamageResistancePercent = -4, DurationTicks = 0 }, out var problems);
        Assert.Equal(new UltimateBuff { DamagePercent = UltimateBuff.MaxPercent, DamageResistancePercent = 0, DurationTicks = 1 }, wild);
        Assert.Equal(3, problems.Count);

        Assert.Null(Clean(new UltimateBuff(), out problems));
        Assert.Single(problems);

        var immune = Clean(new UltimateBuff { DamageResistancePercent = 100, DurationTicks = 480 }, out problems);
        Assert.Equal(UltimateBuff.MaxResistancePercent, immune?.DamageResistancePercent);
        Assert.Single(problems);

        var fine = new UltimateBuff { DamagePercent = 20, DurationTicks = 480 };
        Assert.Equal(fine, Clean(fine, out problems));
        Assert.Empty(problems);
    }
}
