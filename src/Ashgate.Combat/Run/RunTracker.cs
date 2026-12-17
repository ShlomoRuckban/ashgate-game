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
public sealed class PlayerRunStats(ulong playerId, int revivesPerRun)
{
    public ulong PlayerId { get; } = playerId;

    /// <summary>The highest combo reported for this run.</summary>
    public int MaxCombo { get; internal set; }

    /// <summary>Damage taken as a fraction of max HP (1.0 = one full bar).</summary>
    public double DamageTaken { get; internal set; }

    /// <summary>Revives used up: each death with a revive left uses one, whether or not the player comes back.</summary>
    public int RevivesUsed { get; internal set; }

    public int RevivesLeft { get; internal set; } = revivesPerRun;

    /// <summary>Died with a revive left and not revived yet.</summary>
    public bool IsDead { get; internal set; }

    /// <summary>Died with no revive left. An out player stays out for the rest of the run.</summary>
    public bool IsOut { get; internal set; }

    /// <summary>The world tick the player went out on (-1 while not out).</summary>
    public long OutTick { get; internal set; } = -1;

    /// <summary>The world tick of the latest accepted death, revive or out (-1 before any).</summary>
    public long LastLifeTick { get; internal set; } = -1;
}

/// <summary>
/// The one owner of a dungeon run's counts: per player max combo, damage taken,
/// revives used and left, dead and out, plus the clear time and the run's outcome.
/// It is fed from the run and player events with the world tick they happened on.
/// The run fails when every player is out, on the latest of their out ticks, and is
/// cleared when the final room is cleared; a clear on or before the failure's tick
/// still counts as a clear. Events for unknown players, before the start or after
/// the run's end tick are ignored. One player's deaths, revives and outs must come
/// in tick order; one older than the player's latest is refused.
/// </summary>
public sealed class RunTracker
{
    private readonly Dictionary<ulong, PlayerRunStats> _stats = [];
    private readonly List<PlayerRunStats> _players = [];

