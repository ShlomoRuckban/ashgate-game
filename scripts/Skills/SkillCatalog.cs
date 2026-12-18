using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// The skill data the game loads once per session: every <see cref="SkillFile"/> and <see cref="SkillTreeFile"/> in
/// <c>config/skills/</c> (sanitized with <c>config/skill_limits.tres</c>), the skill input timing
/// (<c>config/skill_input.tres</c>), the MP numbers (<c>config/player_mp.tres</c>), the levels (<c>config/levels.tres</c>) and the Wrath gauge
/// (<c>config/wrath.tres</c>). A missing or broken file falls
/// back to the defaults with a line in <see cref="Data.Problems"/>, also pushed as a warning.
/// </summary>
public static class SkillCatalog
{
    public const string SkillsDir = "res://config/skills";
    public const string InputPath = "res://config/skill_input.tres";
    public const string MpPath = "res://config/player_mp.tres";
    public const string LimitsPath = "res://config/skill_limits.tres";
    public const string LevelsPath = "res://config/levels.tres";
    public const string WrathPath = "res://config/wrath.tres";

    /// <summary>The Guard (Q)'s data, which the player loads too; a skill's perfect-guard window must be shorter than the Guard's.</summary>
    public const string GuardPath = "res://config/guard.tres";

    /// <param name="Skills">Every class's skills, sanitized, in file name order.</param>
    /// <param name="Trees">Each class's tree data by class id, not sanitized (the <see cref="SkillTree"/> does it).</param>
    /// <param name="Input">Sanitized; the player still checks the long press against its own L1 and dodge.</param>
    /// <param name="Names">Each skill's window name by skill id, from its file (<see cref="SkillFile.DisplayName"/>).</param>
    /// <param name="Descriptions">Each skill's window description by skill id, from its file (<see cref="SkillFile.Description"/>).</param>
    /// <param name="Levels">The level curve, skill points and level gains (<c>config/levels.tres</c>), sanitized.</param>
    /// <param name="Wrath">The Wrath gauge's numbers (<c>config/wrath.tres</c>), sanitized.</param>
    public sealed record Data(IReadOnlyList<SkillData> Skills, IReadOnlyDictionary<string, SkillTreeData> Trees, SkillInputTuning Input, MpTuning Mp,
        SkillLimits Limits, IReadOnlyList<string> Problems, IReadOnlyDictionary<string, string> Names, IReadOnlyDictionary<string, string> Descriptions,
        LevelTuning Levels, WrathTuning Wrath)
    {
        /// <summary>The window name of <paramref name="skillId"/>: its file's, else made from the id (<see cref="NameFromId"/>).</summary>
        public string NameOf(string skillId) => Names.TryGetValue(skillId, out var name) ? name : NameFromId(skillId);

        /// <summary>The window description of <paramref name="skillId"/>; empty when its file has none.</summary>
        public string DescriptionOf(string skillId) => Descriptions.GetValueOrDefault(skillId) ?? "";

        /// <summary>The skills of <paramref name="classId"/>.</summary>
        public IReadOnlyList<SkillData> SkillsOf(string classId) => Skills.Where(s => s.ClassId == classId).ToList();

        /// <summary>The tree data of <paramref name="classId"/>, or an empty tree (its basic set only) when it has no tree file.</summary>
        public SkillTreeData TreeOf(string classId) => Trees.GetValueOrDefault(classId) ?? new SkillTreeData { ClassId = classId };
    }

    private static Data? _current;

    // The loaded resources stay referenced for the session, so none is ever owned by a C# wrapper alone (see SceneCache).
    private static readonly List<Resource> Kept = [];

    /// <summary>The loaded data; loads it on first use.</summary>
    public static Data Current => _current ??= Load();

