using Ashgate.Combat.Items;

namespace Ashgate.Combat.Skills;

/// <summary>What a skill tree action did, or why it was refused.</summary>
public enum SkillTreeResult
{
    Done,
    UnknownSkill,
    AlreadyLearned,
    NotLearned,

    /// <summary>The skill sits in a branch that isn't the chosen one (or none is chosen yet).</summary>
    BranchLocked,
    LevelTooLow,
    PrerequisiteMissing,
    MaxRank,

    /// <summary>The skill's rank is a milestone without a modifier pick yet.</summary>
    PickNeeded,
    NotEnoughPoints,
    UnknownModifier,

    /// <summary>The modifier's milestone rank is above the skill's rank.</summary>
    MilestoneNotReached,

    /// <summary>The modifier's milestone already has a pick.</summary>
    AlreadyPicked,
    RunActive,
    BranchAlreadyChosen,
    NotABranch,
}

/// <summary>
/// One player's skill tree progress (design.md, Skill tree): learned skills with their ranks and picks, the points
/// spent and the advanced branch. The level and the points earned (<c>LevelTuning.SkillPointsAt</c>) are inputs to
/// each action. A change takes effect in the tree at once; a skill already running keeps the
/// <see cref="ResolvedSkill"/> it started with, and its next start resolves the new record.
/// </summary>
public sealed class SkillTree
{
    private readonly Dictionary<string, SkillTreeEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkillData> _skills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LearnedSkill> _learned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResolvedSkill> _resolved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _stamps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _reserved = new(StringComparer.Ordinal);
    // Refused stored rows of known skills that could still be learned as stored (RestoreKept).
    private readonly Dictionary<string, LearnedSkill> _kept = new(StringComparer.Ordinal);
    private int _learnings;

