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
    public void Attack_ids_name_the_skill_rank_modifiers_and_hit()
    {
        var r = Clean(Lunge).Resolve(5, "fast", "pull");
        Assert.Equal(["warrior.lunge.r5.pull.fast.h1", "warrior.lunge.r5.pull.fast.h2", "warrior.lunge.r5.pull.fast.h3"], r.Hits.Select(h => h.AttackId));
        Assert.All(r.Hits, h => Assert.Equal(h.AttackId, h.Spec.Id));
    }

    [Fact]
    public void Attack_ids_are_unique_over_every_skill_rank_pick_and_hit()
    {
        var ids = SkillSamples.Set.Select(Clean).SelectMany(s => s.AllVariants()).SelectMany(v => v.Hits).Select(h => h.AttackId).ToList();
        Assert.NotEmpty(ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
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
        Assert.Equal(new AttackSpec("warrior.rise.r1.h1", 30, true, new HitReaction(6, 2f, 10, false, KnockbackMode.Aside), AttackKind.Launcher,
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
        var s = Clean(Lunge with { Hits = [Hit(8, 9, 5)], RankChanges = [new() { DamagePercent = 10 }, new() { DamagePercent = -100 }, new() { DamagePercent = -100 }] });
        Assert.Equal(6, s.Resolve(2).Hits[0].Hit.Damage); // 5.5 -> 6
        Assert.Equal(0, s.Resolve(4).Hits[0].Hit.Damage);
    }

    [Fact]
    public void An_ultimate_costs_no_mp_and_has_no_cooldown_at_any_rank()
    {
        var s = Clean(Lunge with { Id = "warrior.wrath", Role = SkillRole.Ultimate, MpCost = 0, CooldownTicks = 0, RankChanges = [new() { CooldownTicks = 600 }] });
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
