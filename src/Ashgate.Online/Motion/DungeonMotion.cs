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

    /// <summary>
    /// Ignored during the player's hit reaction (<see cref="DungeonMotion.Hitstun"/>): an action state or start from the reaction's
    /// tick on, or a walk state after its window. <see cref="MotionResult.Forced"/> is the reaction's one forced state when this
    /// report sent it (a hitstun correction, not a limit break). Its input frames still count.
    /// </summary>
    Hitstun,

    /// <summary>Ignored while the server holds the player dead or out (<see cref="DungeonMotion.SetDown"/>): its pose stays at its body.</summary>
    Down,
}

/// <summary>The limit a report broke.</summary>
public enum MotionLimit
{
    None,

    /// <summary>
    /// Its own tick, as sent, moved further than the server's time allows (<see cref="MotionTuning.ClockRateLimit"/>, within
    /// <see cref="MotionTuning.ClockBankTicks"/>), or a report that moved repeated its own tick as sent sooner than the client's slew
    /// may hold it (<see cref="MotionTuning.ClockSlewIntervalTicks"/>).
    /// </summary>
    OwnTickRate,

    /// <summary>
    /// Its own tick, as sent, is further ahead of the server's than <see cref="MotionTuning.ClockBankTicks"/> plus
    /// <see cref="MotionTuning.OwnTickToleranceTicks"/> and the hitch credit (<see cref="DungeonMotion.ServerClock"/>): a clock that
    /// stays ahead, which the clamp alone would only count.
    /// </summary>
    OwnTickLead,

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

    /// <summary>An airborne report higher above the last ground report than a jump and its skills' data allow.</summary>
    Rise,

    /// <summary>
    /// It left a running attack or skill sooner than its data lets it be left other than by a new start (<see cref="ActionTiming.CommitTicks"/>):
    /// a dodge start, or a walk, sprint, air or dodge state (or a knockback or other state with no reaction the server holds), before the
    /// action's dodge or guard cancel window or its end.
    /// </summary>
    Committed,

    /// <summary>A walk or sprint report higher above the floor below it than <see cref="MotionTuning.FloorToleranceM"/>.</summary>
    Floor,

    /// <summary>
    /// A report higher than a fall under gravity from its span's first report allows (it hovers, or falls too slowly): an air report, and
    /// where the floor is known any state off it, unless the server holds a reaction or an action's data lets it hang there.
    /// </summary>
    Fall,

    /// <summary>
    /// Where the floor is known, a report on the ground higher above the last ground report than <see cref="MotionTuning.ClimbToleranceM"/>
    /// and the steepest floor (<see cref="MotionTuning.MaxFloorSlope"/>) over its horizontal distance allow, or a landing higher above its
    /// span's base than the rise allows: one report can't climb onto a surface the floor query sees.
    /// </summary>
    Climb,
}

/// <summary>The states an action's data has: only these may raise their state's cap, or hang in the air (<see cref="Aerial"/>).</summary>
[Flags]
public enum ActionMotors : byte
{
    None = 0,

    /// <summary>A movement skill's run: held at its cap while the reports stay in it (design.md: holding keeps charging).</summary>
    ChargeRun = 1 << 0,
    Launch = 1 << 1,
    Hover = 1 << 2,

    /// <summary>
    /// An attack of the aerial chain or the slam: a floor contact ends it, and the first <see cref="MotionTuning.AirHangStarts"/> since the
    /// ground fall as its <see cref="ActionTiming.Fall"/> says (a slowed fall, a slam's hang and drop).
    /// </summary>
    Aerial = 1 << 3,
}

/// <summary>
/// A report's result: the outcome, the limit it broke and the forced state sent for it, the starts taken and refused, the new
/// input frames taken (presses refused by a forced state's window removed, counted in <see cref="RefusedPresses"/>), its
/// own and view ticks after the clamp, and the gap tick of each taken start (<see cref="JudgedStart.GapTick"/>, one per entry of
/// <see cref="Starts"/>). <see cref="SentStarts"/> are the taken starts as their client sent them, in the same order
/// (<see cref="Starts"/> carry the clamped ticks, which a stall can bunch onto one tick; the client names an activation by its tick as sent).
/// <see cref="JudgedSentTick"/> is the report's own tick as sent when its starts were judged (taken or forced), else null: every start
/// it carried, up to that tick, has been taken or refused.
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
    ClampedTick ViewTick,
    IReadOnlyList<long> StartGapTicks,
    IReadOnlyList<ReportedStart> SentStarts,
    long? JudgedSentTick)
{
    internal static MotionResult Of(MotionOutcome outcome) => new(outcome, MotionLimit.None, null, [], [], [], 0, default, default, [], [], null);

    /// <summary>The taken starts with their gap ticks.</summary>
    public IEnumerable<JudgedStart> JudgedStarts => Starts.Select((s, i) => new JudgedStart(s, StartGapTicks[i]));
}

/// <summary>
/// A start as <see cref="DungeonMotion"/> judged it: <see cref="Start"/> with its own tick clamped to the view-lag cap (where it
/// happened, for hits and guard windows), and <see cref="GapTick"/>, the tick the gaps between starts are judged at (cooldowns,
/// spacing): as sent, reaching back by a stall's credit, never before the last report taken.
/// </summary>
public readonly record struct JudgedStart(ReportedStart Start, long GapTick);

/// <summary>
/// An attack's or skill's frame data as the motion checks read it: the fewest own ticks from its start to the next start, the own
/// ticks after its start that it may hold its motor state's raised cap, the most metres it moves its user sideways (lunge,
/// modifiers, skill moves) and up (a launch's or hover's rise), the skill states its data has, the fewest own ticks from its start
/// before its owner may leave it other than by a new start (<see cref="CommitTicks"/>; 0 commits to nothing), and whether it is a
/// movement skill (<see cref="MovementSkill"/>: its long press may start out of a dodge). An aerial attack's <see cref="Fall"/> is how it
/// moves its owner down (none: it falls as usual).
/// </summary>
public readonly record struct ActionTiming(int SpacingTicks, int DurationTicks, float Distance = 0, float Rise = 0, ActionMotors Motors = ActionMotors.None,
    int CommitTicks = 0, bool MovementSkill = false, AirFall? Fall = null);

/// <summary>A message for one player (the caller maps the player to its connection).</summary>
public readonly record struct MotionSend(long PlayerId, IMessage Message);

/// <summary>A server tick's forced-state work: the re-sends, and the players to drop as dead connections.</summary>
public sealed record MotionStep(IReadOnlyList<MotionSend> Sends, IReadOnlyList<long> Drops);

/// <summary>A taken start as the history keeps it (<see cref="Start"/>, its own tick clamped) and as its client sent it (<see cref="Sent"/>).</summary>
public readonly record struct TakenStart(ReportedStart Start, ReportedStart Sent);

/// <summary>
/// What a hit reaction took back (<see cref="DungeonMotion.Hitstun"/>): the starts taken with an own tick at or after its tick (refund
/// their skills, close their activations), and the forced state sent when an action state from then on had been taken (the
/// client goes back to the reaction's start point), or null.
/// </summary>
public sealed record HitstunResult(IReadOnlyList<TakenStart> RolledBack, ForcedStateMessage? Forced);

/// <summary>
/// The dungeon's copy of each player's movement (engine-free; question 1, answer (B)): the owner's reports are its pose, within
/// limits. Each report is numbered (as in town) and names the last forced state its client applied; its own tick and view tick
/// are clamped to the view-lag cap. A report is judged against its own-tick rate (<see cref="MotionTuning.ClockRateLimit"/>), the
/// teleport distance, its motor state's speed cap over its own ticks, the dodge's data (length, spacing, a press before each
/// start) and the attack spacing; a report that breaks one isn't taken, and the owner is moved back to the server's pose with a
/// forced state and a log line. Every tick a report carries (its own, its frames', its starts') is judged and kept after the
/// clamp, so it is never after the server's; the gaps between ticks (own-tick rate, start spacing) are judged at ticks that may lead by
/// the clock's tolerance and the server's hitch credit (<see cref="ServerClock"/>) and reach back by a stall's credit. A limit break's forced state keeps the start spacing.
/// Accepted reports go into the player's <see cref="ReportHistory"/>.
/// <para>
/// <b>Hitstun</b> (plan M8.6e): while the server holds a player in a hit reaction from own tick T (<see cref="Hitstun"/>), starts and
/// action states (dodge, attack, skill states) stamped from T on are ignored, as are walk, sprint and air states after the window
/// (T plus the round trip plus <see cref="MotionTuning.HitstunJitterTicks"/>, at least as long after the reaction's event went out as
/// its one-way delay plus the margin, at most the view-lag cap after it), answered by one forced state per reaction carrying it
/// (a hitstun correction, not a limit break; once it is sent, later ones are ignored without another). Inside the window, walk,
/// sprint and air poses newer than the last taken are judged as usual and move the reaction's start point; reports that show the
/// reaction (knockback, knocked down) end the window and are taken within its knockback's metres from the start point, at the
/// knockback's cap. Every forced state sent during a reaction carries it, with the start point as its pose.
/// </para>
/// A raised cap needs a taken start (an attack's, launch's or hover's one the lookup knows, within its action's duration) and
/// holds only until the start's movement budget (the dodge's or the action's data's metres times <see cref="MotionTuning.SpeedSlack"/>)
/// is used; a charge run's is held while its reports stay in it. The last report's speed covers at most a report's first tick, a speed
/// that goes down (but an action's) falls at <see cref="MotionTuning.CapFallRate"/>, and an airborne span rises at most a jump
/// and its skills' rise above the last ground report.
/// Cost per report: a few distance checks and a scan of at most <see cref="PlayerReportMessage.MaxFrames"/> frames (estimate, unmeasured).
/// </summary>
public sealed class DungeonMotion
{
    /// <summary>The running dodge and attack or skill: their starts, the lookup's data and the metres of their budgets left.</summary>
    private struct Actions
    {
        public long? DodgeStart;

