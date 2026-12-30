using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Motion;

/// <summary>What the dungeon did with a player's report.</summary>
public enum MotionOutcome
{
    /// <summary>Within every limit: its pose is the player's server pose.</summary>
    Taken,

    /// <summary>A limit broke: the server kept its pose and sent a forced state (<see cref="MotionResult.Forced"/>).</summary>
    Forced,

    /// <summary>Not newer than the last report numbered from the player (a late or repeated packet).</summary>
    Stale,

    /// <summary>Sent before its client applied the latest forced state: ignored whole, judged by nothing.</summary>
    StaleForced,

    /// <summary>Names a forced-state id never sent: refused and counted; the connection stays.</summary>
    Refused,

    /// <summary>The sender has no player here.</summary>
    NotHere,
}

/// <summary>The limit a report broke.</summary>
public enum MotionLimit
{
    None,

    /// <summary>Its own tick moved further than the server's time allows (<see cref="MotionTuning.ClockRateLimit"/>).</summary>
    OwnTickRate,

    /// <summary>It moved further than <see cref="MotionTuning.TeleportDistance"/> in one report.</summary>
    Teleport,

    /// <summary>It moved faster than its motor state's cap over its own ticks.</summary>
    Speed,

    /// <summary>A dodge state past the dodge's data.</summary>
    DodgeLength,

    /// <summary>A dodge state with no dodge start taken.</summary>
    DodgeWithoutStart,

    /// <summary>A dodge start with no dodge press before it.</summary>
    DodgeWithoutPress,

    /// <summary>A dodge start inside the last dodge.</summary>
    DodgeTooSoon,

    /// <summary>An attack or skill start closer to the last one than the frame data allows.</summary>
    AttackTooSoon,
}

/// <summary>
/// A report's result: the outcome, the limit it broke and the forced state sent for it, the starts taken and refused, the new
/// input frames taken (presses refused by a forced state's window removed, counted in <see cref="RefusedPresses"/>), and its
/// own and view ticks after the clamp.
/// </summary>
public sealed record MotionResult(
    MotionOutcome Outcome,
    MotionLimit Broken,
    ForcedStateMessage? Forced,
    IReadOnlyList<ReportedStart> Starts,
    IReadOnlyList<ReportedStart> RefusedStarts,
    IReadOnlyList<ReportedInput> Frames,
    int RefusedPresses,
    ClampedTick OwnTick,
    ClampedTick ViewTick)
{
    internal static MotionResult Of(MotionOutcome outcome) => new(outcome, MotionLimit.None, null, [], [], [], 0, default, default);
}

/// <summary>
/// An attack's or skill's frame data as the motion checks read it: the fewest own ticks from its start to the next start, and the
/// own ticks after its start that it may hold its motor state's raised cap.
/// </summary>
public readonly record struct ActionTiming(int SpacingTicks, int DurationTicks);

/// <summary>A message for one player (the caller maps the player to its connection).</summary>
public readonly record struct MotionSend(long PlayerId, IMessage Message);

/// <summary>A server tick's forced-state work: the re-sends, and the players to drop as dead connections.</summary>
public sealed record MotionStep(IReadOnlyList<MotionSend> Sends, IReadOnlyList<long> Drops);

/// <summary>
/// The dungeon's copy of each player's movement (engine-free; question 1, answer (B)): the owner's reports are its pose, within
/// limits. Each report is numbered (as in town) and names the last forced state its client applied; its own tick and view tick
/// are clamped to the view-lag cap. A report is judged against its own-tick rate (<see cref="MotionTuning.ClockRateLimit"/>), the
/// teleport distance, its motor state's speed cap over its own ticks, the dodge's data (length, spacing, a press before each
/// start) and the attack spacing; a report that breaks one isn't taken, and the owner is moved back to the server's pose with a
/// forced state and a log line. Every tick a report carries (its own, its frames', its starts') is judged and kept after the
/// clamp, so it is never after the server's. Accepted reports go into the player's <see cref="ReportHistory"/>.
/// A raised cap (attack, charge run, launch, hover) holds only within its action's duration after a taken start; a cap that goes
/// down falls at <see cref="MotionTuning.CapFallRate"/>.
/// Cost per report: a few distance checks and a scan of at most <see cref="PlayerReportMessage.MaxFrames"/> frames (estimate, unmeasured).
/// </summary>
public sealed class DungeonMotion
{
    private sealed class Player(long id, PresencePose pose, MotionTuning tuning)
    {
        public long Id { get; } = id;
        public PresencePose Pose { get; set; } = pose;
        public MotorKind Motor { get; set; } = MotorKind.Walk;
        public uint LastSequence { get; set; }

