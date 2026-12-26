using System.Diagnostics.CodeAnalysis;
using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;

namespace Ashgate.Online.Characters;

/// <summary>One class's skill data: its sanitized tree and skills.</summary>
public sealed record ClassRules(SkillTreeData Tree, IReadOnlyList<SkillData> Skills);

/// <summary>The data a server loads characters with: the level curve and each class's skills.</summary>
public sealed record CharacterRules(LevelTuning Levels, IReadOnlyDictionary<CharacterClass, ClassRules> Classes);

/// <summary>A game server's three reads of one character (character, skills, items), taken at one version.</summary>
public sealed record CharacterReads(CharacterResponse Character, SkillStateResponse Skills, ItemStateResponse Items);

/// <summary>
/// One player's stored state as the game holds it on a server: level and EXP (<see cref="Progress"/>; the backend's
/// <c>xp</c> is the EXP toward the next level), the skill tree, skillbar and branch, the items in the server's
/// <see cref="ItemSession"/> (inventory, equipment, rune board, pending chests, the enhancement generator), and the backend's
/// <see cref="Currency"/>, which the game doesn't use and writes back unchanged. Loaded by <see cref="TryLoad"/>; the write
/// shapes come from <see cref="ProgressWrite"/>, <see cref="SkillWrite"/> and <see cref="ItemWrite"/>. Stored skills and
/// skillbar slots the data can't use are kept aside as stored and written back, like unusable items (the load rule).
/// </summary>
public sealed class CharacterRecord
{
    private readonly ItemSession _session;
    private readonly List<LearnedSkillState> _keptSkills;
    private readonly Dictionary<string, LearnedSkillState> _keptOverDefault;
    // Each kept slot with its skill's learned stamp at load (0: not learned then).
    private readonly List<(SkillbarSlot Slot, int Stamp)> _keptSkillbar;

    private CharacterRecord(CharacterResponse character, long playerId, LevelProgress progress, SkillTree tree, Skillbar skillbar,
        ItemSession session, PlayerItems items, List<LearnedSkillState> keptSkills, Dictionary<string, LearnedSkillState> keptOverDefault,
        List<(SkillbarSlot Slot, int Stamp)> keptSkillbar)
    {
        _keptOverDefault = keptOverDefault;
        CharacterId = character.Id;
        Name = character.Name;
        Class = character.Class;
        Currency = character.Currency;
        PlayerId = playerId;
        Progress = progress;
        Tree = tree;
        Skillbar = skillbar;
        _session = session;
        Items = items;
        _keptSkills = keptSkills;
        _keptSkillbar = keptSkillbar;
        tree.ChangedByPlayer += DropKeptForSkill;
        tree.KeptRowReleased += KeptRowReleased;
        skillbar.Assigned += DropKeptForSlot;
    }

    // Learned as stored, the row is the tree's now, and its stored slot comes back as a load would bring it; dropped, it goes.
    private void KeptRowReleased(string skillId, bool restored)
    {
        if (restored)
            foreach (var (slot, _) in _keptSkillbar.Where(k => k.Stamp == 0 && k.Slot.SkillId == skillId).ToList())
                if (Skillbar.SkillAt(slot.Slot) is null && Skillbar.SlotOf(skillId) == 0) Skillbar.Assign(slot.Slot, skillId);
        DropKeptForSkill(skillId);
    }

    // The player's own choice replaces a kept entry for good, so a later reset or clear can't bring the stored row back.
    private void DropKeptForSkill(string skillId)
    {
        _keptSkills.RemoveAll(k => k.SkillId == skillId);
        _keptOverDefault.Remove(skillId);
        _keptSkillbar.RemoveAll(k => k.Stamp == 0 && k.Slot.SkillId == skillId);
    }

    private void DropKeptForSlot(int slot, string skillId) =>
        _keptSkillbar.RemoveAll(k => k.Slot.Slot == slot || k.Slot.SkillId == skillId);

    public Guid CharacterId { get; }

    public string Name { get; }

    public CharacterClass Class { get; }

    /// <summary>The server's id for this player in the session (<see cref="ItemSession"/>, skills, EXP).</summary>
    public long PlayerId { get; }

    /// <summary>The backend's stored currency: read and written back unchanged (the game has none).</summary>
    public long Currency { get; }

    public LevelProgress Progress { get; }

    public SkillTree Tree { get; }