        /// <summary>
        /// The dodge's start tick as gaps are judged (<see cref="DungeonMotion.Judged"/>) and the action's, never before the last report
        /// taken: the dodge's length and the action's duration and commitment count from these.
        /// </summary>
        public long DodgeAt;
        public long StartAt;

        /// <summary>The running dodge's start was refused (inside a carried spacing): it moves as a dodge but has no i-frames.</summary>
        public bool DodgeRefused;
        public float DodgeBudget;

        /// <summary>The height the dodge started at: a dodge below it has left the floor (off a ledge).</summary>
        public float DodgeY;
        public long? Start;
        public StartKind Kind;
        public ActionTiming? Timing;
        public float Budget;

        /// <summary>A skill start whose data has a run; <see cref="RunSeen"/> once a charge-run report followed it.</summary>
        public bool RunArmed;
        public bool RunSeen;
    }

    /// <summary>
    /// The spacing ticks of the last taken dodge start and attack or skill start, and that action's spacing. A forced state ends
    /// the actions but keeps these after a limit break, marked carried: a start inside a carried spacing is refused instead of
    /// breaking a limit, and keeps only its movement (a refused dodge has no i-frames). A move by the server (<see cref="Force"/>)
    /// clears them.
    /// </summary>
    private struct Spacing
    {
        public long? Dodge;

        /// <summary>The last taken dodge's clamped start tick, as the history keeps it (its i-frames count from it).</summary>
        public long? DodgeFrames;
        public bool DodgeCarried;
        public long? Action;
        public int ActionSpacing;
        public bool ActionCarried;
    }

    private sealed class Player(long id, PresencePose pose, MotionTuning tuning)
    {
        public long Id { get; } = id;
        public PresencePose Pose { get; set; } = pose;
        public MotorKind Motor { get; set; } = MotorKind.Walk;
        public uint LastSequence { get; set; }

        /// <summary>
        /// The own tick the last report taken was judged at (<see cref="DungeonMotion.Judged"/>), never going back; null before the first, and
        /// again after a forced state or a join.
        /// </summary>
        public long? LastOwnTick { get; set; }

        /// <summary>The newest own tick as sent of the reports taken since <see cref="LastOwnTick"/> was set.</summary>
        public long LastSentOwnTick { get; set; }

        /// <summary>The own tick, as sent, of the last report allowed to repeat an own tick over one tick.</summary>
        public long? LastRepeatTick { get; set; }

        /// <summary>The server tick of the last report that arrived, and the stall credit given at <see cref="StallCreditTick"/>.</summary>
        public long LastArrivalTick { get; set; }
        public long StallCredit { get; set; }
        public long StallCreditTick { get; set; }

        /// <summary>Silences longer than the view-lag cap so far, the server tick the last one ended, and the ticks until a current report was taken after it.</summary>
        public long Stalls { get; set; }
        public long? StallEndTick { get; set; }
        public long? LastStallRecovery { get; set; }

        /// <summary>The smoothed server ticks from a current report's own tick to its arrival (its one-way delay), or null before the first.</summary>
        public double? OneWay { get; set; }

        /// <summary>The send tick of the forced state the next accepted report acknowledges (it is judged from then); null otherwise.</summary>
        public long? JudgeFromServerTick { get; set; }

        /// <summary>The server tick of its join, until the first report after it is judged.</summary>
        public long? JoinedAt { get; set; }

        /// <summary>The server's tick plus its late ticks (<see cref="DungeonMotion.ElapsedTick"/>) when the last report was taken or it joined: the banks refill from it.</summary>
        public long LastServerTick { get; set; }
        public double ClockBank { get; set; }
        public float SlackBank { get; set; }

        /// <summary>The speed the last taken report moved at, at most what its state still allowed for one more tick.</summary>
        public float Momentum { get; set; }

        /// <summary>A speed that goes down, falling from <see cref="FallCap"/> at judged own tick <see cref="FallFrom"/> (none after an action).</summary>
        public float FallCap { get; set; }
        public long FallFrom { get; set; }

        /// <summary>
        /// The speed of a fast move carried into the air, held while airborne away from the take-off height (at most
        /// <see cref="MotionTuning.MaxAirCarryTicks"/> after <see cref="CarryFrom"/>) and, once it left that height, until <see cref="CarryUntil"/>.
        /// </summary>
        public float CarryCap { get; set; }
        public bool InAir { get; set; }
        public float TakeOffY { get; set; }
        public bool CarryLeft { get; set; }
        public long CarryFrom { get; set; }
        public long CarryUntil { get; set; } = long.MinValue;
        public long LastFrameTick { get; set; } = long.MinValue;

        /// <summary>The last ground report's height, whether the last report was on the ground, and the metres the span may rise.</summary>
        public float BaseY { get; set; }
        public bool Grounded { get; set; } = true;
        public float RiseBudget { get; set; }

        /// <summary>Own ticks of the air reports in a row on the floor below them (<see cref="MotionTuning.OnFloorToleranceM"/>).</summary>
        public long FloorAirTicks { get; set; }

        /// <summary>The running fall span's envelope (from its first report, or its last aerial start or lost landing), or null.</summary>
        public FallSegment? Span { get; set; }

        /// <summary>The height of the running fall span's first report (the log line's numbers).</summary>
        public float SpanY { get; set; }

        /// <summary>The running fall span's segment had a dodge, which the hit-stop it deals may hold in the air.</summary>
        public bool FallHang { get; set; }

        /// <summary>Aerial starts (the aerial chain, the slam) taken since the last ground report.</summary>
        public int AirHangStarts { get; set; }

        /// <summary>The newest aerial starts taken (gap tick, fall, whether it governs its span), the newest last.</summary>
        public List<AerialStart> Aerials { get; } = [];

        /// <summary>The newest taken reports (judged own tick, height, floor below, state), the newest last: a lost landing is searched in them.</summary>
        public List<SpanReport> Reports { get; } = [];

        /// <summary>Own ticks of the dodge presses taken, the newest last (only the dodge buffer's span is kept).</summary>
        public List<long> DodgePresses { get; } = [];
        public long? GuardPressTick { get; set; }
        public Actions Act;
        public Spacing Space;

        /// <summary>The newest start tick seen per kind, as sent (a start is judged once, taken or not).</summary>
        public Dictionary<StartKind, long> LastStartTick { get; } = [];
        public int RoundTripTicks { get; set; } = tuning.ViewLagCapTicks;
        public ForcedStates Forced { get; } = new(tuning);
        public ReportHistory History { get; } = new(tuning.HistoryTicks);
        public long Breaks { get; set; }
        public long Clamps { get; set; }
        public long RefusedActions { get; set; }
        public long StartsTaken { get; set; }
        public long BreaksSinceLine { get; set; }
        public long? LastBreakLine { get; set; }
        public long ClampsSinceLine { get; set; }
        public long? LastClampLine { get; set; }

        /// <summary>The taken starts, the newest last (the newest <see cref="KeptStarts"/>), so a reaction can take back those after its tick.</summary>
        public List<TakenStart> Taken { get; } = [];
        public Reaction? Reaction { get; set; }
        public bool Down { get; set; }
        public long HitstunCorrections { get; set; }
    }

    /// <summary>A hit reaction the server holds, from the own tick of its state on.</summary>
    private sealed class Reaction(ReactionState state, PresencePose start, long windowEnd, long lastTick)
    {
        public ReactionState State { get; } = state;

        /// <summary>Where the reaction starts: the latest accepted pose before it, or inside its window.</summary>
        public PresencePose Start { get; set; } = start;

        /// <summary>The first own tick after the window in which walk, sprint and air poses still move <see cref="Start"/>.</summary>
        public long WindowEnd { get; } = windowEnd;

        /// <summary>The newest own tick taken (a later report stamped earlier never moves the start point).</summary>
        public long LastTick { get; set; } = lastTick;

        /// <summary>The owner's reports showed the reaction, which ends the window.</summary>
        public bool Shown { get; set; }

        /// <summary>Its one forced state went out: later states it would answer are ignored without another.</summary>
        public bool ForcedSent { get; set; }
    }

    private const int KeptStarts = 32;

    /// <summary>Taken reports kept for the lost-landing search, and aerial starts kept for its span.</summary>
    private const int KeptSpanReports = 64;
    private const int KeptAerials = 8;

    private readonly record struct AerialStart(long Tick, AirFall Fall, bool Governs);

    private readonly record struct SpanReport(long Tick, float Y, float? Floor, MotorKind Motor);

    public const string ForcedLine = "broke a movement limit";
    public const string ResendLine = "re-sent forced state";
    public const string DropLine = "never acknowledged forced state";
    public const string ClampLine = "tick clamped to the view-lag cap";
    public const string HitstunLine = "hitstun correction";

    private readonly Dictionary<long, Player> _players = [];
    private readonly MotionTuning _tuning;
    private readonly DodgeTuning _dodge;
    private readonly float _jumpHeight;
    private readonly float _gravity;
    private readonly float _maxFallSpeed;
    private readonly float _fallAcceleration;
    private readonly FallEnvelope _envelope;
    private readonly Func<PresencePose, float?>? _floorBelow;
    private readonly Func<string, ActionTiming?> _actions;
    private readonly Func<long, JudgedStart, IReadOnlyList<JudgedStart>, bool>? _canStartSkill;
    private readonly Action<string> _log;
    private int _behind;
    private long _lostTotal;
    private double _lostLead;
    private long? _clockTick;

