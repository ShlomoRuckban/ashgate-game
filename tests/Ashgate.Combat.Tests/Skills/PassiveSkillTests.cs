using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>Passive skills (design.md, Skill tree): permanent buffs raised with skill points, never started or slotted.</summary>
public class PassiveSkillTests
{
    private const int Lots = 19;

    private static SkillData Clean(SkillData skill)
    {
        var s = skill.Sanitized(out var problems);
        Assert.Empty(problems);
        return s;
    }

    private static SkillData Toughness => Clean(SkillSamples.Toughness);

    private static SkillData Resolve => Clean(SkillSamples.Resolve);

    private static SkillData Might => Clean(SkillSamples.Might);

    /// <summary>The tree of <see cref="SkillTreeTests"/> with the three sample passives in the base section, learnable from level 1.</summary>
    private static SkillTree NewTree()
    {
        var data = SkillTreeTests.Data with
        {
            Entries = [.. SkillTreeTests.Data.Entries, new() { SkillId = "warrior.toughness" }, new() { SkillId = "warrior.resolve" }, new() { SkillId = "warrior.might" }],
        };
        var tree = new SkillTree(data, [.. SkillTreeTests.Skills, Toughness, Resolve, Might]);
        Assert.Empty(tree.Problems);
        return tree;
    }

    private static void Learn(SkillTree tree, string id, int rank)
    {
        Assert.Equal(SkillTreeResult.Done, tree.Unlock(id, Lots, Lots));
        for (var r = 2; r <= rank; r++) Assert.Equal(SkillTreeResult.Done, tree.RankUp(id, Lots, Lots));
    }

