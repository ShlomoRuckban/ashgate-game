using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Targets;

/// <summary>States of something that gets hit (training dummy, later enemies).</summary>
public enum TargetState
{
    Standing,

    /// <summary>Reeling from a hit for <see cref="TargetTuning.FlinchTicks"/>.</summary>
    Flinch,

    /// <summary>Knocked off balance for <see cref="TargetTuning.StaggerTicks"/>; an attacker doesn't swing.</summary>
    Staggered,

    /// <summary>Launched: in the air until it lands, then <see cref="Downed"/>. Basic hits pop it (decaying per airtime).</summary>
    Airborne,

    /// <summary>Lying on the ground after a launch, for <see cref="TargetTuning.DownedTicks"/>. Only the down attack hits it.</summary>
    Downed,

    /// <summary>Getting up for <see cref="TargetTuning.GetUpTicks"/>. Attacks pass over it; invulnerable from its first tick (<see cref="TargetTuning.GetUpInvulnerableTicks"/>).</summary>
    GettingUp,

    /// <summary>Spawning in for the spawn ticks given at construction, then <see cref="Standing"/>. Attacks pass over it.</summary>
    Spawning,

    /// <summary>Dead (<see cref="TargetStateMachine.Die"/>). Final: hits are ignored and attacks pass over it; it still falls.</summary>
    Dead,
}

/// <summary>What a landed hit did to a target, for the brain and effects.</summary>
public enum TargetReaction
{
    /// <summary>Nothing: not a landed hit, or the target is down, getting up, spawning or dead.</summary>
    Ignored,

    /// <summary>It landed, but poise or super armor kept the target from moving (no flinch, knockback, launch or pop).</summary>
    Absorbed,

    /// <summary>It landed and the target reacted as its state allows (flinch, knockback, launch, pop or slam).</summary>
    Moved,
}