        /// <summary>The own tick of the last report taken; null before the first, and again after a forced state or a join.</summary>
        public long? LastOwnTick { get; set; }

        /// <summary>The send tick of the forced state the next accepted report acknowledges (it is judged from then); null otherwise.</summary>
        public long? JudgeFromServerTick { get; set; }
        public long LastServerTick { get; set; }
        public double ClockBank { get; set; }
        public float SlackBank { get; set; }

        /// <summary>The cap the last taken report's motor state had (after its start checks).</summary>
        public float MotorCap { get; set; } = tuning.WalkSpeedCap;

        /// <summary>A cap that went down, falling from <see cref="FallCap"/> at own tick <see cref="FallFrom"/>.</summary>
        public float FallCap { get; set; }
        public long FallFrom { get; set; }

        /// <summary>
        /// The cap of a fast move carried into the air, held while airborne (at most <see cref="MotionTuning.MaxAirCarryTicks"/> after
        /// <see cref="CarryFrom"/>) and until <see cref="CarryUntil"/>.
        /// </summary>
        public float CarryCap { get; set; }
        public bool InAir { get; set; }
        public long CarryFrom { get; set; }
        public long CarryUntil { get; set; } = long.MinValue;
        public long LastFrameTick { get; set; } = long.MinValue;

        /// <summary>Own ticks of the dodge presses taken, the newest last (only the dodge buffer's span is kept).</summary>
        public List<long> DodgePresses { get; } = [];
        public long? GuardPressTick { get; set; }
        public long? DodgeStart { get; set; }
        public long? AttackStart { get; set; }
        public StartKind AttackKind { get; set; }
        public string AttackId { get; set; } = "";

        /// <summary>The newest start tick seen per kind, as sent (a start is judged once, taken or not).</summary>
        public Dictionary<StartKind, long> LastStartTick { get; } = [];
        public int RoundTripTicks { get; set; } = tuning.ViewLagCapTicks;
        public ForcedStates Forced { get; } = new(tuning);
        public ReportHistory History { get; } = new(tuning.HistoryTicks);
        public long Breaks { get; set; }
        public long Clamps { get; set; }
        public long RefusedActions { get; set; }
        public long BreaksSinceLine { get; set; }
        public long? LastBreakLine { get; set; }
        public long ClampsSinceLine { get; set; }
        public long? LastClampLine { get; set; }
    }

    public const string ForcedLine = "broke a movement limit";
    public const string ResendLine = "re-sent forced state";
    public const string DropLine = "never acknowledged forced state";
    public const string ClampLine = "tick clamped to the view-lag cap";

    private readonly Dictionary<long, Player> _players = [];
    private readonly MotionTuning _tuning;
    private readonly DodgeTuning _dodge;
    private readonly Func<string, ActionTiming?> _actions;
    private readonly Action<string> _log;

    /// <param name="actions">
    /// The frame data of an attack or skill id; null for an id it doesn't know (then <see cref="MotionTuning.MinAttackSpacingTicks"/>
    /// and <see cref="MotionTuning.FallbackActionTicks"/>).
    /// </param>
    public DungeonMotion(MotionTuning tuning, DodgeTuning dodge, Func<string, ActionTiming?> actions, Action<string> log)
    {
        _tuning = tuning.Sanitized(out _);
        _dodge = dodge.Sanitized(out _);
        _actions = actions;
        _log = log;
    }

    public MotionTuning Tuning => _tuning;

    /// <summary>Reports refused for naming a forced-state id never sent, all players.</summary>
    public long RefusedReports { get; private set; }

    /// <summary>Reports ignored as stale, by sequence or by forced-state id, all players.</summary>
    public long StaleReports { get; private set; }

    public PresencePose? PoseOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Pose : null;

    public ReportHistory? HistoryOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.History : null;

    public ForcedStates? ForcedOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Forced : null;

    /// <summary>Limit breaks (forced states sent for a report) of the player so far.</summary>
    public long BreaksOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Breaks : 0;

    /// <summary>Own or view ticks of the player clamped so far.</summary>
    public long ClampsOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Clamps : 0;

    /// <summary>Presses and starts of the player refused inside a forced state's window so far.</summary>
    public long RefusedActionsOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.RefusedActions : 0;

