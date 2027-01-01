using Ashgate.Online.Protocol;

namespace Ashgate.Online.Presence;

/// <summary>What the town did with a pose report.</summary>
public enum ReportOutcome
{
    Taken,

    /// <summary>Taken, cut back to the speed caps.</summary>
    Clamped,

    /// <summary>Not newer than the last report taken from the player (a late or repeated packet).</summary>
    Stale,

    /// <summary>The sender has no player in town (not joined yet, or leaving).</summary>
    NotInTown,
}

/// <summary>A message for one connection: <see cref="PeerId"/> is the town's peer id of the player it goes to.</summary>
public readonly record struct PresenceSend(int PeerId, IMessage Message);

/// <summary>
/// The town's copy of every player's pose (engine-free; a dungeon process keeps its own the same way). Each joined player's client reports its own pose every tick
/// (<see cref="Report"/>); the town holds each report to the speed caps, keeps the result as the player's pose, and every
/// <see cref="PresenceTuning.SnapshotIntervalTicks"/> sends each player that has reported the others within its view range
/// (<see cref="Update"/>): <see cref="PlayerShownMessage"/> for one coming into view, <see cref="PlayerHiddenMessage"/> for one
/// gone (left the town or out of range), then a <see cref="TownSnapshotMessage"/> of the poses. Cost per snapshot tick: one
/// distance per pair of players (256 for 16, estimate, unmeasured on its own; the cost scenario measures the whole update).
/// </summary>
public sealed class TownPresence
{
    private sealed class Player(long id, int peerId, string name, PresencePose pose, long tick)
    {
        public long Id { get; } = id;
        public int PeerId { get; set; } = peerId;
        public string Name { get; set; } = name;
        public PresencePose Pose { get; set; } = pose;
        public uint LastSequence { get; set; }
        public long LastReportTick { get; set; } = tick;

        /// <summary>Server ticks of movement not yet claimed by a report.</summary>
        public double TickBudget { get; set; }

        /// <summary>Metres of <see cref="PresenceTuning.SlackDistance"/> not yet spent.</summary>
        public float SlackBank { get; set; }
        public ReportedInput? LastInput { get; set; }

        /// <summary>A dodge taken, and no report on the ground since: its air moves may carry the dodge's speed.</summary>
        public bool CarriesDodge { get; set; }

        /// <summary>The dodge it carries went into the air (off a ledge).</summary>
        public bool DodgeInAir { get; set; }

        /// <summary>Until this server tick a landing still carries the dodge's speed while the ground brakes it.</summary>
        public long CarryEndsTick { get; set; } = long.MinValue;
        public long Clamps { get; set; }
        public long ClampsSinceLine { get; set; }
        public long? LastLineTick { get; set; }
        public HashSet<long> Shown { get; } = [];

        /// <summary>Players shown to this one that joined again since: hidden at the next snapshot, then shown afresh.</summary>
        public HashSet<long> Rejoined { get; } = [];
    }

    public const string ClampLine = "moved over its speed cap";

    private readonly Dictionary<long, Player> _players = [];
    private readonly PresenceTuning _tuning;
    private readonly PresencePose _spawn;
    private readonly Action<string> _log;
    private long? _lastSnapshotTick;

    /// <param name="spawn">Where a joining player starts (the town scene's spawn point): its first report is judged from there.</param>
    public TownPresence(PresenceTuning tuning, PresencePose spawn, Action<string> log)
    {
        _tuning = tuning.Sanitized(out _);
        _spawn = spawn;
        _log = log;
    }

    public PresenceTuning Tuning => _tuning;

    public int Count => _players.Count;

    /// <summary>Reports cut back to the caps so far, all players.</summary>
    public long Clamps { get; private set; }

    /// <summary>Reports ignored as stale so far.</summary>
    public long StaleReports { get; private set; }

    /// <summary>Snapshots sent so far.</summary>
    public long SnapshotsSent { get; private set; }

    public PresencePose? PoseOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Pose : null;

    public long ClampsOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Clamps : 0;

