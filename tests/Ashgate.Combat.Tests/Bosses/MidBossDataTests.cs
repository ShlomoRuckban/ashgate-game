using Ashgate.Combat.Bosses;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Bosses;

/// <summary>
/// The shipped mid-boss (<c>config/enemies/midboss.tres</c>) against the avoidability check with the shipped player data
/// (<see cref="ShippedBossData.Rules"/>). The scenario <c>midboss_data_checked</c> checks the same with the game's own loading.
/// </summary>
public class MidBossDataTests
{
    [Fact]
    public void The_shipped_mid_boss_keeps_both_phases_and_reports_nothing()
    {
        var (tuning, radius) = LoadMidBoss();
        var sanitized = tuning.Sanitized(ShippedRules(radius), out var problems);
        Assert.Empty(problems);
        Assert.Equal(2, sanitized.Phases.Count);
        for (var i = 0; i < tuning.Phases.Count; i++)
            Assert.Equal(tuning.Phases[i].Pattern.Select(s => (s.AttackId, s.WaitTicks)), sanitized.Phases[i].Pattern.Select(s => (s.AttackId, s.WaitTicks)));
        Assert.Equal(tuning.Brain.Attacks.Count, sanitized.Brain.Attacks.Count);
    }

    [Fact]
    public void Every_mid_boss_attack_can_be_dodged_through_so_the_arena_walls_dont_matter()
    {
        // The check doesn't know the room's walls; an attack a dodge covers in place needs no room to escape into.
        var (tuning, radius) = LoadMidBoss();
        var rules = ShippedRules(radius).Sanitized(out _);
        foreach (var attack in tuning.Sanitized(rules, out _).Brain.Attacks)
        {
            var result = BossAvoidability.Check(attack, rules);
            Assert.True(result.IFrameable, $"{attack.Id}: {BossAvoidability.Describe(attack, result, rules)}");
            Assert.True(attack.WindupTicks >= TelegraphZone.MinLeadTicks(attack.Colour), attack.Id);
        }
    }

    [Fact]
    public void The_mid_boss_has_two_phases_three_zone_shapes_and_both_colours()
    {
        var (tuning, radius) = LoadMidBoss();
        var attacks = tuning.Sanitized(ShippedRules(radius), out _).Brain.Attacks;
        Assert.Equal(2, tuning.Phases.Count);
        Assert.True(attacks.SelectMany(a => a.Zones).Select(z => z.Shape.Kind).Distinct().Count() >= 3);
        Assert.Contains(attacks, a => a.Colour == WarningColour.Red);
        Assert.Contains(attacks, a => a.Colour == WarningColour.Orange);
        // Every attack is played in some phase.
        Assert.All(attacks, a => Assert.Contains(tuning.Phases, p => p.Pattern.Any(s => s.AttackId == a.Id)));
    }

    [Fact]
    public void The_rules_come_from_the_shipped_player_data()
    {
        var (_, radius) = LoadMidBoss();
        var rules = ShippedRules(radius);
        Assert.Equal(8, rules.DealtHitStopTicks);
        // R2 started as a zone appears: its first dodge-cancel tick 26 plus its own 8 ticks of hit-stop.
        Assert.Equal(34, rules.CommitLockTicks);
        Assert.Equal(34, rules.EffectiveReactionTicks);
        Assert.Equal(3, rules.Dodge.StartupTicks);
        Assert.Equal(12, rules.Dodge.InvulnerableTicks);
        Assert.Equal(radius, rules.CasterBodyRadius);
        Assert.Equal(0.75f, radius);
    }

    [Fact]
    public void A_skill_files_hit_stop_counts_in_the_dealt_hit_stop()
    {
        var (_, radius) = LoadMidBoss();
        var copy = Skills.ShippedSkills.CopyWithLauncherHitStop(12);
        try
        {
            var rules = ShippedBossData.Rules(radius, copy);
            Assert.Equal(12, rules.DealtHitStopTicks);
            // The launcher started as a zone appears: its first dodge-cancel tick 14 plus its hit's 12 ticks, under R2's 34.
            Assert.Equal(34, rules.CommitLockTicks);
        }
        finally
        {
            Directory.Delete(copy, recursive: true);
        }
    }

    private static BossAvoidabilityRules ShippedRules(float bossRadius) => ShippedBossData.Rules(bossRadius);

    private static (BossTuning Tuning, float Radius) LoadMidBoss() => ShippedBossData.LoadBoss("midboss.tres");
}

public class CheckedBossTuningTests
{
    private static BossTuning Tuning() => new()
    {
        Brain = new EnemyBrainTuning
        {
            Attacks = [new EnemyAttack { Id = "a", Zones = [new EnemyAttackZone(ZoneShape.Circle(1.5f))], WindupTicks = 30, CooldownTicks = 0 }],
        },
        BreakGauge = 0,
        Phases = [new BossPhase { Pattern = [new BossPatternStep("a")] }],
    };

    [Fact]
    public void Bosses_built_from_one_checked_tuning_share_its_result()
    {
        var rules = new BossAvoidabilityRules { CasterBodyRadius = 0.5f };
        var checkedTuning = new CheckedBossTuning(Tuning(), rules);
        var first = new Boss(1, checkedTuning, new AttackSlots());
        var second = new Boss(2, checkedTuning, new AttackSlots());
        Assert.Same(checkedTuning.Tuning, first.Tuning);
        Assert.Same(checkedTuning.Tuning, second.Tuning);
        Assert.Same(checkedTuning.Problems, second.Problems);
    }

    [Fact]
    public void A_checked_tuning_is_what_the_boss_would_have_sanitized()
    {
        var rules = new BossAvoidabilityRules { CasterBodyRadius = 0.5f };
        var direct = new Boss(1, Tuning(), new AttackSlots(), rules);
        var checkedTuning = new CheckedBossTuning(Tuning(), rules);
        Assert.Equal(direct.Problems, checkedTuning.Problems);
        Assert.Contains(checkedTuning.Problems, p => p.Contains(nameof(BossTuning.BreakGauge)));
        Assert.Equal(direct.Tuning.BreakGauge, checkedTuning.Tuning.BreakGauge);
        Assert.Equal(direct.Tuning.Phases.Count, checkedTuning.Tuning.Phases.Count);
    }
}