    /// <summary>
    /// A player joined at <paramref name="pose"/> (its start or reconnect pose), or joined again with a fresh client: report numbers
    /// start again, and an unacknowledged forced state counts as applied, since the welcome carries the pose. Returns the latest
    /// forced-state id for the welcome (ids count per player per run).
    /// </summary>
    public uint Join(long playerId, PresencePose pose, long serverTick)
    {
        if (!_players.TryGetValue(playerId, out var p)) _players[playerId] = p = new Player(playerId, pose, _tuning);
        p.Pose = pose;
        p.Motor = MotorKind.Walk;
        p.LastSequence = 0;
        p.LastOwnTick = null;
        p.JudgeFromServerTick = null;
        p.LastServerTick = serverTick;
        p.LastFrameTick = long.MinValue;
        p.LastStartTick.Clear();
        EndActions(p);
        return p.Forced.Welcomed(serverTick);
    }

    /// <summary>
    /// The player left the run for good (Leave run, its reconnect window ended, the run ended). A drop (<see cref="MotionStep.Drops"/>,
    /// a lost connection) keeps the player, so its forced-state ids go on when it joins again.
    /// </summary>
    public void Leave(long playerId) => _players.Remove(playerId);

    /// <summary>The player's measured round trip, which sizes a forced state's cancel window (at most the view-lag cap).</summary>
    public void SetRoundTrip(long playerId, int ticks)
    {
        if (_players.TryGetValue(playerId, out var p)) p.RoundTripTicks = Math.Clamp(ticks, 0, _tuning.ViewLagCapTicks);
    }

    /// <summary>
    /// The server moves the player to <paramref name="pose"/> (a sealed room's entry, a teleport): its server pose is that pose at
    /// once, and the forced state for its owner is returned. Null when the player isn't here.
    /// </summary>
    public ForcedStateMessage? Force(long playerId, PresencePose pose, long serverTick, string reason)
    {
        if (!_players.TryGetValue(playerId, out var p)) return null;
        p.Pose = pose;
        var message = SendForced(p, serverTick);
        _log($"player {p.Id} moved by the server ({reason}); forced state {message.Id}");
        return message;
    }

    /// <summary>
    /// A request stamped with own tick <paramref name="ownTick"/> (clamped here) against the player's forced state; a player not
    /// here is refused.
    /// </summary>
    public RequestGate JudgeRequest(long playerId, long ownTick, long serverTick)
    {
        if (!_players.TryGetValue(playerId, out var p)) return RequestGate.Refuse;
        return p.Forced.Judge(TickClamp.Clamp(ownTick, serverTick, _tuning.ViewLagCapTicks).Tick, serverTick);
    }