    /// <summary>The sequence number of the player's last report taken (0 before its first since the join), or null when it isn't here.</summary>
    public uint? LastSequenceOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.LastSequence : null;

    /// <summary>The input frame of the player's last report taken, or null.</summary>
    public ReportedInput? InputOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.LastInput : null;

    /// <summary>
    /// A player joined on <paramref name="peerId"/> (or a newer join took the player over): it starts at <paramref name="at"/>
    /// (the spawn point when null) with no report taken, as its client does.
    /// </summary>
    public void Join(long playerId, int peerId, string name, long tick, PresencePose? at = null)
    {
        var start = at ?? _spawn;
        if (_players.TryGetValue(playerId, out var known))
        {
            known.PeerId = peerId;
            known.Name = name;
            known.Pose = start;
            known.LastSequence = 0;
            known.LastReportTick = tick;
            known.TickBudget = 0;
            known.SlackBank = 0;
            known.LastInput = null;
            known.CarriesDodge = false;
            known.DodgeInAir = false;
            known.CarryEndsTick = long.MinValue;
            known.Shown.Clear();
            known.Rejoined.Clear();
            // The others' clients still hold its old pose: hidden and shown again, they start a new track at the start.
            foreach (var other in _players.Values)
                if (other.Id != playerId && other.Shown.Remove(playerId)) other.Rejoined.Add(playerId);
            return;
        }
        _players[playerId] = new Player(playerId, peerId, name, start, tick);
    }

    /// <summary>The player left the town: the others are told at the next snapshot tick.</summary>
    public void Leave(long playerId) => _players.Remove(playerId);

    /// <summary>
    /// Puts a player at <paramref name="pose"/> at once, as the town decides (no report judged; the scenarios' routine uses it);
    /// later reports are judged from there. False when the player isn't in town.
    /// </summary>
    public bool Place(long playerId, PresencePose pose)
    {
        if (!_players.TryGetValue(playerId, out var p)) return false;
        p.Pose = pose;
        return true;
    }

    /// <summary>
    /// The player's pose from report <paramref name="sequence"/> that its server judged elsewhere (the dungeon's movement limits): held as
    /// is, and the report counts as heard, so its client is sent the others from the next snapshot tick. False when the player isn't here.
    /// </summary>
    public bool Taken(long playerId, PresencePose pose, uint sequence, long tick)
    {
        if (!_players.TryGetValue(playerId, out var p)) return false;
        p.Pose = pose;
        p.LastSequence = Math.Max(p.LastSequence, sequence);
        p.LastReportTick = tick;
        return true;
    }

    /// <summary>Takes a report from <paramref name="playerId"/>'s client at server tick <paramref name="tick"/>.</summary>
    public ReportOutcome Report(long playerId, PoseReportMessage report, long tick)
    {
        if (!_players.TryGetValue(playerId, out var p)) return ReportOutcome.NotInTown;
        if (report.Sequence <= p.LastSequence)
        {
            StaleReports++;
            return ReportOutcome.Stale;
        }
        // A report moves the player for the ticks its sequence gap claims (lost reports), at most the unclaimed ticks the server's
        // time refilled (a little faster than it passes): a client stepping faster than the server, or skipping numbers, gets
        // little more distance than the server's time allows.
        int ticks;
        if (p.LastSequence == 0)
        {
            ticks = _tuning.MaxGapTicks;
            p.TickBudget = _tuning.ArrivalJitterTicks;
            p.SlackBank = _tuning.SlackDistance;
        }
        else
        {
            var budget = Math.Min(p.TickBudget + Math.Max(tick - p.LastReportTick, 0) * (double)_tuning.BudgetRefillRate, _tuning.MaxGapTicks);
            ticks = (int)Math.Min(report.Sequence - (long)p.LastSequence, Math.Floor(budget));
            p.TickBudget = budget - ticks;
            p.SlackBank = Math.Min(p.SlackBank + Math.Max(tick - p.LastReportTick, 0) * _tuning.SlackDistance / PresenceRules.TicksPerSecond,
                _tuning.SlackDistance);
        }
        // A dodge off a ledge keeps its speed in the air and into the landing, so those moves are held to the dodge's cap.
        var check = PresenceRules.Check(p.Pose, report.Pose, ticks, _tuning, p.SlackBank, p.CarriesDodge || tick < p.CarryEndsTick);
        CarryDodge(p, report.Pose.State, tick);
        p.SlackBank -= check.SlackUsed;
        p.Pose = check.Pose;
        p.LastSequence = report.Sequence;
        p.LastReportTick = tick;
        p.LastInput = report.Input;
        if (!check.Clamped) return ReportOutcome.Taken;
        Clamps++;
        p.Clamps++;
        p.ClampsSinceLine++;
        if (p.LastLineTick is not { } last || tick - last >= _tuning.ClampLogIntervalTicks)
        {
            _log($"player {p.Id} {ClampLine} ({(check.Vertical ? "vertical" : report.Pose.State.ToString())}: {check.Speed:0.0} m/s, cap {check.Cap:0.0}); "
                + $"clamped {p.ClampsSinceLine} reports since the last line, {p.Clamps} in all");
            p.LastLineTick = tick;
            p.ClampsSinceLine = 0;
        }
        return ReportOutcome.Clamped;
    }