    public Skillbar Skillbar { get; }

    /// <summary>This player's items in the server's session.</summary>
    public PlayerItems Items { get; }

    /// <summary>
    /// Stored skills the tree can't use (with the current data), written back as stored until the player learns, ranks or
    /// picks on that skill, which drops the entry for good.
    /// </summary>
    public IReadOnlyList<LearnedSkillState> KeptSkills => _keptSkills;

    /// <summary>
    /// Stored skillbar slots that couldn't be filled (the skill isn't usable now), written back while that slot stays empty;
    /// dropped for good once the player puts a skill in that slot or puts that skill on the bar.
    /// </summary>
    public IReadOnlyList<SkillbarSlot> KeptSkillbar => [.. _keptSkillbar.Select(k => k.Slot)];

    /// <summary>
    /// Builds the record of the character in <paramref name="reads"/> for <paramref name="playerId"/>: the level clamped and
    /// the EXP carried over as <see cref="LevelProgress"/> does, the stored skills restored (<see cref="SkillTree.Restore"/>;
    /// a new character with none gets the basic set and an empty bar), and the items loaded into <paramref name="session"/>
    /// by the load rule (<see cref="ItemSession.TryLoad"/>). Every fix and every kept entry gets one line to
    /// <paramref name="log"/>. False, with nothing loaded and the reason in <paramref name="problem"/>, when the reads come
    /// from different versions (a write landed between them), a read has a missing list or entry (or an unknown rarity),
    /// the class has no rules, or the item read has a shape no save can have. Kept rows that could make a later write pass
    /// the backend's list limits (<see cref="MaxStoredEquipment"/>, <see cref="MaxStoredSkills"/>) get a line.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session's ids aren't started, or <paramref name="playerId"/> has items already.</exception>
    public static bool TryLoad(CharacterReads reads, CharacterRules rules, ItemSession session, long playerId, Action<string>? log,
        [NotNullWhen(true)] out CharacterRecord? record, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(session);
        record = null;
        if (ReadProblem(reads) is { } shape)
        {
            problem = $"character {reads.Character?.Id}: {shape}";
            return false;
        }
        var character = reads.Character;
        var name = $"character {character.Id}";
        if (reads.Skills.Version != character.Version || reads.Items.Version != character.Version)
        {
            problem = $"{name}: the reads come from versions {character.Version}, {reads.Skills.Version} and {reads.Items.Version}; read again";
            return false;
        }
        if (!rules.Classes.TryGetValue(character.Class, out var classRules))
        {
            problem = $"{name}: no skill data for class {character.Class}";
            return false;
        }

        var progress = new LevelProgress(rules.Levels, character.Level, character.Xp);
        if (progress.Level != character.Level || progress.Exp != character.Xp)
            log?.Invoke($"{name}: stored level {character.Level} with {character.Xp} EXP reads as level {progress.Level} with {progress.Exp} EXP");

        var tree = new SkillTree(classRules.Tree, classRules.Skills);
        var keptSkills = new List<LearnedSkillState>();
        var restorable = new List<(LearnedSkill Skill, LearnedSkillState Stored)>();
        foreach (var stored in reads.Skills.Skills)
        {
            if (string.IsNullOrWhiteSpace(stored.SkillId))
            {
                Line($"stored skill '{stored.SkillId}' has no id; kept as stored");
                keptSkills.Add(stored);
                continue;
            }
            restorable.Add((new LearnedSkill(stored.SkillId, stored.Rank, stored.Modifiers), stored));
        }
        var branch = reads.Skills.AdvancedClass switch
        {
            AdvancedBranch.BranchA => SkillSection.BranchA,
            AdvancedBranch.BranchB => SkillSection.BranchB,
            _ => (SkillSection?)null,
        };
        // The backend refuses a skill write with a branch below its level 10, which would stop every write for this character. The data's
        // AdvancedLevel stands in for that limit: raising it above BackendLimits.AdvancedClassLevel would clear branches the backend allows.
        if (branch is { } cleared && progress.Level < classRules.Tree.AdvancedLevel)
        {
            // As a level-down does (SkillTree.KeepBranchFor): the branch's skills go, their points refunded.
            var dropped = restorable.RemoveAll(r => tree.SkillOf(r.Skill.SkillId)?.Section == cleared);
            Line($"stored branch {cleared} at level {progress.Level}, below the advanced level {classRules.Tree.AdvancedLevel}: the branch is cleared and its {dropped} stored skills dropped with their points refunded");
            branch = null;
        }
        var refusedSkills = tree.Restore(branch, restorable.Select(r => r.Skill), progress.Level);
        var accepted = restorable.Select(r => r.Skill).Where(s => !refusedSkills.Any(f => ReferenceEquals(f.Skill, s)))
            .Select(s => s.SkillId).ToHashSet(StringComparer.Ordinal);
        var learnedAtLoad = tree.Learned.Select(l => l.SkillId).ToHashSet(StringComparer.Ordinal);
        var keptOverDefault = new Dictionary<string, LearnedSkillState>(StringComparer.Ordinal);
        foreach (var (skill, reason) in refusedSkills)
        {
            Line($"stored skill {skill} can't be used: {reason}; kept as stored");
            var stored = restorable.First(r => ReferenceEquals(r.Skill, skill)).Stored;
            keptSkills.Add(stored);
            // A refused basic-set skill is learned at rank 1 anyway; its stored row is written back until the player changes it.
            if (!accepted.Contains(skill.SkillId) && learnedAtLoad.Contains(skill.SkillId)) keptOverDefault.TryAdd(skill.SkillId, stored);
        }
        // Kept: no rank is taken away; the player spends nothing more until the level earns the points.
        if (tree.PointsSpent + tree.ReservedPoints > progress.SkillPointsEarned)
            Line($"the restored skills cost {tree.PointsSpent} points and the kept ones {tree.ReservedPoints}, above the {progress.SkillPointsEarned} level {progress.Level} earns; kept, nothing more can be spent until then");

        var skillbar = new Skillbar(tree);
        var keptSkillbar = new List<(SkillbarSlot, int)>();
        foreach (var slot in reads.Skills.Skillbar.OrderBy(s => s.Slot))
        {
            if (slot.Slot is < 1 or > Skillbar.SlotCount || skillbar.SkillAt(slot.Slot) is not null || skillbar.SlotOf(slot.SkillId) != 0)
            {
                Line($"stored skillbar slot {slot.Slot} ('{slot.SkillId}') is out of range or listed twice; left out");
                continue;
            }
            if (skillbar.Assign(slot.Slot, slot.SkillId) is var result and not SkillbarResult.Done)
            {
                Line($"stored skillbar slot {slot.Slot} ('{slot.SkillId}') can't be filled: {result}; kept as stored");
                keptSkillbar.Add((slot, tree.LearnedStamp(slot.SkillId)));
            }
        }

        // Last, so a refused load leaves nothing in the session.
        if (!session.TryLoad(playerId, ItemStateMapping.ToStored(reads.Items), Line, out var items, out var itemProblem))
        {
            problem = $"{name}: {itemProblem}";
            return false;
        }
        items.Equipment.SetLevel(progress.Level);
        items.RuneBoard.SetLevel(progress.Level);
        // Kept rows count against the backend's list limits too, so filling the rest can make every later write fail with 400.
        if (items.Equipment.Outside.Count > 0 && items.Equipment.Outside.Count + items.Equipment.SlotIds.Count > MaxStoredEquipment)
            Line($"{items.Equipment.Outside.Count} worn items kept outside the data's {items.Equipment.SlotIds.Count} slots: filling every slot would pass the backend's {MaxStoredEquipment} worn items and fail the item write");
        if (keptSkills.Count > 0 && keptSkills.Count + classRules.Tree.Entries.Count > MaxStoredSkills)
            Line($"{keptSkills.Count} stored skills kept beside the tree's {classRules.Tree.Entries.Count}: learning them all would pass the backend's {MaxStoredSkills} skills and fail the skill write");

        record = new CharacterRecord(character, playerId, progress, tree, skillbar, session, items, keptSkills, keptOverDefault, keptSkillbar);
        problem = null;
        return true;

        void Line(string line) => log?.Invoke($"{name}: {line}");
    }