/// <summary>Tunable numbers for a <see cref="TargetStateMachine"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record TargetTuning
{
    /// <summary>Ticks a landed hit keeps the target flinching (0 = never flinches).</summary>
    public int FlinchTicks { get; init; } = 12;

    /// <summary>Ticks a stagger lasts (0 = never staggers).</summary>
    public int StaggerTicks { get; init; } = 90;

    /// <summary>Downward acceleration while off the floor, m/s².</summary>
    public float Gravity { get; init; } = 28f;

    /// <summary>Fastest fall, m/s.</summary>
    public float MaxFallSpeed { get; init; } = 30f;

    /// <summary>Highest <see cref="LaunchHeight"/> sanitizing allows, metres.</summary>
    public const float MaxLaunchHeight = 5f;

    /// <summary>How high a launch lifts the target's feet above the floor it stood on, metres. Pops never take it higher.</summary>
    public float LaunchHeight { get; init; } = 1.4f;

    /// <summary>Rise of the first basic hit's pop on an airborne target, metres. Each later pop in the same airtime rises less.</summary>
    public float PopHeight { get; init; } = 0.6f;

    /// <summary>Pops per airtime: pop k (0-based) rises <see cref="PopHeight"/> × (1 − k / PopCount); from then on hits don't pop (0 = never).</summary>
    public int PopCount { get; init; } = 4;

    /// <summary>
    /// How much lower each pop peaks than the launch or pop before it in the same airtime, metres,
    /// so a juggle steps down instead of returning to the launch peak.
    /// </summary>
    public float PopPeakDrop { get; init; } = 0.2f;

    /// <summary>Smallest <see cref="PopPeakDrop"/> sanitizing allows, metres: at 0 the pops hang near the launch peak again.</summary>
    public const float MinPopPeakDrop = 0.05f;

    /// <summary>
    /// Least a pop must lift the feet above where they are hit, metres; a hit that would lift
    /// less isn't a pop (no lift, no pop used), so it doesn't spend a pop on a twitch.
    /// </summary>
    public float MinPopLift { get; init; } = 0.15f;

    /// <summary>Ticks the target lies on the ground after landing from a launch.</summary>
    public int DownedTicks { get; init; } = 60;

    /// <summary>Ticks getting up takes, after <see cref="DownedTicks"/>.</summary>
    public int GetUpTicks { get; init; } = 20;

    /// <summary>Invulnerable ticks from the first tick of getting up; longer than <see cref="GetUpTicks"/> means it stands up still invulnerable.</summary>
    public int GetUpInvulnerableTicks { get; init; } = 30;

    /// <summary>
    /// After getting up, ticks of being upright and vulnerable during which a launcher hit
    /// only flinches the target, so launch, land, get up, relaunch can't lock it.
    /// </summary>
    public int RelaunchGuardTicks { get; init; } = 45;

    /// <summary>Downward speed an air slam drives an airborne target at, m/s (at most <see cref="MaxFallSpeed"/>).</summary>
    public float SlamDriveSpeed { get; init; } = 18f;

    /// <summary>The target's poise (default: max poise 0, never armored).</summary>
    public PoiseTuning Poise { get; init; } = new();

    /// <summary>When a launcher launches the target; while it resists, a launcher acts like a basic hit and basic hits don't pop it.</summary>
    public LaunchRule Launch { get; init; } = LaunchRule.Always;

    /// <summary>Whether hits it receives freeze it at first (false for bosses, whose pattern runs on the world tick; see <see cref="TargetStateMachine.ReceivesHitStop"/>).</summary>
    public bool ReceivesHitStop { get; init; } = true;

    /// <summary>Rise of pop <paramref name="index"/> (0-based) in one airtime, metres; 0 once the pops are used up.</summary>
    public float PopRise(int index) =>
        index < 0 || index >= PopCount ? 0f : PopHeight * (1f - (float)index / PopCount);

    public TargetTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new TargetTuning();
        var result = this;
        if (FlinchTicks < 0)
        {
            problems.Add($"{nameof(FlinchTicks)} {FlinchTicks} must be 0 or more; using {defaults.FlinchTicks}");
            result = result with { FlinchTicks = defaults.FlinchTicks };
        }
        if (StaggerTicks < 0)
        {
            problems.Add($"{nameof(StaggerTicks)} {StaggerTicks} must be 0 or more; using {defaults.StaggerTicks}");
            result = result with { StaggerTicks = defaults.StaggerTicks };
        }
        if (!(Gravity > 0f) || !float.IsFinite(Gravity))
        {
            problems.Add($"{nameof(Gravity)} {Gravity} must be above 0; using {defaults.Gravity}");
            result = result with { Gravity = defaults.Gravity };
        }
        if (!(MaxFallSpeed > 0f) || !float.IsFinite(MaxFallSpeed))
        {
            problems.Add($"{nameof(MaxFallSpeed)} {MaxFallSpeed} must be above 0; using {defaults.MaxFallSpeed}");
            result = result with { MaxFallSpeed = defaults.MaxFallSpeed };
        }
        if (!(LaunchHeight > 0f) || !float.IsFinite(LaunchHeight) || LaunchHeight > MaxLaunchHeight)
        {
            problems.Add($"{nameof(LaunchHeight)} {LaunchHeight} must be above 0 and at most {MaxLaunchHeight}; using {defaults.LaunchHeight}");
            result = result with { LaunchHeight = defaults.LaunchHeight };
        }
        if (!(PopHeight >= 0f) || !float.IsFinite(PopHeight))
        {
            problems.Add($"{nameof(PopHeight)} {PopHeight} must be 0 or more; using {defaults.PopHeight}");
            result = result with { PopHeight = defaults.PopHeight };
        }
        if (!float.IsFinite(PopPeakDrop) || PopPeakDrop > MaxLaunchHeight)
        {
            problems.Add($"{nameof(PopPeakDrop)} {PopPeakDrop} must be {MinPopPeakDrop} to {MaxLaunchHeight}; using {defaults.PopPeakDrop}");
            result = result with { PopPeakDrop = defaults.PopPeakDrop };
        }
        else if (PopPeakDrop < MinPopPeakDrop)
        {
            problems.Add($"{nameof(PopPeakDrop)} {PopPeakDrop} is below {MinPopPeakDrop}, which lets pops hang near the launch peak again; using {MinPopPeakDrop}");
            result = result with { PopPeakDrop = MinPopPeakDrop };
        }
        if (!(MinPopLift >= 0f) || !float.IsFinite(MinPopLift) || MinPopLift > MaxLaunchHeight)
        {
            problems.Add($"{nameof(MinPopLift)} {MinPopLift} must be 0 to {MaxLaunchHeight}; using {defaults.MinPopLift}");
            result = result with { MinPopLift = defaults.MinPopLift };
        }
        if (!(SlamDriveSpeed > 0f) || !float.IsFinite(SlamDriveSpeed))
        {
            problems.Add($"{nameof(SlamDriveSpeed)} {SlamDriveSpeed} must be above 0; using {defaults.SlamDriveSpeed}");
            result = result with { SlamDriveSpeed = defaults.SlamDriveSpeed };
        }
        result = result with { Poise = (Poise ?? defaults.Poise).Sanitized(out var poiseProblems) };
        problems.AddRange(poiseProblems.Select(p => $"{nameof(Poise)}: {p}"));
        if (!Enum.IsDefined(Launch))
        {
            problems.Add($"{nameof(Launch)} {Launch} is not a launch rule; using {defaults.Launch}");
            result = result with { Launch = defaults.Launch };
        }
        var found = problems;
        int Ticks(int value, int fallback, string name)
        {
            if (value >= 0) return value;
            found.Add($"{name} {value} must be 0 or more; using {fallback}");
            return fallback;
        }
        return result with
        {
            PopCount = Ticks(PopCount, defaults.PopCount, nameof(PopCount)),
            DownedTicks = Ticks(DownedTicks, defaults.DownedTicks, nameof(DownedTicks)),
            GetUpTicks = Ticks(GetUpTicks, defaults.GetUpTicks, nameof(GetUpTicks)),
            GetUpInvulnerableTicks = Ticks(GetUpInvulnerableTicks, defaults.GetUpInvulnerableTicks, nameof(GetUpInvulnerableTicks)),
            RelaunchGuardTicks = Ticks(RelaunchGuardTicks, defaults.RelaunchGuardTicks, nameof(RelaunchGuardTicks)),
        };
    }
}

