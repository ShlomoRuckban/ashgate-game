using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Bosses;

public class BossAvoidabilityTests
{
    // The default player hurtbox radius.
    private const float Body = 0.35f;

    // Grid sampling error allowed on a distance, in metres.
    private const float Tolerance = 0.05f;

    private static readonly BossAvoidabilityRules Rules = new();

    private static EnemyAttack Attack(string id, int windup, int active, params EnemyAttackZone[] zones) => new()
    {
        Id = id,
        Zones = zones.Length == 0 ? [new EnemyAttackZone(ZoneShape.Circle(2f))] : zones,
        WindupTicks = windup,
        ActiveTicks = active,
        RecoveryTicks = 20,
        Range = 3f,
        CooldownTicks = 0,
    };

    private static EnemyAttackZone Zone(ZoneShape shape, int delay = 0, ZoneAnchor anchor = ZoneAnchor.Caster) => new(shape, anchor, delay);

    private static EnemyAttack Knockdown(string id, int hitStop = 0) =>
        Attack(id, 30, 4) with { Reaction = new HitReaction(hitStop, 0f, 0, KnocksDown: true) };

    private static BossPhase Phase(float threshold, params (string Id, int Wait)[] steps) => new()
    {
        HpThreshold = threshold,
        Pattern = steps.Select(s => new BossPatternStep(s.Id, s.Wait)).ToList(),
    };

    private static BossTuning Tuning(EnemyAttack[] attacks, params BossPhase[] phases) => new()
    {
        Body = new EnemyTuning { MaxHp = 1000 },
        Brain = new EnemyBrainTuning { Attacks = attacks },
        Phases = phases,
    };

    private static AttackAvoidability Check(EnemyAttack attack, BossAvoidabilityRules? rules = null) =>
        BossAvoidability.Check(attack.Sanitized(out _)!, rules ?? Rules);

    private static EscapePoint Worst(ZoneShape shape) =>
        BossAvoidability.WorstEscape([PlacedZone.At(shape.Sanitized(out _), new BodyPose(Vector2.Zero, 0f))], Body);

    [Fact]
    public void An_attack_neither_i_frameable_nor_escapable_is_rejected_and_one_that_is_either_passes()
    {
        // 30-tick windup, 4 active ticks: one dodge after the 23-tick reaction covers it, but a 6 m circle can't be left in 7 ticks.
        var iFrameOnly = Check(Attack("big_quick", 30, 4, Zone(ZoneShape.Circle(6f))));
        Assert.True(iFrameOnly.IFrameable);
        Assert.False(iFrameOnly.Escapable);
        Assert.True(iFrameOnly.Passes);

        // 20 active ticks outlast the dodge, but a 1 m circle is left with the 17 ticks a 40-tick lead gives.
        var escapeOnly = Check(Attack("small_long", 40, 20, Zone(ZoneShape.Circle(1f))));
        Assert.False(escapeOnly.IFrameable);
        Assert.True(escapeOnly.Escapable);
        Assert.True(escapeOnly.Passes);

        var neither = Check(Attack("big_long", 40, 20, Zone(ZoneShape.Circle(6f))));
        Assert.False(neither.IFrameable);
        Assert.False(neither.Escapable);
        Assert.False(neither.Passes);
        Assert.Equal(6f + Body, neither.WorstEscape, Tolerance);
        Assert.Equal(Rules.Reach(40 - 23), neither.Reach, 1e-4f);
    }

    [Fact]
    public void A_phase_using_an_unavoidable_attack_is_dropped_and_the_others_load()
    {
        var attacks = new[] { Attack("fair", 30, 4), Attack("big_long", 40, 20, Zone(ZoneShape.Circle(6f))) };
        var t = Tuning(attacks, Phase(1f, ("fair", 0)), Phase(0.5f, ("fair", 0), ("big_long", 0))).Sanitized(out var problems);
        Assert.Single(t.Phases);
        Assert.Equal("fair", t.Phases[0].Pattern[0].AttackId);
        Assert.Contains(problems, p => p.StartsWith("attack big_long can't be avoided: one dodge can't cover it"));
        Assert.Contains(problems, p => p == "phase 1 uses big_long, which fails the avoidability check; dropped");
    }

    [Fact]
    public void The_reaction_counts_the_dealt_hit_stop_and_the_dodge_startup()
    {
        // 15 reaction + 8 dealt hit-stop + 3 startup: a red attack needs a 26-tick windup to be dodged through.
        Assert.False(Check(Attack("red25", 25, 4, Zone(ZoneShape.Circle(3f)))).Passes);
        Assert.True(Check(Attack("red26", 26, 4, Zone(ZoneShape.Circle(3f)))).Passes);
        Assert.True(Check(Attack("red25", 25, 4, Zone(ZoneShape.Circle(3f))), Rules with { DealtHitStopTicks = 7 }).Passes);
        Assert.True(Check(Attack("red25", 25, 4, Zone(ZoneShape.Circle(3f))), Rules with { ReactionTicks = 14 }).Passes);
    }

