using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Combat.Tests.Skills;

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
        // The worst spot is against the boss's body: 0.7 m from its centre, 5.65 m from the edge.
        Assert.Equal(6f + Body - Rules.BlockedRadius, neither.WorstEscape, Tolerance);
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
    public void A_swing_started_as_the_zone_appears_locks_the_player_until_its_dodge_cancel()
    {
        var chain = new AttackChainTuning();
        // First dodge-cancel tick plus the swing's own hit-stop: L3 22 + 8, R2 26 + 8, L1 9 + 4, the launcher 14 + 6.
        Assert.Equal(30, BossAvoidabilityRules.CommitLock(chain.Left[2]));
        Assert.Equal(34, BossAvoidabilityRules.CommitLock(chain.Right[1]));
        Assert.Equal(13, BossAvoidabilityRules.CommitLock(chain.Left[0]));
        Assert.Equal(20, BossAvoidabilityRules.CommitLock(TestLauncher.Data().Sanitized(out _).Resolve(1)));
        // A swing a dodge can't cancel locks for its whole length.
        Assert.Equal(6 + 3 + 15 + 4, BossAvoidabilityRules.CommitLock(chain.Left[0] with { CancelledBy = AttackCancels.Guard }));
        Assert.Equal(6 + 3 + 15 + 4, BossAvoidabilityRules.CommitLock(chain.Left[0] with { CancelWindow = TickWindow.None }));

        // Only ground swings count: an air swing that never cancels changes nothing.
        var slow = chain.Air[0] with { CancelledBy = AttackCancels.None, RecoveryTicks = 200 };
        var rules = BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), chain with { Air = [slow] }, Body);
        Assert.Equal(34, rules.CommitLockTicks);
        var slowR2 = chain with { Right = [chain.Right[0], chain.Right[1] with { CancelWindow = new TickWindow(30, 37) }] };
        Assert.Equal(38, BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), slowR2, Body).CommitLockTicks);
    }

    [Fact]
    public void Skills_count_in_the_dealt_hit_stop_and_ground_skills_in_the_commit_lock()
    {
        var chain = new AttackChainTuning();
        var rules = BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), chain, Body);
        Assert.Equal((8, 34), (rules.DealtHitStopTicks, rules.CommitLockTicks));

        // A launcher hit of 12 ticks: the longest hit-stop; its lock (14 + 12) stays under R2's 34.
        var heavy = TestLauncher.Data(TestLauncher.DefaultFrames with { HitStopTicks = 12 }).Sanitized(out _);
        rules = BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), chain, Body, skills: [heavy]);
        Assert.Equal((12, 34), (rules.DealtHitStopTicks, rules.CommitLockTicks));

        // A ground skill no dodge cancels locks for its whole length plus its hit-stop; the same skill in the air only adds its hit-stop.
        var stuck = TestLauncher.Data(TestLauncher.DefaultFrames with { CancelledBy = AttackCancels.None }).Sanitized(out _);
        rules = BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), chain, Body, skills: [stuck]);
        Assert.Equal(34 + 6, rules.CommitLockTicks);
        Assert.Equal(34 + 6, BossAvoidabilityRules.CommitLock(stuck.Resolve(1)));
        var air = stuck with { Sequence = null, Role = Ashgate.Combat.Skills.SkillRole.Normal, StartsOn = Ashgate.Combat.Skills.SkillStart.Air };
        Assert.Equal(34, BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), chain, Body, skills: [air]).CommitLockTicks);
        // An ultimate is left out of the lock: a full Wrath gauge makes it a rare commitment the player picks.
        var ultimate = (stuck with
        {
            Id = "warrior.ult", Sequence = null, Role = Ashgate.Combat.Skills.SkillRole.Ultimate, Section = Ashgate.Combat.Skills.SkillSection.BranchA,
            MpCost = 0, CooldownTicks = 0,
        }).Sanitized(out _);
        Assert.Equal(34, BossAvoidabilityRules.FromPlayer(new DodgeTuning(), new MovementTuning(), new ReactionTuning(), chain, Body, skills: [ultimate]).CommitLockTicks);
    }

    [Fact]
    public void The_commit_lock_raises_the_reaction_for_dodging_through_and_for_escaping()
    {
        var locked = Rules with { CommitLockTicks = 34 };
        Assert.Equal(34, locked.EffectiveReactionTicks);
        // Under the reaction plus the dealt hit-stop it changes nothing.
        Assert.Equal(23, (Rules with { CommitLockTicks = 20 }).EffectiveReactionTicks);
        // A dodge pressed on tick 34 is invulnerable from tick 37: a red attack needs a 37-tick windup to be dodged through.
        Assert.False(Check(Attack("red36", 36, 4, Zone(ZoneShape.Circle(3f))), locked).IFrameable);
        Assert.True(Check(Attack("red37", 37, 4, Zone(ZoneShape.Circle(3f))), locked).IFrameable);
        // Escaping starts after the lock too.
        var escape = Check(Attack("small_long", 50, 20, Zone(ZoneShape.Circle(1f))), locked);
        Assert.Equal(locked.Reach(50 - 34), escape.Reach, 1e-4f);
        Assert.Equal(Rules.Reach(50 - 23), Check(Attack("small_long", 50, 20, Zone(ZoneShape.Circle(1f)))).Reach, 1e-4f);
    }

    [Fact]
    public void The_quick_pass_agrees_with_the_full_check()
    {
        EnemyAttack[] attacks =
        [
            Attack("big_quick", 30, 4, Zone(ZoneShape.Circle(6f))),
            Attack("small_long", 40, 20, Zone(ZoneShape.Circle(1f))),
            Attack("big_long", 40, 20, Zone(ZoneShape.Circle(6f))),
            Attack("red25", 25, 4, Zone(ZoneShape.Circle(3f))),
            Attack("pair_gap", 30, 4, Zone(ZoneShape.Circle(1f) with { Offset = new Vector2(-3f, 0f) }), Zone(ZoneShape.Circle(1f) with { Offset = new Vector2(3f, 0f) })),
            Attack("pair_overlap", 30, 4, Zone(ZoneShape.Circle(2f) with { Offset = new Vector2(-1f, 0f) }), Zone(ZoneShape.Circle(2f) with { Offset = new Vector2(1f, 0f) })),
            Attack("pair_big", 30, 4, Zone(ZoneShape.Circle(6f) with { Offset = new Vector2(-3f, 0f) }), Zone(ZoneShape.Circle(6f) with { Offset = new Vector2(3f, 0f) })),
        ];
        var passed = 0;
        foreach (var attack in attacks.Select(a => a.Sanitized(out _)!))
        foreach (var reaction in new int?[] { null, 10, 40 })
        {
            var full = BossAvoidability.Check(attack, Rules, reaction).Passes;
            Assert.True(full == BossAvoidability.Passes(attack, Rules, reaction), $"{attack.Id}, reaction {reaction}");
            if (full) passed++;
        }
        // Both answers occur, so the comparison means something.
        Assert.InRange(passed, 1, attacks.Length * 3 - 1);
    }

    [Fact]
    public void A_walkable_area_takes_away_the_safe_spots_beyond_a_wall()
    {
        // A 3 m circle on the caster: open floor, the worst point is against the boss's body (3.35 - 0.7 m out).
        var zones = new[] { PlacedZone.At(ZoneShape.Circle(3f), new BodyPose(Vector2.Zero, 0f)) };
        var open = BossAvoidability.WorstEscape(zones, Body, Rules.BlockedRadius);
        Assert.Equal(3f + Body - Rules.BlockedRadius, open.Distance, Tolerance);
        // A wall 1 m to the right and the floor ending 1 m ahead: a body on the wall side has to go round to the left or back.
        var walled = BossAvoidability.WorstEscape(zones, Body, Rules.BlockedRadius, walkable: p => p.X <= 1f && p.Y >= -1f);
        Assert.True(walled.Distance > open.Distance + 0.5f, $"{walled} vs {open}");
        Assert.True(walled.Point.X <= 1f && walled.Point.Y >= -1f, walled.ToString());
        // Nothing walkable is in the zone: nobody can stand in it.
        Assert.Equal(0f, BossAvoidability.WorstEscape(zones, Body, Rules.BlockedRadius, walkable: p => p.X > 10f).Distance);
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
        var noGap = Check(Attack("flood", 40, 14, inner, Zone(ZoneShape.Ring(1.5f, 6f), delay: 2)));
        Assert.False(noGap.IFrameable);
        Assert.False(noGap.Escapable);
        Assert.Equal(6f + Body - Rules.BlockedRadius, noGap.WorstEscape, Tolerance);
        // Each zone alone could be left in time; together they leave no spot within reach.
        Assert.True(Check(Attack("inner", 40, 14, inner)).Passes);
        Assert.True(Check(Attack("ring", 42, 14, Zone(ZoneShape.Ring(1.5f, 6f)))).Passes);

        var gap = Check(Attack("rings", 40, 14, inner, Zone(ZoneShape.Ring(2.5f, 6f), delay: 2)));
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
        // A step that starts while the player is down needs a long windup (the follow-up check); slam then lands 54 + 94 + 5 + 30 - 33 = 150 ticks later.
        var late = Attack("late", 70, 4);
        Assert.Equal(2, Tuning([.. attacks, late], Phase(1f, ("slam", 200)), Phase(0.5f, ("late", 5), ("slam", 200))).Sanitized(out _).Phases.Count);
        Assert.Single(Tuning([.. attacks, late], Phase(1f, ("slam", 200)), Phase(0.5f, ("late", 4), ("slam", 200))).Sanitized(out _).Phases);
    }

    [Fact]
    public void The_knockdown_hit_stop_and_the_player_times_set_the_guard()
    {
        // 10 ticks of hit-stop on the player push the guard's end out by 10.
        Assert.Empty(Tuning([Knockdown("slam", hitStop: 10)], Phase(1f, ("slam", 99))).Sanitized(out _).Phases);
        Assert.Single(Tuning([Knockdown("slam", hitStop: 10)], Phase(1f, ("slam", 109))).Sanitized(out _).Phases);

        var quick = new BossAvoidabilityRules { Reactions = new ReactionTuning { KnockdownTicks = 10, GetUpTicks = 0, KnockdownGuardTicks = 50 } };
        // 10 + 0 + 50 = 60: a wait of 9 is enough.
        Assert.Single(Tuning([Knockdown("slam")], Phase(1f, ("slam", 9))).Sanitized(quick, out _).Phases);
        Assert.Empty(Tuning([Knockdown("slam")], Phase(1f, ("slam", 8))).Sanitized(quick, out _).Phases);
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
        Assert.Equal(Rules with { CommitLockTicks = 34 }, rules);
        Assert.Equal(8, rules.DealtHitStopTicks);
        Assert.Equal(34, rules.EffectiveReactionTicks);

        var bad = new BossAvoidabilityRules { ReactionTicks = -1, DealtHitStopTicks = 99, CommitLockTicks = -1, RunSpeed = float.NaN, BodyRadius = -1f }.Sanitized(out var problems);
        Assert.Equal(Rules, bad);
        Assert.Equal(5, problems.Count);
        Tuning([Attack("a", 30, 4)], Phase(1f, ("a", 0))).Sanitized(new BossAvoidabilityRules { ReactionTicks = -1 }, out var reported);
        Assert.Contains(reported, p => p.StartsWith("avoidability rules: ReactionTicks -1"));
    }

    [Fact]
    public void Ring_hole_inside_caster_body_is_rejected()
    {
        // 13 active ticks outlast the dodge, so the ring must be escaped within 38 - 23 = 15 ticks (4.85 m).
        EnemyAttack Ring(float inner, float outer, float ahead = 0f) =>
            Attack("ring", 38, 13, Zone(ZoneShape.Ring(inner, outer) with { Offset = new Vector2(0f, ahead) }));
        // The hole's safe part (0.65 m from the centre) is inside the boss's body (0.35 + 0.35 m).
        Assert.False(Check(Ring(1f, 8f)).Passes);
        // A point-sized boss leaves a 0.3 m wide safe band in the hole; a 1.5 m hole leaves one beyond the boss's body.
        Assert.True(Check(Ring(1f, 8f), Rules with { CasterBodyRadius = 0f }).Passes);
        Assert.True(Check(Ring(1.5f, 8f)).Passes);

        // Away from the boss, a hole only 0.1 m wider than the player's body is still too narrow a safe spot.
        Assert.False(Check(Ring(0.4f, 6f, ahead: 5f)).Passes);
        Assert.True(Check(Ring(0.4f, 6f, ahead: 5f), Rules with { MinSafeWidth = 0f }).Passes);
    }

    [Fact]
    public void The_way_out_goes_around_the_boss()
    {
        // A 300-degree cone around the boss (1.5 m with the player's body here) leaves a safe wedge behind it. From in
        // front the wedge is nearer in a straight line than the cone's rim, but the way there goes around the boss.
        const float blocked = 1.5f;
        var zones = new[] { PlacedZone.At(ZoneShape.Cone(6f, 300f).Sanitized(out _), new BodyPose(Vector2.Zero, 0f)) };
        var worst = BossAvoidability.WorstEscape(zones, Body, blocked);
        Assert.True(worst.Point.Length() >= blocked - Tolerance);

        // Reference: safe points sampled finely, walked to straight or around the boss's disc.
        var safe = new List<Vector2>();
        for (var r = blocked; r <= 7f; r += 0.01f)
            for (var a = 0; a < 1440; a++)
            {
                var s = new Vector2(MathF.Cos(a * MathF.PI / 720f), MathF.Sin(a * MathF.PI / 720f)) * r;
                if (zones.All(z => z.SignedDistance(s, Body) > 0f)) safe.Add(s);
            }
        var straight = safe.Min(s => Vector2.Distance(worst.Point, s));
        var around = safe.Min(s => Around(worst.Point, s, blocked));
        // About 4.4 m around the boss (or out through the rim), where a straight line through it would say 3.4 m.
        Assert.Equal(around, worst.Distance, Tolerance);
        Assert.True(worst.Distance > straight + 0.5f, $"{worst.Distance} m against {straight} m straight");
    }

    // Shortest walk between two points outside a disc of `radius` at the origin.
    private static float Around(Vector2 from, Vector2 to, float radius)
    {
        var d = to - from;
        var t = Math.Clamp(-Vector2.Dot(from, d) / MathF.Max(d.LengthSquared(), 1e-12f), 0f, 1f);
        if ((from + d * t).Length() >= radius) return d.Length();
        float a = MathF.Max(from.Length(), radius), b = MathF.Max(to.Length(), radius);
        var angle = MathF.Acos(Math.Clamp(Vector2.Dot(from, to) / (from.Length() * to.Length()), -1f, 1f)) - MathF.Acos(radius / a) - MathF.Acos(radius / b);
        return MathF.Sqrt(a * a - radius * radius) + MathF.Sqrt(b * b - radius * radius) + radius * MathF.Max(angle, 0f);
    }

    [Fact]
    public void Lingering_zone_left_by_one_dodge_passes()
    {
        // 20 active ticks outlast the dodge's invulnerability, and running gets only 0.35 m in the 7 ticks there are,
        // but a dodge pressed 3 ticks before the hit is invulnerable while it covers its 4 m.
        var lingering = Check(Attack("pool", 30, 20, Zone(ZoneShape.Circle(1.5f) with { Offset = new Vector2(0f, 3f) })));
        Assert.False(lingering.IFrameable);
        Assert.True(lingering.Escapable);
        Assert.True(lingering.Passes);
    }

    [Fact]
    public void A_step_after_a_knockdown_must_be_avoidable_by_a_player_getting_up()
    {
        // The slam's latest hit is tick 33; the player can act again 40 + 20 ticks later, on tick 93.
        var big = Attack("big", 30, 4, Zone(ZoneShape.Circle(6f)));
        Assert.True(Check(big).Passes);
        var t = Tuning([Knockdown("slam"), big], Phase(1f, ("slam", 0), ("big", 45))).Sanitized(out var problems);
        Assert.Empty(t.Phases);
        // big starts on tick 54, so the player acts 39 ticks after its zone appears: too late to dodge a 30-tick windup.
        Assert.Contains(problems, p => p.StartsWith("phase 0 step 1: after knockdown slam (phase 0 step 0) the player can act only 39 ticks after its zones appear; attack big can't be avoided")
            && p.EndsWith("phase 0 dropped"));

        // Starting once the player is up, or with a windup long enough, it passes.
        Assert.Single(Tuning([Knockdown("slam"), big], Phase(1f, ("slam", 40), ("big", 45))).Sanitized(out _).Phases);
        var slow = big with { WindupTicks = 70 };
        Assert.Single(Tuning([Knockdown("slam"), slow], Phase(1f, ("slam", 0), ("big", 5))).Sanitized(out _).Phases);
    }

    [Fact]
    public void A_multi_zone_attack_needs_a_reachable_gap_even_when_one_dodge_covers_it()
    {
        var inner = Zone(ZoneShape.Circle(1f));
        var noGap = Check(Attack("flood", 30, 4, inner, Zone(ZoneShape.Ring(1f, 6f), delay: 2)));
        Assert.True(noGap.IFrameable);
        Assert.False(noGap.Passes);
        Assert.True(Check(Attack("rings", 30, 4, inner, Zone(ZoneShape.Ring(2.5f, 6f), delay: 2))).Passes);
    }

    [Fact]
    public void Target_spots_start_where_the_bodies_touch_and_are_at_most_a_metre_apart()
    {
        // Behind the boss and on the target: they overlap only if the target stood inside the boss (closer than 0.7 m).
        var behind = Zone(ZoneShape.Circle(0.1f) with { Offset = new Vector2(0f, -0.3f) });
        var onTarget = Zone(ZoneShape.Circle(0.1f), anchor: ZoneAnchor.Target);
        Assert.Null(Check(Attack("close", 30, 4, behind, onTarget)).OverlapDelay);

        // 28.4 m ahead, at range 50: only a target spot within 0.9 m of it overlaps, which 8 even samples would miss.
        var far = Zone(ZoneShape.Circle(0.1f) with { Offset = new Vector2(0f, 28.4f) });
        Assert.Equal(0, Check(Attack("far", 30, 4, far, onTarget) with { Range = 50f }).OverlapDelay);

        // A zone on the target never has the boss in its middle: its centre is a standing point (4.65 m out), unlike a circle on the boss (3.95 m).
        var onBoss = Attack("pool", 30, 20, Zone(ZoneShape.Circle(4.3f)));
        Assert.True(Check(onBoss).Passes);
        Assert.False(Check(onBoss with { Zones = [Zone(ZoneShape.Circle(4.3f), anchor: ZoneAnchor.Target)] }).Passes);
    }

    [Fact]
    public void Reach_is_the_farther_of_a_run_from_standing_and_one_dodge()
    {
        Assert.Equal(0f, Rules.Reach(0));
        // A run: 0.75 m/s more each tick up to 6 m/s (0.45 m in the first 8 ticks), then 0.1 m a tick.
        // Under the 3-tick dodge startup no dodge is invulnerable in time: run only.
        Assert.Equal((0.75f + 1.5f) / 60f, Rules.Reach(2), 1e-4f);
        // Run, then a dodge pressed 3 ticks before the hit: invulnerable from it on while its 4 m are covered.
        Assert.Equal(0.75f * 28 / 60f + 4f, Rules.Reach(10), 1e-4f);
        Assert.Equal(0.45f + 89 * 0.1f + 4f, Rules.Reach(100), 1e-3f);
        Assert.Equal(0.45f + 92 * 0.1f, (Rules with { Dodge = new DodgeTuning { Distance = 0f } }).Reach(100), 1e-3f);
    }
}