/// <summary>
/// The engine-free state of a target, stepped once per tick of the target's
/// own clock. While <see cref="Frozen"/> (hit-stop) a step does nothing, so
/// the target's tick, its state timers and its motion pause together.
/// It also owns the target's <see cref="Velocity"/> (world space, Y up): the
/// body moves by it each tick and reports what the collision response left
/// with <see cref="SyncAfterMove"/>. Gravity applies while off the floor.
/// A launcher sends it <see cref="TargetState.Airborne"/>; it lands
/// <see cref="TargetState.Downed"/>, then gets up (<see cref="TargetState.GettingUp"/>)
/// with a short invulnerable window. <see cref="JuggleMath"/> bounds the airtime.
/// </summary>
public sealed class TargetStateMachine
{
    /// <summary>Seconds per tick at the fixed 60 Hz physics rate.</summary>
    public const float DefaultTickSeconds = 1f / 60f;

    private Vector2 _planar;
    private int _planarTicksLeft;
    private float _verticalSpeed;

    // Launch and juggle: the body's height (feet), the floor it last stood on, the airtime's peak, the latest launch or pop peak and pops used.
    private float _height;
    private float _floorHeight;
    private float _peakHeight;
    private float _lastPeak;
    private int _popsUsed;
    private float _tickSeconds = DefaultTickSeconds;

    // Scales launch and pop rises; only a killing blow sets it (TakeKillingHit).
    private float _riseScale = 1f;

    // A launcher that pulls in launches once the pull's drive has run: steps left until then (0 = none), its height factor,
    // and whether its hit broke the poise (which earns the launch through super armor, as for a hit that launches at once).
    private int _launchDelay;
    private float _pendingLaunchFactor = 1f;
    private bool _pendingBrokePoise;

    // Set only during a killing blow: armor and super armor no longer matter once the target dies.
    private bool _killingBlow;

    /// <param name="spawnTicks">Ticks of the target's clock it spends <see cref="TargetState.Spawning"/> before standing; 0 or less starts it standing.</param>
    public TargetStateMachine(TargetTuning tuning, int spawnTicks = 0)
    {
        Tuning = tuning;
        ReceivesHitStop = tuning.ReceivesHitStop;
        Poise = new Poise(tuning.Poise ?? new PoiseTuning());
        if (spawnTicks <= 0) return;
        State = TargetState.Spawning;
        StateTicksLeft = spawnTicks;
    }

    public TargetTuning Tuning { get; }

    /// <summary>The target's poise; stepped with the target's clock.</summary>
    public Poise Poise { get; }

    /// <summary>Whether the target's break gauge is broken, for <see cref="LaunchRule.WhileGaugeBroken"/> (set by its owner).</summary>
    public bool GaugeBroken { get; set; }

    /// <summary>
    /// Super armor, set by the owner (a windup's uninterruptible tail, a boss): landed hits still deal damage but
    /// cause no flinch, knockback, launch or pop. Only a launch rule that is gated and open right now
    /// (<see cref="LaunchRule.WhileGaugeBroken"/> with the gauge broken, <see cref="LaunchRule.WhilePoiseBroken"/> with poise
    /// <see cref="PoiseState.Broken"/>) still lets a launcher launch it and a hit pop or slam it in the air. Poise still takes damage,
    /// and the hit that breaks the poise is earned: it reacts as if the target weren't unflinchable (later hits while broken don't),
    /// unless <see cref="HoldsPoise"/> keeps the poise from breaking.
    /// </summary>
    public bool Unflinchable { get; set; }