    [Fact]
    public void Learning_a_max_hp_passive_raises_max_hp_and_current_hp_by_its_ranks_amount_and_a_reset_removes_it()
    {
        var tree = NewTree();
        var life = new PlayerLife(1, new PlayerLifeTuning { MaxHp = 200 });
        life.TakeDamage(30, 1, null);
        Assert.Equal((170, 200), (life.Hp, life.MaxHp));

        Learn(tree, "warrior.toughness", 1);
        life.SetPassiveMaxHp(tree.Passives.MaxHp);
        Assert.Equal((180, 210), (life.Hp, life.MaxHp));

        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.toughness", Lots, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.toughness", Lots, Lots));
        life.SetPassiveMaxHp(tree.Passives.MaxHp);
        Assert.Equal((200, 230), (life.Hp, life.MaxHp));

        Assert.Equal(SkillTreeResult.Done, tree.Reset(runActive: false, out var unlearned));
        Assert.Contains("warrior.toughness", unlearned);
        Assert.Equal(PassiveEffects.None, tree.Passives);
        life.SetPassiveMaxHp(tree.Passives.MaxHp);
        Assert.Equal((200, 200), (life.Hp, life.MaxHp));
    }

    [Fact]
    public void A_max_mp_bonus_raises_max_and_current_mp_and_dropping_it_keeps_mp_within_the_max()
    {
        var mp = new MpPool(new MpTuning { MaxMp = 100 });
        Assert.True(mp.TrySpend(40));
        mp.SetPassiveMax(25);
        Assert.Equal((85, 125), (mp.Current, mp.Max));
        mp.Refill();
        mp.SetPassiveMax(0);
        Assert.Equal((100, 100), (mp.Current, mp.Max));
    }

    [Fact]
    public void The_level_and_passive_max_hp_bonuses_add_up_and_each_setter_leaves_the_other_bonus()
    {
        var life = new PlayerLife(1, new PlayerLifeTuning { MaxHp = 200 });
        life.TakeDamage(30, 1, null);
        life.SetMaxHpBonus(90);
        Assert.Equal((260, 290), (life.Hp, life.MaxHp));
        life.SetPassiveMaxHp(50);
        Assert.Equal((310, 340), (life.Hp, life.MaxHp));

        // A level-up keeps the passive bonus; a passive reset keeps the level bonus and only clamps HP.
        life.SetMaxHpBonus(100);
        Assert.Equal((320, 350), (life.Hp, life.MaxHp));
        Assert.Equal((100, 50), (life.MaxHpBonus, life.PassiveMaxHp));
        life.SetPassiveMaxHp(0);
        Assert.Equal((300, 300), (life.Hp, life.MaxHp));
        Assert.Equal((100, 0), (life.MaxHpBonus, life.PassiveMaxHp));
    }

    [Fact]
    public void The_level_and_passive_max_hp_bonuses_together_stay_within_the_largest_bonus()
    {
        var life = new PlayerLife(1, new PlayerLifeTuning { MaxHp = 200 });
        life.SetMaxHpBonus(PlayerLifeTuning.MaxMaxHp - 10);
        life.SetPassiveMaxHp(50);
        Assert.Equal(200 + PlayerLifeTuning.MaxMaxHp, life.MaxHp);
        Assert.Equal(life.MaxHp, life.Hp);
    }

    [Fact]
    public void The_level_and_passive_max_mp_bonuses_add_up_and_each_setter_leaves_the_other_bonus()
    {
        var mp = new MpPool(new MpTuning { MaxMp = 100 });
        Assert.True(mp.TrySpend(40));
        mp.SetMaxBonus(18);
        Assert.Equal((78, 118), (mp.Current, mp.Max));
        mp.SetPassiveMax(25);
        Assert.Equal((103, 143), (mp.Current, mp.Max));

        mp.SetMaxBonus(20);
        Assert.Equal((105, 145), (mp.Current, mp.Max));
        Assert.Equal((20, 25), (mp.MaxBonus, mp.PassiveMax));
        mp.Refill();
        mp.SetPassiveMax(0);
        Assert.Equal((120, 120), (mp.Current, mp.Max));
        Assert.Equal((20, 0), (mp.MaxBonus, mp.PassiveMax));

        mp.SetMaxBonus(MpPool.MaxMaxBonus - 10);
        mp.SetPassiveMax(50);
        Assert.Equal(100 + MpPool.MaxMaxBonus, mp.Max);
    }

    [Fact]
    public void A_dead_player_gets_the_max_hp_bonus_on_the_revive_not_before()
    {
        var life = new PlayerLife(1, new PlayerLifeTuning { MaxHp = 50 });
        life.TakeDamage(50, 1, null);
        life.SetPassiveMaxHp(20);
        Assert.Equal((0, 70), (life.Hp, life.MaxHp));
        life.Revive(2, null);
        Assert.Equal(70, life.Hp);
    }

    [Fact]
    public void A_damage_passive_raises_the_damage_in_a_use_snapshot_and_a_running_snapshot_keeps_its_numbers()
    {
        var tree = NewTree();
        Assert.True(tree.TryResolve("warrior.rise", out var before));
        Learn(tree, "warrior.might", 2);
        Assert.True(tree.TryResolve("warrior.rise", out var after));

        var data = tree.SkillOf("warrior.rise")!;
        Assert.Equal(data.Resolve(1).Hits.Select(h => h.Hit.Damage), before.Hits.Select(h => h.Hit.Damage));
        // +20% at rank 2, rounded half up.
        Assert.Equal(before.Hits.Select(h => DamageBonus.Apply(h.Hit.Damage, 20)), after.Hits.Select(h => h.Hit.Damage));
        Assert.True(after.TotalDamage > before.TotalDamage);
        // The snapshot taken before keeps its numbers; MP and cooldown don't change.
        Assert.Equal(data.Resolve(1).TotalDamage, before.TotalDamage);
        Assert.Equal((before.MpCost, before.CooldownTicks), (after.MpCost, after.CooldownTicks));
    }

    [Fact]
    public void A_passive_learned_or_ranked_drops_every_cached_snapshot_and_a_forget_takes_it_back()
    {
        var tree = NewTree();
        Learn(tree, "warrior.might", 1);
        Assert.True(tree.TryResolve("warrior.rise", out var r1));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.might", Lots, Lots));
        Assert.True(tree.TryResolve("warrior.rise", out var r2));
        Assert.True(r2.TotalDamage > r1.TotalDamage);
        Assert.Equal(SkillTreeResult.Done, tree.Forget("warrior.might"));
        Assert.True(tree.TryResolve("warrior.rise", out var none));
        Assert.Equal(tree.SkillOf("warrior.rise")!.Resolve(1).TotalDamage, none.TotalDamage);
    }

    [Fact]
    public void One_passive_with_both_kinds_applies_both()
    {
        var tree = NewTree();
        Learn(tree, "warrior.resolve", 3);
        var p = tree.Passives;
        Assert.Equal(6, p.DamageResistancePercent);
        Assert.Equal(150, p.WrathRollMaxAdd);
        Assert.Equal(0, p.WrathRollMinAdd);
        // No damage part: a use snapshot is unchanged.
        Assert.True(tree.TryResolve("warrior.rise", out var use));
        Assert.Equal(tree.SkillOf("warrior.rise")!.Resolve(1).TotalDamage, use.TotalDamage);

        // The resistance takes its share off a landed hit (the resolver's own record of the target).
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(false, false, Team.Players, HpLeft: 200, DamageResistance: p.DamageResistancePercent) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("swing", 50));
        Assert.True(resolver.BeginActivation(1, "swing", 1, Team.Enemies));
        resolver.Submit(new HitClaim(1, 100, "swing", 1, 10, world[100]));
        Assert.Equal(47, Assert.Single(resolver.Resolve()).Damage);
    }

    [Fact]
    public void Passives_of_several_skills_add_up()
    {
        var tree = NewTree();
        Learn(tree, "warrior.toughness", 2);
        Learn(tree, "warrior.resolve", 1);
        Learn(tree, "warrior.might", 1);
        Assert.Equal(new PassiveEffects { MaxHp = 20, DamageResistancePercent = 2, WrathRollMaxAdd = 50, DamagePercent = 10 }, tree.Passives);
    }

    [Theory]
    [InlineData(10, 0, 30, 7)] // super armor alone
    [InlineData(10, 10, 0, 9)]
    [InlineData(100, 30, 30, 49)] // they multiply: 30% and 30% leave 49%
    [InlineData(5, 0, 30, 3)] // 3.5 from no carry: 3, and the half is carried to the next hit
    [InlineData(1, 99, 0, 1)]
    [InlineData(10, 100, 30, 0)]
    public void A_passive_resistance_multiplies_with_super_armor(int damage, int passive, int superArmor, int dealt)
    {
        var world = new Dictionary<ulong, TargetSnapshot>
        {
            [100] = new(false, false, Team.Players, HpLeft: 500, SuperArmor: superArmor > 0 ? superArmor : null, DamageResistance: passive),
        };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("swing", damage));
        Assert.True(resolver.BeginActivation(1, "swing", 1, Team.Enemies));
        resolver.Submit(new HitClaim(1, 100, "swing", 1, 10, world[100]));
        Assert.Equal(dealt, Assert.Single(resolver.Resolve()).Damage);
    }

    [Fact]
    public void A_passive_resistance_carries_its_leftover_fraction_from_hit_to_hit_and_within_a_batch()
    {
        // 12 damage at 2% is 11.76 a hit: rounded alone, every hit would deal 12 and the passive would save nothing.
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(false, false, Team.Players, HpLeft: 1000, DamageResistance: 2) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("swing", 12));
        var dealt = new List<int>();
        for (var i = 0; i < 10; i++)
        {
            Assert.True(resolver.BeginActivation(1, "swing", i, Team.Enemies));
            resolver.Submit(new HitClaim(1, 100, "swing", i, 10 + i, world[100]));
            var hit = Assert.Single(resolver.Resolve());
            dealt.Add(hit.Damage);
            // The target keeps the carry the hit left, as the player's life does.
            world[100] = world[100] with { DamageCarry = hit.DamageCarry!.Value };
        }
        Assert.Equal([11, 12, 12, 12, 11, 12, 12, 12, 11, 12], dealt);
        Assert.Equal(600_000, world[100].DamageCarry);

        // Two hits in one batch: the second uses the first's carry before the target has applied either.
        world[100] = world[100] with { DamageCarry = 0 };
        Assert.True(resolver.BeginActivation(1, "swing", 20, Team.Enemies));
        Assert.True(resolver.BeginActivation(1, "swing", 21, Team.Enemies));
        resolver.Submit(new HitClaim(1, 100, "swing", 20, 40, world[100]));
        resolver.Submit(new HitClaim(1, 100, "swing", 21, 40, world[100]));
        var batch = resolver.Resolve();
        Assert.Equal([(11, 760_000), (12, 520_000)], batch.Select(h => (h.Damage, h.DamageCarry!.Value)));

        // A target without a lasting resistance gets no carry to keep.
        world[200] = new(false, false, Team.Players, HpLeft: 1000);
        Assert.True(resolver.BeginActivation(1, "swing", 22, Team.Enemies));
        resolver.Submit(new HitClaim(1, 200, "swing", 22, 41, world[200]));
        var plain = Assert.Single(resolver.Resolve());
        Assert.Equal((12, (int?)null), (plain.Damage, plain.DamageCarry));
    }

    /// <summary>12-damage swings by attacker 1, each its own activation and batch, on target 100; the target keeps each carry.</summary>
    private static List<HitEvent> Swings(Dictionary<ulong, TargetSnapshot> world, HitResolver resolver, int count, int superArmor, ref long activation)
    {
        var hits = new List<HitEvent>();
        for (var i = 0; i < count; i++)
        {
            world[100] = world[100] with { SuperArmor = superArmor > 0 ? superArmor : null };
            Assert.True(resolver.BeginActivation(1, "swing", activation, Team.Enemies));
            resolver.Submit(new HitClaim(1, 100, "swing", activation, activation, world[100]));
            activation++;
            var hit = Assert.Single(resolver.Resolve());
            hits.Add(hit);
            if (hit.DamageCarry is { } carry) world[100] = world[100] with { DamageCarry = carry };
        }
        return hits;
    }

    [Fact]
    public void A_passive_resistance_and_super_armor_share_one_carried_share()
    {
        // 12 at 10% and 50% super armor is 5.4 a hit; rounding the armor's half after the passive's floor gave about 5.8.
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(false, false, Team.Players, HpLeft: 100_000, DamageResistance: 10) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("swing", 12));
        long activation = 1;
        var lost = Swings(world, resolver, 100, 50, ref activation).Sum(h => h.Damage);
        Assert.InRange(lost, 539, 541);
    }

    [Fact]
    public void A_fully_armored_hit_leaves_the_carry_where_it_was()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(false, false, Team.Players, HpLeft: 1000, DamageResistance: 10) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("swing", 12));
        long activation = 1;
        var armored = Assert.Single(Swings(world, resolver, 1, 100, ref activation));
        Assert.Equal((0, 0), (armored.Damage, world[100].DamageCarry));
        // 12 at 10% from a carry of 0 is 10.8: 10, not the 11 a carry advanced by the armored hit would give.
        var next = Assert.Single(Swings(world, resolver, 1, 0, ref activation));
        Assert.Equal((10, 800_000), (next.Damage, next.DamageCarry!.Value));
    }

    [Fact]
    public void A_claim_that_saw_another_carry_is_no_state_mismatch()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(false, false, Team.Players, HpLeft: 1000, DamageResistance: 10, DamageCarry: 400_000) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("swing", 12));
        Assert.True(resolver.BeginActivation(1, "swing", 1, Team.Enemies));
        resolver.Submit(new HitClaim(1, 100, "swing", 1, 10, world[100] with { DamageCarry = 0 }));
        // The authority's own carry is used: 12 × 0.9 + 0.4 = 11.2.
        Assert.Equal(11, Assert.Single(resolver.Resolve()).Damage);
        Assert.DoesNotContain(resolver.Problems, p => p.Kind == ClaimProblemKind.StateMismatch);

        // Any other difference is still reported.
        Assert.True(resolver.BeginActivation(1, "swing", 2, Team.Enemies));
        resolver.Submit(new HitClaim(1, 100, "swing", 2, 11, world[100] with { HpLeft = 999 }));
        resolver.Resolve();
        Assert.Contains(resolver.Problems, p => p.Kind == ClaimProblemKind.StateMismatch);
    }

    [Fact]
    public void A_passives_wrath_roll_low_end_never_passes_its_high_end()
    {
        var lines = new List<string>();
        var wrong = new PassiveEffects { WrathRollMinAdd = 80, WrathRollMaxAdd = 30 }.Sanitized("warrior.odd rank 1", lines.Add);
        Assert.Equal((30, 30), (wrong.WrathRollMinAdd, wrong.WrathRollMaxAdd));
        Assert.Contains(lines, l => l.Contains(nameof(PassiveEffects.WrathRollMinAdd)) && l.Contains("using 30"));
        // A sum keeps it too, even of values no sanitize saw.
        var sum = new PassiveEffects { WrathRollMinAdd = 50 }.Plus(new PassiveEffects { WrathRollMaxAdd = 20 });
        Assert.Equal((20, 20), (sum.WrathRollMinAdd, sum.WrathRollMaxAdd));
        var fine = new PassiveEffects { WrathRollMinAdd = -10, WrathRollMaxAdd = 40 };
        Assert.Equal(fine, fine.Sanitized("warrior.fine rank 1", lines.Add));
    }

    [Fact]
    public void A_players_damage_carry_is_kept_in_range_and_starts_again_on_a_revive_and_a_new_life()
    {
        var life = new PlayerLife(1, new PlayerLifeTuning());
        life.KeepDamageCarry(2_000_000);
        Assert.Equal(DamageBonus.CarryScale - 1, life.DamageCarry);
        life.KeepDamageCarry(-3);
        Assert.Equal(0, life.DamageCarry);
        life.KeepDamageCarry(400_000);
        life.TakeDamage(life.Hp, 1, null);
        Assert.Equal(LifeEvents.Revived, life.Revive(2, null));
        Assert.Equal(0, life.DamageCarry);
        Assert.Equal(0, new PlayerLife(1, new PlayerLifeTuning()).DamageCarry);
    }

    [Fact]
    public void A_damage_passive_raises_a_basic_attacks_damage_when_it_opens_and_not_a_skill_snapshots_twice()
    {
        var percent = new Dictionary<ulong, int> { [1] = 20 };
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(false, false, Team.Enemies, HpLeft: 500) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null, damagePercentOf: id => percent.GetValueOrDefault(id));
        resolver.RegisterAttack(new AttackSpec("L1", 12, PoiseDamage: 5, BreakDamage: 9));
        resolver.RegisterAttack(new AttackSpec("warrior.rise.h1", 14));

        HitEvent Swing(string attack, long activation, AttackSpec? use = null)
        {
            Assert.True(resolver.BeginActivation(1, attack, activation, Team.Players, use: use));
            resolver.Submit(new HitClaim(1, 100, attack, activation, 10 + activation, world[100]));
            return Assert.Single(resolver.Resolve());
        }

        var basic = Swing("L1", 1);
        Assert.Equal((14, 6, 11), (basic.Damage, basic.PoiseDamage, basic.BreakDamage));
        // The percent is read when the activation opens: one opened after it changes keeps the new value only.
        percent[1] = 0;
        Assert.Equal(12, Swing("L1", 2).Damage);
        percent[1] = 20;
        // A skill's use snapshot already carries the passives, so the resolver adds nothing on top.
        Assert.Equal(17, Swing("warrior.rise.h1", 3, new AttackSpec("warrior.rise.h1", 17)).Damage);
    }

    [Fact]
    public void An_enemy_attacker_gets_no_damage_percent()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(false, false, Team.Players, HpLeft: 500) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null, damagePercentOf: _ => 0);
        resolver.RegisterAttack(new AttackSpec("bite", 10));
        Assert.True(resolver.BeginActivation(7, "bite", 1, Team.Enemies));
        resolver.Submit(new HitClaim(7, 100, "bite", 1, 10, world[100]));
        Assert.Equal(10, Assert.Single(resolver.Resolve()).Damage);
    }

    [Fact]
    public void A_passive_cant_be_put_in_a_slot_has_no_cost_or_cooldown_and_never_starts()
    {
        var tree = NewTree();
        Learn(tree, "warrior.toughness", 1);
        var bar = new Skillbar(tree);
        for (var slot = 1; slot <= Skillbar.SlotCount; slot++) Assert.Equal(SkillbarResult.NotSlottable, bar.Assign(slot, "warrior.toughness"));
        Assert.All(Enumerable.Range(1, Skillbar.SlotCount), slot => Assert.Null(bar.SkillAt(slot)));

        var skill = Toughness;
        Assert.Equal((0, 0, false), (skill.MpCost, skill.CooldownTicks, skill.Slottable));
        Assert.Empty(skill.Hits);
        Assert.Empty(skill.AllVariants());
        Assert.False(skill.TryResolve(1, [], out _, out var reason));
        Assert.Contains("passive", reason);
        Assert.False(tree.TryResolve("warrior.toughness", out _));
    }

    [Fact]
    public void Sanitizing_a_passive_drops_what_only_a_skill_that_starts_has()
    {
        var raw = SkillSamples.Lunge with { Id = "warrior.odd", Role = SkillRole.Passive, Passive = [new PassiveEffects { MaxHp = 5 }] };
        var s = raw.Sanitized(out var problems);
        Assert.Equal(SkillRole.Passive, s.Role);
        Assert.Equal((0, 0, false), (s.MpCost, s.CooldownTicks, s.Slottable));
        Assert.Empty(s.Hits);
        Assert.Empty(s.Ranks);
        Assert.Empty(s.Milestones);
        Assert.Empty(s.CancelInto);
        Assert.Contains(problems, p => p.Contains("MpCost"));
        Assert.Contains(problems, p => p.Contains("CooldownTicks"));
        Assert.Contains(problems, p => p.Contains("Hits"));
        Assert.Contains(problems, p => p.Contains("Ranks"));
        Assert.Contains(problems, p => p.Contains("Milestones"));
        Assert.Contains(problems, p => p.Contains("CancelInto"));
        Assert.Equal(new PassiveEffects { MaxHp = 5 }, s.PassiveAt(1));
        Assert.Contains(problems, p => p.Contains($"ranks 2-{s.MaxRank} have no Passive entry"));
        Assert.Equal(s.MaxRank, s.Passive.Count);
        // Sanitizing the result again finds nothing.
        s.Sanitized(out var again);
        Assert.Empty(again);
    }

    [Fact]
    public void Passive_effects_on_a_skill_that_starts_are_dropped_and_out_of_range_values_are_clamped()
    {
        var normal = SkillSamples.Rise with { Passive = [new PassiveEffects { MaxHp = 5 }] };
        Assert.Empty(normal.Sanitized(out var lines).Passive);
        Assert.Contains(lines, l => l.Contains("only for a Passive skill"));

        var wild = SkillSamples.Passive("warrior.wild", new PassiveEffects { MaxHp = -5, DamageResistancePercent = 150, PerfectGuardTicks = 99, DamagePercent = 5000 }) with { MaxRank = 1 };
        var s = wild.Sanitized(out var problems);
        Assert.Equal(new PassiveEffects { MaxHp = 0, DamageResistancePercent = 100, PerfectGuardTicks = SkillData.MaxPerfectGuardTicks, DamagePercent = SkillData.MaxDamagePercent },
            s.PassiveAt(1));
        Assert.Equal(4, problems.Count);
    }

    [Fact]
    public void A_rank_without_effects_keeps_the_rank_belows_with_a_warning_and_more_entries_than_ranks_are_dropped()
    {
        var s = (SkillSamples.Passive("warrior.short", new PassiveEffects { MaxHp = 10 }, new PassiveEffects { MaxHp = 25 }) with { MaxRank = 4 }).Sanitized(out var problems);
        Assert.Equal("warrior.short ranks 3-4 have no Passive entry; they repeat rank 2's", Assert.Single(problems));
        Assert.Equal([0, 10, 25, 25, 25], Enumerable.Range(0, 5).Select(r => s.PassiveAt(r).MaxHp));
        (SkillSamples.Passive("warrior.short", new PassiveEffects { MaxHp = 10 }) with { MaxRank = 2 }).Sanitized(out problems);
        Assert.Equal("warrior.short rank 2 has no Passive entry; it repeats rank 1's", Assert.Single(problems));
        (SkillSamples.Passive("warrior.full", new PassiveEffects { MaxHp = 10 }, new PassiveEffects { MaxHp = 25 }) with { MaxRank = 2 }).Sanitized(out problems);
        Assert.Empty(problems);

        var tooMany = (SkillSamples.Passive("warrior.long", Enumerable.Range(1, 7).Select(r => new PassiveEffects { MaxHp = r }).ToArray()) with { MaxRank = 5 })
            .Sanitized(out var lines);
        Assert.Equal(5, tooMany.Passive.Count);
        Assert.Single(lines);
    }

    [Fact]
    public void A_passive_with_no_effects_is_reported()
    {
        SkillSamples.Passive("warrior.empty").Sanitized(out var problems);
        Assert.Contains(problems, p => p.Contains("does nothing"));
    }

    /// <summary>A guard skill: guard window ticks 0 to 30, a 4-tick perfect-guard window (the Guard's is 8).</summary>
    private static SkillData GuardSkill => Clean(SkillSamples.Plain("warrior.wall", 6, 4, 30, 300, 10, SkillSamples.Hit(6, 9, 10)) with
    {
        GuardWindow = new(0, 30), PerfectGuardTicks = 4,
    });

    [Fact]
    public void A_perfect_guard_passive_lengthens_a_skill_guards_window_but_keeps_it_shorter_than_the_guards()
    {
        var skill = GuardSkill;
        Assert.Equal(4, skill.Resolve(1).PerfectGuardTicks);
        Assert.Equal(6, skill.Resolve(1, new PassiveEffects { PerfectGuardTicks = 2 }.SkillEffects).PerfectGuardTicks);
        // The Guard (Q) has 8: the skill's reachable window stays at 7 at most.
        Assert.Equal(7, skill.Resolve(1, new PassiveEffects { PerfectGuardTicks = 20 }.SkillEffects).PerfectGuardTicks);
        // A skill without a perfect window doesn't get one.
        var plain = skill with { PerfectGuardTicks = 0 };
        Assert.Equal(0, plain.Resolve(1, new PassiveEffects { PerfectGuardTicks = 3 }.SkillEffects).PerfectGuardTicks);
    }

    [Fact]
    public void The_skill_window_lists_a_passives_effects_now_and_at_the_next_rank()
    {
        var tree = NewTree();
        var bar = new Skillbar(tree);
        SkillWindowRow Row() => SkillWindowView.Build(bar, Lots, Lots).SelectMany(s => s.Rows).Single(r => r.SkillId == "warrior.resolve");

        var before = Row();
        Assert.Equal(new PassiveEffects { DamageResistancePercent = 2, WrathRollMaxAdd = 50 }, before.Passive);
        Assert.Null(before.NextPassive);
        Assert.False(before.Slottable);
        Assert.Equal((0, 0, 0), (before.MpCost, before.CooldownTicks, before.Damage));

        Learn(tree, "warrior.resolve", 2);
        var after = Row();
        Assert.Equal(4, after.Passive!.DamageResistancePercent);
        Assert.Equal(6, after.NextPassive!.DamageResistancePercent);
        Assert.Equal("damage taken -4%, Wrath roll max +1%", SkillWindowView.Describe(after.Passive, 10_000));
        Assert.Equal("max HP +10", SkillWindowView.Describe(SkillSamples.Toughness.PassiveAt(1), 10_000));
        Assert.Equal("no effect", SkillWindowView.Describe(PassiveEffects.None, 10_000));
        Assert.Equal("Wrath roll min -0.1%, Wrath roll max +0.2%", SkillWindowView.Describe(new PassiveEffects { WrathRollMinAdd = -10, WrathRollMaxAdd = 20 }, 10_000));
        Assert.Null(SkillWindowView.Build(bar, Lots, Lots).SelectMany(s => s.Rows).Single(r => r.SkillId == "warrior.rise").Passive);
    }

    [Fact]
    public void The_shown_numbers_of_a_skill_not_learned_yet_include_the_learned_passives()
    {
        var tree = NewTree();
        var bar = new Skillbar(tree);
        int StompDamage() => SkillWindowView.Build(bar, Lots, Lots).SelectMany(s => s.Rows).Single(r => r.SkillId == "warrior.stomp").Damage;
        var plain = StompDamage();
        Learn(tree, "warrior.might", 5);
        Assert.Equal(DamageBonus.Apply(plain, 50), StompDamage());
    }

    [Fact]
    public void The_level_cap_feel_check_counts_a_max_mp_passive_at_max_rank()
    {
        // The sample set's rotation empties 100 MP inside the window; a passive giving 2000 MP at max rank (400 at rank 1) keeps it from emptying in time.
        var skills = SkillSamples.Set.Select(Clean).ToList();
        var chains = new AttackChainTuning();
        var tuning = new SkillFeelTuning();
        Assert.Empty(SkillFeel.Problems(skills, chains, 100, 5, tuning, pool: FeelPool.Cap));
        var deep = Clean(SkillSamples.Passive("warrior.deep", Enumerable.Range(1, 5).Select(r => new PassiveEffects { MaxMp = 400 * r }).ToArray()));
        var withPassive = SkillFeel.Problems([.. skills, deep], chains, 100, 5, tuning, pool: FeelPool.Cap);
        Assert.Contains(withPassive, p => p.Contains("rotation") && p.Contains("2100 MP"));
    }

    [Fact]
    public void Feel_band_level1_ignores_max_rank_mp_passive()
    {
        // Rank 1 is 6 MP, rank 5 is 30: no starting player owns it, so the level 1 band must not see it.
        var skills = SkillSamples.Set.Select(Clean).ToList();
        var chains = new AttackChainTuning();
        var tuning = new SkillFeelTuning { RotationEmptySeconds = 19, RotationTolerance = 0.05 };
        var plain = SkillFeel.Problems(skills, chains, 100, 5, tuning);
        var well = Clean(SkillSamples.Passive("warrior.well", Enumerable.Range(1, 5).Select(r => new PassiveEffects { MaxMp = 6 * r }).ToArray()));
        Assert.Equal(plain, SkillFeel.Problems([.. skills, well], chains, 100, 5, tuning));
        Assert.Equal(plain, SkillFeel.Problems([.. skills, well], chains, 100, 5, tuning, pool: FeelPool.Start));
    }

    [Fact]
    public void The_feel_checks_apply_a_damage_passive_to_skills_and_basic_attacks_alike()
    {
        var skills = SkillSamples.Set.Select(Clean).ToList();
        var chains = new AttackChainTuning();
        var tuning = new SkillFeelTuning();
        var plain = SkillFeel.Problems(skills, chains, 100, 5, tuning).Where(p => p.Contains("times the plain LMB chain")).ToList();
        var boosted = SkillFeel.Problems([.. skills, Might], chains, 100, 5, tuning).Where(p => p.Contains("times the plain LMB chain")).ToList();
        // Raising both sides by the same percent keeps each skill's share (to rounding): the same skills stay in or out of the band.
        Assert.Equal(plain.Select(Skill), boosted.Select(Skill));

        static string Skill(string line) => line[..line.IndexOf(' ')];
    }
}
