namespace Ashgate.Combat.Run;

/// <summary>
/// The EXP one dungeon run gives each player: a cleared run gives the dungeon's base EXP times the
/// player's overall grade multiplier, a failed or unfinished run gives nothing. Each player can claim
/// it once; asking again returns 0. Create one per run.
/// </summary>
public sealed class RunExp
{
    private readonly GradeTuning _tuning;
    private readonly HashSet<ulong> _claimed = [];

    /// <param name="tuning">The dungeon's sanitized grade tuning.</param>
    public RunExp(GradeTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _tuning = tuning;
    }

    /// <summary>Base EXP times the multiplier, rounded to the nearest whole point (halves up); never below 0.</summary>
    public static int Amount(int baseExp, double multiplier)
    {
        if (baseExp <= 0 || !double.IsFinite(multiplier) || multiplier <= 0) return 0;
        var exp = Math.Round(baseExp * multiplier, MidpointRounding.AwayFromZero);
        return exp >= int.MaxValue ? int.MaxValue : (int)exp;
    }

    /// <summary>What a run with this outcome and overall grade gives, without claiming it.</summary>
    public int For(RunOutcome outcome, Grade overall) =>
        outcome == RunOutcome.Cleared ? Amount(_tuning.BaseExp, _tuning.RewardFor(overall).ExpMultiplier) : 0;

    public bool HasClaimed(ulong playerId) => _claimed.Contains(playerId);

    /// <summary>
    /// The player's EXP for the run, the first time it is asked for after a clear; 0 every other time.
    /// Asking while the run is running or after it failed returns 0 and claims nothing.
    /// </summary>
    public int Claim(ulong playerId, RunOutcome outcome, Grade overall)
    {
        if (outcome != RunOutcome.Cleared || !_claimed.Add(playerId)) return 0;
        return For(outcome, overall);
    }
}
