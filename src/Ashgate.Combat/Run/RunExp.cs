namespace Ashgate.Combat.Run;

/// <summary>
/// The EXP one dungeon run gives each player: a cleared run gives the dungeon's base EXP times the
/// player's final overall grade multiplier, a failed or unfinished run gives nothing. Each player in the
/// run can claim it once, after the grade is final (<see cref="RunTracker.IsGradeFinal"/>); asking again
/// returns 0. Create one per run, with that run's tracker.
/// </summary>
public sealed class RunExp
{
    private readonly RunTracker _tracker;
    private readonly GradeTuning _tuning;
    private readonly Dictionary<ulong, int> _claimed = [];

    /// <param name="tracker">The run's tracker; the grade is read from it.</param>
    /// <param name="tuning">The dungeon's sanitized grade tuning.</param>
    public RunExp(RunTracker tracker, GradeTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(tuning);
        _tracker = tracker;
        _tuning = tuning;
    }

    /// <summary>Base EXP times the multiplier, rounded to the nearest whole point (halves up); never below 0.</summary>
    public static int Amount(int baseExp, double multiplier)
    {
        if (baseExp <= 0 || !double.IsFinite(multiplier) || multiplier <= 0) return 0;
        var exp = Math.Round(baseExp * multiplier, MidpointRounding.AwayFromZero);
        return exp >= int.MaxValue ? int.MaxValue : (int)exp;
    }

    /// <summary>
    /// The EXP <paramref name="playerId"/> gets for an enemy killed during <paramref name="run"/>: the enemy kind's
    /// <paramref name="killExp"/> while the run is still running and the player is in it (out players too), else 0.
    /// The final room's last kill comes before the clear that ends the run, so it counts.
    /// </summary>
    public static int ForKill(RunTracker? run, ulong playerId, int killExp)
    {
        if (run is not { Outcome: RunOutcome.Running } || killExp <= 0) return 0;
        return run.StatsOf(playerId) is null ? 0 : killExp;
    }

    public bool HasClaimed(ulong playerId) => _claimed.ContainsKey(playerId);

    /// <summary>What the player's claim paid, or null before they claimed.</summary>
    public int? ClaimedExp(ulong playerId) => _claimed.TryGetValue(playerId, out var exp) ? exp : null;

    /// <summary>
    /// The player's EXP for the run, the first time it is asked for once the grade is final on
    /// <paramref name="worldTick"/>; 0 every other time. Asking before that (running, failed, or the grade
    /// still open) returns 0 and claims nothing. A player not in the run gets 0.
    /// </summary>
    public int Claim(ulong playerId, long worldTick)
    {
        if (!_tracker.IsGradeFinal(worldTick) || _claimed.ContainsKey(playerId)) return 0;
        var grade = _tracker.FinalGrade(playerId, _tuning);
        if (grade is null) return 0;
        var exp = Amount(_tuning.BaseExp, grade.Reward.ExpMultiplier);
        _claimed.Add(playerId, exp);
        return exp;
    }
}