    private void CarryDodge(Player p, PoseState state, long tick)
    {
        switch (state)
        {
            case PoseState.Dodging:
                p.CarriesDodge = true;
                break;
            case PoseState.Airborne:
                p.DodgeInAir |= p.CarriesDodge;
                break;
            default:
                if (p.CarriesDodge && p.DodgeInAir) p.CarryEndsTick = tick + _tuning.LandingCarryTicks;
                p.CarriesDodge = false;
                p.DodgeInAir = false;
                break;
        }
    }

    /// <summary>On a snapshot tick, what each player is sent: shown and hidden players, then the snapshot. Nothing otherwise.</summary>
    public IReadOnlyList<PresenceSend> Update(long tick)
    {
        if (_lastSnapshotTick is { } last && tick - last < _tuning.SnapshotIntervalTicks) return [];
        _lastSnapshotTick = tick;
        if (_players.Count == 0) return [];
        var sends = new List<PresenceSend>();
        var range = _tuning.ViewRange;
        var keepRange = range + _tuning.ViewRangeSlack;
        var near = new List<(Player Other, float Distance)>();
        foreach (var to in _players.Values)
        {
            // Its client listens once it is in town, which its first report says: a show sent before would be missed.
            if (to.LastSequence == 0) continue;
            near.Clear();
            foreach (var other in _players.Values)
            {
                if (other.Id == to.Id) continue;
                var d = Distance(to.Pose, other.Pose);
                if (d <= range || (to.Shown.Contains(other.Id) && d <= keepRange)) near.Add((other, d));
            }
            // The nearest first, then by id, so the cut at the cap is the same every time.
            near.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Other.Id.CompareTo(b.Other.Id));
            if (near.Count > _tuning.MaxShownPlayers) near.RemoveRange(_tuning.MaxShownPlayers, near.Count - _tuning.MaxShownPlayers);

            var visible = new HashSet<long>(near.Select(n => n.Other.Id));
            foreach (var gone in to.Shown.Where(id => !visible.Contains(id)).Concat(to.Rejoined).Order().ToList())
            {
                to.Shown.Remove(gone);
                sends.Add(new PresenceSend(to.PeerId, new PlayerHiddenMessage(gone)));
            }
            to.Rejoined.Clear();
            foreach (var (other, _) in near)
                if (to.Shown.Add(other.Id)) sends.Add(new PresenceSend(to.PeerId, new PlayerShownMessage(other.Id, other.Name)));
            if (near.Count == 0) continue;
            sends.Add(new PresenceSend(to.PeerId, new TownSnapshotMessage(tick, new ValueList<SnapshotEntry>(near.Select(n => new SnapshotEntry(n.Other.Id, n.Other.Pose))))));
            SnapshotsSent++;
        }
        return sends;
    }

    private static float Distance(PresencePose a, PresencePose b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