    /// <summary>Takes a report from <paramref name="playerId"/>'s client on server tick <paramref name="serverTick"/>.</summary>
    public MotionResult Report(long playerId, PlayerReportMessage report, long serverTick)
    {
        if (!_players.TryGetValue(playerId, out var p)) return MotionResult.Of(MotionOutcome.NotHere);
        var applied = p.Forced.Check(report.AppliedForcedId);
        if (applied == AppliedIdCheck.Refused)
        {
            RefusedReports++;
            return MotionResult.Of(MotionOutcome.Refused);
        }
        if (report.Sequence <= p.LastSequence)
        {
            StaleReports++;
            return MotionResult.Of(MotionOutcome.Stale);
        }
        if (applied == AppliedIdCheck.Stale)
        {
            StaleReports++;
            return MotionResult.Of(MotionOutcome.StaleForced);
        }

        var own = TickClamp.Clamp(report.OwnTick, serverTick, _tuning.ViewLagCapTicks);
        var view = TickClamp.Clamp(report.ViewTick, serverTick, _tuning.ViewLagCapTicks);
        // A lead within the clock's tolerance is an honest estimate: clamped, but not counted.
        var ownCounted = own.Clamped && !(report.OwnTick > serverTick && report.OwnTick - serverTick <= _tuning.OwnTickToleranceTicks);
        CountClamps(p, ownCounted, view.Clamped, report, serverTick);
        var tick = own.Tick;
        if (applied == AppliedIdCheck.Acknowledges) p.Forced.Acknowledge(tick);

        // Frames and starts the server hasn't seen yet (by their ticks as sent), judged at their clamped ticks; a press or start
        // inside a forced state's window is refused.
        var frames = new List<ReportedInput>();
        var refusedPresses = 0;
        var dodgePresses = new List<long>();
        long? guardPress = null;
        foreach (var frame in report.Frames)
        {
            if (frame.Tick <= p.LastFrameTick) continue;
            var at = Clamp(frame.Tick, serverTick);
            var kept = new List<ReportedPress>();
            foreach (var press in frame.Presses)
            {
                if (p.Forced.Refuses(at)) { refusedPresses++; continue; }
                kept.Add(press);
                if (press.Kind == CommandKind.Dodge) dodgePresses.Add(at);
                if (press.Kind == CommandKind.Guard) guardPress = at;
            }
            frames.Add(kept.Count == frame.Presses.Count && at == frame.Tick ? frame
                : frame with { Tick = at, Presses = new ValueList<ReportedPress>(kept) });
        }

        var starts = new List<ReportedStart>();
        var refusedStarts = new List<ReportedStart>();
        var broken = MotionLimit.None;
        var dodgeStart = p.DodgeStart;
        var attackStart = p.AttackStart;
        var attackKind = p.AttackKind;
        var attackId = p.AttackId;
        foreach (var sent in report.Starts)
        {
            if (p.LastStartTick.TryGetValue(sent.Kind, out var last) && sent.OwnTick <= last) continue;
            var start = sent with { OwnTick = Clamp(sent.OwnTick, serverTick) };
            if (p.Forced.Refuses(start.OwnTick)) { refusedStarts.Add(start); continue; }
            if (start.Kind == StartKind.Dodge)
            {
                if (!HasDodgePress(p, dodgePresses, start.OwnTick)) broken = MotionLimit.DodgeWithoutPress;
                else if (dodgeStart is { } previous && start.OwnTick - previous < _dodge.TotalTicks - _tuning.DodgeSlackTicks) broken = MotionLimit.DodgeTooSoon;
                dodgeStart = start.OwnTick;
            }
            else
            {
                var spacing = _actions(attackId)?.SpacingTicks ?? _tuning.MinAttackSpacingTicks;
                if (attackStart is { } previous && start.OwnTick - previous < spacing - _tuning.AttackSlackTicks) broken = MotionLimit.AttackTooSoon;
                attackStart = start.OwnTick;
                attackKind = start.Kind;
                attackId = start.ActionId;
            }
            if (broken != MotionLimit.None) break;
            starts.Add(start);
        }
        // Every start this report carries is judged now: a start in a breaking report isn't judged again after the forced state.
        foreach (var sent in report.Starts)
            if (!p.LastStartTick.TryGetValue(sent.Kind, out var last) || sent.OwnTick > last) p.LastStartTick[sent.Kind] = sent.OwnTick;

        // Own ticks the move is judged over: at least 1 (an own tick may repeat while the client slews), at most what the bank
        // of server time allows. A join gets a fixed span; the acknowledging report the ticks since the forced state went out.
        int ticks;
        double bank;
        if (p.LastOwnTick is { } lastOwn)
        {
            bank = Refill(p, serverTick);
            var judged = Math.Max(tick - lastOwn, 1);
            if (judged > bank && broken == MotionLimit.None) broken = MotionLimit.OwnTickRate;
            ticks = (int)Math.Min(judged, Math.Floor(bank));
            bank -= ticks;
        }
        else if (p.JudgeFromServerTick is { } sentTick)
        {
            bank = Refill(p, serverTick);
            ticks = (int)Math.Clamp(serverTick - sentTick, 1, _tuning.FirstReportTicks);
            bank = Math.Max(bank - ticks, 0);
        }
        else
        {
            ticks = _tuning.FirstReportTicks;
            bank = _tuning.ClockBankTicks;
        }
        var slackBank = p.LastOwnTick is null ? _tuning.SlackDistance
            : Math.Min(p.SlackBank + Math.Max(serverTick - p.LastServerTick, 0) * _tuning.SlackDistance / 60f, _tuning.SlackDistance);

        var from = p.LastOwnTick ?? tick - ticks;
        var motorCap = CapOf(report.Motor, tick, attackStart, attackKind, attackId);
        var falling = (FallingAt(p, from) + FallingAt(p, tick)) / 2;
        var cap = Math.Max(Math.Max(p.MotorCap, motorCap), Math.Max(CarriedAt(p, tick), falling));
        var move = MotionRules.CheckMove(p.Pose, report.Pose, ticks, cap, _tuning, slackBank);
        if (broken == MotionLimit.None)
        {
            if (move.Teleport) broken = MotionLimit.Teleport;
            else if (move.Broken) broken = MotionLimit.Speed;
            else if (report.Motor == MotorKind.Dodge)
            {
                if (dodgeStart is not { } s) broken = MotionLimit.DodgeWithoutStart;
                else if (tick - s >= _dodge.TotalTicks + _tuning.DodgeSlackTicks) broken = MotionLimit.DodgeLength;
            }
        }

        p.LastSequence = report.Sequence;
        p.RefusedActions += refusedPresses + refusedStarts.Count;
        if (broken != MotionLimit.None)
        {
            p.Breaks++;
            var forced = SendForced(p, serverTick);
            LogBreak(p, broken, move, serverTick, forced.Id);
            return new MotionResult(MotionOutcome.Forced, broken, forced, [], refusedStarts, [], refusedPresses, own, view);
        }

        if (report.Frames.Count > 0) p.LastFrameTick = Math.Max(p.LastFrameTick, report.Frames[^1].Tick);
        p.DodgePresses.AddRange(dodgePresses);
        p.DodgePresses.RemoveAll(t => t < tick - _dodge.BufferTicks - _tuning.DodgeSlackTicks);
        if (guardPress is not null) p.GuardPressTick = guardPress;
        p.DodgeStart = dodgeStart;
        p.AttackStart = attackStart;
        p.AttackKind = attackKind;
        p.AttackId = attackId;
        // A cap that goes down falls from where it was, as the motor eases its speed.
        var momentum = Math.Max(p.MotorCap, FallingAt(p, tick));
        if (motorCap < momentum) { p.FallCap = momentum; p.FallFrom = tick; }
        else p.FallCap = 0;
        Carry(p, report.Motor, tick);
        p.MotorCap = motorCap;
        p.Pose = report.Pose;
        p.Motor = report.Motor;
        p.LastOwnTick = tick;
        p.JudgeFromServerTick = null;
        p.LastServerTick = serverTick;
        p.ClockBank = bank;
        p.SlackBank = slackBank - move.SlackUsed;
        var dodging = report.Motor == MotorKind.Dodge ? dodgeStart : null;
        p.History.Add(new HistoryEntry(tick, report.Pose, report.Motor, dodging, (report.Flags & MotionFlags.Guarding) != 0, p.GuardPressTick));
        return new MotionResult(MotionOutcome.Taken, MotionLimit.None, null, starts, refusedStarts, frames, refusedPresses, own, view);
    }

