using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Skills;

/// <summary>
/// One hit of a skill under its attack id, <c>{skill}.h{n}</c> (<see cref="SkillData.HitDefinitions"/>): the same id at
/// every rank and pick. In <see cref="SkillData.HitDefinitions"/> it carries the hit as the data defines it (what the
/// resolver registers under the id, ADR 0004); in a <see cref="ResolvedSkill"/>, that use's numbers.
/// </summary>
public sealed record ResolvedSkillHit(string AttackId, SkillHit Hit, bool IsRunBlast = false)
{
    /// <summary>The hit as an <see cref="AttackSpec"/> under <see cref="AttackId"/>; a run blast's never adds to the combo.</summary>
    public AttackSpec Spec => Hit.ToSpec(AttackId) with { CountsForCombo = !IsRunBlast };
}

/// <summary>
/// One use of a skill (the use snapshot, ADR 0004): its rank's base data with the picks and the user's effects applied,
/// fixed from the moment the skill starts until that use ends. The MP cost and cooldown are paid from it, and its hits
/// give that use's damage and hitboxes. <see cref="Frames"/> has the modifiers' lunge; <see cref="CooldownTicks"/> is at
/// least the skill's length (0 for an ultimate).
/// </summary>
public sealed record ResolvedSkill(
    SkillData Data,
    int Rank,
    IReadOnlyList<string> Modifiers,
    AttackData Frames,
    IReadOnlyList<ResolvedSkillHit> Hits,
    int MpCost,
    int CooldownTicks)
{
    public string Id => Data.Id;

    private readonly int? _perfectGuardTicks;

    /// <summary>This use's perfect-guard window in ticks from its start: the data's, with the user's effects (passives).</summary>
    public int PerfectGuardTicks
    {
        get => _perfectGuardTicks ?? Data.PerfectGuardTicks;
        init => _perfectGuardTicks = value;
    }

    /// <summary>This use's run blast (<see cref="SkillData.RunBlast"/>) under its attack id, or null without a run. Not one of <see cref="Hits"/>.</summary>
    public ResolvedSkillHit? RunBlast { get; init; }

    /// <summary>A label for logs, problem lines and the overlay: <c>{skill}.r{rank}[.{modifier}...]</c>. Not an attack id.</summary>
    public string Name => $"{Data.Id}.r{Rank}" + string.Concat(Modifiers.Select(m => "." + m));

    public int TotalTicks => Frames.TotalTicks;

    /// <summary>
    /// The earliest tick a move with damage can follow the skill, with every hit dealt: its chain window's start when a basic attack may cancel it
    /// (<see cref="SkillData.CancelledByAttacks"/>), or
    /// its cancel window's start when it lists a skill in <see cref="SkillData.CancelInto"/> (<see cref="SkillFeel.Problems"/>
    /// keeps only targets that deal damage and aren't ultimates), else its length; never
    /// before the last hit's last live tick has passed. A dodge or the guard cancelling it deal nothing, so they don't
    /// count (the basic chain is measured the same way).
    /// </summary>
    public int ExitTicks
    {
        get
        {
            var exit = TotalTicks;
            if (!Frames.ChainWindow.IsEmpty && Data.CancelledByAttacks != SkillAttackCancels.None) exit = Math.Min(exit, Frames.ChainWindow.Start);
            if (!Frames.CancelWindow.IsEmpty && Data.CancelInto.Count > 0)
                exit = Math.Min(exit, Frames.CancelWindow.Start);
            var lastHit = Hits.Count == 0 ? 0 : Hits.Max(h => h.Hit.Window.End + 1);
            return Math.Max(exit, lastHit);
        }
    }

    /// <summary>Total damage of all hits on one target, if every hit lands.</summary>
    public int TotalDamage => Hits.Sum(h => h.Hit.Damage);

    /// <summary>The hit-stop every landed hit adds, in world ticks, if every hit lands.</summary>
    public int TotalHitStopTicks => Hits.Sum(h => h.Hit.HitStopTicks);

    /// <summary>True when one of the hits launches.</summary>
    public bool Launches => Hits.Any(h => h.Hit.Kind == AttackKind.Launcher);
}

/// <summary>
/// A skill a player has learned: its id, rank and chosen modifier ids. The record the skill tree, the skillbar
/// and the player keep; <see cref="Resolve"/> turns it into the data the game runs.
/// </summary>
public sealed class LearnedSkill : IEquatable<LearnedSkill>
{
    public LearnedSkill(string skillId, int rank = 1, IEnumerable<string>? modifiers = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillId);
        SkillId = skillId;
        Rank = rank;
        Modifiers = (modifiers ?? []).ToArray();
    }

    public string SkillId { get; }

    public int Rank { get; }

    /// <summary>The chosen modifier ids, at most one per reached milestone.</summary>
    public IReadOnlyList<string> Modifiers { get; }

    /// <summary>The skill resolved from <paramref name="data"/>; false with the reason when the record doesn't fit it.</summary>
    public bool TryResolve(SkillData data, out ResolvedSkill skill, out string reason) => TryResolve(data, null, out skill, out reason);

    /// <summary>One use resolved from <paramref name="data"/> with <paramref name="effects"/> (<see cref="SkillData.TryResolve(int, IReadOnlyCollection{string}, IReadOnlyList{SkillEffect}?, out ResolvedSkill, out string)"/>).</summary>
    public bool TryResolve(SkillData data, IReadOnlyList<SkillEffect>? effects, out ResolvedSkill skill, out string reason)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Id != SkillId)
        {
            skill = null!;
            reason = $"learned skill '{SkillId}' resolved against '{data.Id}'";
            return false;
        }
        return data.TryResolve(Rank, Modifiers.ToArray(), effects, out skill, out reason);
    }

    public LearnedSkill WithRank(int rank) => new(SkillId, rank, Modifiers);

    public LearnedSkill WithModifiers(IEnumerable<string> modifiers) => new(SkillId, Rank, modifiers);

    /// <summary>Same skill, rank and modifiers, whatever order the modifiers are in.</summary>
    public bool Equals(LearnedSkill? other) =>
        other is not null && SkillId == other.SkillId && Rank == other.Rank
        && Modifiers.Order(StringComparer.Ordinal).SequenceEqual(other.Modifiers.Order(StringComparer.Ordinal));

    public override bool Equals(object? obj) => Equals(obj as LearnedSkill);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(SkillId);
        hash.Add(Rank);
        foreach (var m in Modifiers.Order(StringComparer.Ordinal)) hash.Add(m);
        return hash.ToHashCode();
    }

    public override string ToString() => $"{SkillId} r{Rank}{string.Concat(Modifiers.Select(m => " " + m))}";
}
