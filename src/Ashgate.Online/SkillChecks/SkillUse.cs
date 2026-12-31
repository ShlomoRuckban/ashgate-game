using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;

namespace Ashgate.Online.SkillChecks;

/// <summary>
/// One skill use the dungeon server took: the skill's use snapshot built from the server's record (ADR 0004), the owner's own tick
/// it started on (after the clamp), whether it got its perfect-guard window from the fresh-press budget, and what it paid (MP, the
/// cooldown it started), so a rollback can give them back (<see cref="ServerSkills.Refund"/>).
/// </summary>
public sealed class SkillUse
{
    internal SkillUse(ResolvedSkill skill, long startTick, bool perfectGuard, int mpPaid, long? cooldownReadyAt)
    {
        Skill = skill;
        StartTick = startTick;
        PerfectGuard = perfectGuard;
        MpPaid = mpPaid;
        CooldownReadyAt = cooldownReadyAt;
    }

    /// <summary>The use snapshot: fixed from the start until the use ends.</summary>
    public ResolvedSkill Skill { get; }

    public string SkillId => Skill.Id;

    /// <summary>The own tick the use started on (the skill's tick 0, <c>SkillStartTick</c> in solo).</summary>
    public long StartTick { get; }

    /// <summary>The fresh-press budget allowed this use's perfect-guard window (only a skill with one asks).</summary>
    public bool PerfectGuard { get; }

    public int MpPaid { get; }

    /// <summary>The gap tick its cooldown ends on (its start's gap tick plus the cooldown), or null without one (an ultimate).</summary>
    public long? CooldownReadyAt { get; }

    /// <summary>The own tick something ended it on before its length ran out (a later start, a forced state, a hit), or null.</summary>
    public long? EndedTick { get; internal set; }

    /// <summary>Its ultimate's first active tick emptied the gauge (and started its buff).</summary>
    public bool FiredWrath { get; internal set; }

    /// <summary>
    /// The player's own action ended its ultimate in the startup and emptied the gauge; an earlier stop by something else or a
    /// rollback found later gives the gauge back.
    /// </summary>
    public bool CancelledByOwnAction { get; internal set; }

    /// <summary>Given back by a rollback: it never ran.</summary>
    public bool Refunded { get; internal set; }

    /// <summary>
    /// The skill's own tick on own tick <paramref name="tick"/> (0 on its start), or null when it doesn't run then: before its start,
    /// from the tick something ended it, past its length, or refunded. <paramref name="frozenTicks"/> are the owner's hit-stop ticks
    /// since the start, which hold the skill's clock while own ticks go on.
    /// </summary>
    public int? SkillTickAt(long tick, int frozenTicks = 0)
    {
        if (Refunded || tick < StartTick || tick >= (EndedTick ?? long.MaxValue)) return null;
        var skillTick = tick - StartTick - Math.Max(frozenTicks, 0);
        return skillTick >= 0 && skillTick < Math.Max(Skill.TotalTicks, 1) ? (int)skillTick : null;
    }

    /// <summary>
    /// The skill guard the hit resolver sees on own tick <paramref name="tick"/> (as solo's <c>CharacterMotor.GuardFor</c> gives it
    /// while the Guard (Q) is down): inside the skill's guard window, a guard that holds orange attacks too, with this use's
    /// perfect-guard window from its start when the fresh-press budget allowed it; null outside. <paramref name="frozenTicks"/> are
    /// the owner's hit-stop ticks since the start, which hold the skill's own clock while own ticks go on.
    /// </summary>
    public GuardSnapshot? GuardAt(long tick, float arcDegrees, int frozenTicks = 0)
    {
        if (SkillTickAt(tick, frozenTicks) is not { } skillTick || !Skill.Data.GuardWindow.Contains(skillTick)) return null;
        return new GuardSnapshot(StartTick, PerfectGuard ? Skill.PerfectGuardTicks : 0, arcDegrees, HoldsGuardBreak: true);
    }
}
