using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Motion;

/// <summary>
/// The dungeon's action lookup for <see cref="DungeonMotion"/>: each basic attack's and skill's <see cref="ActionTiming"/> from its
/// frame data, by the id a report names (the attack's id, or the skill's).
/// </summary>
/// <remarks>
/// Spacing: the soonest the frame data lets any attack or skill start after this one (a chain step at its chain window, a skill or
/// down attack in its cancel window, a movement skill's halt skipping to its recovery, the slam landing, else its whole length).
/// Duration: its length plus every hit's hit-stop, since hit-stop holds the owner's clock while its own ticks run on, plus the
/// hit-stop allowance for the freezes it takes or repeats. Distance: its lunge, its moves and its share of the run speed. A skill
/// takes the widest of every rank, pick set and rune copy (the use that runs is one of them). Spacing and duration are at least 1;
/// bad distances are none.
/// </remarks>
public static class ActionTimings
{
    /// <param name="slam">The air slam: it goes to its recovery on the tick it lands, so its drop may end at once.</param>
    /// <param name="skills">Each skill's data and every rune copy of it (<c>RuneSkills</c>), under the skill's id.</param>
    public static Dictionary<string, ActionTiming> Build(IEnumerable<AttackData> attacks, AttackData? slam, IEnumerable<SkillData> skills,
        MovementTuning movement, int hitStopAllowanceTicks = HitReaction.MaxHitStopTicks)
    {
        var all = new Dictionary<string, ActionTiming>(StringComparer.Ordinal);
        foreach (var a in attacks) all.TryAdd(a.Id, Of(a, movement, hitStopAllowanceTicks));
        if (slam is not null) all[slam.Id] = OfSlam(slam, movement, hitStopAllowanceTicks);
        foreach (var s in skills.Where(s => !s.IsPassive))
        {
            var timing = Of(s, movement, hitStopAllowanceTicks);
            all[s.Id] = all.TryGetValue(s.Id, out var known) ? Widest(known, timing) : timing;
        }
        return all;
    }

    public static ActionTiming Of(AttackData a, MovementTuning movement, int hitStopAllowanceTicks = HitReaction.MaxHitStopTicks)
    {
        var spacing = a.TotalTicks;
        if (!a.ChainWindow.IsEmpty) spacing = Math.Min(spacing, a.ChainWindow.Start);
        if (!a.CancelWindow.IsEmpty && (a.CancelledBy & (AttackCancels.Skill | AttackCancels.DownAttack | AttackCancels.Slam)) != 0)
            spacing = Math.Min(spacing, a.CancelWindow.Start);
        return new ActionTiming(Ticks(spacing), Ticks(a.TotalTicks + Math.Max(a.HitStopTicks, 0) + Allowance(hitStopAllowanceTicks)),
            Metres(a.LungeDistance) + Walked(a, movement));
    }

    /// <summary>The slam: landing skips the rest of its drop, on its first tick at the soonest (on an enemy), so its spacing is its recovery after that tick.</summary>
    public static ActionTiming OfSlam(AttackData slam, MovementTuning movement, int hitStopAllowanceTicks = HitReaction.MaxHitStopTicks) =>
        Of(slam, movement, hitStopAllowanceTicks) with { SpacingTicks = Ticks(Math.Min(slam.TotalTicks, 1 + Math.Max(slam.RecoveryTicks, 0))) };

    public static ActionTiming Of(SkillData s, MovementTuning movement, int hitStopAllowanceTicks = HitReaction.MaxHitStopTicks)
    {
        var f = s.Frames;
        var spacing = f.TotalTicks;
        if (s.CancelledByAttacks != SkillAttackCancels.None && !f.ChainWindow.IsEmpty) spacing = Math.Min(spacing, f.ChainWindow.Start);
        if (s.CancelInto.Count > 0 && !f.CancelWindow.IsEmpty) spacing = Math.Min(spacing, f.CancelWindow.Start);
        if (s.Role == SkillRole.Movement) spacing = Math.Min(spacing, f.StartupTicks + f.RecoveryTicks);
        var moves = s.Moves.Sum(m => Metres(m.Distance));
        var duration = 0;
        var distance = 0f;
        foreach (var use in s.AllVariants())
        {
            var hitStop = use.Hits.Sum(h => Math.Max(h.Hit.HitStopTicks, 0)) + Math.Max(use.RunBlast?.Hit.HitStopTicks ?? 0, 0);
            duration = Math.Max(duration, use.TotalTicks + hitStop);
            distance = Math.Max(distance, Metres(use.Frames.LungeDistance) + moves + Walked(use.Frames, movement));
        }
        var motors = (s.HasRun ? ActionMotors.ChargeRun : ActionMotors.None) | (s.HoversInAir ? ActionMotors.Hover : ActionMotors.None);
        return new ActionTiming(Ticks(spacing), Ticks(duration + Allowance(hitStopAllowanceTicks)), distance, 0, motors);
    }

    private static ActionTiming Widest(ActionTiming a, ActionTiming b) => new(Math.Min(a.SpacingTicks, b.SpacingTicks),
        Math.Max(a.DurationTicks, b.DurationTicks), Math.Max(a.Distance, b.Distance), Math.Max(a.Rise, b.Rise), a.Motors | b.Motors);

    // An attack that lets its user run at a share of the run speed covers that share for its whole length.
    private static float Walked(AttackData a, MovementTuning movement) =>
        Metres(a.MoveSpeedFactor) * Metres(movement.RunSpeed) * Math.Max(a.TotalTicks, 0) / MotionRules.TicksPerSecond;

    private static int Allowance(int ticks) => Math.Max(ticks, 0);

    private static int Ticks(int ticks) => Math.Max(ticks, 1);

    private static float Metres(float value) => float.IsFinite(value) && value > 0 ? value : 0;
}

/// <summary>What a dungeon report names of its owner's motor (question 1, answer (B)): the motor state behind its speed cap.</summary>
public static class ReportKinds
{
    /// <param name="running">A movement skill's run (the shield charge's held second phase).</param>
    /// <param name="hovering">A skill holding the user's height in the air.</param>
    public static MotorKind KindOf(MotorState state, bool holstered, bool running, bool hovering) => state switch
    {
        MotorState.Dead or MotorState.KnockedDown or MotorState.GettingUp => MotorKind.Other,
        MotorState.Flinching => MotorKind.Knockback,
        MotorState.Dodging => MotorKind.Dodge,
        MotorState.Attacking => running ? MotorKind.ChargeRun : hovering ? MotorKind.Hover : MotorKind.Attack,
        MotorState.Airborne => MotorKind.Air,
        _ => holstered ? MotorKind.Sprint : MotorKind.Walk,
    };
}