    /// <summary>The re-sends and drops due on server tick <paramref name="serverTick"/>.</summary>
    public MotionStep Step(long serverTick)
    {
        List<MotionSend>? sends = null;
        List<long>? drops = null;
        foreach (var p in _players.Values)
        {
            switch (p.Forced.Step(serverTick))
            {
                case ForcedStep.Resend:
                    (sends ??= []).Add(new MotionSend(p.Id, p.Forced.Latest!));
                    _log($"player {p.Id} {ResendLine} {p.Forced.LatestId} ({p.Forced.Resends} of {_tuning.ForcedResendCap})");
                    break;
                case ForcedStep.Drop:
                    (drops ??= []).Add(p.Id);
                    _log($"player {p.Id} {DropLine} {p.Forced.LatestId} after {_tuning.ForcedResendCap} re-sends; dropped as a dead connection");
                    break;
            }
        }
        return new MotionStep(sends ?? [], drops ?? []);
    }

    private ForcedStateMessage SendForced(Player p, long serverTick)
    {
        var message = p.Forced.Force(p.Pose, serverTick, p.RoundTripTicks);
        // Its next accepted report is the acknowledging one, from the forced pose: judged over the ticks since this one went out.
        p.LastOwnTick = null;
        p.JudgeFromServerTick = serverTick;
        EndActions(p);
        return message;
    }

    // A forced state, a join: the client ends every action and stands still at the pose (ForcedStateMessage's contract).
    private void EndActions(Player p)
    {
        p.Motor = MotorKind.Walk;
        p.MotorCap = _tuning.WalkSpeedCap;
        p.FallCap = 0;
        p.InAir = false;
        p.CarryUntil = long.MinValue;
        p.DodgeStart = null;
        p.AttackStart = null;
        p.AttackId = "";
    }

    private static long Clamp(long tick, long serverTick, int capTicks) => TickClamp.Clamp(tick, serverTick, capTicks).Tick;

    private long Clamp(long tick, long serverTick) => Clamp(tick, serverTick, _tuning.ViewLagCapTicks);

