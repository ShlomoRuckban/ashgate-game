using System.Globalization;
using System.Text.RegularExpressions;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Bosses;

/// <summary>
/// The shipped mid-boss (<c>config/enemies/midboss.tres</c>) against the avoidability check with the shipped player data
/// (<c>config/dodge.tres</c>, <c>player_reactions.tres</c>, the longest hit-stop in <c>warrior_attacks.tres</c>, the
/// player's default run numbers and 0.35 m hurtbox). The text resources are read here the way the game's resource
/// classes map them (<c>BossKindData</c>, <c>EnemyAttackData</c>, <c>EnemyZoneData</c>), with their export defaults for
/// fields the file leaves out. The scenario <c>midboss_data_checked</c> checks the same with the game's own loading.
/// </summary>
public partial class MidBossDataTests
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
        Assert.Equal(3, rules.Dodge.StartupTicks);
        Assert.Equal(12, rules.Dodge.InvulnerableTicks);
        Assert.Equal(radius, rules.CasterBodyRadius);
        Assert.Equal(0.75f, radius);
    }

    // ---- shipped data ----

    private static BossAvoidabilityRules ShippedRules(float bossRadius)
    {
        var config = Path.Combine(RepoRoot(), "config");
        var dodge = Fill(new DodgeTuning(), ReadTres(Path.Combine(config, "dodge.tres"))["resource"]);
        var reactions = Fill(new ReactionTuning(), ReadTres(Path.Combine(config, "player_reactions.tres"))["resource"]);
        var hitStop = ReadTres(Path.Combine(config, "warrior_attacks.tres")).Values
            .Where(f => f.ContainsKey("HitStopTicks")).Max(f => Int(f, "HitStopTicks"));
        return BossAvoidabilityRules.FromPlayer(dodge, new MovementTuning(), reactions, new AttackChainTuning(), 0.35f, bossRadius)
            with { DealtHitStopTicks = hitStop };
    }

    private static (BossTuning Tuning, float Radius) LoadMidBoss()
    {
        var sections = ReadTres(Path.Combine(RepoRoot(), "config", "enemies", "midboss.tres"));
        var main = sections["resource"];
        IEnumerable<Dictionary<string, string>> Refs(Dictionary<string, string> f, string key) =>
            f.TryGetValue(key, out var list) ? SubResourceRef().Matches(list).Select(m => sections[m.Groups[1].Value]) : [];

        var attacks = Refs(main, "Attacks").Select(a => ToAttack(a, Refs(a, "Zones"))).ToList();
        var phases = Refs(main, "Phases").Select(p => new BossPhase
        {
            HpThreshold = FloatOr(p, "HpThreshold", 1f),
            Pattern = Refs(p, "Steps").Select(s => new BossPatternStep(Str(s, "AttackId"), IntOr(s, "WaitTicks", 0))).ToList(),
        }).ToList();
        var brainDefaults = new EnemyBrainTuning();
        var targetDefaults = new TargetTuning();
        var tuning = new BossTuning
        {
            Body = new EnemyTuning
            {
                MaxHp = IntOr(main, "MaxHp", new EnemyTuning().MaxHp),
                Target = targetDefaults with
                {
                    FlinchTicks = IntOr(main, "FlinchTicks", targetDefaults.FlinchTicks),
                    StaggerTicks = IntOr(main, "StaggerTicks", new BossTuning().StaggerTicks),
                    Launch = (LaunchRule)IntOr(main, "Launch", (int)LaunchRule.WhileGaugeBroken),
                },
            },
            Brain = new EnemyBrainTuning
            {
                RetargetTicks = IntOr(main, "RetargetTicks", brainDefaults.RetargetTicks),
                RetargetMargin = FloatOr(main, "RetargetMargin", brainDefaults.RetargetMargin),
                UninterruptibleTailTicks = IntOr(main, "UninterruptibleTailTicks", brainDefaults.UninterruptibleTailTicks),
                SlotClass = (SlotClass)IntOr(main, "SlotClass", (int)SlotClass.None),
                HoldDistance = FloatOr(main, "HoldDistance", brainDefaults.HoldDistance),
                SlotSwitchDistance = FloatOr(main, "SlotSwitchDistance", brainDefaults.SlotSwitchDistance),
                SlotTimeoutTicks = IntOr(main, "SlotTimeoutTicks", brainDefaults.SlotTimeoutTicks),
                MinAttackCycleTicks = IntOr(main, "MinAttackCycleTicks", 0),
                Attacks = attacks,
            },
            BreakGauge = IntOr(main, "BreakGauge", new BossTuning().BreakGauge),
            BrokenTicks = IntOr(main, "BrokenTicks", new BossTuning().BrokenTicks),
            StaggerTicks = IntOr(main, "StaggerTicks", new BossTuning().StaggerTicks),
            PerfectGuardBreak = IntOr(main, "PerfectGuardBreak", new BossTuning().PerfectGuardBreak),
            Phases = phases,
        };
        return (tuning, FloatOr(main, "BodyRadius", 0.35f));
    }

    // Mirrors EnemyAttackData.ToAttack and EnemyZoneData.ToZone, with their export defaults.
    private static EnemyAttack ToAttack(Dictionary<string, string> f, IEnumerable<Dictionary<string, string>> zones)
    {
        var d = new EnemyAttack();
        var poise = IntOr(f, "PoiseDamage", -1);
        return new EnemyAttack
        {
            Id = Str(f, "Id"),
            Zones = zones.Select(ToZone).ToList(),
            WindupTicks = IntOr(f, "WindupTicks", d.WindupTicks),
            ActiveTicks = IntOr(f, "ActiveTicks", d.ActiveTicks),
            RecoveryTicks = IntOr(f, "RecoveryTicks", d.RecoveryTicks),
            CooldownTicks = IntOr(f, "CooldownTicks", d.CooldownTicks),
            Damage = IntOr(f, "Damage", d.Damage),
            PoiseDamage = poise < 0 ? null : poise,
            GuardBreak = f.TryGetValue("GuardBreak", out var gb) && gb == "true",
            Range = FloatOr(f, "Range", d.Range),
            Reaction = new HitReaction(IntOr(f, "HitStopTicks", 0), FloatOr(f, "KnockbackDistance", 0f),
                IntOr(f, "KnockbackTicks", HitReaction.DefaultKnockbackTicks), f.TryGetValue("KnocksDown", out var kd) && kd == "true"),
        };
    }

    private static EnemyAttackZone ToZone(Dictionary<string, string> f) => new(new ZoneShape((ZoneShapeKind)IntOr(f, "Kind", (int)ZoneShapeKind.Rectangle))
    {
        Radius = FloatOr(f, "Radius", 1f),
        InnerRadius = FloatOr(f, "InnerRadius", 0f),
        Width = FloatOr(f, "Width", 1f),
        Length = FloatOr(f, "Length", 1f),
        AngleDegrees = FloatOr(f, "AngleDegrees", 90f),
        Yaw = FloatOr(f, "YawDegrees", 0f) * MathF.PI / 180f,
        Height = FloatOr(f, "Height", ZoneShape.DefaultHeight),
        Offset = Vector2Or(f, "Offset"),
    }, (ZoneAnchor)IntOr(f, "Anchor", (int)ZoneAnchor.Caster));

    private static System.Numerics.Vector2 Vector2Or(Dictionary<string, string> f, string key)
    {
        if (!f.TryGetValue(key, out var v)) return default;
        var parts = Regex.Match(v, @"Vector2\(([^,]+),\s*([^)]+)\)");
        return new System.Numerics.Vector2(float.Parse(parts.Groups[1].Value, CultureInfo.InvariantCulture), float.Parse(parts.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Sets each number in <paramref name="fields"/> on the record property of the same name.</summary>
    private static T Fill<T>(T record, Dictionary<string, string> fields) where T : class
    {
        foreach (var (key, value) in fields)
        {
            var property = typeof(T).GetProperty(key);
            if (property is null) continue;
            var parsed = property.PropertyType == typeof(int)
                ? (object)int.Parse(value, CultureInfo.InvariantCulture)
                : float.Parse(value, CultureInfo.InvariantCulture);
            property.SetValue(record, parsed);
        }
        return record;
    }

    private static string Str(Dictionary<string, string> f, string key) => f[key].Trim('"');

    private static int Int(Dictionary<string, string> f, string key) => int.Parse(f[key], CultureInfo.InvariantCulture);

    private static int IntOr(Dictionary<string, string> f, string key, int fallback) => f.ContainsKey(key) ? Int(f, key) : fallback;

    private static float FloatOr(Dictionary<string, string> f, string key, float fallback) =>
        f.TryGetValue(key, out var v) ? float.Parse(v, CultureInfo.InvariantCulture) : fallback;

    /// <summary>The sections of a text resource by sub-resource id ("resource" for the main one), each as key = value.</summary>
    private static Dictionary<string, Dictionary<string, string>> ReadTres(string path)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                current = null;
                if (line.StartsWith("[resource]")) sections["resource"] = current = [];
                else if (SubResourceId().Match(line) is { Success: true } m) sections[m.Groups[1].Value] = current = [];
                continue;
            }
            var eq = line.IndexOf(" = ", StringComparison.Ordinal);
            if (current is null || eq < 0) continue;
            current[line[..eq]] = line[(eq + 3)..];
        }
        return sections;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ashgate.sln"))) return dir.FullName;
        throw new InvalidOperationException("Ashgate.sln not found above the test assembly");
    }

    [GeneratedRegex("^\\[sub_resource [^\\]]*id=\"([^\"]+)\"")]
    private static partial Regex SubResourceId();

    [GeneratedRegex("SubResource\\(\"([^\"]+)\"\\)")]
    private static partial Regex SubResourceRef();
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