    /// <param name="actions">
    /// The frame data of an attack or skill id; null for an id it doesn't know (spaced by <see cref="MotionTuning.MinAttackSpacingTicks"/>,
    /// raising no cap).
    /// </param>
    /// <param name="canStartSkill">
    /// Whether the player (first argument) may start the reported skill (second) on the server's record after the skill starts this
    /// report already took (third, oldest first) (<c>ServerSkills.CanStart</c>: learned, cooldown, Wrath, MP); a skill start it refuses
    /// goes to <see cref="MotionResult.RefusedStarts"/> and raises no cap. Null checks none.
    /// </param>
    /// <param name="movement">
    /// The players' movement data: an airborne span rises at most its jump height, and an air span falls at least at its gravity down
    /// to its fall cap (the defaults when null).
    /// </param>
    /// <param name="floorBelow">
    /// The height of the highest floor below a pose, within reach, or null where it finds none; null checks nothing against the floor.
    /// With it, a walk or sprint stays near the floor (<see cref="MotionLimit.Floor"/>), a dodge, charge run, attack, knockback or other
    /// state on the floor counts as on the ground (else as airborne, held to the rise), and air reports on the floor lose the air cap
    /// and a carried speed after <see cref="MotionTuning.AirOnFloorTicks"/>.
    /// </param>
    public DungeonMotion(MotionTuning tuning, DodgeTuning dodge, Func<string, ActionTiming?> actions, Action<string> log,
        Func<long, JudgedStart, IReadOnlyList<JudgedStart>, bool>? canStartSkill = null, MovementTuning? movement = null,
        Func<PresencePose, float?>? floorBelow = null)
    {
        _tuning = tuning.Sanitized(out _);
        _dodge = dodge.Sanitized(out _);
        var moves = (movement ?? new MovementTuning()).Sanitized(out _);
        _jumpHeight = moves.JumpHeight;
        _gravity = moves.Gravity;
        _maxFallSpeed = moves.MaxFallSpeed;
        // The most a body in the air speeds up downward: a fall's gravity, or a jump's cut short.
        _fallAcceleration = moves.Gravity * Math.Max(1f, Math.Max(moves.FallGravityMultiplier, moves.JumpReleaseGravityMultiplier));
        _envelope = new FallEnvelope(_gravity, _maxFallSpeed, _tuning.UpwardSpeedCap, _tuning.FallSlackTicks);
        _floorBelow = floorBelow;
        _actions = actions;
        _canStartSkill = canStartSkill;
        _log = log;
    }

    public MotionTuning Tuning => _tuning;

    /// <summary>
    /// The server's hitch on <paramref name="serverTick"/>, before its reports are taken (<see cref="HitchMeter"/>): the ticks it runs
    /// late and will catch up back to back, and the ticks lost this tick. An honest client's own tick runs on in real time through a
    /// hitch, so its reports may lead the server's tick by these (the hitch credit): gaps between ticks are judged as sent within it,
    /// the banks refill by it, and the lead and clamp counts leave it out. Lost ticks stay in the credit while an honest clock slews
    /// back to the server's, one tick per <see cref="MotionTuning.ClockSlewIntervalTicks"/>. Called once per server tick; unset, the server runs on time.
    /// </summary>
    public void ServerClock(long serverTick, int behindTicks, int lostTicks)
    {
        if (_clockTick is { } last && serverTick > last)
            _lostLead = Math.Max(_lostLead - (serverTick - last) / (double)_tuning.ClockSlewIntervalTicks, 0);
        _clockTick = Math.Max(serverTick, _clockTick ?? serverTick);
        _behind = Math.Max(behindTicks, 0);
        var lost = Math.Max(lostTicks, 0);
        _lostTotal += lost;
        _lostLead = Math.Min(_lostLead + lost, _tuning.ServerCatchUpTicks + _tuning.ClockBankTicks);
    }

    /// <summary>The hitch credit now (<see cref="ServerClock"/>): own ticks an honest report may lead the server's tick by, past the clock's tolerance.</summary>
    public int HitchCredit => _behind + (int)Math.Ceiling(_lostLead);

    /// <summary>The server's tick with the ticks it runs late and lost added: the time its banks refill over.</summary>
    private long ElapsedTick(long serverTick) => serverTick + _behind + _lostTotal;

    /// <summary>Reports refused for naming a forced-state id never sent, all players.</summary>
    public long RefusedReports { get; private set; }

    /// <summary>Reports ignored as stale, by sequence or by forced-state id, all players.</summary>
    public long StaleReports { get; private set; }

    public PresencePose? PoseOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Pose : null;

    /// <summary>The number of the player's last report taken since it joined (0 before the first), or null when it isn't here.</summary>
    public uint? LastSequenceOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.LastSequence : null;

    public ReportHistory? HistoryOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.History : null;

    public ForcedStates? ForcedOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Forced : null;

    /// <summary>Whether the server holds the player dead or out (<see cref="SetDown"/>).</summary>
    public bool IsDown(long playerId) => _players.TryGetValue(playerId, out var p) && p.Down;

    /// <summary>Limit breaks (forced states sent for a report) of the player so far.</summary>
    public long BreaksOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Breaks : 0;

    /// <summary>Own or view ticks of the player clamped so far.</summary>
    public long ClampsOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Clamps : 0;

    /// <summary>Presses and starts of the player refused inside a forced state's window so far.</summary>
    public long RefusedActionsOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.RefusedActions : 0;

    /// <summary>Dodge, attack and skill starts of the player taken so far.</summary>
    public long StartsTakenOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.StartsTaken : 0;

    /// <summary>Silences of the player longer than the view-lag cap so far (stalls: its reports held back, then arriving together).</summary>
    public long StallsOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Stalls : 0;

    /// <summary>
    /// Server ticks from the end of the player's last stall (its first report arriving after the silence) to the first current report
    /// taken after it (one whose own tick the view-lag cap didn't clamp); null before any stall, or while it waits for one.
    /// </summary>
    public long? LastStallRecoveryOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.LastStallRecovery : null;

    /// <summary>Forced states sent to the player for its hit reactions (hitstun corrections) so far; they don't count in <see cref="BreaksOf"/>.</summary>
    public long HitstunCorrectionsOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.HitstunCorrections : 0;

    /// <summary>The hit reaction the server holds the player in, if one is running or due, else null.</summary>
    public ReactionState? ReactionOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Reaction?.State : null;

    /// <summary>The reaction's start point (the pose its forced states carry), if one is held, else null.</summary>
    public PresencePose? ReactionStartOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.Reaction?.Start : null;

    /// <summary>
    /// A held hit landed on the player with <paramref name="reaction"/>, from its own tick <see cref="ReactionState.FromTick"/>, on
    /// <paramref name="serverTick"/>: the reaction replaces any earlier one. Every running action ends (the hit interrupts it) and
    /// spacing is forgotten; the starts taken from its tick on are taken back (returned), and the history keeps no dodge or raised
    /// guard from then on (<see cref="ReportHistory.Rollback"/>). The start point is the latest accepted pose that isn't an action
    /// state from its tick on; when such a state had been taken, the server's pose goes back there and the reaction's one forced state
    /// goes out now. Null when the player isn't here.
    /// </summary>
    public HitstunResult? Hitstun(long playerId, ReactionState reaction, long serverTick)
    {
        if (!_players.TryGetValue(playerId, out var p)) return null;
        var from = Math.Max(reaction.FromTick, 0);
        var rolledBack = p.Taken.Where(t => t.Start.OwnTick >= from).ToList();
        p.Taken.RemoveAll(t => t.Start.OwnTick >= from);
        p.History.Rollback(from);
        var start = p.History.NewestWhere(e => e.OwnTick < from || !IsAction(e.Motor));
        var undone = p.History.Newest is { } newest && (start is null || newest.OwnTick != start.Value.OwnTick);
        var pose = start?.Pose ?? p.Pose;
        var rtt = p.RoundTripTicks;
        var windowEnd = Math.Max(from + rtt, serverTick + (rtt + 1) / 2) + _tuning.HitstunJitterTicks;
        windowEnd = Math.Max(Math.Min(windowEnd, serverTick + _tuning.ViewLagCapTicks), from);
        p.Reaction = new Reaction(reaction with { FromTick = from }, pose, windowEnd, start?.OwnTick ?? long.MinValue);
        p.Act = default;
        p.Space = default;
        p.Pose = pose;
        ForcedStateMessage? forced = null;
        if (undone)
        {
            forced = SendForced(p, serverTick, keepSpacing: false, cancelFrom: from);
            LogHitstun(p, "an action state after the hit had been taken", forced.Id);
        }
        return new HitstunResult(rolledBack, forced);
    }

    /// <summary>
    /// A fresh client process joined while the server holds the player in a reaction that is still running on
    /// <paramref name="serverTick"/>: one forced state carrying it, from its start point (a dropped player keeps its reaction).
    /// Null when it holds none.
    /// </summary>
    public ForcedStateMessage? ReactionOnJoin(long playerId, long serverTick)
    {
        if (!_players.TryGetValue(playerId, out var p) || p.Reaction is not { } r) return null;
        if (serverTick >= r.State.EndTick)
        {
            p.Reaction = null;
            return null;
        }
        var forced = SendForced(p, serverTick, keepSpacing: false, cancelFrom: r.State.FromTick);
        LogHitstun(p, "joined during its reaction", forced.Id);
        return forced;
    }

