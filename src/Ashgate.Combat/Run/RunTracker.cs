using System.Diagnostics.CodeAnalysis;

namespace Ashgate.Combat.Run;

/// <summary>Where a dungeon run stands.</summary>
public enum RunOutcome
{
    Running,

    /// <summary>The final room was cleared.</summary>
    Cleared,

    /// <summary>Every player in the run is out. No grade.</summary>
    Failed,
}

/// <summary>One player's counts in a run.</summary>
public sealed class PlayerRunStats(ulong playerId)
{
    public ulong PlayerId { get; } = playerId;

    /// <summary>The highest combo reported for this run.</summary>
    public int MaxCombo { get; internal set; }

    /// <summary>Damage taken as a fraction of max HP (1.0 = one full bar).</summary>
    public double DamageTaken { get; internal set; }

    public int RevivesUsed { get; internal set; }

    /// <summary>Died with no revive left. An out player stays out for the rest of the run.</summary>
    public bool IsOut { get; internal set; }

    /// <summary>The world tick the player went out on (-1 while not out).</summary>
    public long OutTick { get; internal set; } = -1;
}

/// <summary>
/// The one owner of a dungeon run's counts: per player max combo, damage taken,
/// revives used and who is out, plus the clear time and the run's outcome. It is
/// fed from the run and player events with the world tick they happened on.
/// The run fails when every player is out and is cleared when the final room is
/// cleared; a clear on the same world tick as the failure still counts as a clear.
/// Events for unknown players, before the start or after the run's end tick are ignored.
/// </summary>
public sealed class RunTracker
{
    private readonly Dictionary<ulong, PlayerRunStats> _stats = [];
    private readonly List<PlayerRunStats> _players = [];

    public RunTracker(long startTick, IEnumerable<ulong> playerIds)
    {
        StartTick = startTick;
        foreach (var id in playerIds)
        {
            if (_stats.ContainsKey(id)) throw new ArgumentException($"player {id} is listed twice", nameof(playerIds));
            var stats = new PlayerRunStats(id);
            _stats.Add(id, stats);
            _players.Add(stats);
        }
        if (_players.Count == 0) throw new ArgumentException("a run needs at least one player", nameof(playerIds));
    }

    /// <summary>The world tick the run started on.</summary>
    public long StartTick { get; }

    public RunOutcome Outcome { get; private set; } = RunOutcome.Running;

    /// <summary>The world tick the run ended on (-1 while running).</summary>
    public long EndTick { get; private set; } = -1;

    public IReadOnlyList<PlayerRunStats> Players => _players;

    public PlayerRunStats? StatsOf(ulong playerId) => _stats.GetValueOrDefault(playerId);

    /// <summary>World ticks from the start to <paramref name="worldTick"/>, frozen at the end tick once the run is over.</summary>
    public long ClearTimeTicks(long worldTick)
    {
        var until = Outcome == RunOutcome.Running ? worldTick : Math.Min(worldTick, EndTick);
        return Math.Max(0, until - StartTick);
    }

    /// <summary>
    /// A "damage taken" event: adds <paramref name="amount"/> / <paramref name="maxHp"/>
    /// (the player's max HP when hit). Ignored unless both are finite and above 0.
    /// </summary>
    public bool RecordDamage(ulong playerId, double amount, double maxHp, long worldTick)
    {
        if (!double.IsFinite(amount) || amount <= 0 || !double.IsFinite(maxHp) || maxHp <= 0) return false;
        if (!Accepts(playerId, worldTick, out var stats)) return false;
        stats.DamageTaken += amount / maxHp;
        return true;
    }

    /// <summary>The player's combo max (<c>ComboCounter.Max</c>). Keeps the highest reported; negatives are ignored.</summary>
    public bool RecordMaxCombo(ulong playerId, int maxCombo, long worldTick)
    {
        if (maxCombo < 0 || !Accepts(playerId, worldTick, out var stats)) return false;
        if (maxCombo <= stats.MaxCombo) return false;
        stats.MaxCombo = maxCombo;
        return true;
    }

    /// <summary>A "revived" event: one revive used. Ignored for a player who is out.</summary>
    public bool RecordRevive(ulong playerId, long worldTick)
    {
        if (!Accepts(playerId, worldTick, out var stats) || stats.IsOut) return false;
        stats.RevivesUsed++;
        return true;
    }

    /// <summary>An "out" event. When every player is out, a running run fails on this tick.</summary>
    public bool RecordOut(ulong playerId, long worldTick)
    {
        if (!Accepts(playerId, worldTick, out var stats) || stats.IsOut) return false;
        stats.IsOut = true;
        stats.OutTick = worldTick;
        if (Outcome == RunOutcome.Running && _players.All(p => p.IsOut))
        {
            Outcome = RunOutcome.Failed;
            EndTick = worldTick;
        }
        return true;
    }

    /// <summary>The final room was cleared. Also turns a failure on the same tick into a clear.</summary>
    public bool RecordCleared(long worldTick)
    {
        if (worldTick < StartTick || Outcome == RunOutcome.Cleared) return false;
        if (Outcome == RunOutcome.Failed && worldTick > EndTick) return false;
        Outcome = RunOutcome.Cleared;
        EndTick = worldTick;
        return true;
    }

    /// <summary>The grade <paramref name="playerId"/> would get if the run ended on <paramref name="worldTick"/> (the HUD badge).</summary>
    public GradeReport? LiveGrade(ulong playerId, long worldTick, GradeTuning tuning) =>
        _stats.TryGetValue(playerId, out var stats) ? GradeRules.Report(tuning, InputOf(stats, ClearTimeTicks(worldTick))) : null;

    /// <summary>The player's grade for a cleared run; null while running, after a failure, or for an unknown player.</summary>
    public GradeReport? FinalGrade(ulong playerId, GradeTuning tuning) =>
        Outcome == RunOutcome.Cleared ? LiveGrade(playerId, EndTick, tuning) : null;

    private static GradeInput InputOf(PlayerRunStats s, long clearTimeTicks) =>
        new(clearTimeTicks, s.MaxCombo, s.DamageTaken, s.RevivesUsed);

    private bool Accepts(ulong playerId, long worldTick, [NotNullWhen(true)] out PlayerRunStats? stats)
    {
        if (!_stats.TryGetValue(playerId, out stats) || worldTick < StartTick) return false;
        return Outcome == RunOutcome.Running || worldTick <= EndTick;
    }
}