    /// <summary>
    /// Set by the owner while a windup can't be interrupted: hits still take poise, but never below 1, so the break
    /// comes on the first hit after the attack goes live and a mashed armored enemy still attacks (working assumption 8).
    /// </summary>
    public bool HoldsPoise { get; set; }

    /// <summary>Whether a launcher would launch the target now, by its <see cref="TargetTuning.Launch"/> rule.</summary>
    public bool Launchable => Tuning.Launch switch
    {
        LaunchRule.WhilePoiseBroken => !Poise.IsArmored,
        LaunchRule.WhileGaugeBroken => GaugeBroken,
        _ => true,
    };

    public TargetState State { get; private set; } = TargetState.Standing;

    /// <summary>Steps left in the current timed state (0 when <see cref="TargetState.Standing"/>).</summary>
    public int StateTicksLeft { get; private set; }

    /// <summary>The target's own tick: steps taken while not frozen.</summary>
    public long Tick { get; private set; }

    public bool Frozen { get; set; }

    /// <summary>Whether the body was on the floor after its last move. Starts false, so a target placed in the air falls.</summary>
    public bool OnFloor { get; private set; }

    /// <summary>The velocity the body should move by this tick, m/s.</summary>
    public Vector3 Velocity => new(_planar.X, _verticalSpeed, _planar.Y);

    /// <summary>Ticks of the target's own clock the current horizontal drive still lasts.</summary>
    public int DriveTicksLeft => _planarTicksLeft;

    /// <summary>
    /// Whether the latest <see cref="TakeHit(HitOutcome, Vector3, HitReaction, float, AttackKind, int, float)"/> started a
    /// knockback drive: false when that hit was absorbed, ignored or didn't push, even while an older drive still runs.
    /// </summary>
    public bool LastHitPushed { get; private set; }

    /// <summary>Steps left of the get-up invulnerability.</summary>
    public int InvulnerableTicksLeft { get; private set; }

    /// <summary>In the get-up invulnerable window.</summary>
    public bool IsInvulnerable => InvulnerableTicksLeft > 0;

    /// <summary>Upright, vulnerable ticks left in which a launcher hit only flinches (<see cref="TargetTuning.RelaunchGuardTicks"/>).</summary>
    public int RelaunchGuardTicksLeft { get; private set; }

    /// <summary>
    /// Whether a landed hit's hit-stop freezes this target. Not while downed: the downed and
    /// get-up timers keep running, so down attack hits can't keep a target down longer.
    /// A dead target does: the killing blow freezes it like any landed hit. Never while <see cref="ReceivesHitStop"/> is false.
    /// </summary>
    public bool TakesHitStop => ReceivesHitStop && State != TargetState.Downed;

    /// <summary>Whether hits it receives may freeze it; starts as <see cref="TargetTuning.ReceivesHitStop"/>, and its owner may change it (a boss while broken).</summary>
    public bool ReceivesHitStop { get; set; }

    /// <summary>How the target lies, for the resolver: attacks pass over it while down, getting up, spawning or dead.</summary>
    public TargetPosture Posture => State switch
    {
        TargetState.Downed => TargetPosture.Downed,
        TargetState.GettingUp => TargetPosture.GettingUp,
        TargetState.Spawning => TargetPosture.Spawning,
        TargetState.Dead => TargetPosture.Dead,
        _ => TargetPosture.Upright,
    };

    /// <summary>The body's height (feet) as of the last <see cref="SyncAfterMove"/>, metres.</summary>
    public float Height => _height;

    /// <summary>Highest the feet may get in the current airtime: the launch floor plus the launch's height (<see cref="Launch"/>).</summary>
    public float PeakHeight => _peakHeight;

    /// <summary>Peak of the latest launch or pop in the current airtime; the next pop peaks at least <see cref="TargetTuning.PopPeakDrop"/> lower.</summary>
    public float LastPeak => _lastPeak;

    /// <summary>Pops used in the current airtime.</summary>
    public int PopsUsed => _popsUsed;

