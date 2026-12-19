using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>
/// The shipped skill data read from the repo's text resources the way the game's resource classes map them
/// (<c>SkillFile</c>, <c>SkillHitData</c>, <c>SkillRankData</c>, <c>SkillMilestoneData</c>, <c>SkillModifierData</c>,
/// <c>AttackFrameData</c>, <c>SkillInputData</c>, <c>MpData</c>, <c>SkillLimitsData</c>, <c>SkillFeelData</c>), with their
/// export defaults for fields a file leaves out. Skill files are every <c>.tres</c> in <c>config/skills/</c> whose main
/// resource is a <c>SkillFile</c>.
/// </summary>
internal static partial class ShippedSkills
{
    public const string SkillScript = "res://scripts/Skills/SkillFile.cs";

    public static string ConfigDir => Path.Combine(RepoRoot(), "config");

    public static string SkillsDir => Path.Combine(ConfigDir, "skills");

    /// <summary>The skills of <paramref name="dir"/> (default <c>config/skills/</c>), sanitized with the shipped limits, in file name order.</summary>
    public static List<SkillData> Load(out List<string> problems, string? dir = null)
    {
        problems = [];
        var limits = Limits();
        var skills = new List<SkillData>();
        foreach (var raw in LoadRaw(problems, dir))
        {
            skills.Add(raw.Sanitized(out var p, limits));
            problems.AddRange(p.Select(line => $"{raw.Id}: {line}"));
        }
        return skills;
    }

    /// <summary>
    /// The skill sets one player can own, as the feel checks split them (the branch choice is final): base + branch A and
    /// base + branch B, for each branch with a non-ultimate skill (an ultimate alone doesn't make a set, as in the freeze search);
    /// all of <paramref name="skills"/> when no branch has any.
    /// </summary>
    public static List<List<SkillData>> BranchSets(IReadOnlyList<SkillData> skills)
    {
        var sets = new[] { SkillSection.BranchA, SkillSection.BranchB }
            .Where(b => HasBranchSkills(skills, b))
            .Select(b => skills.Where(s => s.Section == SkillSection.Base || s.Section == b).ToList())
            .ToList();
        return sets.Count > 0 ? sets : [skills.ToList()];
    }

    /// <summary>Whether <paramref name="branch"/> has a skill other than its ultimate: the rule for searching or checking it as its own set.</summary>
    public static bool HasBranchSkills(IEnumerable<SkillData> skills, SkillSection branch) =>
        skills.Any(s => s.Section == branch && s.Role != SkillRole.Ultimate);

    /// <summary>One skill file (a Mythic rune's variant lives outside <c>config/skills/</c>) as data, not sanitized.</summary>
    public static SkillData LoadFile(string path, List<string> problems)
    {
        var file = Tres.Read(path);
        if (file.MainScript != SkillScript) throw new InvalidOperationException($"{path} is not a skill file");
        return ToSkill(file, file.Main, problems);
    }