    [Fact]
    public void One_dodge_must_cover_every_zone_of_a_sequence()
    {
        // Each zone is 4 active ticks, but the second hits 10 ticks after the first: 14 ticks of danger, over the 12 invulnerable ones.
        var spread = Check(Attack("pair", 30, 4, Zone(ZoneShape.Circle(6f) with { Offset = new Vector2(-10f, 0f) }),
            Zone(ZoneShape.Circle(6f) with { Offset = new Vector2(10f, 0f) }, delay: 10)));
        Assert.False(spread.IFrameable);
        var close = Check(Attack("pair", 30, 4, Zone(ZoneShape.Circle(6f) with { Offset = new Vector2(-10f, 0f) }),
            Zone(ZoneShape.Circle(6f) with { Offset = new Vector2(10f, 0f) }, delay: 8)));
        Assert.True(close.IFrameable);
    }

    [Fact]
    public void The_worst_standing_point_of_a_circle_is_its_centre()
    {
        var worst = Worst(ZoneShape.Circle(3f));
        Assert.Equal(3f + Body, worst.Distance, Tolerance);
        Assert.True(worst.Point.Length() < Tolerance);
    }

    [Fact]
    public void The_worst_standing_point_of_a_ring_is_midway_across_its_band_unless_the_hole_is_too_small()
    {
        var wide = Worst(ZoneShape.Ring(1f, 4f));
        Assert.Equal(1.5f + Body, wide.Distance, Tolerance);
        Assert.Equal(2.5f, wide.Point.Length(), Tolerance);

        // A hole narrower than the body is no way out: the whole disc counts.
        var narrow = Worst(ZoneShape.Ring(0.3f, 4f));
        Assert.Equal(4f + Body, narrow.Distance, Tolerance);
        Assert.True(narrow.Point.Length() < Tolerance);
    }

    [Fact]
    public void The_worst_standing_point_of_a_rectangle_is_on_its_centre_line()
    {
        var worst = Worst(ZoneShape.Rectangle(2f, 6f));
        Assert.Equal(1f + Body, worst.Distance, Tolerance);
        Assert.Equal(0f, worst.Point.X, Tolerance);
        // Forward is -Z for a zone facing yaw 0: the point is between 1 m and 5 m ahead.
        Assert.InRange(-worst.Point.Y, 1f - Tolerance, 5f + Tolerance);
    }

    [Fact]
    public void The_worst_standing_point_of_a_narrow_cone_is_its_inscribed_centre()
    {
        var worst = Worst(ZoneShape.Cone(4f, 90f));
        var sin = MathF.Sin(MathF.PI / 4f);
        Assert.Equal(4f * sin / (1f + sin) + Body, worst.Distance, Tolerance);
        Assert.Equal(0f, worst.Point.X, Tolerance);
        Assert.Equal(4f / (1f + sin), -worst.Point.Y, Tolerance);
    }

    [Fact]
    public void A_wide_cone_can_be_left_through_its_back_wedge()
    {
        // 270 degrees leaves a 90-degree wedge behind the tip; a body fits in it from 0.35 / sin 45 m behind the tip.
        var wedge = Body / MathF.Sin(MathF.PI / 4f);
        var ahead = (4f + Body - wedge) / 2f;
        var worst = Worst(ZoneShape.Cone(4f, 270f));
        Assert.Equal(ahead + wedge, worst.Distance, Tolerance);
        Assert.Equal(ahead, -worst.Point.Y, Tolerance);

        var full = Worst(ZoneShape.Cone(4f, 360f));
        Assert.Equal(4f + Body, full.Distance, Tolerance);
    }

    [Fact]
    public void A_multi_zone_attack_with_no_reachable_uncovered_spot_is_rejected_and_one_with_a_gap_passes()
    {
        // A circle and a ring hitting 2 ticks apart, 14 active ticks each, so one dodge can't cover them.
        var inner = Zone(ZoneShape.Circle(1f));
        var noGap = Check(Attack("flood", 40, 14, inner, Zone(ZoneShape.Ring(1f, 4f), delay: 2)));
        Assert.False(noGap.IFrameable);
        Assert.False(noGap.Escapable);
        Assert.Equal(4f + Body, noGap.WorstEscape, Tolerance);
        // Each zone alone could be left in time; together they leave no spot within reach.
        Assert.True(Check(Attack("inner", 40, 14, inner)).Passes);
        Assert.True(Check(Attack("ring", 42, 14, Zone(ZoneShape.Ring(1f, 4f)))).Passes);

        var gap = Check(Attack("rings", 40, 14, inner, Zone(ZoneShape.Ring(2.5f, 4f), delay: 2)));
        Assert.True(gap.Escapable);
        Assert.True(gap.Passes);
    }