    /// <summary>The backend's most worn items in one item write (its <c>ItemLimits.MaxEquipmentSlots</c>).</summary>
    public const int MaxStoredEquipment = Storage.BackendLimits.MaxEquipmentSlots;

    /// <summary>The backend's most learned skills in one skill write (its <c>SkillLimits.MaxSkills</c>).</summary>
    public const int MaxStoredSkills = Storage.BackendLimits.MaxSkills;

    // A read built by hand (an in-memory store) can have holes the backend client never lets through; refused, not thrown on.
    private static string? ReadProblem(CharacterReads reads)
    {
        if (reads.Character is null || reads.Skills is null || reads.Items is null) return "a read is missing";
        var s = reads.Skills;
        if (s.Skills is null || s.Skillbar is null) return "the skill read has a missing list";
        if (s.Skills.Any(k => k is null || k.Modifiers is null || k.Modifiers.Any(m => m is null))) return "the skill read has a missing entry";
        if (s.Skillbar.Any(b => b?.SkillId is null)) return "the skillbar read has a missing entry";
        var i = reads.Items;
        if (i.Inventory is null || i.Equipment is null || i.RuneBoard is null || i.PendingChests is null) return "the item read has a missing list";
        if (i.Inventory.Any(e => !IsWhole(e?.Item)) || i.Equipment.Any(e => e?.Slot is null || !IsWhole(e.Item)) || i.RuneBoard.Any(e => !IsWhole(e?.Item)))
            return "the item read has a missing entry or an unknown rarity";
        if (i.PendingChests.Any(c => c?.Contents is null || c.Contents.Any(r => r?.DefinitionId is null || !Enum.IsDefined(r.Rarity))))
            return "the item read has a missing chest or row, or an unknown rarity";
        return null;

        static bool IsWhole(ItemState? item) => item?.DefinitionId is not null && Enum.IsDefined(item.Rarity);
    }

