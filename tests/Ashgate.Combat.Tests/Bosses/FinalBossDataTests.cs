using System.Numerics;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Bosses;

/// <summary>
/// The shipped final boss (<c>config/enemies/boss.tres</c>) against the avoidability check with the shipped player data
/// (<see cref="ShippedBossData.Rules"/>), and its multi-zone attacks against the boss room's walls, which the check itself
/// doesn't know. The scenario <c>boss_data_checked</c> checks the same with the game's own loading.
/// </summary>
public class FinalBossDataTests
{
    // The boss room's floor (scenes/dungeon/BossRoomShell.tscn): walls 0.4 m thick centred 14.2 m from the middle.
    private const float RoomHalf = 14f;

    [Fact]
    public void The_shipped_final_boss_keeps_its_three_phases_and_reports_nothing()
    {
        var (tuning, radius) = LoadBoss();
        var sanitized = tuning.Sanitized(ShippedBossData.Rules(radius), out var problems);
        Assert.Empty(problems);
        Assert.Equal(3, sanitized.Phases.Count);
        for (var i = 0; i < tuning.Phases.Count; i++)
            Assert.Equal(tuning.Phases[i].Pattern.Select(s => (s.AttackId, s.WaitTicks)), sanitized.Phases[i].Pattern.Select(s => (s.AttackId, s.WaitTicks)));
        Assert.Equal(tuning.Brain.Attacks.Count, sanitized.Brain.Attacks.Count);
    }

    [Fact]
    public void Its_attacks_are_bigger_than_the_mid_boss_and_include_a_ring_multi_zone_attacks_and_a_knockdown()
    {
        var (tuning, radius) = LoadBoss();
        var attacks = tuning.Sanitized(ShippedBossData.Rules(radius), out _).Brain.Attacks;
        var (mid, midRadius) = ShippedBossData.LoadBoss("midboss.tres");
        var midAttacks = mid.Sanitized(ShippedBossData.Rules(midRadius), out _).Brain.Attacks;

        // Each shape it shares with the mid-boss is bigger (its farthest reach from the caster).
        foreach (var kind in midAttacks.SelectMany(a => a.Zones).Select(z => z.Shape.Kind).Distinct())
            Assert.True(Reach(attacks, kind) > Reach(midAttacks, kind), $"{kind}: {Reach(attacks, kind)} vs the mid-boss's {Reach(midAttacks, kind)}");
        Assert.Contains(attacks, a => a.Zones.Any(z => z.Shape.Kind == ZoneShapeKind.Ring));
        Assert.True(attacks.Count(a => a.Zones.Count > 1) >= 2);
        Assert.Contains(attacks, a => a.Reaction.KnocksDown);
        Assert.Contains(attacks, a => a.Colour == WarningColour.Red);
        Assert.Contains(attacks, a => a.Colour == WarningColour.Orange);
        Assert.All(attacks, a => Assert.Contains(tuning.Phases, p => p.Pattern.Any(s => s.AttackId == a.Id)));
    }

    [Fact]
    public void Every_single_zone_attack_can_be_dodged_through_even_by_a_player_committed_to_a_swing()
    {
        // The rules count R2 started as the zone appears (34 ticks): a red attack needs a 37-tick windup.
        var (tuning, radius) = LoadBoss();
        var rules = ShippedBossData.Rules(radius).Sanitized(out _);
        Assert.Equal(34, rules.EffectiveReactionTicks);
        foreach (var attack in tuning.Sanitized(rules, out _).Brain.Attacks.Where(a => a.Zones.Count == 1))
        {
            var result = BossAvoidability.Check(attack, rules);
            Assert.True(result.IFrameable, $"{attack.Id}: {BossAvoidability.Describe(attack, result, rules)}");
            Assert.True(attack.WindupTicks >= TelegraphZone.MinLeadTicks(attack.Colour), attack.Id);
        }
    }

    [Fact]
    public void Every_multi_zone_attack_can_be_escaped_inside_the_boss_room_wherever_the_boss_stands()
    {
        var (tuning, radius) = LoadBoss();
        var rules = ShippedBossData.Rules(radius).Sanitized(out _);
        var multi = tuning.Sanitized(rules, out _).Brain.Attacks.Where(a => a.Zones.Count > 1).ToList();
        Assert.NotEmpty(multi);
        // The boss's centre stays its radius inside the walls; a player's body centre stays 0.35 m inside.
        var bossLimit = RoomHalf - radius;
        var playerLimit = RoomHalf - rules.BodyRadius;
        foreach (var attack in multi)
        {
            var reach = rules.Reach(attack.WindupTicks - rules.EffectiveReactionTicks);
            var symmetric = attack.Zones.All(z => z.Shape.Kind is ZoneShapeKind.Circle or ZoneShapeKind.Ring && z.Shape.Offset == Vector2.Zero);
            // The room is a square and the facings are 45° apart, so mirroring maps every pose onto one in this quadrant:
            // every 0.5 m for a round attack, every 2 m with 8 facings for the others (the boss against a wall included).
            var facings = symmetric ? 1 : 8;
            var step = symmetric ? 0.5f : 2f;
            var spots = Enumerable.Range(0, (int)(bossLimit / step) + 1).Select(i => i * step).Append(bossLimit).Distinct().ToList();
            var poses = (from x in spots from z in spots from f in Enumerable.Range(0, facings)
                         select (Boss: new Vector2(x, z), Yaw: f * MathF.Tau / facings)).ToList();
            var results = new (float Distance, string Where)[poses.Count];
            Parallel.For(0, poses.Count, i =>
            {
                var (boss, yaw) = poses[i];
                var placed = attack.Zones.Select(zone => PlacedZone.At(zone.Shape, new BodyPose(Vector2.Zero, yaw))).ToList();
                var escape = BossAvoidability.WorstEscape(placed, rules.BodyRadius, rules.BlockedRadius, rules.MinSafeWidth,
                    p => MathF.Abs(boss.X + p.X) <= playerLimit && MathF.Abs(boss.Y + p.Y) <= playerLimit);
                results[i] = (escape.Distance, $"boss at {boss}, yaw {yaw:0.00}, point {escape.Point}");
            });
            var worst = results.MaxBy(r => r.Distance);
            Assert.True(worst.Distance <= reach, $"{attack.Id}: {worst.Distance:0.00} m from {worst.Where}, reach {reach:0.00} m ({poses.Count} poses)");
        }
    }

    [Fact]
    public void The_rules_come_from_the_shipped_player_data_and_the_boss_body()
    {
        var (_, radius) = LoadBoss();
        var rules = ShippedBossData.Rules(radius);
        Assert.Equal(1f, radius);
        Assert.Equal(radius, rules.CasterBodyRadius);
        Assert.Equal(34, rules.CommitLockTicks);
    }

    private static float Reach(IEnumerable<EnemyAttack> attacks, ZoneShapeKind kind) => attacks.SelectMany(a => a.Zones)
        .Where(z => z.Shape.Kind == kind)
        .Max(z => z.Shape.Offset.Length() + (kind == ZoneShapeKind.Rectangle ? z.Shape.Length : z.Shape.Radius));

    private static (BossTuning Tuning, float Radius) LoadBoss() => ShippedBossData.LoadBoss("boss.tres");
}