    /// <summary>Builds the tree from <paramref name="data"/> and the class's sanitized <paramref name="skills"/>; sanitizes the tree data.</summary>
    public SkillTree(SkillTreeData data, IReadOnlyList<SkillData> skills)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = data.Sanitized(skills, out var problems);
        Problems = problems;
        foreach (var skill in skills)
            if (skill is not null) _skills.TryAdd(skill.Id, skill);
        foreach (var entry in Data.Entries) _entries.Add(entry.SkillId, entry);
        LearnBasicSet();
    }

    /// <summary>The sanitized tree data.</summary>
    public SkillTreeData Data { get; }

    /// <summary>What sanitizing the tree data fixed.</summary>
    public IReadOnlyList<string> Problems { get; }

    public int PointsSpent { get; private set; }

    /// <summary>The chosen advanced branch, or null before level <see cref="SkillTreeData.AdvancedLevel"/>'s choice.</summary>
    public SkillSection? Branch { get; private set; }

    /// <summary>Goes up by one on every change, so a window or HUD can tell when to refresh.</summary>
    public int Revision { get; private set; }

    public IEnumerable<LearnedSkill> Learned => _learned.Values;

    /// <summary>
    /// Points the stored rows <see cref="Restore"/> refused still cost (a known skill's ranks up to its max, the basic set's
    /// rank 1 free; an unknown id's every rank), held while the caller keeps those rows as stored; a skill's share goes once
    /// the player changes that skill, once <see cref="RestoreKept"/> learns its row, or once a rank of its prerequisite needs
    /// those points. A row in the branch not chosen holds nothing: it can never be learned.
    /// </summary>
    public int ReservedPoints => ReservedExcept(null);

    /// <summary>Each held share of <see cref="ReservedPoints"/> by skill id (an id the tree doesn't know included).</summary>
    public IReadOnlyDictionary<string, int> Reserved => _reserved;

    // A stored rank comes from outside; the cap keeps the sums below from overflowing.
    private const int MaxReserved = int.MaxValue / 4;

    // Holds, on a client, what the server reserves for skill ids its tree doesn't know; no skill id is empty.
    private const string OtherKey = "";

    /// <summary>Points left to spend, the reserved ones taken off; 0 when the level was set below what was already spent.</summary>
    public int AvailablePoints(int pointsEarned) => Math.Max(0, pointsEarned - PointsSpent - ReservedPoints);

    // Changing a skill drops its kept row for good, so only the other skills' reservations count against that change. A
    // prerequisite below the rank kept rows need may also take their points, else a player with no free points could never fix them.
    private int AvailableFor(string skillId, int pointsEarned) =>
        Math.Max(0, pointsEarned - PointsSpent - ReservedExcept(skillId, NeedingAsPrerequisite(skillId)));

    private int ReservedExcept(string? skillId, IReadOnlyCollection<string>? others = null)
    {
        long sum = 0;
        foreach (var (id, points) in _reserved)
            if (id != skillId && others?.Contains(id) != true) sum += points;
        return (int)Math.Min(MaxReserved, sum);
    }

    // The held skills whose tree entry needs skillId as their prerequisite at a rank above its current one, by id.
    private List<string> NeedingAsPrerequisite(string skillId)
    {
        var rank = Find(skillId)?.Rank ?? 0;
        return [.. _reserved.Keys.Where(id => _entries.TryGetValue(id, out var e) && e.Prerequisite is { } pre && pre.SkillId == skillId && rank < pre.Rank)
            .Order(StringComparer.Ordinal)];
    }

    private void Release(string skillId)
    {
        _reserved.Remove(skillId);
        _kept.Remove(skillId);
    }

    /// <summary>
    /// Raised with a skill's id when the tree stops holding that skill's kept row without the player changing the skill:
    /// <paramref name="restored"/> true when <see cref="RestoreKept"/> learned the row as stored, false when a rank of its
    /// prerequisite took its points (the row is dropped for good). The caller drops the row it keeps as stored.
    /// </summary>
    public event Action<string, bool>? KeptRowReleased;

    // Spent points over what is earned come from the lenders (NeedingAsPrerequisite before the change), each dropped one gone
    // for good. Rows whose prerequisite rank is still unmet go first, since those met now can be learned; within each group the
    // smallest row that covers what is left goes, or, when none does, the largest, so no row goes that a smaller one could spare.
    private void SettleOverspend(IReadOnlyList<string> lenders, string skillId, int pointsEarned)
    {
        var rank = Find(skillId)?.Rank ?? 0;
        var unmet = lenders.Where(id => _entries[id].Prerequisite!.Rank > rank).ToList();
        foreach (var group in new[] { unmet, lenders.Except(unmet).ToList() })
        {
            while (group.Count > 0)
            {
                var over = (long)PointsSpent + ReservedPoints - pointsEarned;
                if (over <= 0) return;
                var byHeld = group.OrderBy(id => _reserved[id]).ThenBy(id => id, StringComparer.Ordinal).ToList();
                var id = byHeld.FirstOrDefault(id => _reserved[id] >= over) ?? byHeld[^1];
                group.Remove(id);
                Release(id);
                Revision++;
                KeptRowReleased?.Invoke(id, false);
            }
        }
    }

    /// <summary>
    /// A client showing the server's state: replaces every reservation with <paramref name="bySkill"/> (ids the tree doesn't
    /// know left out) plus <paramref name="other"/> points held for skills the tree doesn't know. The client never learns a
    /// kept row itself; the server's next state does.
    /// </summary>
    public void ShowReserved(IReadOnlyDictionary<string, int> bySkill, int other)
    {
        ArgumentNullException.ThrowIfNull(bySkill);
        _reserved.Clear();
        _kept.Clear();
        foreach (var (id, points) in bySkill)
            if (id is not null && _entries.ContainsKey(id) && points > 0) _reserved[id] = Math.Min(points, MaxReserved);
        if (other > 0) _reserved[OtherKey] = Math.Min(other, MaxReserved);
        Revision++;
    }

    public LearnedSkill? Find(string skillId) => skillId is null ? null : _learned.GetValueOrDefault(skillId);

    public bool IsLearned(string skillId) => skillId is not null && _learned.ContainsKey(skillId);

    /// <summary>The class skill with <paramref name="skillId"/>, learned or not; null when the class has none by that id.</summary>
    public SkillData? SkillOf(string skillId) => skillId is null ? null : _skills.GetValueOrDefault(skillId);

    /// <summary>
    /// Stays the same while the skill stays learned (rank-ups and picks included) and changes each time it is learned
    /// anew after being unlearned; 0 while it isn't learned. The skillbar keeps it to drop skills unlearned since.
    /// </summary>
    public int LearnedStamp(string skillId) => skillId is null ? 0 : _stamps.GetValueOrDefault(skillId);

    /// <summary>True for the base section, and for the chosen branch once it is chosen.</summary>
    public bool IsSectionOpen(SkillSection section) => section == SkillSection.Base || section == Branch;

    /// <summary>True when the skill's rank is a milestone with no pick yet: it can't rank up until one is picked.</summary>
    public bool NeedsPick(string skillId) =>
        skillId is not null && _learned.TryGetValue(skillId, out var learned) && MissingPickAt(_skills[skillId], learned) is not null;

    /// <summary>
    /// The effects on the owner's skill numbers from outside the tree (equipped items and runes, <see cref="ItemTotals.SkillEffects"/>; a buff's damage is <see cref="BuffDamagePercent"/>), applied to every use
    /// snapshot after the rank, the picks and the learned passives (<see cref="UseEffectsFor"/>). Empty until something provides them.
    /// </summary>
    public IReadOnlyList<SkillEffect> Effects { get; private set; } = [];

    /// <summary>
    /// Replaces <see cref="Effects"/>; the next start of each skill uses them, a running one keeps its snapshot. Effects equal
    /// to the current ones, in the same order, change nothing (no new <see cref="Revision"/>), so a caller that recomputes on a
    /// new revision doesn't loop.
    /// </summary>
    public void SetEffects(IReadOnlyList<SkillEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        if (effects.SequenceEqual(Effects)) return;
        Effects = effects.ToArray();
        _useEffects.Clear();
        _resolved.Clear();
        Revision++;
    }

    /// <summary>
    /// The counted runes' changes to their skills, by skill id: each skill's data carrying its rune (<see cref="SkillData.Rune"/>,
    /// from <see cref="RuneSkills.For"/>). A use of a skill listed here resolves from that data instead of the skill's own. Empty
    /// until something provides them.
    /// </summary>
    public IReadOnlyDictionary<string, SkillData> Runes { get; private set; } = new Dictionary<string, SkillData>();

    /// <summary>
    /// Replaces <see cref="Runes"/>; the next start of each skill uses them, a running one keeps its snapshot. An entry whose data
    /// isn't for a non-passive skill of this class with that id is left out. Runes equal to the current ones change nothing (no
    /// new <see cref="Revision"/>).
    /// </summary>
    public void SetRunes(IReadOnlyDictionary<string, SkillData> runes)
    {
        ArgumentNullException.ThrowIfNull(runes);
        var kept = new Dictionary<string, SkillData>(StringComparer.Ordinal);
        foreach (var (skillId, data) in runes)
            if (skillId is not null && data is not null && data.Id == skillId && _skills.TryGetValue(skillId, out var own) && !own.IsPassive)
                kept[skillId] = data;
        if (kept.Count == Runes.Count && kept.All(p => Runes.TryGetValue(p.Key, out var current) && Equals(current, p.Value))) return;
        Runes = kept;
        _useEffects.Clear();
        _resolved.Clear();
        Revision++;
    }

    private PassiveEffects? _passives;
    private readonly Dictionary<string, IReadOnlyList<SkillEffect>> _useEffects = new(StringComparer.Ordinal);

    /// <summary>The sum of every learned passive skill's effects at its rank; recomputed only after a change.</summary>
    public PassiveEffects Passives => _passives ??= _learned.Values
        .Select(l => _skills[l.SkillId].PassiveAt(l.Rank))
        .Aggregate(PassiveEffects.None, (sum, p) => sum.Plus(p));

    /// <summary>The running buffs' damage percent (an ultimate's), added to the learned passives' in the use snapshot.</summary>
    public int BuffDamagePercent { get; private set; }

    /// <summary>
    /// Sets <see cref="BuffDamagePercent"/> (kept to 0 to <see cref="SkillData.MaxDamagePercent"/>): skills started from now on
    /// take it; a running one keeps its snapshot.
    /// </summary>
    public void SetBuffDamagePercent(int percent)
    {
        percent = Math.Clamp(percent, 0, SkillData.MaxDamagePercent);
        if (percent == BuffDamagePercent) return;
        BuffDamagePercent = percent;
        _useEffects.Clear();
        _resolved.Clear();
        Revision++;
    }

    /// <summary>
    /// Every effect a use snapshot of <paramref name="skillId"/> takes, in order: the learned passives' (<see cref="Passives"/>)
    /// with the running buffs' and the items' damage percents added to theirs, so they all round once, then
    /// <see cref="Effects"/> with every item effect for this skill (<see cref="ItemSkillEffect.AppliesTo"/>: every skill's and
    /// its rune's) merged into one in the first one's place, without damage: each cut summed, at most 100%, and applied once.
    /// Each part of an item effect counts as at least 0. The caller caps the items' totals first (<see cref="ItemTuning.Capped(ItemStats, ItemStats, IReadOnlyDictionary{string, ItemStats}?, int)"/>).
    /// </summary>
    public IReadOnlyList<SkillEffect> UseEffectsFor(string skillId)
    {
        ArgumentNullException.ThrowIfNull(skillId);
        if (!_useEffects.TryGetValue(skillId, out var effects)) _useEffects[skillId] = effects = BuildUseEffects(skillId);
        return effects;
    }

    private IReadOnlyList<SkillEffect> BuildUseEffects(string skillId)
    {
        var items = Effects.OfType<ItemSkillEffect>().Where(e => e.AppliesTo(skillId)).ToList();
        var damage = (long)Passives.DamagePercent + BuffDamagePercent + items.Sum(e => (long)Math.Max(0, e.DamagePercent));
        static int Total(IEnumerable<int> cuts) => (int)Math.Clamp(cuts.Sum(c => (long)Math.Max(0, c)), 0, ItemStats.MaxPercent);
        var merged = new ItemSkillEffect(0, Total(items.Select(e => e.MpCostCutPercent)), Total(items.Select(e => e.CooldownCutPercent)));
        var effects = new List<SkillEffect>(Passives.SkillEffects.Count + Effects.Count + 1);
        effects.AddRange((Passives with { DamagePercent = (int)Math.Clamp(damage, 0, SkillData.MaxDamagePercent) }).SkillEffects);
        var mergedAdded = false;
        foreach (var effect in Effects)
        {
            if (effect is not ItemSkillEffect item) effects.Add(effect);
            else if (!mergedAdded && item.AppliesTo(skillId))
            {
                effects.Add(merged);
                mergedAdded = true;
            }
        }
        return effects;
    }

    /// <summary>
    /// The use snapshot for the learned skill starting now: its current rank and picks with <see cref="UseEffectsFor"/>, from its
    /// rune's data when <see cref="Runes"/> has one. The same instance until the record, the effects or the runes change. False
    /// when the skill isn't learned, or is a passive (it never starts).
    /// </summary>
    public bool TryResolve(string skillId, out ResolvedSkill skill)
    {
        skill = null!;
        if (skillId is null) return false;
        if (_resolved.TryGetValue(skillId, out skill!)) return true;
        var data = Runes.GetValueOrDefault(skillId) ?? _skills.GetValueOrDefault(skillId);
        if (data is null || !_learned.TryGetValue(skillId, out var learned) || !learned.TryResolve(data, UseEffectsFor(skillId), out skill, out _)) return false;
        _resolved[skillId] = skill;
        return true;
    }

    public SkillTreeResult CanUnlock(string skillId, int level, int pointsEarned)
    {
        if (skillId is null || !_entries.TryGetValue(skillId, out var entry)) return SkillTreeResult.UnknownSkill;
        if (_learned.ContainsKey(skillId)) return SkillTreeResult.AlreadyLearned;
        if (!IsSectionOpen(_skills[skillId].Section)) return SkillTreeResult.BranchLocked;
        if (level < entry.RequiredLevel) return SkillTreeResult.LevelTooLow;
        if (entry.Prerequisite is { } pre && (Find(pre.SkillId)?.Rank ?? 0) < pre.Rank) return SkillTreeResult.PrerequisiteMissing;
        return AvailableFor(skillId, pointsEarned) < Data.PointsPerRank ? SkillTreeResult.NotEnoughPoints : SkillTreeResult.Done;
    }

    /// <summary>
    /// Raised with the skill's id after <see cref="Unlock"/>, <see cref="RankUp"/> or <see cref="Pick"/> changed it: the
    /// player's own choices, not <see cref="Restore"/>, <see cref="Reset"/> or <see cref="Forget"/>.
    /// </summary>
    public event Action<string>? ChangedByPlayer;

    /// <summary>Learns the skill at rank 1 for <see cref="SkillTreeData.PointsPerRank"/> points.</summary>
    public SkillTreeResult Unlock(string skillId, int level, int pointsEarned)
    {
        var result = CanUnlock(skillId, level, pointsEarned);
        if (result != SkillTreeResult.Done) return result;
        var lenders = NeedingAsPrerequisite(skillId);
        Set(new LearnedSkill(skillId));
        PointsSpent += Data.PointsPerRank;
        Release(skillId);
        ChangedByPlayer?.Invoke(skillId);
        SettleOverspend(lenders, skillId, pointsEarned);
        return result;
    }

    public SkillTreeResult CanRankUp(string skillId, int level, int pointsEarned)
    {
        if (skillId is null || !_entries.TryGetValue(skillId, out var entry)) return SkillTreeResult.UnknownSkill;
        if (!_learned.TryGetValue(skillId, out var learned)) return SkillTreeResult.NotLearned;
        var skill = _skills[skillId];
        if (learned.Rank >= skill.MaxRank) return SkillTreeResult.MaxRank;
        if (MissingPickAt(skill, learned) is not null) return SkillTreeResult.PickNeeded;
        if (level < entry.RequiredLevel) return SkillTreeResult.LevelTooLow;
        return AvailableFor(skillId, pointsEarned) < Data.PointsPerRank ? SkillTreeResult.NotEnoughPoints : SkillTreeResult.Done;
    }

    /// <summary>Raises the skill one rank for <see cref="SkillTreeData.PointsPerRank"/> points.</summary>
    public SkillTreeResult RankUp(string skillId, int level, int pointsEarned)
    {
        var result = CanRankUp(skillId, level, pointsEarned);
        if (result != SkillTreeResult.Done) return result;
        var lenders = NeedingAsPrerequisite(skillId);
        Set(_learned[skillId].WithRank(_learned[skillId].Rank + 1));
        PointsSpent += Data.PointsPerRank;
        Release(skillId);
        ChangedByPlayer?.Invoke(skillId);
        SettleOverspend(lenders, skillId, pointsEarned);
        return result;
    }

    public SkillTreeResult CanPick(string skillId, string modifierId)
    {
        if (skillId is null || !_entries.ContainsKey(skillId)) return SkillTreeResult.UnknownSkill;
        if (!_learned.TryGetValue(skillId, out var learned)) return SkillTreeResult.NotLearned;
        if (modifierId is null || _skills[skillId].FindModifier(modifierId) is not { } found) return SkillTreeResult.UnknownModifier;
        if (found.Rank > learned.Rank) return SkillTreeResult.MilestoneNotReached;
        var milestone = _skills[skillId].Milestones.First(m => m.Rank == found.Rank);
        return learned.Modifiers.Any(id => milestone.Options.Any(o => o.Id == id)) ? SkillTreeResult.AlreadyPicked : SkillTreeResult.Done;
    }

    /// <summary>Picks one of a reached milestone's two modifiers; free, and final until a reset.</summary>
    public SkillTreeResult Pick(string skillId, string modifierId)
    {
        var result = CanPick(skillId, modifierId);
        if (result != SkillTreeResult.Done) return result;
        var learned = _learned[skillId];
        Set(learned.WithModifiers(learned.Modifiers.Append(modifierId)));
        Release(skillId);
        ChangedByPlayer?.Invoke(skillId);
        return result;
    }

    /// <summary>
    /// Refunds every point and clears every pick: the basic set goes back to rank 1, every other skill is unlearned.
    /// The branch stays, and so do the kept rows with the points they hold (<see cref="ReservedPoints"/>), since the caller
    /// still writes those rows back. Refused while <paramref name="runActive"/>. <paramref name="unlearned"/> lists the skills no
    /// longer learned, for the skillbar to clear.
    /// </summary>
    public SkillTreeResult Reset(bool runActive, out IReadOnlyList<string> unlearned)
    {
        unlearned = [];
        if (runActive) return SkillTreeResult.RunActive;
        unlearned = _learned.Keys.Where(id => _skills[id].Role != SkillRole.BasicSet).Order(StringComparer.Ordinal).ToArray();
        foreach (var id in unlearned) _stamps.Remove(id);
        _learned.Clear();
        PassivesChanged();
        PointsSpent = 0;
        LearnBasicSet();
        Revision++;
        return SkillTreeResult.Done;
    }

    /// <summary>
    /// Unlearns one skill and refunds the points its ranks cost; its picks go with it (the dev console's <c>forget</c>).
    /// A basic-set skill is always known, so it goes back to rank 1 without picks instead, refunding the ranks above 1
    /// (rank 1 was free). Skills that need it as a prerequisite stay learned.
    /// </summary>
    public SkillTreeResult Forget(string skillId)
    {
        if (skillId is null || !_entries.ContainsKey(skillId)) return SkillTreeResult.UnknownSkill;
        if (!_learned.TryGetValue(skillId, out var learned)) return SkillTreeResult.NotLearned;
        if (_skills[skillId].Role == SkillRole.BasicSet)
        {
            PointsSpent = Math.Max(0, PointsSpent - (learned.Rank - 1) * Data.PointsPerRank);
            Set(new LearnedSkill(skillId));
            return SkillTreeResult.Done;
        }
        PointsSpent = Math.Max(0, PointsSpent - learned.Rank * Data.PointsPerRank);
        _learned.Remove(skillId);
        _resolved.Remove(skillId);
        if (_skills[skillId].IsPassive) PassivesChanged();
        _stamps.Remove(skillId);
        Revision++;
        return SkillTreeResult.Done;
    }

    public SkillTreeResult CanChooseBranch(SkillSection branch, int level)
    {
        if (branch is not (SkillSection.BranchA or SkillSection.BranchB)) return SkillTreeResult.NotABranch;
        if (Branch is not null) return SkillTreeResult.BranchAlreadyChosen;
        return level < Data.AdvancedLevel ? SkillTreeResult.LevelTooLow : SkillTreeResult.Done;
    }

    /// <summary>
    /// Chooses the advanced branch: its section becomes learnable and the other one never does, so the other branch's kept
    /// rows stop holding points (the caller still keeps those rows as stored).
    /// </summary>
    public SkillTreeResult ChooseBranch(SkillSection branch, int level)
    {
        var result = CanChooseBranch(branch, level);
        if (result != SkillTreeResult.Done) return result;
        Branch = branch;
        foreach (var id in _reserved.Keys.Where(id => _skills.TryGetValue(id, out var s) && IsClosedForGood(s.Section)).ToList()) Release(id);
        Revision++;
        return result;
    }

    // The branch not chosen, once one is: its skills can never be learned (only the dev console changes the branch).
    private bool IsClosedForGood(SkillSection section) => section != SkillSection.Base && Branch is not null && section != Branch;

    /// <summary>
    /// Learns each kept row (a stored row <see cref="Restore"/> refused for the level, a missing prerequisite or a branch not
    /// chosen yet) that now fits at <paramref name="level"/>, as stored, when the points it holds cover it; checked again until
    /// nothing more fits, since one row can be another's prerequisite. A server runs it after a level change and after the
    /// player's tree changes. Returns the ids learned, each also raised through <see cref="KeptRowReleased"/>.
    /// </summary>
    public IReadOnlyList<string> RestoreKept(int level, int pointsEarned)
    {
        var restored = new List<string>();
        for (var any = _kept.Count > 0; any;)
        {
            any = false;
            foreach (var (id, row) in _kept.OrderBy(k => k.Key, StringComparer.Ordinal).ToList())
            {
                var skill = _skills[id];
                var entry = _entries[id];
                if (!IsSectionOpen(skill.Section) || level < entry.RequiredLevel) continue;
                var basic = skill.Role == SkillRole.BasicSet;
                if (!basic && entry.Prerequisite is { } pre && (Find(pre.SkillId)?.Rank ?? 0) < pre.Rank) continue;
                // A basic-set skill is learned at rank 1 for free, so only its stored ranks above 1 cost anything.
                var cost = (basic ? row.Rank - 1 : row.Rank) * Data.PointsPerRank;
                if (pointsEarned - (long)PointsSpent - ReservedExcept(id) < cost) continue;
                Set(row);
                PointsSpent += cost;
                Release(id);
                restored.Add(id);
                any = true;
                KeptRowReleased?.Invoke(id, true);
            }
        }
        return restored;
    }

    /// <summary>
    /// For the dev console only (in the game the choice is final): sets <paramref name="branch"/> as the chosen branch, or
    /// clears it when null. Skills of a branch no longer chosen are forgotten with their points refunded (<paramref name="forgotten"/>,
    /// for the skillbar to clear). Setting one needs the advanced level, as the choice does; refused during a run, as a reset is.
    /// </summary>
    public SkillTreeResult ChangeBranch(SkillSection? branch, int level, bool runActive, out IReadOnlyList<string> forgotten)
    {
        forgotten = [];
        if (branch is { } b && b is not (SkillSection.BranchA or SkillSection.BranchB)) return SkillTreeResult.NotABranch;
        if (branch is not null && level < Data.AdvancedLevel) return SkillTreeResult.LevelTooLow;
        if (runActive) return SkillTreeResult.RunActive;
        if (Branch == branch) return SkillTreeResult.Done;
        var old = Branch;
        forgotten = _learned.Keys.Where(id => old is not null && _skills[id].Section == old).Order(StringComparer.Ordinal).ToArray();
        foreach (var id in forgotten) Forget(id);
        Branch = branch;
        Revision++;
        return SkillTreeResult.Done;
    }

    /// <summary>
    /// The level went down to <paramref name="level"/>: the branch is kept only at the advanced level or above, so below it
    /// the branch is cleared and any of its skills still learned are forgotten with their points refunded. Returns whether
    /// it cleared a branch.
    /// </summary>
    public bool KeepBranchFor(int level)
    {
        if (Branch is not { } branch || level >= Data.AdvancedLevel) return false;
        foreach (var id in _learned.Keys.Where(id => _skills[id].Section == branch).ToArray()) Forget(id);
        Branch = null;
        Revision++;
        return true;
    }

    /// <summary>
    /// Replaces the whole record with a stored one (loading a character): <paramref name="branch"/> as stored, then each
    /// stored skill the tree can use is learned at its rank with its picks, and the points spent are what those ranks cost
    /// (a basic-set skill's rank 1 is free). A stored skill that doesn't fit the data (an unknown id, one listed twice, a
    /// branch skill outside <paramref name="branch"/>, a rank outside 1 to its max, or a pick that isn't one of its reached
    /// milestones' options, or a second pick for one milestone) is refused before any table is indexed and returned with the
    /// reason, for the caller to keep as stored. Basic-set skills not stored are learned at rank 1, as for a new character.
    /// With <paramref name="level"/> (a server loading a character), a skill whose tree entry needs a higher level is refused
    /// too, and so is a skill whose prerequisite isn't learned at its rank once the rest is restored (checked again until
    /// nothing more is refused, since refusing one can take another's prerequisite away); basic-set skills are always known.
    /// What the refused rows cost is held as <see cref="ReservedPoints"/>, so a row kept as stored can't have its points spent
    /// twice; a row in the branch not chosen holds nothing. A refused row of a known skill with a valid rank and picks is
    /// remembered for <see cref="RestoreKept"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="branch"/> is neither null nor a branch.</exception>
    public IReadOnlyList<(LearnedSkill Skill, string Reason)> Restore(SkillSection? branch, IEnumerable<LearnedSkill> stored, int? level = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (branch is { } b && b is not (SkillSection.BranchA or SkillSection.BranchB)) throw new ArgumentException($"{b} is not a branch", nameof(branch));
        _learned.Clear();
        _stamps.Clear();
        _reserved.Clear();
        _kept.Clear();
        PassivesChanged();
        PointsSpent = 0;
        Branch = branch;
        var refused = new List<(LearnedSkill, string)>();
        var restored = new Dictionary<string, LearnedSkill>(StringComparer.Ordinal);
        foreach (var skill in stored)
        {
            ArgumentNullException.ThrowIfNull(skill);
            if ((RestoreProblem(skill) ?? LevelProblem(skill, level)) is { } reason)
            {
                refused.Add((skill, reason));
                continue;
            }
            Learn(skill);
            restored[skill.SkillId] = skill;
            PointsSpent += Cost(skill);
        }
        foreach (var entry in Data.Entries)
            if (_skills[entry.SkillId].Role == SkillRole.BasicSet && !_learned.ContainsKey(entry.SkillId)) Learn(new LearnedSkill(entry.SkillId));
        if (level is not null)
        {
            for (var dropped = true; dropped;)
            {
                dropped = false;
                foreach (var (id, skill) in restored.OrderBy(r => r.Key, StringComparer.Ordinal).ToList())
                {
                    if (_skills[id].Role == SkillRole.BasicSet || _entries[id].Prerequisite is not { } pre || (Find(pre.SkillId)?.Rank ?? 0) >= pre.Rank) continue;
                    refused.Add((skill, $"its prerequisite {pre.SkillId} at rank {pre.Rank} isn't learned"));
                    restored.Remove(id);
                    _learned.Remove(id);
                    _stamps.Remove(id);
                    PointsSpent -= Cost(skill);
                    dropped = true;
                }
            }
            PassivesChanged();
        }
        foreach (var (skill, _) in refused)
        {
            // A row also restored (listed twice) isn't kept; an unknown id's rank counts as plain ranks.
            if (skill.SkillId is null || restored.ContainsKey(skill.SkillId)) continue;
            var known = _skills.TryGetValue(skill.SkillId, out var data);
            if (known && IsClosedForGood(data!.Section)) continue;
            if (known && ShapeProblem(skill, data!) is null) _kept.TryAdd(skill.SkillId, skill);
            var free = known && data!.Role == SkillRole.BasicSet ? 1 : 0;
            // A known skill can't cost more than its max rank; an unknown id's max isn't known.
            var rank = known ? Math.Min(skill.Rank, data!.MaxRank) : skill.Rank;
            var points = (int)Math.Min(MaxReserved, Math.Max(0L, (long)rank - free) * Data.PointsPerRank);
            _reserved[skill.SkillId] = Math.Max(points, _reserved.GetValueOrDefault(skill.SkillId));
        }
        Revision++;
        return refused;

        int Cost(LearnedSkill skill) => (_skills[skill.SkillId].Role == SkillRole.BasicSet ? skill.Rank - 1 : skill.Rank) * Data.PointsPerRank;
    }

    private string? LevelProblem(LearnedSkill skill, int? level) =>
        level is { } l && _entries[skill.SkillId].RequiredLevel is var needed && l < needed ? $"it needs level {needed}, above level {l}" : null;

    private string? RestoreProblem(LearnedSkill skill)
    {
        if (!_entries.ContainsKey(skill.SkillId)) return "the class's tree has no such skill";
        if (_learned.ContainsKey(skill.SkillId)) return "it is listed twice";
        var data = _skills[skill.SkillId];
        if (!IsSectionOpen(data.Section)) return $"it is in {data.Section}, which isn't the chosen branch";
        return ShapeProblem(skill, data);
    }

    private static string? ShapeProblem(LearnedSkill skill, SkillData data)
    {
        if (skill.Rank < 1 || skill.Rank > data.MaxRank) return $"rank {skill.Rank} must be 1 to {data.MaxRank}";
        var picked = new HashSet<int>();
        foreach (var modifier in skill.Modifiers)
        {
            if (modifier is null || data.FindModifier(modifier) is not { } found) return $"'{modifier}' is not one of its modifiers";
            if (found.Rank > skill.Rank) return $"'{modifier}' is picked at rank {found.Rank}, above rank {skill.Rank}";
            if (!picked.Add(found.Rank)) return $"two picks for its rank {found.Rank} milestone";
        }
        return null;
    }

    private void LearnBasicSet()
    {
        foreach (var entry in Data.Entries)
            if (_skills[entry.SkillId].Role == SkillRole.BasicSet) Learn(new LearnedSkill(entry.SkillId));
    }

    private void Learn(LearnedSkill learned)
    {
        if (!_stamps.ContainsKey(learned.SkillId)) _stamps[learned.SkillId] = ++_learnings;
        _learned[learned.SkillId] = learned;
    }

    private void Set(LearnedSkill learned)
    {
        Learn(learned);
        _resolved.Remove(learned.SkillId);
        if (_skills[learned.SkillId].IsPassive) PassivesChanged();
        Revision++;
    }

    /// <summary>A passive was learned, ranked or dropped: every skill's next snapshot takes the new totals.</summary>
    private void PassivesChanged()
    {
        _passives = null;
        _useEffects.Clear();
        _resolved.Clear();
    }

    private static SkillMilestone? MissingPickAt(SkillData skill, LearnedSkill learned)
    {
        var milestone = skill.Milestones.FirstOrDefault(m => m.Rank == learned.Rank);
        if (milestone is null) return null;
        return learned.Modifiers.Any(id => milestone.Options.Any(o => o.Id == id)) ? null : milestone;
    }
}