    /// <summary>The progress write at <paramref name="version"/>: level, EXP toward the next level, and the stored currency unchanged.</summary>
    public ProgressRequest ProgressWrite(uint version) => new(Progress.Level, Progress.Exp, Currency, version);

    /// <summary>
    /// The skill write at <paramref name="version"/>: the branch, every learned skill (the basic set included) with the kept
    /// skills not learned since, and the filled skillbar slots with the kept ones whose slot is still empty and whose skill is
    /// either a kept skill in the write, still not learned, or one learned at load and not learned anew since (a skill the
    /// data no longer lets sit in a slot). A refused basic-set skill, learned at rank 1 at load, is written as
    /// stored while it is still at rank 1 with no picks.
    /// </summary>
    public SkillStateRequest SkillWrite(uint version)
    {
        var skills = Tree.Learned
            .OrderBy(l => l.SkillId, StringComparer.Ordinal)
            .Select(l => _keptOverDefault.TryGetValue(l.SkillId, out var stored) && l.Rank == 1 && l.Modifiers.Count == 0
                ? stored
                : new LearnedSkillState(l.SkillId, l.Rank, [.. l.Modifiers]))
            .ToList();
        var learned = Tree.Learned.Select(l => l.SkillId).ToHashSet(StringComparer.Ordinal);
        var ids = new HashSet<string>(learned, StringComparer.Ordinal);
        foreach (var kept in _keptSkills)
            if (ids.Add(kept.SkillId)) skills.Add(kept);

        var bar = new List<SkillbarSlot>();
        for (var slot = 1; slot <= Skillbar.SlotCount; slot++)
            if (Skillbar.SkillAt(slot) is { } id) bar.Add(new SkillbarSlot(slot, id));
        foreach (var (kept, stamp) in _keptSkillbar)
        {
            if (Skillbar.SkillAt(kept.Slot) is not null || bar.Any(b => b.Slot == kept.Slot || b.SkillId == kept.SkillId)) continue;
            // A skill learned again since the load is the player's to place; its old slot isn't brought back.
            var keep = stamp == 0
                ? ids.Contains(kept.SkillId) && !learned.Contains(kept.SkillId)
                : Tree.LearnedStamp(kept.SkillId) == stamp;
            if (keep) bar.Add(kept);
        }
        bar.Sort((a, b) => a.Slot.CompareTo(b.Slot));

        var branch = Tree.Branch switch
        {
            SkillSection.BranchA => AdvancedBranch.BranchA,
            SkillSection.BranchB => AdvancedBranch.BranchB,
            _ => (AdvancedBranch?)null,
        };
        return new SkillStateRequest(branch, skills, bar, version);
    }

    /// <summary>The item write at <paramref name="version"/>: every item where it is, usable or not, the chests and the generator.</summary>
    public ItemStateRequest ItemWrite(uint version) => ItemStateMapping.ToRequest(_session.Save(PlayerId), version);
}
