using Ashgate.Combat.Attacks;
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
/// down attack in its cancel window, a movement skill's halt skipping to its recovery, else its whole length). Duration: its length
/// plus every hit's hit-stop, since hit-stop holds the owner's clock while its own ticks run on. Distance: its lunge, its moves and
/// its share of the run speed. Spacing and duration are at least 1; bad distances are none.
/// </remarks>
public static class ActionTimings
{
    public static Dictionary<string, ActionTiming> Build(IEnumerable<AttackData> attacks, IEnumerable<SkillData> skills, MovementTuning movement)
    {
        var all = new Dictionary<string, ActionTiming>(StringComparer.Ordinal);
        foreach (var a in attacks) all.TryAdd(a.Id, Of(a, movement));
        foreach (var s in skills.Where(s => !s.IsPassive)) all.TryAdd(s.Id, Of(s, movement));
        return all;
    }

    public static ActionTiming Of(AttackData a, MovementTuning movement)
    {
        var spacing = a.TotalTicks;
        if (!a.ChainWindow.IsEmpty) spacing = Math.Min(spacing, a.ChainWindow.Start);
        if (!a.CancelWindow.IsEmpty && (a.CancelledBy & (AttackCancels.Skill | AttackCancels.DownAttack | AttackCancels.Slam)) != 0)
            spacing = Math.Min(spacing, a.CancelWindow.Start);
        return new ActionTiming(Ticks(spacing), Ticks(a.TotalTicks + Math.Max(a.HitStopTicks, 0)), Metres(a.LungeDistance) + Walked(a, movement));
    }

    public static ActionTiming Of(SkillData s, MovementTuning movement)
    {
        var f = s.Frames;
        var spacing = f.TotalTicks;
        if (s.CancelledByAttacks != SkillAttackCancels.None && !f.ChainWindow.IsEmpty) spacing = Math.Min(spacing, f.ChainWindow.Start);
        if (s.CancelInto.Count > 0 && !f.CancelWindow.IsEmpty) spacing = Math.Min(spacing, f.CancelWindow.Start);
        if (s.Role == SkillRole.Movement) spacing = Math.Min(spacing, f.StartupTicks + f.RecoveryTicks);
        var hitStop = s.Hits.Sum(h => Math.Max(h.HitStopTicks, 0)) + Math.Max(s.RunBlast?.HitStopTicks ?? 0, 0);
        var distance = Metres(f.LungeDistance) + s.Moves.Sum(m => Metres(m.Distance)) + Walked(f, movement);
        var motors = (s.HasRun ? ActionMotors.ChargeRun : ActionMotors.None) | (s.HoversInAir ? ActionMotors.Hover : ActionMotors.None);
        return new ActionTiming(Ticks(spacing), Ticks(f.TotalTicks + hitStop), distance, 0, motors);
    }

    // An attack that lets its user run at a share of the run speed covers that share for its whole length.
    private static float Walked(AttackData a, MovementTuning movement) =>
        Metres(a.MoveSpeedFactor) * Metres(movement.RunSpeed) * Math.Max(a.TotalTicks, 0) / MotionRules.TicksPerSecond;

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