    public RunTracker(long startTick, IEnumerable<ulong> playerIds, int revivesPerRun)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(revivesPerRun);
        StartTick = startTick;
        RevivesPerRun = revivesPerRun;
        foreach (var id in playerIds)
        {
            if (_stats.ContainsKey(id)) throw new ArgumentException($"player {id} is listed twice", nameof(playerIds));
            var stats = new PlayerRunStats(id, revivesPerRun);
            _stats.Add(id, stats);
            _players.Add(stats);
        }
        if (_players.Count == 0) throw new ArgumentException("a run needs at least one player", nameof(playerIds));
    }

    /// <summary>The world tick the run started on.</summary>
    public long StartTick { get; }

    public int RevivesPerRun { get; }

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
    /// (the player's max HP when hit). Send the HP actually lost, so a killing blow
    /// counts only the HP that was left. Ignored unless both are finite and above 0,
    /// and for a player who is out (an out player's stats are frozen).
    /// </summary>
    public bool RecordDamage(ulong playerId, double amount, double maxHp, long worldTick)
    {
        if (!double.IsFinite(amount) || amount <= 0 || !double.IsFinite(maxHp) || maxHp <= 0) return false;
        if (!Accepts(playerId, worldTick, out var stats) || stats.IsOut) return false;
        stats.DamageTaken += amount / maxHp;
        return true;
    }

    /// <summary>
    /// The player's combo max (<c>ComboCounter.Max</c>). Keeps the highest reported; negatives are ignored.
    /// Ignored for a player who is out, except one who went out on a clear's own tick (a trade kill): their reports up to
    /// the tick after still count, so the finisher's combo isn't lost. Reports on or before the start tick are ignored, so a
    /// max from before the run's combo reset can't leak in. After a clear, a report on the tick after the end still counts:
    /// the finishing blow's combo may register a tick late.
    /// </summary>
    public bool RecordMaxCombo(ulong playerId, int maxCombo, long worldTick)
    {
        if (maxCombo < 0 || worldTick <= StartTick || !_stats.TryGetValue(playerId, out var stats)) return false;
        if (stats.IsOut && !(Outcome == RunOutcome.Cleared && stats.OutTick == EndTick && worldTick <= stats.OutTick + 1)) return false;
        var lastTick = Outcome switch
        {
            RunOutcome.Running => long.MaxValue,
            RunOutcome.Cleared => EndTick + 1,
            _ => EndTick,
        };
        if (worldTick > lastTick || maxCombo <= stats.MaxCombo) return false;
        stats.MaxCombo = maxCombo;
        return true;
    }

    /// <summary>
    /// A "died" event. With a revive left it uses one up and the player is dead until revived;
    /// with none left the player is out (see <see cref="RecordOut"/>). Refused for a player already dead or out.
    /// </summary>
    public bool RecordDied(ulong playerId, long worldTick)
    {
        if (!AcceptsLifeEvent(playerId, worldTick, out var stats) || stats.IsDead) return false;
        if (stats.RevivesLeft == 0)
        {
            GoOut(stats, worldTick);
            return true;
        }
        stats.RevivesUsed++;
        stats.RevivesLeft--;
        stats.IsDead = true;
        stats.LastLifeTick = worldTick;
        return true;
    }

    /// <summary>A "revived" event: brings a dead player back. Refused for a player who isn't dead.</summary>
    public bool RecordRevive(ulong playerId, long worldTick)
    {
        if (!AcceptsLifeEvent(playerId, worldTick, out var stats) || !stats.IsDead) return false;
        stats.IsDead = false;
        stats.LastLifeTick = worldTick;
        return true;
    }

    /// <summary>
    /// An "out" event, refused while the player has a revive left. When every player is
    /// out, a running run fails on the latest out tick.
    /// </summary>
    public bool RecordOut(ulong playerId, long worldTick)
    {
        if (!AcceptsLifeEvent(playerId, worldTick, out var stats) || stats.RevivesLeft > 0) return false;
        GoOut(stats, worldTick);
        return true;
    }

    /// <summary>The final room was cleared. A clear on or before a failure's tick replaces the failure.</summary>
    public bool RecordCleared(long worldTick)
    {
        if (worldTick < StartTick || Outcome == RunOutcome.Cleared) return false;
        if (Outcome == RunOutcome.Failed && worldTick > EndTick) return false;
        Outcome = RunOutcome.Cleared;
        EndTick = worldTick;
        return true;
    }

    /// <summary>
    /// The grade <paramref name="playerId"/> would get if the run ended on <paramref name="worldTick"/> (the HUD badge).
    /// Null once the run is over, or for an unknown player.
    /// </summary>
    public GradeReport? LiveGrade(ulong playerId, long worldTick, GradeTuning tuning) =>
        Outcome == RunOutcome.Running ? Report(playerId, ClearTimeTicks(worldTick), tuning) : null;

    /// <summary>
    /// The player's grade for a cleared run, also for a player who was out by then (from their stats when they went out).
    /// Null while running, after a failure, or for an unknown player.
    /// </summary>
    public GradeReport? FinalGrade(ulong playerId, GradeTuning tuning) =>
        Outcome == RunOutcome.Cleared ? Report(playerId, EndTick - StartTick, tuning) : null;

    /// <summary>
    /// True when the run is cleared and its final grades can no longer change on <paramref name="worldTick"/>:
    /// from EndTick + 2 on, since the finishing blow's combo still counts on EndTick + 1 and may come after other code that tick.
    /// </summary>
    public bool IsGradeFinal(long worldTick) => Outcome == RunOutcome.Cleared && worldTick >= EndTick + 2;

    private GradeReport? Report(ulong playerId, long clearTimeTicks, GradeTuning tuning) =>
        _stats.TryGetValue(playerId, out var s)
            ? GradeRules.Report(tuning, new GradeInput(clearTimeTicks, s.MaxCombo, s.DamageTaken, s.RevivesUsed))
            : null;

    private void GoOut(PlayerRunStats stats, long worldTick)
    {
        stats.IsDead = false;
        stats.IsOut = true;
        stats.OutTick = worldTick;
        stats.LastLifeTick = worldTick;
        if (Outcome != RunOutcome.Running || !_players.All(p => p.IsOut)) return;
        Outcome = RunOutcome.Failed;
        EndTick = _players.Max(p => p.OutTick);
    }

    /// <summary>
    /// Whether the run still counts <paramref name="playerId"/>'s events on <paramref name="worldTick"/>: the player is in
    /// it and the run is running, or it ended on or after that tick (the same rule as the run's other records).
    /// </summary>
    public bool CountsAt(ulong playerId, long worldTick) => Accepts(playerId, worldTick, out _);

    private bool AcceptsLifeEvent(ulong playerId, long worldTick, [NotNullWhen(true)] out PlayerRunStats? stats) =>
        Accepts(playerId, worldTick, out stats) && !stats.IsOut && worldTick >= stats.LastLifeTick;

    private bool Accepts(ulong playerId, long worldTick, [NotNullWhen(true)] out PlayerRunStats? stats)
    {
        if (!_stats.TryGetValue(playerId, out stats) || worldTick < StartTick) return false;
        return Outcome == RunOutcome.Running || worldTick <= EndTick;
    }
}