    /// <summary>
    /// Applies a resolved hit. A landed basic hit (re)starts the flinch on the
    /// ground and pops an airborne target; a launcher launches it, except during
    /// the relaunch guard after getting up, when it flinches like a basic hit; a slam
    /// drives an airborne target down and is a basic hit on the ground. An avoided
    /// hit changes nothing, a basic hit doesn't cut a stagger short, and a
    /// target down, getting up, spawning or dead ignores hits: the resolver passes over it, and
    /// the down attack's hit (whose damage the health takes) neither relaunches it nor extends its downed time.
    /// The hit takes <paramref name="poiseDamage"/> off the <see cref="Poise"/>: while armored it doesn't move
    /// the target at all. A target that isn't <see cref="Launchable"/> takes a launcher as a basic hit, and
    /// basic hits don't pop it. An <see cref="Unflinchable"/> target reacts only as described there.
    /// Returns <see cref="TargetReaction.Absorbed"/> when poise or super armor kept the target from moving.
    /// A launch goes to the launch height times <paramref name="launchHeightFactor"/> (<see cref="Launch"/>).
    /// </summary>
    public TargetReaction TakeHit(HitOutcome outcome, AttackKind kind = AttackKind.Basic, int poiseDamage = 0, float launchHeightFactor = 1f)
    {
        LastHitPushed = false;
        return React(outcome, kind, poiseDamage, launchHeightFactor, 0);
    }

    // pullTicks > 0: a launch from the ground waits that many steps (the pull's drive), flinching meanwhile.
    private TargetReaction React(HitOutcome outcome, AttackKind kind, int poiseDamage, float launchHeightFactor, int pullTicks)
    {
        if (outcome != HitOutcome.Hit || State is TargetState.Downed or TargetState.GettingUp or TargetState.Spawning or TargetState.Dead)
            return TargetReaction.Ignored;
        // A later hit ends a launch still waiting for its pull; a new pull-launch below sets its own.
        _launchDelay = 0;
        var wasBroken = Poise.State == PoiseState.Broken;
        if (!_killingBlow && !Poise.TakeHit(poiseDamage, HoldsPoise)) return TargetReaction.Absorbed;
        var breaksPoise = !wasBroken && Poise.State == PoiseState.Broken;
        var launchable = Launchable;
        var superArmor = Unflinchable && !_killingBlow && !breaksPoise;
        if (superArmor && !LaunchRuleOpen) return TargetReaction.Absorbed;
        if (kind == AttackKind.Launcher && launchable && RelaunchGuardTicksLeft == 0)
        {
            // Super armor isn't pulled: it launches at once, as without a pull.
            if (pullTicks > 0 && State != TargetState.Airborne && !superArmor)
            {
                // The drive's last move is on step pullTicks; the launch comes on the step after it.
                State = TargetState.Flinch;
                StateTicksLeft = pullTicks + 1;
                _launchDelay = pullTicks + 1;
                _pendingLaunchFactor = launchHeightFactor;
                _pendingBrokePoise = breaksPoise;
                return TargetReaction.Moved;
            }
            Launch(launchHeightFactor);
            return TargetReaction.Moved;
        }
        if (State == TargetState.Airborne)
        {
            if (kind == AttackKind.Slam) SlamDown();
            else if (launchable) Pop();
            return TargetReaction.Moved;
        }
        if (superArmor) return TargetReaction.Absorbed;
        if (Tuning.FlinchTicks <= 0 || State == TargetState.Staggered) return TargetReaction.Moved;
        State = TargetState.Flinch;
        StateTicksLeft = Tuning.FlinchTicks;
        return TargetReaction.Moved;
    }

    // A launch rule gated on something other than "always", and open now: what still moves an unflinchable target.
    private bool LaunchRuleOpen => Tuning.Launch switch
    {
        LaunchRule.WhileGaugeBroken => GaugeBroken,
        LaunchRule.WhilePoiseBroken => Poise.State == PoiseState.Broken,
        _ => false,
    };

    /// <summary>
    /// Sends the target up so its feet peak <see cref="TargetTuning.LaunchHeight"/> times <paramref name="heightFactor"/>
    /// (kept inside <see cref="AttackSpec"/>'s factor limits) above the floor it last stood on (or above where it is now, if it fell
    /// below that floor), never more than <see cref="TargetTuning.MaxLaunchHeight"/>, and gives it a fresh set of pops. Also from the air:
    /// only a new launch restores the full height. It goes straight up: a
    /// knockback still running from an earlier hit stops. Not while down, getting up, spawning or dead.
    /// </summary>
    public void Launch(float heightFactor = 1f)
    {
        _launchDelay = 0;
        if (State is TargetState.Downed or TargetState.GettingUp or TargetState.Spawning or TargetState.Dead) return;
        _planar = Vector2.Zero;
        _planarTicksLeft = 0;
        State = TargetState.Airborne;
        StateTicksLeft = 0;
        _popsUsed = 0;
        // Off a ledge the last floor is above it: measuring from there would send it past every hitbox.
        var from = OnFloor ? _floorHeight : MathF.Min(_floorHeight, _height);
        _peakHeight = from + JuggleMath.LaunchPeakHeight(Tuning, heightFactor, _riseScale);
        _lastPeak = _peakHeight;
        _verticalSpeed = SpeedForRise(_peakHeight - _height);
    }