    /// <summary>The repo path of a <c>res://</c> path.</summary>
    public static string FromRes(string resPath) => Path.Combine(RepoRoot(), resPath["res://".Length..].Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The skill files of <paramref name="dir"/> as data, not sanitized.</summary>
    public static List<SkillData> LoadRaw(List<string> problems, string? dir = null)
    {
        var skills = new List<SkillData>();
        foreach (var path in Directory.GetFiles(dir ?? SkillsDir, "*.tres").Order(StringComparer.Ordinal))
        {
            var file = Tres.Read(path);
            if (file.MainScript != SkillScript) continue;
            skills.Add(ToSkill(file, file.Main, problems));
        }
        return skills;
    }

    public const string TreeScript = "res://scripts/Skills/SkillTreeFile.cs";

    /// <summary>The tree file of <paramref name="classId"/> in <c>config/skills/</c> (mirrors <c>SkillTreeFile.ToData</c>), not sanitized.</summary>
    public static SkillTreeData Tree(string classId = "warrior")
    {
        foreach (var path in Directory.GetFiles(SkillsDir, "*.tres").Order(StringComparer.Ordinal))
        {
            var file = Tres.Read(path);
            if (file.MainScript != TreeScript || Tres.Str(file.Main, "ClassId", new SkillTreeData().ClassId) != classId) continue;
            var f = file.Main;
            var d = new SkillTreeData();
            return new SkillTreeData
            {
                ClassId = classId,
                AdvancedLevel = Tres.Int(f, "AdvancedLevel", d.AdvancedLevel),
                PointsPerRank = Tres.Int(f, "PointsPerRank", d.PointsPerRank),
                Entries = file.Refs(f, "Entries").Select(e =>
                {
                    var pre = Tres.Str(e, "PrerequisiteSkillId", "");
                    return new SkillTreeEntry
                    {
                        SkillId = Tres.Str(e, "SkillId", ""),
                        RequiredLevel = Tres.Int(e, "RequiredLevel", 1),
                        Prerequisite = pre.Length == 0 ? null : new SkillPrerequisite(pre, Tres.Int(e, "PrerequisiteRank", 1)),
                    };
                }).ToArray(),
                // Mirrors SkillBranchData.ToInfo.
                Branches = file.Refs(f, "Branches").Select(b => new SkillBranchInfo
                {
                    Section = (SkillSection)Tres.Int(b, "Section", (int)SkillSection.BranchA),
                    Name = Tres.Str(b, "Name", ""),
                    Description = Tres.Str(b, "Description", ""),
                    ShieldOnBack = Tres.Bool(b, "ShieldOnBack", false),
                }).ToArray(),
            };
        }
        throw new InvalidOperationException($"no tree file for '{classId}' in config/skills/");
    }

    public static SkillLimits Limits()
    {
        var f = Tres.Read(Path.Combine(ConfigDir, "skill_limits.tres")).Main;
        var d = new SkillLimits();
        return new SkillLimits
        {
            MaxHitboxSize = Tres.Float(f, "MaxHitboxSize", d.MaxHitboxSize),
            MaxHitboxReach = Tres.Float(f, "MaxHitboxReach", d.MaxHitboxReach),
            MaxMilestones = Tres.Int(f, "MaxMilestones", d.MaxMilestones),
            MaxHits = Tres.Int(f, "MaxHits", d.MaxHits),
        };
    }

    public static MpTuning Mp()
    {
        var f = Tres.Read(Path.Combine(ConfigDir, "player_mp.tres")).Main;
        var d = new MpTuning();
        return new MpTuning
        {
            MaxMp = Tres.Int(f, "MaxMp", d.MaxMp),
            RegenPerSecond = Tres.Float(f, "RegenPerSecond", (float)d.RegenPerSecond),
            RefillOnRevive = Tres.Bool(f, "RefillOnRevive", d.RefillOnRevive),
            RefillOnBossRoom = Tres.Bool(f, "RefillOnBossRoom", d.RefillOnBossRoom),
            RefillOnRunStart = Tres.Bool(f, "RefillOnRunStart", d.RefillOnRunStart),
        };
    }

    public static LevelTuning Levels()
    {
        var f = Tres.Read(Path.Combine(ConfigDir, "levels.tres")).Main;
        var d = new LevelTuning();
        IReadOnlyList<int> Or(int[] read, IReadOnlyList<int> fallback) => read.Length > 0 ? read : fallback;
        return new LevelTuning
        {
            ExpPerLevel = Or(Tres.Ints(f, "ExpPerLevel"), d.ExpPerLevel),
            MaxHpPerLevel = Or(Tres.Ints(f, "MaxHpPerLevel"), d.MaxHpPerLevel),
            MaxMpPerLevel = Or(Tres.Ints(f, "MaxMpPerLevel"), d.MaxMpPerLevel),
            SkillPointsPerLevel = Tres.Int(f, "SkillPointsPerLevel", d.SkillPointsPerLevel),
        }.Sanitized(out _);
    }

    public static SkillInputTuning Input()
    {
        var f = Tres.Read(Path.Combine(ConfigDir, "skill_input.tres")).Main;
        var d = new SkillInputTuning();
        return new SkillInputTuning { BufferTicks = Tres.Int(f, "BufferTicks", d.BufferTicks), LongPressTicks = Tres.Int(f, "LongPressTicks", d.LongPressTicks) };
    }

    public static WrathTuning Wrath()
    {
        var f = Tres.Read(Path.Combine(ConfigDir, "wrath.tres")).Main;
        var d = new WrathTuning();
        return new WrathTuning
        {
            Max = Tres.Int(f, "Max", d.Max),
            DealtPerHp = Tres.Int(f, "DealtPerHp", d.DealtPerHp),
            TakenPerHp = Tres.Int(f, "TakenPerHp", d.TakenPerHp),
            PerfectGuardRollMin = Tres.Int(f, "PerfectGuardRollMin", d.PerfectGuardRollMin),
            PerfectGuardRollMax = Tres.Int(f, "PerfectGuardRollMax", d.PerfectGuardRollMax),
            RoomsPerFill = Tres.Float(f, "RoomsPerFill", (float)d.RoomsPerFill),
            FeelPerfectGuardsPerKiloHp = Tres.Float(f, "FeelPerfectGuardsPerKiloHp", (float)d.FeelPerfectGuardsPerKiloHp),
            FeelHpLostPerKiloHp = Tres.Float(f, "FeelHpLostPerKiloHp", (float)d.FeelHpLostPerKiloHp),
            DamageOnlyMinRoomsPerFill = Tres.Float(f, "DamageOnlyMinRoomsPerFill", (float)d.DamageOnlyMinRoomsPerFill),
            FeelMaxDamageShare = Tres.Float(f, "FeelMaxDamageShare", (float)d.FeelMaxDamageShare),
        };
    }

    public static SkillFeelTuning Feel()
    {
        var f = Tres.Read(Path.Combine(ConfigDir, "skill_feel.tres")).Main;
        var d = new SkillFeelTuning();
        return new SkillFeelTuning
        {
            RotationEmptySeconds = Tres.Float(f, "RotationEmptySeconds", (float)d.RotationEmptySeconds),
            RotationTolerance = Tres.Float(f, "RotationTolerance", (float)d.RotationTolerance),
            MaxSustainedSecondsAtCap = Tres.Float(f, "MaxSustainedSecondsAtCap", (float)d.MaxSustainedSecondsAtCap),
            RotationSlots = Tres.Int(f, "RotationSlots", d.RotationSlots),
            MinDamageShare = Tres.Float(f, "MinDamageShare", (float)d.MinDamageShare),
            MaxDamageShare = Tres.Float(f, "MaxDamageShare", (float)d.MaxDamageShare),
            MaxRunDamageShare = Tres.Float(f, "MaxRunDamageShare", (float)d.MaxRunDamageShare),
            MaxProtectedTicks = Tres.Int(f, "MaxProtectedTicks", d.MaxProtectedTicks),
            MaxCountedRecoveryTicks = Tres.Int(f, "MaxCountedRecoveryTicks", d.MaxCountedRecoveryTicks),
            MaxSearchStates = Tres.Int(f, "MaxSearchStates", d.MaxSearchStates),
            MaxUltimateProtectedTicks = Tres.Int(f, "MaxUltimateProtectedTicks", d.MaxUltimateProtectedTicks),
            MaxUltimateStartupTicks = Tres.Int(f, "MaxUltimateStartupTicks", d.MaxUltimateStartupTicks),
            MaxUltimateRecoveryTicks = Tres.Int(f, "MaxUltimateRecoveryTicks", d.MaxUltimateRecoveryTicks),
        };
    }

    /// <summary><c>config/warrior_attacks.tres</c> as the chain tuning (mirrors <c>AttackChainData.ToTuning</c>), sanitized.</summary>
    public static AttackChainTuning Attacks()
    {
        var file = Tres.Read(Path.Combine(ConfigDir, "warrior_attacks.tres"));
        var f = file.Main;
        var d = new AttackChainTuning();
        AttackData[] Chain(string key) => file.Refs(f, key).Select(ToFrames).ToArray();
        return new AttackChainTuning
        {
            BufferTicks = Tres.Int(f, "BufferTicks", d.BufferTicks),
            Left = Chain("Left"),
            Right = Chain("Right"),
            DownAttack = Chain("DownAttack").Single(),
            Air = Chain("Air"),
            AirAttackGravityFactor = Tres.Float(f, "AirAttackGravityFactor", d.AirAttackGravityFactor),
            AirAttackMaxFallSpeed = Tres.Float(f, "AirAttackMaxFallSpeed", d.AirAttackMaxFallSpeed),
            Slam = Chain("Slam").Single(),
            SlamMinHeight = Tres.Float(f, "SlamMinHeight", d.SlamMinHeight),
            SlamFallSpeed = Tres.Float(f, "SlamFallSpeed", d.SlamFallSpeed),
        }.Sanitized(out _);
    }

    /// <summary>
    /// A temporary copy of <c>config/skills/</c> where every launcher hit of the launch skill's file has
    /// <paramref name="hitStopTicks"/>; the caller deletes the folder.
    /// </summary>
    public static string CopyWithLauncherHitStop(int hitStopTicks)
    {
        var dir = Directory.CreateTempSubdirectory("ashgate-skill-copy-").FullName;
        foreach (var path in Directory.GetFiles(SkillsDir, "*.tres"))
        {
            var text = File.ReadAllText(path);
            if (Path.GetFileName(path) == "warrior_launcher.tres")
            {
                var replaced = HitStopLine().Replace(text, $"HitStopTicks = {hitStopTicks}");
                if (replaced == text) throw new InvalidOperationException("warrior_launcher.tres has no hit-stop line to change");
                // The frames' own hit-stop doesn't count for a skill (sanitizing zeroes it); only the hits' changed number matters.
                text = replaced;
            }
            File.WriteAllText(Path.Combine(dir, Path.GetFileName(path)), text);
        }
        return dir;
    }

    [GeneratedRegex(@"(?m)^HitStopTicks = \d+")]
    private static partial Regex HitStopLine();

    /// <summary><c>config/dodge.tres</c> as the dodge tuning.</summary>
    public static DodgeTuning Dodge() => Tres.Fill(new DodgeTuning(), Tres.Read(Path.Combine(ConfigDir, "dodge.tres")).Main);

    // Mirrors SkillFile.ToData.
    private static SkillData ToSkill(Tres file, Dictionary<string, string> f, List<string> problems)
    {
        var d = new SkillData();
        var id = Tres.Str(f, "Id", d.Id);
        InputSequence? sequence = null;
        var text = Tres.Str(f, "Sequence", "");
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                sequence = InputSequence.Parse(text);
            }
            catch (FormatException e)
            {
                problems.Add($"{id}: Sequence '{text}' can't be read ({e.Message}); no sequence");
            }
        }
        var frames = file.Refs(f, "Frames").Select(ToFrames).FirstOrDefault();
        var role = (SkillRole)Tres.Int(f, "Role", (int)d.Role);
        if (frames is null && role != SkillRole.Passive) problems.Add($"{id}: no Frames entry; using the default frames");
        return new SkillData
        {
            Id = id,
            ClassId = Tres.Str(f, "ClassId", d.ClassId),
            Section = (SkillSection)Tres.Int(f, "Section", (int)d.Section),
            Role = role,
            Sequence = sequence,
            LongPress = Tres.Bool(f, "LongPress", false),
            StartsOn = (SkillStart)Tres.Int(f, "StartsOn", (int)d.StartsOn),
            MpCost = Tres.Int(f, "MpCost", d.MpCost),
            CooldownTicks = Tres.Int(f, "CooldownTicks", d.CooldownTicks),
            Frames = frames ?? d.Frames,
            Hits = file.Refs(f, "Hits").Select(ToHit).ToArray(),
            CancelInto = Tres.Strings(f, "CancelInto"),
            CancelledByAttacks = (SkillAttackCancels)Tres.Int(f, "CancelledByAttacks", (int)d.CancelledByAttacks),
            MinDamageShare = Tres.Float(f, "MinDamageShare", (float)d.MinDamageShare),
            HoversInAir = Tres.Bool(f, "HoversInAir", d.HoversInAir),
            GuardWindow = Window(f, "GuardWindow"),
            PerfectGuardTicks = Tres.Int(f, "PerfectGuardTicks", d.PerfectGuardTicks),
            SuperArmorWindow = Window(f, "SuperArmorWindow"),
            SuperArmorResistance = Tres.Int(f, "SuperArmorResistance", d.SuperArmorResistance),
            KeepsSuperArmorWhenHalted = Tres.Bool(f, "KeepsSuperArmorWhenHalted", d.KeepsSuperArmorWhenHalted),
            InvulnerableWindow = Window(f, "InvulnerableWindow"),
            Slottable = Tres.Bool(f, "Slottable", d.Slottable),
            // Mirrors SkillMoveData.ToMove.
            Moves = file.Refs(f, "Moves").Select(m => new SkillMove { Ticks = Window(m, "Ticks"), Distance = Tres.Float(m, "Distance", 0f) }).ToArray(),
            RunBlast = file.Refs(f, "RunBlast").Select(ToHit).FirstOrDefault(),
            RunBlastIntervalTicks = Tres.Int(f, "RunBlastIntervalTicks", d.RunBlastIntervalTicks),
            RunStallTicks = Tres.Int(f, "RunStallTicks", d.RunStallTicks),
            RunStallShare = Tres.Float(f, "RunStallShare", d.RunStallShare),
            // Mirrors SkillBuffData.ToBuff.
            Buff = file.Refs(f, "Buff").Select(b => new UltimateBuff
            {
                DamagePercent = Tres.Int(b, "DamagePercent", 0),
                DamageResistancePercent = Tres.Int(b, "DamageResistancePercent", 0),
                DurationTicks = Tres.Int(b, "DurationTicks", new UltimateBuff().DurationTicks),
            }).FirstOrDefault(),
            MaxRank = Tres.Int(f, "MaxRank", d.MaxRank),
            // Mirrors SkillRankData.ToRank: below 0 keeps the rank below's.
            Ranks = file.Refs(f, "Ranks").Select(r => new SkillRank
            {
                MpCost = Tres.Int(r, "MpCost", -1) is var mp and >= 0 ? mp : null,
                CooldownTicks = Tres.Int(r, "CooldownTicks", -1) is var cd and >= 0 ? cd : null,
                HitDamage = Tres.Ints(r, "HitDamage").Select(d => d >= 0 ? d : (int?)null).ToArray(),
                ExtraHits = file.Refs(r, "ExtraHits").Select(ToHit).ToArray(),
            }).ToArray(),
            Milestones = file.Refs(f, "Milestones").Select(m => new SkillMilestone
            {
                Rank = Tres.Int(m, "Rank", new SkillMilestone().Rank),
                Options = file.Refs(m, "Options").Select(o => ToModifier(file, o)).ToArray(),
            }).ToArray(),
            // Mirrors SkillPassiveData.ToEffects.
            Passive = file.Refs(f, "Passive").Select(p => new PassiveEffects
            {
                MaxHp = Tres.Int(p, "MaxHp", 0),
                MaxMp = Tres.Int(p, "MaxMp", 0),
                DamagePercent = Tres.Int(p, "DamagePercent", 0),
                DamageResistancePercent = Tres.Int(p, "DamageResistancePercent", 0),
                WrathRollMinAdd = Tres.Int(p, "WrathRollMinAdd", 0),
                WrathRollMaxAdd = Tres.Int(p, "WrathRollMaxAdd", 0),
                PerfectGuardTicks = Tres.Int(p, "PerfectGuardTicks", 0),
            }).ToArray(),
        };
    }

    private static TickWindow Window(Dictionary<string, string> f, string name) => new(Tres.Int(f, name + "Start", 0), Tres.Int(f, name + "End", -1));

    // Mirrors AttackFrameData.ToData (export defaults are AttackData's).
    public static AttackData ToFrames(Dictionary<string, string> f)
    {
        var d = new AttackData();
        return new AttackData
        {
            Id = Tres.Str(f, "Id", d.Id),
            StartupTicks = Tres.Int(f, "StartupTicks", d.StartupTicks),
            ActiveTicks = Tres.Int(f, "ActiveTicks", d.ActiveTicks),
            RecoveryTicks = Tres.Int(f, "RecoveryTicks", d.RecoveryTicks),
            ChainWindow = new TickWindow(Tres.Int(f, "ChainWindowStart", d.ChainWindow.Start), Tres.Int(f, "ChainWindowEnd", d.ChainWindow.End)),
            CancelWindow = new TickWindow(Tres.Int(f, "CancelWindowStart", d.CancelWindow.Start), Tres.Int(f, "CancelWindowEnd", d.CancelWindow.End)),
            CancelledBy = (AttackCancels)Tres.Int(f, "CancelledBy", (int)d.CancelledBy),
            Damage = Tres.Int(f, "Damage", d.Damage),
            HitboxOffset = Tres.Vector3(f, "HitboxOffset", d.HitboxOffset),
            HitboxSize = Tres.Vector3(f, "HitboxSize", d.HitboxSize),
            HitStopTicks = Tres.Int(f, "HitStopTicks", d.HitStopTicks),
            KnockbackDistance = Tres.Float(f, "KnockbackDistance", d.KnockbackDistance),
            KnockbackTicks = Tres.Int(f, "KnockbackTicks", d.KnockbackTicks),
            LungeDistance = Tres.Float(f, "LungeDistance", d.LungeDistance),
            MoveSpeedFactor = Tres.Float(f, "MoveSpeedFactor", d.MoveSpeedFactor),
            TurnSpeedFactor = Tres.Float(f, "TurnSpeedFactor", d.TurnSpeedFactor),
        };
    }

    // Mirrors SkillHitData.ToHit.
    private static SkillHit ToHit(Dictionary<string, string> f)
    {
        var d = new SkillHit();
        var poise = Tres.Int(f, "PoiseDamage", -1);
        var brk = Tres.Int(f, "BreakDamage", -1);
        return new SkillHit
        {
            Window = new TickWindow(Tres.Int(f, "WindowStart", d.Window.Start), Tres.Int(f, "WindowEnd", d.Window.End)),
            Damage = Tres.Int(f, "Damage", d.Damage),
            HitboxOffset = Tres.Vector3(f, "HitboxOffset", d.HitboxOffset),
            HitboxSize = Tres.Vector3(f, "HitboxSize", d.HitboxSize),
            Kind = (AttackKind)Tres.Int(f, "Kind", (int)d.Kind),
            HitStopTicks = Tres.Int(f, "HitStopTicks", d.HitStopTicks),
            KnockbackDistance = Tres.Float(f, "KnockbackDistance", d.KnockbackDistance),
            KnockbackTicks = Tres.Int(f, "KnockbackTicks", d.KnockbackTicks),
            Mode = (KnockbackMode)Tres.Int(f, "Mode", (int)d.Mode),
            PullStopDistance = Tres.Float(f, "PullStopDistance", d.PullStopDistance),
            GuardBreak = Tres.Bool(f, "GuardBreak", d.GuardBreak),
            PoiseDamage = poise >= 0 ? poise : null,
            BreakDamage = brk >= 0 ? brk : null,
            LaunchHeightFactor = Tres.Float(f, "LaunchHeightFactor", d.LaunchHeightFactor),
        };
    }

    // Mirrors SkillModifierData.ToModifier.
    public static SkillModifier ToModifier(Tres file, Dictionary<string, string> f)
    {
        var d = new SkillModifier();
        return new SkillModifier
        {
            Id = Tres.Str(f, "Id", d.Id),
            DamagePercent = Tres.Int(f, "DamagePercent", 0),
            ExtraHits = file.Refs(f, "ExtraHits").Select(ToHit).ToArray(),
            LaunchHeightFactorAdd = Tres.Float(f, "LaunchHeightFactorAdd", 0f),
            PullIn = Tres.Bool(f, "PullIn", false) ? new PullInChange(Tres.Float(f, "PullStopDistance", 0f), Tres.Float(f, "PullDistance", 0f)) : null,
            CooldownTicks = Tres.Int(f, "CooldownTicks", 0),
            MpCost = Tres.Int(f, "MpCost", 0),
            HitboxScale = Tres.Float(f, "HitboxScale", d.HitboxScale),
            LungeDistance = Tres.Float(f, "LungeDistance", 0f),
        };
    }

    public static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ashgate.sln"))) return dir.FullName;
        throw new InvalidOperationException("Ashgate.sln not found above the test assembly");
    }
}

