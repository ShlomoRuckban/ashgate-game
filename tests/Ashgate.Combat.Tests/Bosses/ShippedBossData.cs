using System.Globalization;
using System.Text.RegularExpressions;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Bosses;

/// <summary>
/// Shipped boss and player data read from the repo's text resources, the way the game's resource classes map them
/// (<c>BossKindData</c>, <c>EnemyAttackData</c>, <c>EnemyZoneData</c>, <c>AttackFrameData</c>), with their export defaults
/// for fields a file leaves out.
/// </summary>
internal static partial class ShippedBossData
{
    /// <summary>
    /// The avoidability rules from the shipped player data: <c>config/dodge.tres</c>, <c>player_reactions.tres</c>, the
    /// attacks in <c>warrior_attacks.tres</c> and the skills in <paramref name="skillsDir"/> (default <c>config/skills/</c>;
    /// dealt hit-stop and commit lock, each use with <paramref name="effects"/>: gear), the player's default run numbers and its 0.35 m hurtbox.
    /// </summary>
    public static BossAvoidabilityRules Rules(float bossRadius, string? skillsDir = null, IReadOnlyList<Ashgate.Combat.Skills.SkillEffect>? effects = null)
    {
        var skills = ShippedSkills.Load(out var problems, skillsDir);
        if (problems.Count > 0) throw new InvalidOperationException($"shipped skill data has problems: {string.Join("; ", problems)}");
        return Rules(bossRadius, skills, effects);
    }

    /// <summary>The avoidability rules with <paramref name="skills"/> in place of the shipped skills (runes' versions of them).</summary>
    public static BossAvoidabilityRules Rules(float bossRadius, IEnumerable<Ashgate.Combat.Skills.SkillData> skills, IReadOnlyList<Ashgate.Combat.Skills.SkillEffect>? effects)
    {
        var config = Path.Combine(RepoRoot(), "config");
        var dodge = Fill(new DodgeTuning(), ReadTres(Path.Combine(config, "dodge.tres"))["resource"]);
        var reactions = Fill(new ReactionTuning(), ReadTres(Path.Combine(config, "player_reactions.tres"))["resource"]);
        return BossAvoidabilityRules.FromPlayer(dodge, new MovementTuning(), reactions, WarriorAttacks(), 0.35f, bossRadius, skills: skills, effects: effects);
    }

    /// <summary>The frame data of <c>config/warrior_attacks.tres</c> the avoidability rules read.</summary>
    public static AttackChainTuning WarriorAttacks()
    {
        var sections = ReadTres(Path.Combine(RepoRoot(), "config", "warrior_attacks.tres"));
        var main = sections["resource"];
        List<AttackData> List(string key) => Refs(sections, main, key).Select(ToAttackData).ToList();
        AttackData One(string key) => List(key).Single();
        return new AttackChainTuning
        {
            Left = List("Left"), Right = List("Right"), DownAttack = One("DownAttack"),
            Air = List("Air"), Slam = One("Slam"),
        };
    }

    /// <summary>A shipped boss kind (<c>config/enemies/&lt;file&gt;</c>) as engine-free tuning, and its body radius.</summary>
    public static (BossTuning Tuning, float Radius) LoadBoss(string file)
    {
        var sections = ReadTres(Path.Combine(RepoRoot(), "config", "enemies", file));
        var main = sections["resource"];
        var attacks = Refs(sections, main, "Attacks").Select(a => ToAttack(a, Refs(sections, a, "Zones"))).ToList();
        var phases = Refs(sections, main, "Phases").Select(p => new BossPhase
        {
            HpThreshold = FloatOr(p, "HpThreshold", 1f),
            Pattern = Refs(sections, p, "Steps").Select(s => new BossPatternStep(Str(s, "AttackId"), IntOr(s, "WaitTicks", 0))).ToList(),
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

    private static IEnumerable<Dictionary<string, string>> Refs(Dictionary<string, Dictionary<string, string>> sections, Dictionary<string, string> f, string key) =>
        f.TryGetValue(key, out var list) ? SubResourceRef().Matches(list).Select(m => sections[m.Groups[1].Value]) : [];

    // Mirrors AttackFrameData for the fields the avoidability rules read.
    private static AttackData ToAttackData(Dictionary<string, string> f) => new()
    {
        Id = Str(f, "Id"),
        StartupTicks = IntOr(f, "StartupTicks", 0),
        ActiveTicks = IntOr(f, "ActiveTicks", 1),
        RecoveryTicks = IntOr(f, "RecoveryTicks", 0),
        CancelWindow = new TickWindow(IntOr(f, "CancelWindowStart", 0), IntOr(f, "CancelWindowEnd", -1)),
        CancelledBy = (AttackCancels)IntOr(f, "CancelledBy", 0),
        HitStopTicks = IntOr(f, "HitStopTicks", 0),
    };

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

    private static int IntOr(Dictionary<string, string> f, string key, int fallback) =>
        f.TryGetValue(key, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;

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