    [Fact]
    public void Overlapping_zones_that_hit_on_the_same_tick_are_rejected()
    {
        Zone2 Pair(float x, int delay) => new(Zone(ZoneShape.Circle(1f) with { Offset = new Vector2(-x, 0f) }),
            Zone(ZoneShape.Circle(1f) with { Offset = new Vector2(x, 0f) }, delay));

        // i-frameable either way: only the double hit rejects it.
        var overlapping = Pair(0.9f, 0);
        var result = Check(Attack("twin", 30, 4, overlapping.A, overlapping.B));
        Assert.True(result.IFrameable);
        Assert.Equal(0, result.OverlapDelay);
        Assert.False(result.Passes);

        // 0.6 m apart: a 0.7 m wide body touches both.
        var touching = Pair(1.3f, 0);
        Assert.False(Check(Attack("twin", 30, 4, touching.A, touching.B)).Passes);
        var apart = Pair(1.4f, 0);
        Assert.True(Check(Attack("twin", 30, 4, apart.A, apart.B)).Passes);
        // Different delays are separate hits.
        var sequence = Pair(0.9f, 6);
        Assert.True(Check(Attack("twin", 30, 4, sequence.A, sequence.B)).Passes);
    }

    private readonly record struct Zone2(EnemyAttackZone A, EnemyAttackZone B);

    [Fact]
    public void A_target_anchored_zone_is_checked_anywhere_from_the_caster_to_the_range()
    {
        // A caster zone 3 m ahead and a target zone: they overlap only when the target stands about 3 m away.
        var ahead = Zone(ZoneShape.Circle(0.5f) with { Offset = new Vector2(0f, 3f) });
        var onTarget = Zone(ZoneShape.Circle(0.5f), anchor: ZoneAnchor.Target);
        Assert.False(Check(Attack("mixed", 30, 4, ahead, onTarget) with { Range = 3f }).Passes);
        Assert.True(Check(Attack("mixed", 30, 4, ahead, onTarget) with { Range = 1f }).Passes);
    }

    [Fact]
    public void An_orange_lead_under_36_is_rejected_instead_of_raised()
    {
        var orange30 = Attack("orange", 30, 4) with { GuardBreak = true };
        var t = Tuning([Attack("fair", 30, 4), orange30], Phase(1f, ("fair", 0)), Phase(0.5f, ("orange", 0))).Sanitized(out var problems);
        Assert.Single(t.Phases);
        Assert.Contains(problems, p => p == "attack orange: a boss's Orange lead 30 is below the minimum 36");
        Assert.Contains(problems, p => p == "phase 1 uses orange, which fails the avoidability check; dropped");

        var orange36 = orange30 with { WindupTicks = 36 };
        var kept = Tuning([orange36], Phase(1f, ("orange", 0))).Sanitized(out var none);
        Assert.Single(kept.Phases);
        Assert.Empty(none);

        // Red keeps its 24 minimum: below it is rejected too, whatever the rules.
        var red20 = Attack("red", 20, 4);
        Tuning([red20], Phase(1f, ("red", 0))).Sanitized(new BossAvoidabilityRules { ReactionTicks = 0, DealtHitStopTicks = 0 }, out var red);
        Assert.Contains(red, p => p == "attack red: a boss's Red lead 20 is below the minimum 24");
    }

    [Fact]
    public void Two_knockdowns_inside_the_loop_guard_are_rejected()
    {
        // Start to start 54 + wait; the second can land 51 + wait ticks after the first, and the guard is 40 + 20 + 90 = 150.
        var loop = Tuning([Knockdown("slam")], Phase(1f, ("slam", 98))).Sanitized(out var problems);
        Assert.Empty(loop.Phases);
        Assert.Contains(problems, p => p.StartsWith("phase 0 step 0: knockdown slam can land 149 ticks after knockdown slam (phase 0 step 0)")
            && p.Contains("(150 ticks)"));

        var spaced = Tuning([Knockdown("slam")], Phase(1f, ("slam", 99))).Sanitized(out var none);
        Assert.Single(spaced.Phases);
        Assert.Empty(none);
    }