    /// <summary>
    /// A basic hit in the air pops the target: it sets (never adds) the upward
    /// speed so the feet peak at that pop's rise above where they are, but at least
    /// <see cref="TargetTuning.PopPeakDrop"/> below <see cref="LastPeak"/> (so never
    /// above <see cref="PeakHeight"/>). Only a pop that would take the target higher than
    /// its current flight is already heading, and by at least <see cref="TargetTuning.MinPopLift"/>
    /// above where it is, is used; any other hit leaves the motion, the peak and the pops
    /// alone, so a hit never shortens the airtime. Once the pops are used up, hits leave the fall alone.
    /// </summary>
    private void Pop()
    {
        var rise = Tuning.PopRise(_popsUsed) * _riseScale;
        if (rise <= 0f) return;
        var peak = MathF.Min(_height + rise, _lastPeak - Tuning.PopPeakDrop);
        // The tolerance lets a pop whose rise equals MinPopLift through despite float rounding.
        if (peak - _height < Tuning.MinPopLift - 1e-4f) return;
        if (peak <= _height + RiseForSpeed(_verticalSpeed)) return;
        _popsUsed++;
        _verticalSpeed = SpeedForRise(peak - _height);
        _lastPeak = peak;
    }

    /// <summary>
    /// Drives an airborne target straight down at <see cref="TargetTuning.SlamDriveSpeed"/>
    /// (or faster if it already falls faster); it lands downed. Its pops are used up, so
    /// later basic hits in this airtime don't hold it up.
    /// </summary>
    private void SlamDown()
    {
        _planar = Vector2.Zero;
        _planarTicksLeft = 0;
        _popsUsed = Math.Max(_popsUsed, Tuning.PopCount);
        _verticalSpeed = MathF.Min(_verticalSpeed, -MathF.Min(Tuning.SlamDriveSpeed, Tuning.MaxFallSpeed));
    }

    /// <summary>
    /// Upward speed whose per-tick path peaks exactly <paramref name="rise"/> higher.
    /// Gravity is applied before each move, so half a gravity step is added: the
    /// tick positions then lie on the continuous arc and never pass its top.
    /// </summary>
    private float SpeedForRise(float rise) =>
        rise > 0f ? MathF.Sqrt(2f * Tuning.Gravity * rise) + Tuning.Gravity * _tickSeconds / 2f : 0f;

    /// <summary>How much higher a target moving up at <paramref name="speed"/> still gets: the inverse of <see cref="SpeedForRise"/>.</summary>
    private float RiseForSpeed(float speed)
    {
        var v = speed - Tuning.Gravity * _tickSeconds / 2f;
        return v > 0f ? v * v / (2f * Tuning.Gravity) : 0f;
    }

    /// <summary>
    /// Applies a resolved hit with its <paramref name="reaction"/>: a landed hit
    /// reacts as <see cref="TakeHit(HitOutcome, AttackKind, int, float)"/> and, if the target is
    /// still on its feet, is knocked back along
    /// <paramref name="away"/> (horizontal part; the attacker-to-target direction),
    /// covering the knockback distance in its ticks of
    /// <paramref name="tickSeconds"/> each, as a <see cref="Drive"/> that replaces a running one.
    /// A staggered target keeps its stagger and isn't knocked back. A launched or
    /// popped target isn't either: the launch is its reaction, straight up, so it
    /// stays in reach of the juggle. An armored (<see cref="Poise"/>) or <see cref="Unflinchable"/> target isn't either.
    /// A launcher whose reaction pulls in (<see cref="KnockbackMode.PullIn"/>) on a target on the ground pulls first:
    /// the target flinches through the pull's drive and launches from where it ends, on the step after its last move.
    /// Returns what the hit did, as the other overload.
    /// </summary>
    public TargetReaction TakeHit(HitOutcome outcome, Vector3 away, HitReaction reaction, float tickSeconds = DefaultTickSeconds, AttackKind kind = AttackKind.Basic,
        int poiseDamage = 0, float launchHeightFactor = 1f)
    {
        LastHitPushed = false;
        if (outcome != HitOutcome.Hit) return TargetReaction.Ignored;
        var wasStaggered = State == TargetState.Staggered;
        var planar = new Vector2(away.X, away.Z);
        var canPush = !wasStaggered && reaction.HasKnockback && tickSeconds > 0f && float.IsFinite(tickSeconds)
            && float.IsFinite(planar.X) && float.IsFinite(planar.Y) && planar.LengthSquared() >= 1e-8f;
        var pullTicks = canPush && !_killingBlow && kind == AttackKind.Launcher && reaction.Mode == KnockbackMode.PullIn ? reaction.KnockbackTicks : 0;
        var result = React(outcome, kind, poiseDamage, launchHeightFactor, pullTicks);
        if (result != TargetReaction.Moved || !canPush) return result;
        if (State is TargetState.Airborne or TargetState.Downed or TargetState.GettingUp or TargetState.Spawning or TargetState.Dead) return result;
        var direction = Vector2.Normalize(planar);
        var speed = reaction.KnockbackDistance / (reaction.KnockbackTicks * tickSeconds);
        Drive(new Vector3(direction.X, 0f, direction.Y) * speed, reaction.KnockbackTicks);
        LastHitPushed = true;
        return result;
    }