    /// <summary>
    /// The server holds the player dead or out (<paramref name="down"/>), or living again (a revive): while down its reports are
    /// ignored (<see cref="MotionOutcome.Down"/>), so a client can't walk its body away; back up, its next report is judged as a
    /// join's first, from the body's pose.
    /// </summary>
    public void SetDown(long playerId, bool down)
    {
        if (!_players.TryGetValue(playerId, out var p) || p.Down == down) return;
        p.Down = down;
        p.Reaction = null;
        EndActions(p);
        if (down) return;
        p.LastOwnTick = null;
        p.JudgeFromServerTick = null;
        p.JoinedAt = null;
    }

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
        p.LastServerTick = ElapsedTick(serverTick);
        p.JoinedAt = serverTick;
        p.LastFrameTick = long.MinValue;
        p.LastStartTick.Clear();
        // The new client's presses start afresh: none of the old one's may back its starts or guard windows.
        p.DodgePresses.Clear();
        p.GuardPressTick = null;
        p.LastRepeatTick = null;
        p.LastSentOwnTick = 0;
        p.LastArrivalTick = serverTick;
        p.StallCredit = 0;
        p.StallEndTick = null;
        p.Space = default;
        // The new client's own ticks needn't continue the old one's, and the history keeps one order of own ticks.
        p.History.Clear();
        EndActions(p);
        return p.Forced.Welcomed(serverTick);
    }

    /// <summary>
    /// The player left the run for good (Leave run, its reconnect window ended, the run ended). A drop (<see cref="MotionStep.Drops"/>,
    /// a lost connection) keeps the player, so its forced-state ids go on when it joins again.
    /// </summary>
    public void Leave(long playerId) => _players.Remove(playerId);

    /// <summary>The player's round trip in ticks as set (<see cref="SetRoundTrip"/>; the view-lag cap until then), or the cap for a player not here.</summary>
    public int RoundTripOf(long playerId) => _players.TryGetValue(playerId, out var p) ? p.RoundTripTicks : _tuning.ViewLagCapTicks;

    /// <summary>The player's round trip, which sizes a forced state's cancel window and a hit reaction's window (at most the view-lag cap).</summary>
    public void SetRoundTrip(long playerId, int ticks)
    {
        if (_players.TryGetValue(playerId, out var p)) p.RoundTripTicks = Math.Clamp(ticks, 0, _tuning.ViewLagCapTicks);
    }

    /// <summary>
    /// The player's round trip as its reports show it: twice the smoothed ticks from a current report's own tick to its arrival, at
    /// least twice <see cref="MotionTuning.MinOneWayDelayTicks"/> and at most the view-lag cap; null before its first current report.
    /// A clock set ahead only shortens it to that floor.
    /// </summary>
    public int? MeasuredRoundTripOf(long playerId) =>
        _players.TryGetValue(playerId, out var p) && p.OneWay is { } oneWay
            ? (int)Math.Clamp(Math.Round(2 * oneWay), 2L * _tuning.MinOneWayDelayTicks, _tuning.ViewLagCapTicks)
            : null;

    /// <summary>Sets every player's round trip (<see cref="SetRoundTrip"/>) to the one its reports show (<see cref="MeasuredRoundTripOf"/>), where they show one.</summary>
    public void ApplyMeasuredRoundTrips()
    {
        foreach (var p in _players.Values)
            if (MeasuredRoundTripOf(p.Id) is { } ticks) p.RoundTripTicks = ticks;
    }

    /// <summary>
    /// The server moves the player to <paramref name="pose"/> (a sealed room's entry, a teleport): its server pose is that pose at
    /// once, and the forced state for its owner is returned. Null when the player isn't here.
    /// </summary>
    public ForcedStateMessage? Force(long playerId, PresencePose pose, long serverTick, string reason)
    {
        if (!_players.TryGetValue(playerId, out var p)) return null;
        p.Pose = pose;
        if (p.Reaction is { } r) r.Start = pose;
        // The player broke nothing: its next starts aren't held to the spacing of the actions the move ended.
        var message = SendForced(p, serverTick, keepSpacing: false, keepRise: false);
        _log($"player {p.Id} moved by the server ({reason}); forced state {message.Id}");
        return message;
    }

    /// <summary>
    /// A request (a claim, a pick-up, an interaction) stamped with own tick <paramref name="ownTick"/> (clamped here) against the
    /// player's forced states (<see cref="ForcedStates.Judge"/>): one stamped inside an unacknowledged forced state's window is held
    /// until the acknowledgement or the limit, never judged at a pose the client is taking back. A player not here is refused.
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
            p.Forced.AppliedEarlier(report.AppliedForcedId);
            StaleReports++;
            // A new report naming an older forced state shows a live client, not a stall: acknowledging late earns no stall credit.
            p.LastArrivalTick = Math.Max(p.LastArrivalTick, serverTick);
            return MotionResult.Of(MotionOutcome.StaleForced);
        }
        // A refused or repeated packet doesn't end a silence: it doesn't shorten the stall it is credited from.
        var credit = StallCreditOf(p, serverTick);

        var own = TickClamp.Clamp(report.OwnTick, serverTick, _tuning.ViewLagCapTicks);
        var view = TickClamp.Clamp(report.ViewTick, serverTick, _tuning.ViewLagCapTicks);
        // A lead within the clock's tolerance and the hitch credit is an honest estimate: clamped, but not counted.
        var ownCounted = own.Clamped && !(report.OwnTick > serverTick && report.OwnTick - serverTick <= _tuning.OwnTickToleranceTicks + HitchCredit);
        CountClamps(p, ownCounted, view.Clamped, report, serverTick);
        var tick = own.Tick;
        if (applied == AppliedIdCheck.Acknowledges)
            p.Forced.Acknowledge(tick, report.AppliedTick > 0 ? Clamp(report.AppliedTick, serverTick) : null);
        if (p.Down)
        {
            p.LastSequence = report.Sequence;
            return MotionResult.Of(MotionOutcome.Down);
        }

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

        // A hit reaction from its tick on: action states and starts, and walk states after its window, are ignored.
        var reaction = p.Reaction;
        if (reaction is not null && tick >= reaction.State.EndTick) p.Reaction = reaction = null;
        if (reaction is not null && tick < reaction.State.FromTick) reaction = null;
        if (reaction is not null && Gate(p, reaction, report, tick) is { } why)
            return Ignored(p, reaction, report, why, frames, dodgePresses, guardPress, refusedPresses, own, view, serverTick);

        var starts = new List<ReportedStart>();
        var startGaps = new List<long>();
        var sentStarts = new List<ReportedStart>();
        List<JudgedStart>? takenSkills = null;
        var refusedStarts = new List<ReportedStart>();
        var broken = MotionLimit.None;
        var act = p.Act;
        var space = p.Space;
        var startRise = 0f;
        var airHangStarts = p.AirHangStarts;
        var aerials = new List<AerialStart>();
        // The running action's ticks and commitment when leaving it broke its commitment (the log line's numbers).
        (long Elapsed, int Commit)? commitBreak = null;
        foreach (var sent in report.Starts)
        {
            if (p.LastStartTick.TryGetValue(sent.Kind, out var last) && sent.OwnTick <= last) continue;
            var start = sent with { OwnTick = Clamp(sent.OwnTick, serverTick) };
            if (p.Forced.Refuses(start.OwnTick)) { refusedStarts.Add(start); continue; }
            var at = Judged(sent.OwnTick, serverTick, credit);
            // A start stamped before the last report taken would shorten its cooldown, spacing and commitment by that much: they count from that report.
            var gap = p.LastOwnTick is { } lastTaken ? Math.Max(at, lastTaken) : at;
            // I-frames count from the clamped tick, so starts judged apart by a stall's credit mustn't clamp closer; at the top they may lead by the hitch credit.
            var framesAt = Math.Clamp(sent.OwnTick, serverTick - _tuning.ViewLagCapTicks, serverTick + _tuning.OwnTickToleranceTicks + HitchCredit);
            var inDodge = space.Dodge is { } dodgeAt && at - dodgeAt < _dodge.TotalTicks - _tuning.DodgeSlackTicks;
            if (start.Kind == StartKind.Dodge)
            {
                var refused = false;
                if (!TakeDodgePress(p, dodgePresses, start.OwnTick))
                {
                    // Its press may be one a forced state's window refused (the client's buffer held it across the move): refused, not broken.
                    if (p.Forced.Overlaps(start.OwnTick - _dodge.BufferTicks - _tuning.DodgeSlackTicks, start.OwnTick)) refused = true;
                    else broken = MotionLimit.DodgeWithoutPress;
                }
                else if (CommittedAt(act, gap) is { } c)
                {
                    broken = MotionLimit.Committed;
                    commitBreak = c;
                }
                else if (inDodge && space.DodgeCarried) refused = true;
                else if (inDodge) broken = MotionLimit.DodgeTooSoon;
                // Starts the stall credit judged apart can clamp closer: the later one gets no i-frames, as a refused start.
                else if (space.DodgeFrames is { } framesFrom && framesAt - framesFrom < _dodge.TotalTicks - _tuning.DodgeSlackTicks) refused = true;
                if (!refused) space.DodgeFrames = framesAt;
                // A refused start's motion still plays on the client (the forced state is already applied), so it keeps its movement.
                act.DodgeStart = start.OwnTick;
                act.DodgeAt = at;
                act.DodgeRefused = refused;
                act.DodgeBudget = _dodge.Distance * _tuning.SpeedSlack;
                act.DodgeY = p.Pose.Y;
                // Even refused, it is the spacing a next start is held to, so starts inside it can't refresh the budget.
                space.Dodge = gap;
                space.DodgeCarried = false;
                if (refused) { refusedStarts.Add(start); continue; }
            }
            else
            {
                // A skill the server's record refuses is no start at all: no cap, budget or spacing.
                if (start.Kind == StartKind.Skill && _canStartSkill is { } canStart && !canStart(p.Id, new JudgedStart(start, gap), takenSkills ?? []))
                {
                    refusedStarts.Add(start);
                    continue;
                }
                var timing = _actions(start.ActionId);
                var tooSoon = space.Action is { } previous && at - previous < space.ActionSpacing - _tuning.AttackSlackTicks;
                // Only the movement skill's long press starts out of a dodge (CharacterMotor: CanAttack needs the ground).
                var outOfDodge = inDodge && !space.DodgeCarried && !(start.Kind == StartKind.Skill && timing is { MovementSkill: true });
                if (outOfDodge || (tooSoon && !space.ActionCarried)) broken = MotionLimit.AttackTooSoon;
                act.Start = start.OwnTick;
                act.StartAt = gap;
                act.Kind = start.Kind;
                act.Timing = timing;
                act.Budget = Metres(timing?.Distance) * _tuning.SpeedSlack;
                act.RunArmed = start.Kind == StartKind.Skill && timing is { } t && (t.Motors & ActionMotors.ChargeRun) != 0;
                act.RunSeen = false;
                startRise += Metres(timing?.Rise) * _tuning.SpeedSlack;
                space.Action = gap;
                space.ActionSpacing = timing?.SpacingTicks ?? _tuning.MinAttackSpacingTicks;
                space.ActionCarried = false;
                if (broken == MotionLimit.None && tooSoon) { refusedStarts.Add(start); continue; }
                // Only a taken aerial start counts against the span's: a refused one never ran.
                if (timing is { } aerial && (aerial.Motors & ActionMotors.Aerial) != 0)
                {
                    airHangStarts++;
                    if (aerial.Fall is { } fall) aerials.Add(new AerialStart(gap, fall, airHangStarts <= _tuning.AirHangStarts));
                }
            }
            if (broken != MotionLimit.None) break;
            starts.Add(start);
            startGaps.Add(gap);
            sentStarts.Add(sent);
            p.Taken.Add(new TakenStart(start, sent));
            if (p.Taken.Count > KeptStarts) p.Taken.RemoveAt(0);
            if (start.Kind == StartKind.Skill) (takenSkills ??= []).Add(new JudgedStart(start, gap));
        }
        // Every start this report carries is judged now: a start in a breaking report isn't judged again after the forced state.
        foreach (var sent in report.Starts)
            if (!p.LastStartTick.TryGetValue(sent.Kind, out var last) || sent.OwnTick > last) p.LastStartTick[sent.Kind] = sent.OwnTick;

        // Own ticks the move is judged over, at most what the bank of server time allows. Ticks the clamp merged are judged as one
        // (a server hitch's reports lead within the hitch credit, so they aren't merged). The bank is spent by the own tick's move as
        // sent, which an honest clock keeps to the server's time and its late ticks. An own tick repeated as sent
        // gets 1 at most once per slew interval of own ticks (the client's slew hold), else none. A join's first report gets the
        // server ticks since the join (within the fixed span and the bank); the acknowledging report the ticks since the forced state went out.
        var judgeTick = Judged(report.OwnTick, serverTick, credit);
        long? repeatAt = null;
        var repeatRefused = false;
        int ticks;
        double bank;
        var joinReport = false;
        if (p.LastOwnTick is { } lastOwn)
        {
            bank = Refill(p, serverTick);
            long judged = judgeTick - lastOwn;
            long spent = report.OwnTick - p.LastSentOwnTick;
            if (spent <= 0)
            {
                var allowed = p.LastRepeatTick is not { } lastRepeat || report.OwnTick - lastRepeat >= _tuning.ClockSlewIntervalTicks - 1;
                spent = allowed ? 1 : 0;
                repeatRefused = !allowed;
                if (allowed) repeatAt = report.OwnTick;
            }
            if (judged <= 0) judged = Math.Min(spent, 1);
            if (spent > bank && broken == MotionLimit.None) broken = MotionLimit.OwnTickRate;
            ticks = (int)Math.Min(judged, Math.Floor(bank));
            bank = Math.Max(bank - spent, 0);
        }
        else if (p.JudgeFromServerTick is { } sentTick)
        {
            bank = Refill(p, serverTick);
            ticks = (int)Math.Clamp(serverTick - sentTick, 1, _tuning.FirstReportTicks);
            bank = Math.Max(bank - ticks, 0);
        }
        else
        {
            // The first report after a join: its client may have moved since the join, while its clock settled, in any way it moves on
            // the ground (dodges, sprints and the shield charge's run included), so it is judged at the fastest of them.
            joinReport = true;
            ticks = p.JoinedAt is { } joined
                ? (int)Math.Clamp(serverTick - joined, _tuning.FirstReportTicks, Math.Max(_tuning.ClockBankTicks, _tuning.FirstReportTicks))
                : _tuning.FirstReportTicks;
            bank = _tuning.ClockBankTicks;
            p.JoinedAt = null;
        }
        // A lead the bank couldn't have paid for (a first report set ahead, or a clock that ran fast and stays ahead).
        var lead = report.OwnTick - serverTick - HitchCredit;
        if (broken == MotionLimit.None && lead > _tuning.ClockBankTicks + _tuning.OwnTickToleranceTicks) broken = MotionLimit.OwnTickLead;
        var slackBank = p.LastOwnTick is null ? _tuning.SlackDistance
            : Math.Min(p.SlackBank + Math.Max(ElapsedTick(serverTick) - p.LastServerTick, 0) * _tuning.SlackDistance / MotionRules.TicksPerSecond, _tuning.SlackDistance);

        // The fall's ticks are judged ticks, as the span's are (a clamped tick would give a client ahead of the server extra falling speed).
        var from = p.LastOwnTick ?? judgeTick - ticks;
        var span = Math.Max(ticks, 1);
        // Metres above the floor below the pose, when the floor is known there.
        float? height = _floorBelow?.Invoke(report.Pose) is { } floor ? report.Pose.Y - floor : null;
        var onFloor = height <= _tuning.OnFloorToleranceM;
        // A dodge off a ledge keeps its speed through the recovery while it falls (CharacterMotor.StepDodge): judged as airborne,
        // carrying the dodge's speed even when it left the floor before its invulnerable ticks sped it up. Down a ramp it stays on the floor.
        var airDodge = report.Motor == MotorKind.Dodge && act.DodgeStart is not null && report.Pose.Y < act.DodgeY && !onFloor;
        var airborne = airDodge || report.Motor is MotorKind.Air or MotorKind.Launch or MotorKind.Hover;
        // Air on the floor past a landing's or a step's few ticks is a walk: no air cap and no carried speed.
        var floorAirTicks = report.Motor == MotorKind.Air && onFloor ? p.FloorAirTicks + span : 0;
        var airOnFloor = floorAirTicks > _tuning.AirOnFloorTicks;
        Carry(p, airborne, airDodge, report.Pose.Y, height, tick);
        // Set at take-off by Carry, so read after it.
        var carryHeld = height is null ? report.Pose.Y != p.TakeOffY : !airOnFloor;
        var motorCap = StateCap(report.Motor, judgeTick, act, span, reaction is not null, airOnFloor);
        var falling = (FallingAt(p, from) + FallingAt(p, judgeTick)) / 2;
        var rest = Math.Max(motorCap, Math.Max(CarriedAt(p, tick, carryHeld), falling));
        if (joinReport) rest = Math.Max(rest, JoinSpeedCap);
        // The last report's speed covers at most the first tick of this one.
        var cap = (Math.Max(p.Momentum, rest) + (span - 1) * rest) / span;
        float? teleportLimit = joinReport
            ? Math.Max(_tuning.TeleportDistance, cap * _tuning.SpeedSlack * ticks / MotionRules.TicksPerSecond + slackBank)
            : null;
        var move = MotionRules.CheckMove(p.Pose, report.Pose, ticks, cap, _tuning, slackBank, teleportLimit);
        // Where the floor is known, a state that may leave it (a dodge, a charge run, an attack, a reaction) is on the ground on it.
        var grounded = report.Motor switch
        {
            MotorKind.Walk or MotorKind.Sprint => true,
            // The landing tick's report is still an air state, on the floor; a jump buffered for the tick after never reports the ground.
            MotorKind.Air when onFloor => true,
            MotorKind.Air or MotorKind.Launch or MotorKind.Hover => false,
            MotorKind.Dodge when airDodge => false,
            _ when height is not null => onFloor,
            MotorKind.Dodge or MotorKind.ChargeRun => true,
            _ => p.Grounded,
        };
        // A take-off inside the report climbed the ground before it left it: the span's base may be up to the floor below the pose,
        // as far as that climb's upward speed allows (a ramp jump with sparse reports).
        var flat = MathF.Sqrt((report.Pose.X - p.Pose.X) * (report.Pose.X - p.Pose.X) + (report.Pose.Z - p.Pose.Z) * (report.Pose.Z - p.Pose.Z));
        var baseY = p.BaseY;
        if (p.Grounded && !grounded && height is { } above)
            baseY = Math.Min(Math.Max(baseY, report.Pose.Y - above), baseY + flat * _tuning.MaxFloorSlope);
        var riseBudget = p.RiseBudget + startRise;
        // The states whose height must fall under gravity: air, and where the floor is known every state off it. A reaction the server
        // holds, or an attack or skill within its length that may hang or launch there, ends the span; the rise still bounds them.
        // Where the floor is known a ground report climbs only along a floor, and a landing only as high as its span's rise.
        var climbLimit = grounded && height is not null
            ? baseY + (p.Grounded ? _tuning.ClimbToleranceM + flat * _tuning.MaxFloorSlope : riseBudget + _tuning.SlackDistance)
            : float.PositiveInfinity;
        var fallSpan = !grounded && reaction is null && !ActionHangs(report.Motor, judgeTick, act)
            && (height is not null || report.Motor == MotorKind.Air);
        // The span's envelope through this report's aerial starts: each one that governs starts a segment at its tick.
        var segment = p.Span;
        var fallHang = p.FallHang;
        foreach (var aerial in aerials)
        {
            if (!aerial.Governs || segment is not { } seg) continue;
            segment = _envelope.Rebase(seg, aerial.Tick, aerial.Fall, HangTicks(fallHang));
            fallHang = false;
        }
        fallHang |= report.Motor == MotorKind.Dodge;
        var fallLimit = fallSpan && segment is { } running
            ? _envelope.At(running, judgeTick, HangTicks(fallHang)).Y + _tuning.SlackDistance
            : float.PositiveInfinity;
        var spanY = p.SpanY;
        // An air or attack report the span can't hold may follow a landing the server didn't see (its reports lost) and a jump after it.
        if (fallSpan && p.Span is not null && Airborne(report.Motor) && height is { } overFloor
            && (report.Pose.Y > fallLimit || report.Pose.Y - baseY > riseBudget + _tuning.SlackDistance)
            && LostLanding(p, judgeTick, report.Pose.Y, report.Pose.Y - overFloor, aerials) is { } landing)
        {
            segment = landing.Segment;
            fallHang = false;
            fallLimit = _envelope.At(landing.Segment, judgeTick, 0).Y + _tuning.SlackDistance;
            baseY = spanY = landing.Floor;
            riseBudget = JumpBudget + startRise;
            airHangStarts = landing.Aerials;
        }
        // The hit-stop the player deals during its dodge holds its motor while its own ticks run on.
        var dodgeTicks = _dodge.TotalTicks + _tuning.DodgeSlackTicks + _tuning.DodgeHitStopTicks;
        if (broken == MotionLimit.None)
        {
            if (move.Teleport) broken = MotionLimit.Teleport;
            else if (move.Broken) broken = repeatRefused ? MotionLimit.OwnTickRate : MotionLimit.Speed;
            else if (report.Motor == MotorKind.Dodge)
            {
                if (act.DodgeStart is null) broken = MotionLimit.DodgeWithoutStart;
                else if (judgeTick - act.DodgeAt >= dodgeTicks) broken = MotionLimit.DodgeLength;
            }
            if (broken == MotionLimit.None && !grounded && report.Pose.Y - baseY > riseBudget + _tuning.SlackDistance) broken = MotionLimit.Rise;
            if (broken == MotionLimit.None && report.Pose.Y > fallLimit) broken = MotionLimit.Fall;
            if (broken == MotionLimit.None && report.Pose.Y > climbLimit) broken = MotionLimit.Climb;
            if (broken == MotionLimit.None && report.Motor is MotorKind.Walk or MotorKind.Sprint && height > _tuning.FloorToleranceM) broken = MotionLimit.Floor;
            // A hit reaction the server holds (knockback, other), a new start or an action state of its own may end an action early;
            // nothing else may, a knockback or other state with no reaction behind it included.
            var leaves = report.Motor is MotorKind.Walk or MotorKind.Sprint or MotorKind.Air or MotorKind.Dodge
                || (IsShowing(report.Motor) && reaction is null);
            if (broken == MotionLimit.None && leaves && CommittedAt(act, judgeTick) is { } c)
            {
                broken = MotionLimit.Committed;
                commitBreak = c;
            }
        }

        p.LastSequence = report.Sequence;
        p.RefusedActions += refusedPresses + refusedStarts.Count;
        if (broken == MotionLimit.None) p.StartsTaken += starts.Count;
        // Its presses are seen, taken or not: the next report's redundant frames can't bring them back.
        if (report.Frames.Count > 0) p.LastFrameTick = Math.Max(p.LastFrameTick, report.Frames[^1].Tick);
        if (broken != MotionLimit.None)
        {
            p.Breaks++;
            var detail = broken switch
            {
                MotionLimit.Speed or MotionLimit.Teleport => FormattableString.Invariant($" ({move.Distance:0.00} m, allowed {move.Allowed:0.00})"),
                MotionLimit.Rise => FormattableString.Invariant(
                    $" ({report.Pose.Y - baseY:0.00} m above the last ground report, allowed {riseBudget + _tuning.SlackDistance:0.00})"),
                MotionLimit.Fall => FormattableString.Invariant(
                    $" ({report.Pose.Y - spanY:0.00} m above its fall span's first report, allowed {fallLimit - spanY:0.00})"),
                MotionLimit.Floor => FormattableString.Invariant($" ({height:0.00} m above the floor, allowed {_tuning.FloorToleranceM:0.00})"),
                MotionLimit.Climb => FormattableString.Invariant($" ({report.Pose.Y - baseY:0.00} m above the last ground report, allowed {climbLimit - baseY:0.00})"),
                MotionLimit.Committed when commitBreak is { } c => $" ({c.Elapsed} ticks after its start, committed for {c.Commit})",
                _ => "",
            };
            var forced = SendForced(p, serverTick, keepSpacing: true);
            LogBreak(p, broken, detail, serverTick, forced.Id);
            return new MotionResult(MotionOutcome.Forced, broken, forced, [], refusedStarts, [], refusedPresses, own, view, [], [], report.OwnTick);
        }

        p.DodgePresses.AddRange(dodgePresses);
        p.DodgePresses.RemoveAll(t => t < tick - _dodge.BufferTicks - _tuning.DodgeSlackTicks);
        if (guardPress is not null) p.GuardPressTick = guardPress;
        var budgeted = report.Motor is MotorKind.Dodge or MotorKind.Attack or MotorKind.Launch or MotorKind.Hover;
        if (report.Motor == MotorKind.Dodge) act.DodgeBudget = Math.Max(act.DodgeBudget - move.Distance, 0);
        else if (budgeted) act.Budget = Math.Max(act.Budget - move.Distance, 0);
        if (report.Motor == MotorKind.ChargeRun && act.RunArmed) act.RunSeen = true;
        else if (act.RunSeen) act.RunArmed = act.RunSeen = false;
        p.Act = act;
        p.Space = space;
        if (repeatAt is not null) p.LastRepeatTick = repeatAt;
        // An action's budget holds all of its movement, so only a speed outside one falls as the motor eases it.
        var still = Math.Max(StateCap(report.Motor, judgeTick, act, 1, reaction is not null, airOnFloor), CarriedAt(p, tick, carryHeld));
        if (!budgeted) still = Math.Max(still, FallingAt(p, judgeTick));
        p.Momentum = ticks > 0 ? Math.Min(move.Distance * MotionRules.TicksPerSecond / ticks, still) : 0;
        p.FallCap = budgeted ? 0 : p.Momentum;
        p.FallFrom = judgeTick;
        p.BaseY = grounded ? report.Pose.Y : baseY;
        p.RiseBudget = grounded ? JumpBudget + startRise : riseBudget;
        p.Grounded = grounded;
        p.AirHangStarts = grounded ? 0 : airHangStarts;
        if (grounded) p.Aerials.Clear();
        else
        {
            p.Aerials.AddRange(aerials);
            if (p.Aerials.Count > KeptAerials) p.Aerials.RemoveRange(0, p.Aerials.Count - KeptAerials);
        }
        p.FloorAirTicks = floorAirTicks;
        // A landing (an air report on the floor) ends the span too: a jump on the next tick starts a new one.
        if (!fallSpan) p.Span = null;
        else if (segment is null)
        {
            // A span that starts inside a governing aerial start's fall is governed by it.
            var governing = p.Aerials.Count > 0 && p.Aerials[^1] is { Governs: true } newest && judgeTick < AirEnd(newest) ? newest : (AerialStart?)null;
            p.Span = _envelope.Start(judgeTick, report.Pose.Y, 0, governing?.Tick ?? 0, governing?.Fall);
            p.SpanY = report.Pose.Y;
            fallHang = report.Motor == MotorKind.Dodge;
        }
        else
        {
            p.Span = segment;
            p.SpanY = spanY;
        }
        if (fallSpan) p.FallHang = fallHang;
        p.Reports.Add(new SpanReport(judgeTick, report.Pose.Y, height is { } h ? report.Pose.Y - h : null, report.Motor));
        if (p.Reports.Count > KeptSpanReports) p.Reports.RemoveAt(0);
        p.Pose = report.Pose;
        p.Motor = report.Motor;
        p.LastSentOwnTick = p.LastOwnTick is null ? report.OwnTick : Math.Max(report.OwnTick, p.LastSentOwnTick);
        p.LastOwnTick = Math.Max(judgeTick, p.LastOwnTick ?? long.MinValue);
        p.JudgeFromServerTick = null;
        p.LastServerTick = ElapsedTick(serverTick);
        p.ClockBank = bank;
        p.SlackBank = slackBank - move.SlackUsed;
        if (!own.Clamped)
        {
            // A current report: the stall it followed is over, and its own tick's age on arrival is its one-way delay.
            if (p.StallEndTick is { } stallEnd)
            {
                p.LastStallRecovery = serverTick - stallEnd;
                p.StallEndTick = null;
            }
            var oneWay = (double)(serverTick - report.OwnTick);
            p.OneWay = p.OneWay is { } smoothed ? smoothed + _tuning.ClockSmoothing * (oneWay - smoothed) : oneWay;
        }
        var dodging = report.Motor == MotorKind.Dodge && !act.DodgeRefused ? act.DodgeStart : null;
        // In a reaction the player neither dodges nor guards.
        var guarding = (report.Flags & MotionFlags.Guarding) != 0 && reaction is null;
        p.History.Add(new HistoryEntry(tick, report.Pose, report.Motor, reaction is null ? dodging : null, guarding, p.GuardPressTick));
        if (reaction is not null)
        {
            if (!IsShowing(report.Motor)) reaction.Start = report.Pose;
            reaction.LastTick = Math.Max(reaction.LastTick, tick);
        }
        return new MotionResult(MotionOutcome.Taken, MotionLimit.None, null, starts, refusedStarts, frames, refusedPresses, own, view, startGaps, sentStarts, report.OwnTick);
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

    /// <param name="keepRise">
    /// An airborne player keeps its rise base and budget (it can't jump again before it lands), so breaks can't climb; false when
    /// the server moves it elsewhere.
    /// </param>
    private ForcedStateMessage SendForced(Player p, long serverTick, bool keepSpacing, long? cancelFrom = null, bool keepRise = true)
    {
        var (airborne, baseY, riseBudget) = (!p.Grounded, p.BaseY, p.RiseBudget);
        // During a reaction every forced state carries it, from its start point, and counts as its one.
        var r = p.Reaction is { } running && serverTick < running.State.EndTick ? running : null;
        if (r is not null)
        {
            p.Pose = r.Start;
            r.ForcedSent = true;
            cancelFrom = r.State.FromTick;
        }
        var message = p.Forced.Force(p.Pose, serverTick, p.RoundTripTicks, cancelFrom, r?.State);
        // Its next accepted report is the acknowledging one, from the forced pose: judged over the ticks since this one went out.
        p.LastOwnTick = null;
        p.JudgeFromServerTick = serverTick;
        EndActions(p);
        if (keepRise && airborne)
        {
            p.Grounded = false;
            p.BaseY = baseY;
            p.RiseBudget = riseBudget;
        }
        if (keepSpacing) p.Space.DodgeCarried = p.Space.ActionCarried = true;
        else p.Space = default;
        return message;
    }

    // A forced state, a join: the client ends every action and stands still at the pose (ForcedStateMessage's contract).
    private void EndActions(Player p)
    {
        p.Motor = MotorKind.Walk;
        p.Momentum = 0;
        p.FallCap = 0;
        p.InAir = false;
        p.CarryUntil = long.MinValue;
        p.BaseY = p.Pose.Y;
        p.Grounded = true;
        p.RiseBudget = JumpBudget;
        p.FloorAirTicks = 0;
        p.Span = null;
        p.AirHangStarts = 0;
        p.Aerials.Clear();
        p.Reports.Clear();
        p.Act = default;
    }

    private static bool IsAction(MotorKind motor) => motor is MotorKind.Dodge or MotorKind.Attack or MotorKind.ChargeRun or MotorKind.Launch or MotorKind.Hover;

    private static bool IsShowing(MotorKind motor) => motor is MotorKind.Knockback or MotorKind.Other;

    /// <summary>
    /// Why a report from a running reaction's tick on is ignored, or null when it is judged as usual: an action state or a start not
    /// seen yet stamped from the reaction's tick on; a walk, sprint or air state after the window, after the forced state, after the
    /// reaction showed, or not newer than the last taken; a report showing the reaction further from the start point than its knockback.
    /// </summary>
    private string? Gate(Player p, Reaction r, PlayerReportMessage report, long tick)
    {
        var newStart = report.Starts.Any(s => s.OwnTick >= r.State.FromTick
            && (!p.LastStartTick.TryGetValue(s.Kind, out var last) || s.OwnTick > last));
        if (IsAction(report.Motor) || newStart) return "an action during its reaction";
        if (IsShowing(report.Motor))
        {
            r.Shown = true;
            var dx = report.Pose.X - r.Start.X;
            var dz = report.Pose.Z - r.Start.Z;
            var allowed = r.State.DistanceAt(tick) * _tuning.SpeedSlack + _tuning.SlackDistance;
            return MathF.Sqrt(dx * dx + dz * dz) > allowed ? "moved past its knockback" : null;
        }
        if (tick <= r.LastTick) return "";
        if (r.Shown || r.ForcedSent || tick >= r.WindowEnd) return "a walk state after its window";
        return null;
    }

    // An ignored report during a reaction: its frames count, its starts are refused, and its pose is never taken; the reaction's
    // one forced state goes out unless it went already (an empty reason never sends one: a late report stamped before the last).
    private MotionResult Ignored(Player p, Reaction r, PlayerReportMessage report, string why, List<ReportedInput> frames, List<long> dodgePresses,
        long? guardPress, int refusedPresses, ClampedTick own, ClampedTick view, long serverTick)
    {
        var refused = new List<ReportedStart>();
        foreach (var sent in report.Starts)
        {
            if (p.LastStartTick.TryGetValue(sent.Kind, out var last) && sent.OwnTick <= last) continue;
            refused.Add(sent with { OwnTick = Clamp(sent.OwnTick, serverTick) });
            p.LastStartTick[sent.Kind] = sent.OwnTick;
        }
        p.LastSequence = report.Sequence;
        p.RefusedActions += refusedPresses + refused.Count;
        if (report.Frames.Count > 0) p.LastFrameTick = Math.Max(p.LastFrameTick, report.Frames[^1].Tick);
        p.DodgePresses.AddRange(dodgePresses);
        if (guardPress is not null) p.GuardPressTick = guardPress;
        ForcedStateMessage? forced = null;
        if (!r.ForcedSent && why.Length > 0)
        {
            forced = SendForced(p, serverTick, keepSpacing: false);
            LogHitstun(p, why, forced.Id);
        }
        return new MotionResult(MotionOutcome.Hitstun, MotionLimit.None, forced, [], refused, frames, refusedPresses, own, view, [], [], report.OwnTick);
    }

    private void LogHitstun(Player p, string why, uint id)
    {
        p.HitstunCorrections++;
        _log($"player {p.Id} {HitstunLine} ({why}); forced state {id}; {p.HitstunCorrections} in all");
    }

    /// <summary>
    /// A tick as the gaps between ticks (own-tick rate, start spacing, dodge length, action duration and commitment) are judged: as sent,
    /// at most the clock's tolerance plus the hitch credit ahead of the server and the view-lag cap plus a stall's credit behind. Starts
    /// and reports held back together (a client stall, a server hitch) keep their gaps, while far-past or far-ahead claims still bunch at the ends.
    /// </summary>
    private long Judged(long tick, long serverTick, long credit) =>
        Math.Clamp(tick, serverTick - _tuning.ViewLagCapTicks - credit, serverTick + _tuning.OwnTickToleranceTicks + HitchCredit);

    /// <summary>
    /// The stall credit on this report's arrival: after a silence longer than the view-lag cap, the whole silence (at most
    /// <see cref="MotionTuning.ClockBankTicks"/>), going down by the server ticks since it was given. The floor then sits a cap before
    /// the last arrival, covering the held reports' one-way delay.
    /// </summary>
    private long StallCreditOf(Player p, long serverTick)
    {
        var silence = serverTick - p.LastArrivalTick;
        p.LastArrivalTick = Math.Max(p.LastArrivalTick, serverTick);
        // The wait for a join's first report (the scene loads, the clock syncs) is no stall.
        if (silence > _tuning.ViewLagCapTicks && p.JoinedAt is null)
        {
            p.Stalls++;
            p.StallEndTick = serverTick;
            p.LastStallRecovery = null;
        }
        var credit = Math.Max(p.StallCredit - Math.Max(serverTick - p.StallCreditTick, 0), 0);
        if (silence > _tuning.ViewLagCapTicks && Math.Min(silence, _tuning.ClockBankTicks) > credit)
        {
            credit = Math.Min(silence, _tuning.ClockBankTicks);
            p.StallCredit = credit;
            p.StallCreditTick = serverTick;
        }
        return credit;
    }

    /// <summary>Metres an airborne span may rise above the last ground report, before the slack and its skills' rise: the jump's, with the speed slack.</summary>
    public float JumpBudget => _jumpHeight * _tuning.SpeedSlack;

    // Metres from the action data, which comes from outside: missing or bad is none.
    private static float Metres(float? value) => value is { } v && float.IsFinite(v) && v > 0 ? v : 0;

    private static long Clamp(long tick, long serverTick, int capTicks) => TickClamp.Clamp(tick, serverTick, capTicks).Tick;

    private long Clamp(long tick, long serverTick) => Clamp(tick, serverTick, _tuning.ViewLagCapTicks);

    // The fastest a player moves on the ground: a sprint, dodges back to back, or a charge run (its start isn't seen before the first report).
    private float JoinSpeedCap => Math.Max(Math.Max(_tuning.SprintSpeedCap, _tuning.ChargeRunSpeedCap),
        _dodge.Distance * MotionRules.TicksPerSecond / Math.Max(_dodge.TotalTicks, 1));

    // During a hitch the bank may hold its late ticks too: the reports held back by it arrive together, each one own tick on.
    private double Refill(Player p, long serverTick) =>
        Math.Min(p.ClockBank + Math.Max(ElapsedTick(serverTick) - p.LastServerTick, 0) * (double)_tuning.ClockRateLimit, _tuning.ClockBankTicks + HitchCredit);

    /// <summary>
    /// The cap of <paramref name="motor"/> at judged own tick <paramref name="tick"/> over <paramref name="ticks"/> own ticks: a raised one
    /// needs a taken start the lookup knows (a skill's whose data has the state for the skill states) and holds within its action's
    /// duration, as far as its budget left allows on top of the walk's; a charge run's is held while its reports stay in it. Else
    /// the walk's. A knockback or other state has its own cap only during a reaction the server holds, and air on the floor past its
    /// few ticks (<paramref name="airOnFloor"/>) has none, else the walk's.
    /// </summary>
    private float StateCap(MotorKind motor, long tick, in Actions a, int ticks, bool inReaction, bool airOnFloor)
    {
        var walk = _tuning.WalkSpeedCap;
        switch (motor)
        {
            case MotorKind.Dodge:
                return Budgeted(_tuning.DodgeSpeedCap, a.DodgeBudget, ticks);
            case MotorKind.Attack or MotorKind.ChargeRun or MotorKind.Launch or MotorKind.Hover:
                if (a.Timing is not { } timing || a.Start is null) return walk;
                var within = tick - a.StartAt <= timing.DurationTicks + _tuning.AttackSlackTicks;
                if (motor == MotorKind.Attack) return within ? Budgeted(_tuning.AttackSpeedCap, a.Budget, ticks) : walk;
                if (a.Kind != StartKind.Skill) return walk;
                if (motor == MotorKind.ChargeRun) return a.RunArmed && (a.RunSeen || within) ? _tuning.ChargeRunSpeedCap : walk;
                var state = motor == MotorKind.Launch ? ActionMotors.Launch : ActionMotors.Hover;
                return within && (timing.Motors & state) != 0 ? Budgeted(_tuning.CapOf(motor), a.Budget, ticks) : walk;
            case MotorKind.Knockback or MotorKind.Other:
                return inReaction ? _tuning.CapOf(motor) : walk;
            case MotorKind.Air when airOnFloor:
                return walk;
            default:
                return _tuning.CapOf(motor);
        }
    }

    /// <summary>
    /// The running attack or skill's own ticks since its start at judged tick <paramref name="tick"/> and its commitment, when its
    /// owner may not yet leave it other than by a new start (<see cref="ActionTiming.CommitTicks"/>, less the attack slack); else null.
    /// A dodge started after it had already left it.
    /// </summary>
    private (long Elapsed, int Commit)? CommittedAt(in Actions a, long tick)
    {
        if (a.Start is null || a.Timing is not { CommitTicks: > 0 } timing) return null;
        if (a.DodgeStart is not null && a.DodgeAt > a.StartAt) return null;
        var elapsed = tick - a.StartAt;
        return elapsed < timing.CommitTicks - _tuning.AttackSlackTicks ? (elapsed, timing.CommitTicks) : null;
    }

    private float Budgeted(float cap, float budget, int ticks) =>
        Math.Min(cap, _tuning.WalkSpeedCap + budget * MotionRules.TicksPerSecond / (_tuning.SpeedSlack * Math.Max(ticks, 1)));

    private float FallingAt(Player p, long tick) => p.FallCap <= 0 ? 0
        : Math.Max(p.FallCap - _tuning.CapFallRate * Math.Max(tick - p.FallFrom, 0) / MotionRules.TicksPerSecond, 0);

    // Airborne, the carry holds while held (away from the take-off height, or where the floor is known, not on it past its few ticks).
    private float CarriedAt(Player p, long tick, bool held) =>
        p.InAir ? (tick - p.CarryFrom <= _tuning.MaxAirCarryTicks && held ? p.CarryCap : 0)
        : tick < p.CarryUntil ? p.CarryCap : 0;

    private int HangTicks(bool dodged) => dodged ? _tuning.DodgeHitStopTicks : 0;

    // The last tick an aerial start's fall runs (its schedule runs the fall slack's ticks late).
    private long AirEnd(AerialStart a) =>
        a.Tick + Math.Max(a.Fall.HangTicks + a.Fall.DropTicks, a.Fall.SlowTicks) + _tuning.FallSlackTicks;

    /// <summary>
    /// A landing the server didn't see (the landing's reports lost, a jump after it): the newest gap between two taken reports, or the
    /// last one and this report, of 2 or more own ticks, that the fastest fall from the air reports before it reaches the floor inside
    /// (gravity, a jump cut short or the fall cap, from their speed; air or attack reports), where a jump from that floor taken in the rest of the gap holds
    /// every report after it, this one included, through the aerial starts since. Its envelope starts at the earliest such landing on
    /// the gap's floor (the highest floor below its ends, at most the height before it), late by up to the gap's end.
    /// </summary>
    private (FallSegment Segment, float Floor, int Aerials)? LostLanding(Player p, long tick, float y, float floorNow, List<AerialStart> fresh)
    {
        var reports = p.Reports;
        for (var i = reports.Count - 1; i >= 1; i--)
        {
            var last = i + 1 == reports.Count;
            // A ground state after the gap ended the span there: no landing before it is looked for.
            if (!last && !Airborne(reports[i + 1].Motor)) break;
            var before = reports[i - 1];
            var from = reports[i];
            var nextTick = last ? tick : reports[i + 1].Tick;
            var nextFloor = last ? floorNow : reports[i + 1].Floor;
            if (!Airborne(before.Motor) || !Airborne(from.Motor) || from.Floor is not { } fromFloor || nextFloor is not { } toFloor) continue;
            var gap = nextTick - from.Tick;
            if (gap < 2) continue;
            var floor = Math.Min(from.Y, Math.Max(fromFloor, toFloor));
            long? landed = null;
            for (var dt = 1; dt < gap && landed is null; dt++)
                if (Lowest(before, from, dt) <= floor + _tuning.OnFloorToleranceM) landed = from.Tick + dt;
            if (landed is not { } land) continue;
            var since = p.Aerials.Concat(fresh).Where(a => a.Tick >= land).OrderBy(a => a.Tick).ToList();
            var segment = _envelope.Start(land, floor, (int)(nextTick - land));
            var next = 0;
            var holds = true;
            for (var j = i + 1; j <= reports.Count && holds; j++)
            {
                var (at, height) = j < reports.Count ? (reports[j].Tick, reports[j].Y) : (tick, y);
                for (; next < since.Count && since[next].Tick <= at; next++)
                    if (next < _tuning.AirHangStarts) segment = _envelope.Rebase(segment, since[next].Tick, since[next].Fall, 0);
                holds = height <= _envelope.At(segment, at, 0).Y + _tuning.SlackDistance;
            }
            if (holds) return (segment, floor, since.Count);
        }
        return null;
    }

    // Air and attack states speed up downward no faster than a fall (an aerial attack slower; the slam's drop faster, which only hides
    // a landing from the search).
    private static bool Airborne(MotorKind motor) => motor is MotorKind.Air or MotorKind.Attack;

    // The lowest a body in the air may be dt ticks after report b, with a the air report before it: it speeds up downward at most at
    // the fall acceleration (so its height plus half that times t squared is convex through a and b), and falls no faster than the cap.
    private float Lowest(SpanReport a, SpanReport b, int dt)
    {
        var span = Math.Max(b.Tick - a.Tick, 1);
        var slope = (b.Y - a.Y) / span;
        var convex = b.Y + slope * dt - _fallAcceleration / 2 * (dt / (float)MotionRules.TicksPerSecond) * ((dt + span) / (float)MotionRules.TicksPerSecond);
        return Math.Max(convex, b.Y - _maxFallSpeed * dt / MotionRules.TicksPerSecond);
    }

    /// <summary>A launch or hover skill whose data has the state, taken and within its length at judged own tick <paramref name="tick"/>.</summary>
    private bool ActionHangs(MotorKind motor, long tick, in Actions a)
    {
        if (motor is not (MotorKind.Launch or MotorKind.Hover) || a.Timing is not { } timing || a.Start is null) return false;
        if (tick - a.StartAt > timing.DurationTicks + _tuning.AttackSlackTicks) return false;
        var state = motor == MotorKind.Launch ? ActionMotors.Launch : ActionMotors.Hover;
        return a.Kind == StartKind.Skill && (timing.Motors & state) != 0;
    }

    // Uses up a dodge press within the buffer before the start: one press backs one start.
    private bool TakeDodgePress(Player p, List<long> fresh, long startTick)
    {
        var earliest = startTick - _dodge.BufferTicks - _tuning.DodgeSlackTicks;
        var kept = p.DodgePresses.FindIndex(t => t >= earliest && t <= startTick);
        if (kept >= 0) { p.DodgePresses.RemoveAt(kept); return true; }
        var sent = fresh.FindIndex(t => t >= earliest && t <= startTick);
        if (sent >= 0) { fresh.RemoveAt(sent); return true; }
        return false;
    }

    // A fast move carried into the air keeps the speed it moved at while airborne away from the take-off height (up to the longest
    // air time from the first take-off) and, once it left that height (or the floor, where it is known), for the landing's ticks after;
    // a jump in them carries it on, still counted from that first take-off. Run before the report is judged: a forced state resets it.
    private void Carry(Player p, bool airborne, bool airDodge, float y, float? height, long ownTick)
    {
        if (airborne && p.InAir && airDodge) p.CarryCap = Math.Max(p.CarryCap, p.Momentum);
        if (airborne && !p.InAir)
        {
            if (ownTick < p.CarryUntil) p.CarryCap = Math.Max(p.CarryCap, p.Momentum);
            else
            {
                p.CarryCap = p.Momentum;
                p.CarryFrom = ownTick;
            }
            p.TakeOffY = p.Pose.Y;
            p.CarryLeft = false;
            p.InAir = true;
        }
        else if (!airborne && p.InAir)
        {
            p.InAir = false;
            p.CarryUntil = p.CarryLeft && ownTick - p.CarryFrom <= _tuning.MaxAirCarryTicks ? ownTick + _tuning.LandingCarryTicks : long.MinValue;
        }
        if (p.InAir && (height is { } h ? h > _tuning.OnFloorToleranceM : y != p.TakeOffY)) p.CarryLeft = true;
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

    private void LogBreak(Player p, MotionLimit broken, string detail, long serverTick, uint id)
    {
        p.BreaksSinceLine++;
        if (p.LastBreakLine is { } last && serverTick - last < _tuning.LogIntervalTicks) return;
        _log($"player {p.Id} {ForcedLine}: {broken}{detail}; forced state {id}; {p.BreaksSinceLine} since the last line, {p.Breaks} in all");
        p.LastBreakLine = serverTick;
        p.BreaksSinceLine = 0;
    }
}