    [Fact]
    public void Steps_between_two_knockdowns_count_but_a_phase_change_drops_the_wait()
    {
        var attacks = new[] { Knockdown("slam"), Attack("a", 30, 4) };
        // slam, a, slam: 108 + 30 - 33 = 105 ticks apart.
        Assert.Empty(Tuning(attacks, Phase(1f, ("slam", 0), ("a", 0))).Sanitized(out _).Phases);
        Assert.Single(Tuning(attacks, Phase(1f, ("slam", 45), ("a", 0))).Sanitized(out _).Phases);

        // The phase can change right after phase 0's slam, skipping its 200-tick wait: phase 1's slam lands 51 ticks later.
        var t = Tuning(attacks, Phase(1f, ("slam", 200)), Phase(0.5f, ("slam", 200))).Sanitized(out var problems);
        Assert.Single(t.Phases);
        Assert.Contains(problems, p => p.StartsWith("phase 1 step 0: knockdown slam can land 51 ticks after knockdown slam (phase 0 step 0)")
            && p.EndsWith("phase 1 dropped"));
        Assert.Equal(2, Tuning(attacks, Phase(1f, ("slam", 200)), Phase(0.5f, ("a", 45), ("slam", 200))).Sanitized(out _).Phases.Count);
    }

    [Fact]
    public void The_knockdown_hit_stop_and_the_player_times_set_the_guard()
    {
        // 10 ticks of hit-stop on the player push the guard's end out by 10.
        Assert.Empty(Tuning([Knockdown("slam", hitStop: 10)], Phase(1f, ("slam", 99))).Sanitized(out _).Phases);
        Assert.Single(Tuning([Knockdown("slam", hitStop: 10)], Phase(1f, ("slam", 109))).Sanitized(out _).Phases);

        var noGuard = new BossAvoidabilityRules { Reactions = new ReactionTuning { KnockdownGuardTicks = 0 } };
        // 40 + 20 = 60: a wait of 9 is enough.
        Assert.Single(Tuning([Knockdown("slam")], Phase(1f, ("slam", 9))).Sanitized(noGuard, out _).Phases);
        Assert.Empty(Tuning([Knockdown("slam")], Phase(1f, ("slam", 8))).Sanitized(noGuard, out _).Phases);
    }

    [Fact]
    public void Dropping_the_first_phase_for_a_knockdown_loop_starts_the_next_at_full_hp()
    {
        var attacks = new[] { Knockdown("slam"), Attack("a", 30, 4) };
        var t = Tuning(attacks, Phase(1f, ("slam", 0)), Phase(0.5f, ("a", 0))).Sanitized(out var problems);
        Assert.Single(t.Phases);
        Assert.Equal("a", t.Phases[0].Pattern[0].AttackId);
        Assert.Equal(1f, t.Phases[0].HpThreshold);
        Assert.Contains(problems, p => p == "phase 1 is the first phase left; it starts at full HP");
    }

    [Fact]
    public void The_boss_checks_with_the_rules_it_is_given()
    {
        var red25 = Attack("red25", 25, 4, Zone(ZoneShape.Circle(3f)));
        var tuning = Tuning([red25], Phase(1f, ("red25", 0)));
        Assert.Empty(new Boss(1, tuning, new AttackSlots()).Tuning.Phases);
        Assert.Single(new Boss(1, tuning, new AttackSlots(), Rules with { DealtHitStopTicks = 0 }).Tuning.Phases);
    }

    [Fact]
    public void Rules_come_from_the_player_data_and_bad_values_fall_back()
    {
        var rules = BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), new AttackChainTuning(), Body);
        Assert.Equal(Rules, rules);
        Assert.Equal(8, rules.DealtHitStopTicks);
        Assert.Equal(23, rules.EffectiveReactionTicks);

        var bad = new BossAvoidabilityRules { ReactionTicks = -1, DealtHitStopTicks = 99, RunSpeed = float.NaN, BodyRadius = -1f }.Sanitized(out var problems);
        Assert.Equal(Rules, bad);
        Assert.Equal(4, problems.Count);
        Tuning([Attack("a", 30, 4)], Phase(1f, ("a", 0))).Sanitized(new BossAvoidabilityRules { ReactionTicks = -1 }, out var reported);
        Assert.Contains(reported, p => p.StartsWith("avoidability rules: ReactionTicks -1"));
    }

    [Fact]
    public void Reach_is_the_farther_of_a_run_from_standing_and_one_dodge()
    {
        Assert.Equal(0f, Rules.Reach(0));
        // A dodge: 4 m over 12 invulnerable ticks after 3 of startup.
        Assert.Equal(4f * 7 / 12, Rules.Reach(10), 1e-4f);
        Assert.Equal(4f, Rules.Reach(15), 1e-4f);
        // A run: 0.75 m/s more each tick up to 6 m/s (0.45 m in the first 8 ticks), then 0.1 m a tick.
        Assert.Equal(0.45f + 92 * 0.1f, Rules.Reach(100), 1e-3f);
    }
}