    /// <summary>
    /// (Re)starts a stagger of <see cref="TargetTuning.StaggerTicks"/>, replacing a flinch and dropping a launch still waiting for its pull.
    /// Not while launched, down, getting up, spawning or dead.
    /// </summary>
    public void Stagger()
    {
        if (Tuning.StaggerTicks <= 0 || State is TargetState.Airborne or TargetState.Downed or TargetState.GettingUp or TargetState.Spawning or TargetState.Dead) return;
        _launchDelay = 0;
        State = TargetState.Staggered;
        StateTicksLeft = Tuning.StaggerTicks;
    }

    /// <summary>
    /// Applies the hit that killed the target, then makes it <see cref="Die"/>: the hit reacts as
    /// <see cref="TakeHit(HitOutcome, Vector3, HitReaction, float, AttackKind, int, float)"/>, with its knockback
    /// distance and any launch or pop rise scaled by <paramref name="multiplier"/> (0 = drops in place).
    /// So the body still slides or flies from the killing blow, then lies still. Neither poise nor
    /// <see cref="Unflinchable"/> stops it: an armored target reacts to its killing blow too, though the launch rule still applies.
    /// A killing launcher launches at once, without waiting for a pull-in. A pull-in or knock-aside is never lengthened (the
    /// resolver measured it to stop short of the attacker), only shortened by a multiplier below 1.
    /// </summary>
    public TargetReaction TakeKillingHit(HitOutcome outcome, Vector3 away, HitReaction reaction, float multiplier, float tickSeconds = DefaultTickSeconds, AttackKind kind = AttackKind.Basic,
        float launchHeightFactor = 1f)
    {
        _riseScale = float.IsFinite(multiplier) && multiplier >= 0f ? multiplier : 1f;
        var pushScale = reaction.Mode == KnockbackMode.Away ? _riseScale : MathF.Min(_riseScale, 1f);
        var scaled = (reaction with { KnockbackDistance = reaction.KnockbackDistance * pushScale }).Clamped();
        _killingBlow = true;
        var result = TakeHit(outcome, away, scaled, tickSeconds, kind, launchHeightFactor: launchHeightFactor);
        _killingBlow = false;
        _riseScale = 1f;
        Die();
        return result;
    }

    /// <summary>
    /// Makes the target <see cref="TargetState.Dead"/> for good: its timers clear, and from
    /// now on hits, launches, staggers and drives do nothing. A drive and a rise already
    /// running finish, and gravity still applies, so the body slides or falls to the floor
    /// (it doesn't land downed), then lies still. Prefer <see cref="Targets.EnemyLife"/>, which calls it.
    /// </summary>
    public void Die()
    {
        State = TargetState.Dead;
        StateTicksLeft = 0;
        _launchDelay = 0;
        _popsUsed = 0;
        InvulnerableTicksLeft = 0;
        RelaunchGuardTicksLeft = 0;
    }

    /// <summary>
    /// Moves the target horizontally at <paramref name="velocity"/> (m/s, its Y
    /// ignored) for the next <paramref name="ticks"/> unfrozen steps, then stops
    /// it. Replaces any drive already running; 0 ticks stops at once. Ignored while
    /// spawning or dead: a spawning enemy doesn't move, and a dead body only finishes its last drive.
    /// </summary>
    public void Drive(Vector3 velocity, int ticks)
    {
        if (State is TargetState.Spawning or TargetState.Dead) return;
        var planar = new Vector2(velocity.X, velocity.Z);
        if (ticks <= 0 || !float.IsFinite(planar.X) || !float.IsFinite(planar.Y))
        {
            _planar = Vector2.Zero;
            _planarTicksLeft = 0;
            return;
        }
        _planar = planar;
        _planarTicksLeft = ticks;
    }

