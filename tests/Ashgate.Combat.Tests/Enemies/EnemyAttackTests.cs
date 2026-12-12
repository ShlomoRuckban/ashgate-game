using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Enemies;

public class EnemyAttackTests
{
    private static EnemyAttack Valid(bool guardBreak = false) => new()
    {
        Id = "swing",
        Zones = [new EnemyAttackZone(ZoneShape.Rectangle(1.6f, 1.4f))],
        WindupTicks = 40,
        ActiveTicks = 4,
        RecoveryTicks = 20,
        Damage = 12,
        PoiseDamage = 30,
        Reaction = new HitReaction(8, 0.6f, 8, KnocksDown: true),
        GuardBreak = guardBreak,
        Range = 1.5f,
        CooldownTicks = 60,
    };

    [Fact]
    public void Valid_data_is_kept_unchanged()
    {
        var attack = Valid();
        var clean = attack.Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.NotNull(clean);
        Assert.Equal(attack.Zones, clean.Zones);
        Assert.Equal(attack with { Zones = clean.Zones }, clean);
    }

    [Fact]
    public void Guard_break_picks_the_zone_colour_and_the_hit_spec_agrees_with_the_zone()
    {
        foreach (var guardBreak in new[] { false, true })
        {
            var attack = Valid(guardBreak);
            Assert.Equal(guardBreak ? WarningColour.Orange : WarningColour.Red, attack.Colour);
            var zone = attack.ZoneData(attack.Zones[0]);
            Assert.Equal(attack.WindupTicks, zone.LeadTicks);
            Assert.Equal(attack.ActiveTicks, zone.ActiveTicks);
            var spec = attack.HitSpec();
            Assert.Equal(spec, zone.HitSpec(spec, out var problems));
            Assert.Empty(problems);
            Assert.Equal(guardBreak, spec.GuardBreak);
            Assert.False(spec.FreezesAttacker);
            Assert.Equal(30, spec.PoiseDamageDealt);
            Assert.True(spec.Reaction.KnocksDown);
            Assert.Equal(12, spec.Damage);
        }
    }

    [Theory]
    [InlineData(false, 10, 24)]
    [InlineData(false, 23, 24)]
    [InlineData(true, 24, 36)]
    [InlineData(true, 35, 36)]
    [InlineData(false, 99999, TelegraphZone.MaxTicks)]
    public void A_windup_below_its_colours_minimum_lead_is_raised_and_a_huge_one_capped(bool guardBreak, int windup, int expected)
    {
        var clean = (Valid(guardBreak) with { WindupTicks = windup }).Sanitized(out var problems);
        Assert.Equal(expected, clean!.WindupTicks);
        Assert.Single(problems);
    }

    [Fact]
    public void Bad_numbers_are_fixed_with_one_problem_each()
    {
        var bad = Valid() with
        {
            ActiveTicks = 0,
            RecoveryTicks = -1,
            CooldownTicks = 99999,
            Damage = -5,
            PoiseDamage = -2,
            Reaction = new HitReaction(500, float.NaN, 5),
            Range = float.NaN,
        };
        var clean = bad.Sanitized(out var problems)!;
        Assert.Equal(7, problems.Count);
        Assert.Equal(1, clean.ActiveTicks);
        Assert.Equal(0, clean.RecoveryTicks);
        Assert.Equal(EnemyAttack.MaxTicks, clean.CooldownTicks);
        Assert.Equal(0, clean.Damage);
        Assert.Null(clean.PoiseDamage);
        Assert.Equal(new HitReaction(HitReaction.MaxHitStopTicks, 0f, 5), clean.Reaction);
        Assert.Equal(EnemyAttack.DefaultRange, clean.Range);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(51f)]
    [InlineData(float.PositiveInfinity)]
    public void A_range_must_be_above_zero_and_at_most_fifty_metres(float range)
    {
        var clean = (Valid() with { Range = range }).Sanitized(out var problems)!;
        Assert.Equal(EnemyAttack.DefaultRange, clean.Range);
        Assert.Single(problems);
    }

    [Fact]
    public void Missing_or_empty_zones_are_dropped_and_an_attack_with_none_left_is_unusable()
    {
        var mixed = Valid() with
        {
            Zones = [null!, new EnemyAttackZone(ZoneShape.Circle(0f)), new EnemyAttackZone(ZoneShape.Circle(2f), (ZoneAnchor)7), new EnemyAttackZone(ZoneShape.Circle(2f), ZoneAnchor.Target)],
        };
        var clean = mixed.Sanitized(out var problems)!;
        Assert.Single(clean.Zones);
        Assert.Equal(ZoneAnchor.Target, clean.Zones[0].Anchor);
        Assert.Contains(problems, p => p.Contains("zone 0 is missing"));
        Assert.Contains(problems, p => p.Contains("zone 1 has no area"));
        Assert.Contains(problems, p => p.Contains("zone 2 anchor 7"));

        Assert.Null((Valid() with { Zones = [] }).Sanitized(out var none));
        Assert.Contains(none, p => p.Contains("no zone"));
        Assert.Null((Valid() with { Zones = null! }).Sanitized(out _));
    }