    private double Refill(Player p, long serverTick) =>
        Math.Min(p.ClockBank + Math.Max(serverTick - p.LastServerTick, 0) * (double)_tuning.ClockRateLimit, _tuning.ClockBankTicks);

    /// <summary>
    /// The cap of <paramref name="motor"/> at own tick <paramref name="tick"/>: a raised one (attack, charge run, launch, hover) only
    /// within its action's duration after a taken start (a skill's for all but the attack), else the walk's. A knockback has the
    /// walk's until M8.6e's hit events say when one is due.
    /// </summary>
    private float CapOf(MotorKind motor, long tick, long? actionStart, StartKind actionKind, string actionId)
    {
        switch (motor)
        {
            case MotorKind.Attack or MotorKind.ChargeRun or MotorKind.Launch or MotorKind.Hover:
                var duration = _actions(actionId)?.DurationTicks ?? _tuning.FallbackActionTicks;
                var backed = actionStart is { } at && tick - at <= duration + _tuning.AttackSlackTicks
                    && (motor == MotorKind.Attack || actionKind == StartKind.Skill);
                return backed ? _tuning.CapOf(motor) : _tuning.WalkSpeedCap;
            case MotorKind.Knockback:
                return _tuning.WalkSpeedCap;
            default:
                return _tuning.CapOf(motor);
        }
    }

    private float FallingAt(Player p, long tick) => p.FallCap <= 0 ? 0
        : Math.Max(p.FallCap - _tuning.CapFallRate * Math.Max(tick - p.FallFrom, 0) / MotionRules.TicksPerSecond, 0);

    private float CarriedAt(Player p, long tick) =>
        p.InAir ? (tick - p.CarryFrom <= _tuning.MaxAirCarryTicks ? p.CarryCap : 0)
        : tick < p.CarryUntil ? p.CarryCap : 0;

    private bool HasDodgePress(Player p, List<long> fresh, long startTick)
    {
        var earliest = startTick - _dodge.BufferTicks - _tuning.DodgeSlackTicks;
        foreach (var t in p.DodgePresses) if (t >= earliest && t <= startTick) return true;
        foreach (var t in fresh) if (t >= earliest && t <= startTick) return true;
        return false;
    }

    // A fast move carried into the air keeps its cap while airborne (up to the longest air time from the first take-off) and for
    // the landing's ticks after; a jump in them carries it on, still counted from that first take-off.
    private void Carry(Player p, MotorKind next, long ownTick)
    {
        var airborne = next is MotorKind.Air or MotorKind.Launch or MotorKind.Hover;
        if (airborne && !p.InAir)
        {
            if (ownTick < p.CarryUntil) p.CarryCap = Math.Max(p.CarryCap, p.MotorCap);
            else
            {
                p.CarryCap = p.MotorCap;
                p.CarryFrom = ownTick;
            }
            p.InAir = true;
        }
        else if (!airborne && p.InAir)
        {
            p.InAir = false;
            p.CarryUntil = ownTick - p.CarryFrom <= _tuning.MaxAirCarryTicks ? ownTick + _tuning.LandingCarryTicks : long.MinValue;
        }
    }

    private void CountClamps(Player p, bool ownClamped, bool viewClamped, PlayerReportMessage report, long serverTick)
    {
        if (!ownClamped && !viewClamped) return;
        p.Clamps++;
        p.ClampsSinceLine++;
        if (p.LastClampLine is { } last && serverTick - last < _tuning.LogIntervalTicks) return;
        _log($"player {p.Id} {ClampLine} (own {report.OwnTick}, view {report.ViewTick}, server {serverTick}); "
            + $"{p.ClampsSinceLine} since the last line, {p.Clamps} in all");
        p.LastClampLine = serverTick;
        p.ClampsSinceLine = 0;
    }

    private void LogBreak(Player p, MotionLimit broken, MoveCheck move, long serverTick, uint id)
    {
        p.BreaksSinceLine++;
        if (p.LastBreakLine is { } last && serverTick - last < _tuning.LogIntervalTicks) return;
        var detail = broken is MotionLimit.Speed or MotionLimit.Teleport ? $" ({move.Distance:0.00} m, allowed {move.Allowed:0.00})" : "";
        _log($"player {p.Id} {ForcedLine}: {broken}{detail}; forced state {id}; {p.BreaksSinceLine} since the last line, {p.Breaks} in all");
        p.LastBreakLine = serverTick;
        p.BreaksSinceLine = 0;
    }
}