    private static Data Load()
    {
        var problems = new List<string>();
        var limits = Read<SkillLimitsData>(LimitsPath, problems)?.ToLimits() ?? new SkillLimits();
        var guard = (Read<GuardData>(GuardPath, problems)?.ToTuning() ?? new GuardTuning()).Sanitized(out _);
        limits = (limits with { GuardPerfectGuardTicks = guard.PerfectGuardTicks, GuardFreshPressTicks = guard.FreshPressTicks }).Sanitized(out var limitProblems);
        problems.AddRange(limitProblems.Select(p => $"limits: {p}"));
        var input = (Read<SkillInputData>(InputPath, problems)?.ToTuning() ?? new SkillInputTuning()).Sanitized(out var inputProblems);
        problems.AddRange(inputProblems.Select(p => $"skill input: {p}"));
        var mp = (Read<MpData>(MpPath, problems)?.ToTuning() ?? new MpTuning()).Sanitized(out var mpProblems);
        problems.AddRange(mpProblems.Select(p => $"mp: {p}"));
        var levels = (Read<LevelData>(LevelsPath, problems)?.ToTuning() ?? new LevelTuning()).Sanitized(out var levelProblems);
        problems.AddRange(levelProblems.Select(p => $"levels: {p}"));
        var wrath = (Read<WrathData>(WrathPath, problems)?.ToTuning() ?? new WrathTuning()).Sanitized(out var wrathProblems);
        problems.AddRange(wrathProblems.Select(p => $"wrath: {p}"));

        var skills = new List<SkillData>();
        var trees = new Dictionary<string, SkillTreeData>();
        var names = new Dictionary<string, string>();
        var descriptions = new Dictionary<string, string>();
        var files = ResourceLoader.ListDirectory(SkillsDir).Where(f => f.EndsWith(".tres")).Order().ToList();
        if (files.Count == 0) problems.Add($"no skill files in {SkillsDir}");
        foreach (var file in files)
        {
            var path = $"{SkillsDir}/{file}";
            var resource = ResourceLoader.Load(path);
            if (resource is not null) Kept.Add(resource);
            switch (resource)
            {
                case SkillFile skill:
                    var raw = skill.ToData(problems);
                    if (skills.Any(s => s.Id == raw.Id))
                    {
                        problems.Add($"{file}: skill id '{raw.Id}' is already taken; skipped");
                        break;
                    }
                    skills.Add(raw.Sanitized(out var p, limits));
                    if (!string.IsNullOrWhiteSpace(skill.DisplayName)) names[raw.Id] = skill.DisplayName.Trim();
                    if (!string.IsNullOrWhiteSpace(skill.Description)) descriptions[raw.Id] = skill.Description.Trim();
                    problems.AddRange(p.Select(line => $"{raw.Id}: {line}"));
                    break;
                case SkillTreeFile tree:
                    var data = tree.ToData(problems);
                    if (!trees.TryAdd(data.ClassId, data)) problems.Add($"{file}: a second tree for class '{data.ClassId}'; skipped");
                    break;
                default:
                    problems.Add($"{file} is not a skill or tree file; skipped");
                    break;
            }
        }
        foreach (var line in problems) GD.PushWarning($"[skills] {line}");
        return new Data(skills, trees, input, mp, limits, problems, names, descriptions, levels, wrath);
    }

    /// <summary>A skill name made from a skill id: its last segment, first letter upper case (<c>warrior.launcher</c> is "Launcher").</summary>
    public static string NameFromId(string skillId)
    {
        var last = (skillId ?? "").Split('.')[^1].Replace('_', ' ').Trim();
        return last.Length == 0 ? "?" : char.ToUpperInvariant(last[0]) + last[1..];
    }

    private static T? Read<T>(string path, List<string> problems) where T : Resource
    {
        var resource = ResourceLoader.Exists(path) ? ResourceLoader.Load(path) : null;
        if (resource is not null) Kept.Add(resource);
        if (resource is T typed) return typed;
        problems.Add($"{path} is missing or not a {typeof(T).Name}; using the defaults");
        return null;
    }
}