    [Fact]
    public void A_zone_shape_is_sanitized_too()
    {
        var clean = (Valid() with { Zones = [new EnemyAttackZone(ZoneShape.Circle(2f) with { Height = 0.5f })] }).Sanitized(out var problems)!;
        Assert.Equal(ZoneShape.MinHeight, clean.Zones[0].Shape.Height);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void An_attack_without_an_id_is_unusable(string? id)
    {
        Assert.Null((Valid() with { Id = id! }).Sanitized(out var problems));
        Assert.Single(problems);
    }

    [Fact]
    public void Brain_tuning_defaults_are_the_working_assumptions()
    {
        var t = new EnemyBrainTuning();
        Assert.Equal(8, t.UninterruptibleTailTicks);
        Assert.Equal(30, t.RetargetTicks);
        t.Sanitized(out var problems);
        Assert.Empty(problems);
    }

    [Fact]
    public void Brain_tuning_fixes_bad_timers_drops_unusable_and_duplicate_attacks_and_reports_a_tail_covering_the_windup()
    {
        var tuning = new EnemyBrainTuning
        {
            RetargetTicks = 0,
            UninterruptibleTailTicks = -1,
            SlotTimeoutTicks = 99999,
            HoldDistance = float.NaN,
            Attacks = [Valid(), Valid() with { Damage = 99 }, Valid() with { Id = "" }, null!, Valid() with { Id = "short", WindupTicks = 24 }],
        };
        var clean = tuning.Sanitized(out var problems);
        var defaults = new EnemyBrainTuning();
        Assert.Equal(defaults.RetargetTicks, clean.RetargetTicks);
        Assert.Equal(defaults.UninterruptibleTailTicks, clean.UninterruptibleTailTicks);
        Assert.Equal(defaults.SlotTimeoutTicks, clean.SlotTimeoutTicks);
        Assert.Equal(defaults.HoldDistance, clean.HoldDistance);
        Assert.Equal(new[] { "swing", "short" }, clean.Attacks.Select(a => a.Id));
        Assert.Equal(12, clean.Attacks[0].Damage);
        Assert.Contains(problems, p => p.Contains("appears twice"));
        Assert.Equal(7, problems.Count);

        var covered = (new EnemyBrainTuning { UninterruptibleTailTicks = 40, Attacks = [Valid()] }).Sanitized(out var tailProblems);
        Assert.Single(covered.Attacks);
        Assert.Contains(tailProblems, p => p.Contains("whole 40-tick windup"));
    }

    [Fact]
    public void An_attack_cycle_below_the_floor_gets_a_longer_cooldown()
    {
        // 24 windup + max(4 + 0, 5) = 29 ticks, below the default floor of 45.
        var quick = Valid() with { WindupTicks = 24, RecoveryTicks = 0, CooldownTicks = 5 };
        var clean = new EnemyBrainTuning { Attacks = [quick] }.Sanitized(out var problems);
        Assert.Equal(45 - 24, clean.Attacks[0].CooldownTicks);
        Assert.Single(problems);
        Assert.Contains("cycle of 29", problems[0]);

        // Recovery counts toward the cycle: 24 + max(4 + 20, 0) = 48 passes.
        new EnemyBrainTuning { Attacks = [quick with { RecoveryTicks = 20, CooldownTicks = 0 }] }.Sanitized(out var fine);
        Assert.Empty(fine);

        var floorOff = new EnemyBrainTuning { MinAttackCycleTicks = 0, Attacks = [quick] }.Sanitized(out var none);
        Assert.Equal(5, floorOff.Attacks[0].CooldownTicks);
        Assert.Empty(none);
    }

    [Fact]
    public void Brain_tuning_fixes_bad_distances_slot_class_and_cycle_floor()
    {
        var clean = new EnemyBrainTuning
        {
            RetargetMargin = -1f,
            SlotSwitchDistance = float.PositiveInfinity,
            SlotClass = (SlotClass)9,
            MinAttackCycleTicks = -3,
        }.Sanitized(out var problems);
        var defaults = new EnemyBrainTuning();
        Assert.Equal(defaults.RetargetMargin, clean.RetargetMargin);
        Assert.Equal(defaults.SlotSwitchDistance, clean.SlotSwitchDistance);
        Assert.Equal(SlotClass.Melee, clean.SlotClass);
        Assert.Equal(defaults.MinAttackCycleTicks, clean.MinAttackCycleTicks);
        Assert.Equal(4, problems.Count);
    }

    [Fact]
    public void Brain_tuning_with_no_attacks_left_says_so()
    {
        new EnemyBrainTuning { Attacks = [Valid() with { Zones = [] }] }.Sanitized(out var problems);
        Assert.Contains(problems, p => p.Contains("never attacks"));
        new EnemyBrainTuning { Attacks = null! }.Sanitized(out var missing);
        Assert.Contains(missing, p => p.Contains("never attacks"));
    }

    [Fact]
    public void The_brain_sanitizes_its_tuning()
    {
        var brain = new EnemyBrain(1, new EnemyBrainTuning { RetargetTicks = -4, Attacks = [Valid() with { WindupTicks = 1 }] }, new AttackSlots());
        Assert.Equal(30, brain.Tuning.RetargetTicks);
        Assert.Equal(TelegraphZone.MinRedLeadTicks, brain.Tuning.Attacks[0].WindupTicks);
        Assert.Equal(2, brain.Problems.Count);
    }
}
