using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Players;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// One player's skill progress for the session: the class's skills, its <see cref="SkillTree"/> (learned skills, ranks,
/// picks), the <see cref="Skillbar"/> built on that tree and the <see cref="SkillUser"/> (MP, cooldowns). Kept together
/// so a bar never meets another player's tree or user.
/// </summary>
public sealed class PlayerSkills
{
    public PlayerSkills(IReadOnlyList<SkillData> skills, SkillTreeData tree, MpTuning mp, LevelTuning levels, WrathTuning wrath)
    {
        Level = new LevelProgress(levels);
        Skills = skills;
        Tree = new SkillTree(tree, skills);
        Bar = new Skillbar(Tree);
        User = new SkillUser(mp);
        // The perfect-guard rolls come from the seeded global RNG (the scenario runner seeds it), so a run repeats.
        Wrath = new PlayerWrath(wrath, static (min, max) => (int)GD.RandRange(min, max));
        NonFillingAttackIds = WrathFill.NonFillingAttackIds(skills);
    }

    /// <summary>
    /// The player's level and EXP (starts at level 1): the skill window reads the level and the skill points earned from it,
    /// and the player its max HP and MP gains. Kills and cleared runs in a dungeon raise it (<c>DungeonRun</c>).
    /// </summary>
    public LevelProgress Level { get; }

    /// <summary>The class's sanitized skills.</summary>
    public IReadOnlyList<SkillData> Skills { get; }

    public SkillTree Tree { get; }

    public Skillbar Bar { get; }

    public SkillUser User { get; }

    /// <summary>The Wrath gauge and the ultimate's buff (locked until a branch is chosen).</summary>
    public PlayerWrath Wrath { get; }

    /// <summary>The attack ids whose hits never fill Wrath: the ultimates' and the free run's blasts (<see cref="WrathFill"/>).</summary>
    public IReadOnlySet<string> NonFillingAttackIds { get; }

    /// <summary>The skill with <paramref name="id"/>, or null.</summary>
    public SkillData? Find(string id) => Skills.FirstOrDefault(s => s.Id == id);

    /// <summary>
    /// Whether the player has set the equipped items' max MP on this record's pool yet. A new pool starts full without it,
    /// so the first time the player sets it, the pool is refilled to the new max (<c>PlayerController.SyncItems</c>).
    /// </summary>
    public bool ItemMaxSet { get; set; }

    /// <summary>What building the tree and the MP pool fixed in their data.</summary>
    public IEnumerable<string> Problems => Tree.Problems.Select(p => $"tree: {p}").Concat(User.Mp.Problems.Select(p => $"mp: {p}"));
}

/// <summary>
/// Skill and level progress per player id for the session (progress lasts until the game quits; nothing is saved yet). It lives outside the
/// player node, which each scene builds anew, so progress, MP and cooldowns survive the switch between the test room
/// and the dungeon. Starts empty when the game starts; each player's record starts at the defaults (the basic set at
/// rank 1, an empty skillbar, full MP). The scenario runner resets it before each scenario.
/// </summary>
public static class SkillSession
{
    private static readonly Dictionary<long, PlayerSkills> Players = [];

    /// <summary>The class every player is until classes are chosen (only the Warrior is in the slice).</summary>
    public const string DefaultClass = "warrior";

    /// <summary>The record of <paramref name="playerId"/>, made from the loaded data on first use.</summary>
    public static PlayerSkills For(long playerId)
    {
        if (Players.TryGetValue(playerId, out var found)) return found;
        var data = SkillCatalog.Current;
        return Players[playerId] = new PlayerSkills(data.SkillsOf(DefaultClass), data.TreeOf(DefaultClass), data.Mp, data.Levels, data.Wrath);
    }

    /// <summary>
    /// A fresh record for <paramref name="playerId"/> with <paramref name="skills"/> (sanitized) as the class's skills and
    /// the class's tree data, replacing the old one (scenarios that need a test skill or MP data, <paramref name="mp"/>). The player
    /// picks it up when its next scene builds it, or at once through <c>PlayerController.ReloadSkills</c>.
    /// </summary>
    public static PlayerSkills Replace(long playerId, IReadOnlyList<SkillData> skills, SkillTreeData? tree = null, MpTuning? mp = null)
    {
        var data = SkillCatalog.Current;
        return Players[playerId] = new PlayerSkills(skills, tree ?? data.TreeOf(DefaultClass), mp ?? data.Mp, data.Levels, data.Wrath);
    }

    /// <summary>
    /// A fresh record for <paramref name="playerId"/> with the level, skills and skillbar the game server sent
    /// (<paramref name="state"/>), for display in the online world. Returns the lines for what the client's data couldn't take.
    /// </summary>
    public static IReadOnlyList<string> UseServerState(long playerId, Online.Protocol.SkillStateMessage state)
    {
        Players.Remove(playerId);
        var record = For(playerId);
        return Online.Requests.OwnState.ApplySkills(state, record.Level, record.Tree, record.Bar);
    }

    /// <summary>Forgets every player's progress (the defaults again on next use).</summary>
    public static void Reset() => Players.Clear();
}
