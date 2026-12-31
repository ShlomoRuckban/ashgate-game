using Ashgate.Combat.Damage;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Hits;

/// <summary>
/// The dungeon server's numbers for claims and activations (plan M8.6d), engine-free; part 2 loads them from data. Each default is
/// an estimate from the data named on it. <see cref="Sanitized"/> puts a value out of range back at its default, with one line per
/// fix. The hold and the history's length are <see cref="Motion.MotionTuning"/>'s (the one view-lag number).
/// </summary>
public sealed record HitTuning
{
    /// <summary>The owner's hit-stop an activation may outlast its data by, in own ticks (<see cref="HitReaction.MaxHitStopTicks"/>).</summary>
    public int HitStopAllowanceTicks { get; init; } = HitReaction.MaxHitStopTicks;

    /// <summary>Own ticks of slack on an activation's window, for the client's slew of its own tick.</summary>
    public int WindowSlackTicks { get; init; } = 2;

    /// <summary>
    /// Server ticks an activation its owner never closed stays open past its window and the hold, for claims re-sent after a lost
    /// packet (reliable delivery re-sends after about a round trip or more; estimate, unmeasured).
    /// </summary>
    public int ResendAllowanceTicks { get; init; } = 30;

    /// <summary>
    /// The reach a claim may have from the attacker's pose to the target's when the action's data names none: the largest hitbox
    /// reach (6 m) plus half the largest hitbox (4 m, config/skill_limits.tres) plus a body radius (1 m).
    /// </summary>
    public float DefaultReach { get; init; } = 11f;

    /// <summary>Metres a claim may reach past its action's reach (the target's interpolated pose on the client against the server's).</summary>
    public float ReachSlack { get; init; } = 1.5f;

    /// <summary>The most claims one player may have waiting; a claim past it is dropped.</summary>
    public int MaxWaitingClaims { get; init; } = 64;

    /// <summary>Server ticks between two drop lines; the drops in between are counted on the next line.</summary>
    public int LogIntervalTicks { get; init; } = 60;

    public HitTuning Sanitized(out List<string> problems)
    {
        var d = new HitTuning();
        var found = new List<string>();

        int Ticks(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        float Metres(float value, float min, float max, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var result = new HitTuning
        {
            HitStopAllowanceTicks = Ticks(HitStopAllowanceTicks, 0, 600, d.HitStopAllowanceTicks, nameof(HitStopAllowanceTicks)),
            WindowSlackTicks = Ticks(WindowSlackTicks, 0, 60, d.WindowSlackTicks, nameof(WindowSlackTicks)),
            ResendAllowanceTicks = Ticks(ResendAllowanceTicks, 0, 600, d.ResendAllowanceTicks, nameof(ResendAllowanceTicks)),
            DefaultReach = Metres(DefaultReach, 0.1f, 100, d.DefaultReach, nameof(DefaultReach)),
            ReachSlack = Metres(ReachSlack, 0, 10, d.ReachSlack, nameof(ReachSlack)),
            MaxWaitingClaims = Ticks(MaxWaitingClaims, 1, 4096, d.MaxWaitingClaims, nameof(MaxWaitingClaims)),
            LogIntervalTicks = Ticks(LogIntervalTicks, 1, 60 * 60, d.LogIntervalTicks, nameof(LogIntervalTicks)),
        };
        problems = found;
        return result;
    }
}

/// <summary>
/// What an attack or skill start opens, from the server's own data (never from a client): the attack id of each hit by its index
/// (a skill's hits, a run's blasts; at most <see cref="HitWire.MaxHits"/>), the own ticks from the start to its last hit's end, and
/// the metres from the attacker's pose a claim may reach (null: <see cref="HitTuning.DefaultReach"/>). <see cref="OutlivesLaterStarts"/>
/// keeps its hits claimable after the player's next start (a hit that isn't the player's own swing, such as a zone or a projectile it
/// leaves behind); without it a later start ends them.
/// </summary>
public sealed record ActionHits(IReadOnlyList<string> AttackIds, int LengthTicks, float? Reach = null, bool OutlivesLaterStarts = false);
