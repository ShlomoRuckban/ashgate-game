using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Skills;

/// <summary>
/// One hit of a resolved skill under its own attack id: <c>{skill}.r{rank}[.{modifier}...].h{n}</c>, modifiers in
/// milestone order, n from 1. Each rank and set of picks has its own ids, so one id always stands for one set
/// of data (ADR 0004) and no per-player scaling goes into <see cref="AttackSpec"/>.
/// </summary>
public sealed record ResolvedSkillHit(string AttackId, SkillHit Hit)
{
    /// <summary>The spec the resolver registers under <see cref="AttackId"/>.</summary>
    public AttackSpec Spec => Hit.ToSpec(AttackId);
}

/// <summary>
/// A skill at one rank with its picks applied: what the game runs. <see cref="Frames"/> has the modifiers' lunge;
/// <see cref="CooldownTicks"/> is at least the skill's length (0 for an ultimate).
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

    /// <summary>The start of every hit's attack id: <c>{skill}.r{rank}[.{modifier}...]</c>.</summary>
    public string Name => NameOf(Data.Id, Rank, Modifiers);

    internal static string NameOf(string skillId, int rank, IEnumerable<string> modifiers) =>
        $"{skillId}.r{rank}" + string.Concat(modifiers.Select(m => "." + m));

    public int TotalTicks => Frames.TotalTicks;

    /// <summary>
    /// The earliest tick a move with damage can follow the skill, with every hit dealt: its chain window's start, or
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
            if (!Frames.ChainWindow.IsEmpty) exit = Math.Min(exit, Frames.ChainWindow.Start);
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
    public bool TryResolve(SkillData data, out ResolvedSkill skill, out string reason)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Id != SkillId)
        {
            skill = null!;
            reason = $"learned skill '{SkillId}' resolved against '{data.Id}'";
            return false;
        }
        return data.TryResolve(Rank, Modifiers.ToArray(), out skill, out reason);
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
