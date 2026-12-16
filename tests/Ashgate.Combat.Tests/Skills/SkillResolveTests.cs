using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Skills;

public class SkillResolveTests
{
    /// <summary>Which parts of two resolved skills differ.</summary>
    private static SortedSet<string> Diff(ResolvedSkill a, ResolvedSkill b)
    {
        var d = new SortedSet<string>();
        if (a.MpCost != b.MpCost) d.Add("mp");
        if (a.CooldownTicks != b.CooldownTicks) d.Add("cooldown");
        if (a.Frames.LungeDistance != b.Frames.LungeDistance) d.Add("lunge");
        if (a.Frames with { LungeDistance = 0 } != b.Frames with { LungeDistance = 0 }) d.Add("frames");
        if (a.Hits.Count != b.Hits.Count) d.Add("hit count");
        for (var i = 0; i < Math.Min(a.Hits.Count, b.Hits.Count); i++)
        {
            var x = a.Hits[i].Hit;
            var y = b.Hits[i].Hit;
            if (x.Damage != y.Damage) d.Add("damage");
            if (x.HitboxSize != y.HitboxSize) d.Add("hitbox");
            if (x.LaunchHeightFactor != y.LaunchHeightFactor) d.Add("launch factor");
            if (x.Mode != y.Mode || x.PullStopDistance != y.PullStopDistance || x.KnockbackDistance != y.KnockbackDistance) d.Add("pull");
            if (x with { Damage = 0, HitboxSize = default, LaunchHeightFactor = 0, Mode = default, PullStopDistance = 0, KnockbackDistance = 0 }
                != y with { Damage = 0, HitboxSize = default, LaunchHeightFactor = 0, Mode = default, PullStopDistance = 0, KnockbackDistance = 0 })
                d.Add("other hit data");
        }
        return d;
    }

    private static SkillData Clean(SkillData s)
    {
        var clean = s.Sanitized(out var problems);
        Assert.Empty(problems);
        return clean;
    }

    [Fact]
    public void Rank_1_is_the_base_data()
    {
        var r1 = Clean(Lunge).Resolve(1);
        Assert.Equal([20, 15], r1.Hits.Select(h => h.Hit.Damage));
        Assert.Equal(300, r1.CooldownTicks);
        Assert.Equal(20, r1.MpCost);
        Assert.Equal(1.5f, r1.Frames.LungeDistance);
    }

    [Fact]
    public void Each_rank_changes_exactly_what_it_names()
    {
        var s = Clean(Lunge);
        Assert.Equal(["damage"], Diff(s.Resolve(1), s.Resolve(2)));
        Assert.Equal(["cooldown"], Diff(s.Resolve(2), s.Resolve(3)));
        Assert.Equal(["hit count"], Diff(s.Resolve(3), s.Resolve(4)));
        Assert.Equal(["damage"], Diff(s.Resolve(4), s.Resolve(5)));
    }

    [Fact]
    public void Ranks_add_up()
    {
        var r5 = Clean(Lunge).Resolve(5);
        // +20 %: 20 -> 24, 15 -> 18, the rank 4 hit 10 -> 12.
        Assert.Equal([24, 18, 12], r5.Hits.Select(h => h.Hit.Damage));
        Assert.Equal(270, r5.CooldownTicks);
    }

    [Theory]
    [InlineData("pull", "pull")]
    [InlineData("wide", "hitbox")]
    public void A_rank_3_modifier_changes_exactly_its_fields(string modifier, string field)
    {
        var s = Clean(Lunge);
        Assert.Equal([field], Diff(s.Resolve(3), s.Resolve(3, modifier)));
    }

    [Theory]
    [InlineData("fast", "cooldown")]
    [InlineData("cheap", "mp")]
    public void A_rank_5_modifier_changes_exactly_its_fields(string modifier, string field)
    {
        var s = Clean(Lunge);
        Assert.Equal([field], Diff(s.Resolve(5, "pull"), s.Resolve(5, "pull", modifier)));
    }