/// <summary>A Godot text resource: its sections by sub-resource id ("resource" for the main one), each as key = value, and its scripts by ext id.</summary>
internal sealed partial class Tres
{
    private Tres(Dictionary<string, Dictionary<string, string>> sections, Dictionary<string, string> scripts)
    {
        Sections = sections;
        Scripts = scripts;
    }

    public Dictionary<string, Dictionary<string, string>> Sections { get; }

    public Dictionary<string, string> Scripts { get; }

    public Dictionary<string, string> Main => Sections["resource"];

    /// <summary>The script path of the main resource, or null.</summary>
    public string? MainScript =>
        Main.TryGetValue("script", out var s) && ExtRef().Match(s) is { Success: true } m && Scripts.TryGetValue(m.Groups[1].Value, out var path) ? path : null;

    public static Tres Read(string path)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>();
        var scripts = new Dictionary<string, string>();
        Dictionary<string, string>? current = null;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                current = null;
                if (line.StartsWith("[resource]")) sections["resource"] = current = [];
                else if (SubResourceId().Match(line) is { Success: true } m) sections[m.Groups[1].Value] = current = [];
                else if (ExtResource().Match(line) is { Success: true } e) scripts[e.Groups[2].Value] = e.Groups[1].Value;
                continue;
            }
            var eq = line.IndexOf(" = ", StringComparison.Ordinal);
            if (current is null || eq < 0) continue;
            current[line[..eq]] = line[(eq + 3)..];
        }
        return new Tres(sections, scripts);
    }

    /// <summary>The path of the external resource a field names (<c>ExtResource("id")</c>), or null.</summary>
    public string? ExtPath(Dictionary<string, string> f, string key) =>
        f.TryGetValue(key, out var v) && ExtRef().Match(v) is { Success: true } m && Scripts.TryGetValue(m.Groups[1].Value, out var path) ? path : null;

    /// <summary>The sub-resources a field lists (one or an array), in order.</summary>
    public IEnumerable<Dictionary<string, string>> Refs(Dictionary<string, string> f, string key) =>
        f.TryGetValue(key, out var list) ? SubRef().Matches(list).Select(m => Sections[m.Groups[1].Value]) : [];

    public static string Str(Dictionary<string, string> f, string key, string fallback) => f.TryGetValue(key, out var v) ? v.Trim('"') : fallback;

    public static int Int(Dictionary<string, string> f, string key, int fallback) =>
        f.TryGetValue(key, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;

    public static float Float(Dictionary<string, string> f, string key, float fallback) =>
        f.TryGetValue(key, out var v) ? float.Parse(v, CultureInfo.InvariantCulture) : fallback;

    public static bool Bool(Dictionary<string, string> f, string key, bool fallback) => f.TryGetValue(key, out var v) ? v == "true" : fallback;

    public static string[] Strings(Dictionary<string, string> f, string key) =>
        f.TryGetValue(key, out var v) ? Quoted().Matches(v).Select(m => m.Groups[1].Value).ToArray() : [];

    /// <summary>A <c>PackedInt32Array(1, 2)</c> (or <c>[1, 2]</c>) field's numbers; none when missing.</summary>
    public static int[] Ints(Dictionary<string, string> f, string key)
    {
        if (!f.TryGetValue(key, out var v)) return [];
        var open = v.IndexOfAny(['(', '[']);
        var close = v.LastIndexOfAny([')', ']']);
        if (open < 0 || close <= open) return [];
        return v[(open + 1)..close].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
    }

    public static Vector3 Vector3(Dictionary<string, string> f, string key, Vector3 fallback)
    {
        if (!f.TryGetValue(key, out var v)) return fallback;
        var m = Vector3Value().Match(v);
        float P(int i) => float.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
        return new Vector3(P(1), P(2), P(3));
    }

    /// <summary>Sets each number in <paramref name="fields"/> on the record property of the same name.</summary>
    public static T Fill<T>(T record, Dictionary<string, string> fields) where T : class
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

    [GeneratedRegex("^\\[sub_resource [^\\]]*id=\"([^\"]+)\"")]
    private static partial Regex SubResourceId();

    [GeneratedRegex("^\\[ext_resource [^\\]]*path=\"([^\"]+)\"[^\\]]*id=\"([^\"]+)\"")]
    private static partial Regex ExtResource();

    [GeneratedRegex("SubResource\\(\"([^\"]+)\"\\)")]
    private static partial Regex SubRef();

    [GeneratedRegex("ExtResource\\(\"([^\"]+)\"\\)")]
    private static partial Regex ExtRef();

    [GeneratedRegex("\"([^\"]*)\"")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"Vector3\(\s*([^,]+),\s*([^,]+),\s*([^)]+)\)")]
    private static partial Regex Vector3Value();
}