    /// <summary>
    /// Stops all motion and makes the target airborne until its next floor contact (teleports).
    /// It changes no state but Airborne: a spawning or dead target stays so, with its timers. A launch waiting for a pull-in is dropped.
    /// </summary>
    public void Stop()
    {
        _launchDelay = 0;
        _planar = Vector2.Zero;
        _planarTicksLeft = 0;
        _verticalSpeed = 0f;
        OnFloor = false;
        // A teleported target isn't mid-launch: it falls without landing downed.
        if (State == TargetState.Airborne) State = TargetState.Standing;
    }

    /// <summary>
    /// One tick of the target's clock. A flinch or stagger ends after its
    /// ticks, lying down ends in getting up, getting up and spawning in standing; a
    /// drive runs for its ticks; gravity pulls while off the floor.
    /// </summary>
    public void Step(float delta = DefaultTickSeconds)
    {
        if (Frozen) return;
        Tick++;
        if (delta > 0f && float.IsFinite(delta)) _tickSeconds = delta;
        // Checked again when it fires, as the hit itself checks: a target that re-armored, or whose launch window closed, during the pull stays on the ground.
        if (_launchDelay > 0 && --_launchDelay == 0 && Launchable && !(Unflinchable && !_pendingBrokePoise && !LaunchRuleOpen))
            Launch(_pendingLaunchFactor);
        StepMotion(delta);
        if (State is not (TargetState.Spawning or TargetState.Dead)) Poise.Step();
        if (InvulnerableTicksLeft > 0) InvulnerableTicksLeft--;
        else if (RelaunchGuardTicksLeft > 0 && Posture == TargetPosture.Upright) RelaunchGuardTicksLeft--;
        if (State is TargetState.Standing or TargetState.Airborne or TargetState.Dead) return;
        if (--StateTicksLeft > 0) return;
        if (State == TargetState.Downed)
        {
            GetUp();
            return;
        }
        State = TargetState.Standing;
        StateTicksLeft = 0;
    }

    private void LandDowned()
    {
        _popsUsed = 0;
        if (Tuning.DownedTicks <= 0)
        {
            GetUp();
            return;
        }
        State = TargetState.Downed;
        StateTicksLeft = Tuning.DownedTicks;
    }

    private void GetUp()
    {
        InvulnerableTicksLeft = Tuning.GetUpInvulnerableTicks;
        RelaunchGuardTicksLeft = Tuning.RelaunchGuardTicks;
        State = Tuning.GetUpTicks > 0 ? TargetState.GettingUp : TargetState.Standing;
        StateTicksLeft = Tuning.GetUpTicks;
    }

    /// <summary>
    /// The velocity the body kept after moving (walls and floor take their
    /// part) and whether it now stands on the floor. A running drive continues
    /// at the kept velocity: a head-on wall ends its push, while a wall at an
    /// angle leaves the part along it, so the target slides along the wall.
    /// <paramref name="height"/> is the body's height (feet) after the move; without it
    /// the height is tracked from the kept vertical speed. A launched target that
    /// reaches the floor moving down lands downed.
    /// </summary>
    public void SyncAfterMove(Vector3 velocity, bool onFloor, float? height = null)
    {
        OnFloor = onFloor;
        if (_planarTicksLeft > 0) _planar = new Vector2(velocity.X, velocity.Z);
        _verticalSpeed = onFloor && velocity.Y <= 0f ? 0f : velocity.Y;
        _height = height is { } h && float.IsFinite(h) ? h : _height + velocity.Y * _tickSeconds;
        if (!onFloor) return;
        _floorHeight = _height;
        if (State == TargetState.Airborne && velocity.Y <= 0f) LandDowned();
    }

    private void StepMotion(float delta)
    {
        if (_planarTicksLeft > 0)
        {
            _planarTicksLeft--;
        }
        else
        {
            _planar = Vector2.Zero;
        }
        if (OnFloor && _verticalSpeed <= 0f)
        {
            _verticalSpeed = 0f;
        }
        else
        {
            _verticalSpeed = MathF.Max(_verticalSpeed - Tuning.Gravity * delta, -Tuning.MaxFallSpeed);
        }
    }
}