    [Fact]
    public void A_launch_height_modifier_changes_only_launcher_hits_factor()
    {
        var s = Clean(Rise);
        Assert.Equal(["launch factor"], Diff(s.Resolve(3), s.Resolve(3, "high")));
        Assert.Equal(1.3f, s.Resolve(3, "high").Hits[0].Spec.LaunchHeightFactor, 4);
        // A basic hit's factor isn't touched by it.
        var mixed = Clean(Rise with { Hits = [.. Rise.Hits, Hit(10, 11, 5)] });
        Assert.Equal(1f, mixed.Resolve(3, "high").Hits[1].Hit.LaunchHeightFactor);
    }

    [Fact]
    public void A_pull_modifier_makes_every_hit_a_pull_in()
    {
        var hits = Clean(Lunge).Resolve(3, "pull").Hits;
        Assert.All(hits, h =>
        {
            Assert.Equal(KnockbackMode.PullIn, h.Spec.Reaction.Mode);
            Assert.Equal(1.5f, h.Spec.Reaction.PullStopDistance);
            Assert.Equal(3f, h.Spec.Reaction.KnockbackDistance);
        });
    }

    [Fact]
    public void A_modifier_raising_the_factor_past_the_limit_is_clamped()
    {
        var s = Clean(Rise with { Hits = [Rise.Hits[0] with { LaunchHeightFactor = 1.7f }] });
        Assert.Equal(AttackSpec.MaxLaunchHeightFactor, s.Resolve(3, "high").Hits[0].Spec.LaunchHeightFactor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(6)]
    public void A_rank_outside_1_to_max_is_refused(int rank)
    {
        Assert.False(Clean(Lunge).TryResolve(rank, [], out _, out var reason));
        Assert.Contains("rank", reason);
        Assert.Throws<ArgumentException>(() => Clean(Lunge).Resolve(rank));
    }

    [Fact]
    public void A_modifier_below_its_milestone_rank_is_refused()
    {
        var s = Clean(Lunge);
        Assert.False(s.TryResolve(2, ["pull"], out _, out var reason));
        Assert.Contains("needs rank 3", reason);
        Assert.False(s.TryResolve(4, ["pull", "fast"], out _, out reason));
        Assert.Contains("needs rank 5", reason);
    }

    [Fact]
    public void Two_picks_at_one_milestone_and_unknown_modifiers_are_refused()
    {
        var s = Clean(Lunge);
        Assert.False(s.TryResolve(3, ["pull", "wide"], out _, out var reason));
        Assert.Contains("second pick", reason);
        Assert.False(s.TryResolve(3, ["pull", "pull"], out _, out _));
        Assert.False(s.TryResolve(5, ["nope"], out _, out reason));
        Assert.Contains("no modifier", reason);
    }

    [Fact]
    public void A_reached_milestone_without_a_pick_resolves()
    {
        Assert.True(Clean(Lunge).TryResolve(5, ["fast"], out var r, out _));
        Assert.Equal(["fast"], r.Modifiers);
    }

    [Fact]
    public void Attack_ids_name_the_skill_and_hit_only()
    {
        var r = Clean(Lunge).Resolve(5, "fast", "pull");
        Assert.Equal(["warrior.lunge.h1", "warrior.lunge.h2", "warrior.lunge.h3"], r.Hits.Select(h => h.AttackId));
        Assert.All(r.Hits, h => Assert.Equal(h.AttackId, h.Spec.Id));
        Assert.All(r.Hits, h => Assert.DoesNotMatch(@"\.r\d|pull|fast", h.AttackId));
    }

    [Fact]
    public void The_same_skill_and_hit_have_the_same_id_at_every_rank_and_pick()
    {
        var s = Clean(Lunge);
        Assert.All(s.AllVariants(), v => Assert.Equal(["warrior.lunge.h1", "warrior.lunge.h2"], v.Hits.Take(2).Select(h => h.AttackId)));
        Assert.Equal("warrior.lunge.h3", s.Resolve(4).Hits[2].AttackId);
        Assert.Equal("warrior.lunge.h3", s.Resolve(5, "cheap", "wide").Hits[2].AttackId);
    }

    [Fact]
    public void Every_hit_the_data_defines_has_its_own_id()
    {
        // Base hits h1-h2, rank 3's extra hit h3, rank 4's h4, then each pick's: "more" h5, "other" h6 (milestone 3), "late" h7 (milestone 5).
        var s = Clean(Lunge with
        {
            Ranks = [new(), new() { ExtraHits = [Hit(12, 12, 3)] }, new() { ExtraHits = [Hit(13, 13, 4)] }],
            Milestones =
            [
                new() { Rank = 3, Options = [new() { Id = "more", ExtraHits = [Hit(10, 10, 5)] }, new() { Id = "other", ExtraHits = [Hit(11, 11, 6)] }] },
                new() { Rank = 5, Options = [new() { Id = "late", ExtraHits = [Hit(9, 9, 7)] }, new() { Id = "none" }] },
            ],
        });
        var defined = s.HitDefinitions();
        Assert.Equal(Enumerable.Range(1, 7).Select(n => $"warrior.lunge.h{n}"), defined.Select(d => d.AttackId));
        Assert.Equal([20, 15, 3, 4, 5, 6, 7], defined.Select(d => d.Hit.Damage));
        // A skill whose rank 3 and pick both add a hit gets two different ids for them.
        var r3 = s.Resolve(3, "more").Hits;
        Assert.Equal(["warrior.lunge.h1", "warrior.lunge.h2", "warrior.lunge.h3", "warrior.lunge.h5"], r3.Select(h => h.AttackId));
        Assert.Equal(["warrior.lunge.h1", "warrior.lunge.h2", "warrior.lunge.h3", "warrior.lunge.h4", "warrior.lunge.h6", "warrior.lunge.h7"],
            s.Resolve(5, "other", "late").Hits.Select(h => h.AttackId));
        // Every variant's hits are among the defined ones, with each id once per use.
        Assert.All(s.AllVariants(), v =>
        {
            Assert.All(v.Hits, h => Assert.Contains(h.AttackId, defined.Select(d => d.AttackId)));
            Assert.Equal(v.Hits.Count, v.Hits.Select(h => h.AttackId).Distinct().Count());
        });
    }

    [Fact]
    public void A_skill_deals_its_rank_rows_damage_and_pays_its_mp_and_cooldown()
    {
        // Design.md's lunge: 25 MP and a 30 s cooldown at rank 1, damage 5, 7, 10, 15, 20, MP and cooldown falling with rank.
        var s = Clean(new SkillData
        {
            Id = "warrior.lunge", MpCost = 25, CooldownTicks = 1800, Frames = Lunge.Frames, Hits = [Hit(8, 10, 5)],
            Ranks =
            [
                new() { HitDamage = [7], MpCost = 23, CooldownTicks = 1700 },
                new() { HitDamage = [10], MpCost = 21, CooldownTicks = 1600 },
                new() { HitDamage = [15], MpCost = 19, CooldownTicks = 1500 },
                new() { HitDamage = [20], MpCost = 17, CooldownTicks = 1400 },
            ],
            Milestones = [new() { Rank = 3, Options = [new() { Id = "hard", DamagePercent = 50 }, new() { Id = "cheap", MpCost = -5, CooldownTicks = -100 }] }],
        });
        Assert.Equal([5, 7, 10, 15, 20], Enumerable.Range(1, 5).Select(r => s.Resolve(r).Hits[0].Hit.Damage));
        Assert.Equal([25, 23, 21, 19, 17], Enumerable.Range(1, 5).Select(r => s.Resolve(r).MpCost));
        Assert.Equal([1800, 1700, 1600, 1500, 1400], Enumerable.Range(1, 5).Select(r => s.Resolve(r).CooldownTicks));
        // A pick changes exactly its fields on top of the rank's row.
        Assert.Equal(["damage"], Diff(s.Resolve(4), s.Resolve(4, "hard")));
        Assert.Equal(23, s.Resolve(4, "hard").Hits[0].Hit.Damage); // 15 + 50 %, 22.5 rounds up
        Assert.Equal(["cooldown", "mp"], Diff(s.Resolve(4), s.Resolve(4, "cheap")));
        Assert.Equal((14, 1400), (s.Resolve(4, "cheap").MpCost, s.Resolve(4, "cheap").CooldownTicks));
    }

    [Fact]
    public void A_rank_without_a_row_or_a_value_keeps_the_rank_belows()
    {
        var s = Clean(Lunge with { MpCost = 20, Ranks = [new() { MpCost = 18 }, new() { HitDamage = [null, 30] }] });
        Assert.Equal(18, s.Resolve(3).MpCost);
        Assert.Equal([20, 30], s.Resolve(3).Hits.Select(h => h.Hit.Damage));
        Assert.Equal([20, 30], s.Resolve(5).Hits.Select(h => h.Hit.Damage));
        Assert.Equal((18, 300), (s.Resolve(5).MpCost, s.Resolve(5).CooldownTicks));
    }

    private sealed record DoubleDamage : SkillEffect
    {
        public override SkillHit Hit(SkillData skill, SkillHit hit) => hit with { Damage = hit.Damage * 2, HitboxSize = hit.HitboxSize * 100f };
    }

    private sealed record Costly(int Mp, int Cooldown) : SkillEffect
    {
        public override int MpCost(SkillData skill, int mpCost) => mpCost + Mp;

        public override int CooldownTicks(SkillData skill, int cooldownTicks) => cooldownTicks + Cooldown;
    }

    [Fact]
    public void An_effect_never_takes_a_perfect_guard_skills_cooldown_under_the_guards_fresh_press_ticks()
    {
        // A 10-tick guard skill with a 5-tick perfect window and a 20-tick cooldown; a test effect cuts 100 ticks.
        var guard = new SkillData
        {
            Id = "warrior.quick_guard", Role = SkillRole.Normal, MpCost = 5, CooldownTicks = 20,
            Frames = new AttackData { StartupTicks = 2, ActiveTicks = 2, RecoveryTicks = 6, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None, CancelledBy = AttackCancels.None },
            GuardWindow = new(0, 9), PerfectGuardTicks = 5,
        }.Sanitized(out var problems, new SkillLimits { GuardFreshPressTicks = 20 });
        Assert.Empty(problems);

        Assert.True(guard.TryResolve(1, [], [new Costly(0, -100)], out var use, out _));
        Assert.Equal(20, use.CooldownTicks);
        // Without a perfect window the same effect still stops at the skill's length.
        Assert.True((guard with { PerfectGuardTicks = 0 }).TryResolve(1, [], [new Costly(0, -100)], out var plain, out _));
        Assert.Equal(10, plain.CooldownTicks);
    }

    private sealed record Rewired : SkillEffect
    {
        public override SkillHit Hit(SkillData skill, SkillHit hit) =>
            hit with { GuardBreak = !hit.GuardBreak, Mode = hit.Mode == KnockbackMode.Away ? KnockbackMode.PullIn : KnockbackMode.Away, Damage = hit.Damage + 1 };
    }

    [Fact]
    public void An_effect_changes_no_hits_guard_breaking_or_knockback_mode()
    {
        var s = Clean(Lunge);
        var plain = s.Resolve(3);
        var rewired = s.Resolve(3, [new Rewired()]);
        Assert.Equal(plain.Hits.Select(h => (h.Hit.GuardBreak, h.Hit.Mode)), rewired.Hits.Select(h => (h.Hit.GuardBreak, h.Hit.Mode)));
        Assert.Equal(plain.Hits.Select(h => h.Hit.Damage + 1), rewired.Hits.Select(h => h.Hit.Damage));
        // A pull-in pick's mode stays under the effect.
        Assert.All(s.Resolve(3, [new Rewired()], "pull").Hits, h => Assert.Equal(KnockbackMode.PullIn, h.Hit.Mode));
    }

    [Fact]
    public void An_effect_changes_the_use_and_no_effects_give_the_base_data_exactly()
    {
        var s = Clean(Lunge);
        var none = Array.Empty<SkillEffect>();
        Assert.Equal(s.Resolve(2), s.Resolve(2, none), new ResolvedEquality());
        Assert.Equal(s.Resolve(3, "pull"), s.Resolve(3, none, "pull"), new ResolvedEquality());
        var doubled = s.Resolve(2, [new DoubleDamage()]);
        Assert.Equal([44, 34], doubled.Hits.Select(h => h.Hit.Damage));
        // Kept inside the skill's limits after the effect: the hitbox is fitted again.
        Assert.All(doubled.Hits, h => Assert.True(h.Hit.HitboxSize.X <= s.Limits.MaxHitboxSize));
        Assert.Equal(s.Resolve(2).Hits.Select(h => h.AttackId), doubled.Hits.Select(h => h.AttackId));
        var costly = s.Resolve(1, [new Costly(5, 60)]);
        Assert.Equal((25, 360), (costly.MpCost, costly.CooldownTicks));
        // Effects never take the cooldown under the skill's length or the cost under 0.
        var cheap = s.Resolve(1, [new Costly(-500, -5000)]);
        Assert.Equal((0, s.TotalTicks), (cheap.MpCost, cheap.CooldownTicks));
    }

    /// <summary>Two uses with the same numbers (records with lists compare by reference).</summary>
    private sealed class ResolvedEquality : IEqualityComparer<ResolvedSkill>
    {
        public bool Equals(ResolvedSkill? a, ResolvedSkill? b) =>
            a is not null && b is not null && a.Id == b.Id && a.Rank == b.Rank && a.Modifiers.SequenceEqual(b.Modifiers) && a.Frames == b.Frames
            && a.Hits.SequenceEqual(b.Hits) && a.MpCost == b.MpCost && a.CooldownTicks == b.CooldownTicks;

        public int GetHashCode(ResolvedSkill obj) => obj.Id.GetHashCode();
    }

    [Fact]
    public void A_hitbox_scale_pick_and_an_extra_hit_rank_shape_the_use()
    {
        var s = Clean(Lunge);
        var plain = s.Resolve(3);
        var wide = s.Resolve(3, "wide");
        Assert.Equal(plain.Hits.Select(h => h.Hit.HitboxSize * 1.5f), wide.Hits.Select(h => h.Hit.HitboxSize));
        Assert.Equal(2, s.Resolve(3).Hits.Count);
        Assert.Equal(3, s.Resolve(4).Hits.Count);
    }

    [Fact]
    public void Every_rank_and_pick_set_is_a_variant()
    {
        // Ranks 1-2: no pick. Ranks 3-4: none, pull, wide. Rank 5: 3 x 3.
        Assert.Equal(2 + 3 * 2 + 9, Clean(Lunge).AllVariants().Count());
    }

    [Fact]
    public void Attack_ids_are_stable_whatever_order_the_picks_come_in()
    {
        var s = Clean(Lunge);
        var a = s.Resolve(5, "pull", "cheap").Hits.Select(h => h.AttackId);
        var b = s.Resolve(5, "cheap", "pull").Hits.Select(h => h.AttackId);
        var c = Clean(Lunge).Resolve(5, "pull", "cheap").Hits.Select(h => h.AttackId);
        Assert.Equal(a, b);
        Assert.Equal(a, c);
        Assert.Equal(s.Resolve(5, "pull", "cheap").Hits.Select(h => h.Spec), s.Resolve(5, "cheap", "pull").Hits.Select(h => h.Spec));
    }

    [Fact]
    public void The_spec_carries_the_hit_data()
    {
        var hit = new SkillHit
        {
            Window = new(8, 9), Damage = 30, Kind = AttackKind.Launcher, GuardBreak = true, HitStopTicks = 6, KnockbackDistance = 2f, KnockbackTicks = 10,
            Mode = KnockbackMode.Aside, PoiseDamage = 50, BreakDamage = 5, LaunchHeightFactor = 1.4f,
        };
        var spec = Clean(Rise with { Hits = [hit] }).Resolve(1).Hits[0].Spec;
        Assert.Equal(new AttackSpec("warrior.rise.h1", 30, true, new HitReaction(6, 2f, 10, false, KnockbackMode.Aside), AttackKind.Launcher,
            GuardSource.Caster, 50, true, 5, 1.4f), spec);
    }

    [Fact]
    public void A_modifier_lunge_is_capped_and_never_negative()
    {
        var s = Clean(Lunge with
        {
            Milestones = [new() { Rank = 3, Options = [new() { Id = "far", LungeDistance = 5f }, new() { Id = "back", LungeDistance = -5f }] }],
        });
        Assert.Equal(5f, s.Resolve(3, "far").Frames.LungeDistance);
        Assert.Equal(0f, s.Resolve(3, "back").Frames.LungeDistance);
    }

    [Fact]
    public void Damage_rounds_halves_up_and_never_goes_below_0()
    {
        var s = Clean(Lunge with
        {
            Hits = [Hit(8, 9, 5)], Ranks = [],
            Milestones = [new() { Rank = 2, Options = [new() { Id = "up", DamagePercent = 10 }, new() { Id = "gone", DamagePercent = -100 }] }],
        });
        Assert.Equal(6, s.Resolve(2, "up").Hits[0].Hit.Damage); // 5.5 -> 6
        Assert.Equal(0, s.Resolve(2, "gone").Hits[0].Hit.Damage);
    }

    [Fact]
    public void An_ultimate_costs_no_mp_and_has_no_cooldown_at_any_rank()
    {
        var s = Clean(Lunge with { Id = "warrior.wrath", Role = SkillRole.Ultimate, MpCost = 0, CooldownTicks = 0, Ranks = [new() { CooldownTicks = 0 }] });
        Assert.All(s.AllVariants(), v =>
        {
            Assert.Equal(0, v.MpCost);
            Assert.Equal(0, v.CooldownTicks);
        });
    }

    [Fact]
    public void A_learned_skill_resolves_against_its_own_data_only()
    {
        var learned = new LearnedSkill("warrior.lunge", 3, ["pull"]);
        Assert.True(learned.TryResolve(Clean(Lunge), out var r, out _));
        Assert.Equal("warrior.lunge.r3.pull", r.Name);
        Assert.False(learned.TryResolve(Clean(Rise), out _, out var reason));
        Assert.Contains("warrior.rise", reason);
        Assert.False(learned.WithRank(2).TryResolve(Clean(Lunge), out _, out _));
    }

    [Fact]
    public void Learned_skills_compare_by_id_rank_and_picks_in_any_order()
    {
        var a = new LearnedSkill("warrior.lunge", 5, ["pull", "fast"]);
        var b = new LearnedSkill("warrior.lunge", 5, ["fast", "pull"]);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, a.WithRank(4));
        Assert.NotEqual(a, a.WithModifiers(["pull"]));
        Assert.Equal(new LearnedSkill("warrior.lunge"), new LearnedSkill("warrior.lunge", 1, []));
    }

    [Fact]
    public void A_learned_skill_keeps_its_own_copy_of_the_picks()
    {
        var picks = new List<string> { "pull" };
        var learned = new LearnedSkill("warrior.lunge", 3, picks);
        picks[0] = "wide";
        Assert.Equal(["pull"], learned.Modifiers);
    }
}
