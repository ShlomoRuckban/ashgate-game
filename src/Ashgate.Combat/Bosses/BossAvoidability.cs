using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Bosses;

/// <summary>
/// The numbers the boss avoidability check measures against: the reaction time, the worst hit-stop one player swing
/// deals (the attacking player is frozen that long, so it adds to the reaction), the dodge, the run, the player's body
/// radius, the knockdown times, the boss's own body radius (no one stands inside the boss) and the narrowest safe spot.
/// The player defaults match the shipped player data (<c>config/dodge.tres</c>, <c>config/player_reactions.tres</c>,
/// <c>config/warrior_attacks.tres</c>, the skills in <c>config/skills/</c>, the 0.35 m hurtbox).
/// </summary>
public sealed record BossAvoidabilityRules
{
    /// <summary>The longest reaction time data may set (ten seconds).</summary>
    public const int MaxReactionTicks = 600;

    /// <summary>The largest body radius (player or boss) and safe width data may set, in metres.</summary>
    public const float MaxBodyRadius = 5f;

    /// <summary>Ticks from a zone appearing until a player who reacts in time presses dodge or starts to move.</summary>
    public int ReactionTicks { get; init; } = 15;

    /// <summary>The longest hit-stop one player swing deals (overlapping freezes take the longest, never the sum).</summary>
    public int DealtHitStopTicks { get; init; } = 8;

    /// <summary>
    /// The longest a player who starts a ground swing on the tick a zone appears waits before they can dodge: the swing's
    /// first dodge-cancel tick plus its own hit-stop (R2: 26 + 8 = 34 with the shipped data). 0 here (not counted);
    /// <see cref="FromPlayer"/> counts it from the attack data.
    /// </summary>
    public int CommitLockTicks { get; init; }

    public DodgeTuning Dodge { get; init; } = new();

    public ReactionTuning Reactions { get; init; } = new();

    /// <summary>Run speed in m/s (<see cref="MovementTuning.RunSpeed"/>).</summary>
    public float RunSpeed { get; init; } = new MovementTuning().RunSpeed;

    /// <summary>Ground acceleration in m/s² from standing (<see cref="MovementTuning.GroundAcceleration"/>).</summary>
    public float RunAcceleration { get; init; } = new MovementTuning().GroundAcceleration;

    /// <summary>The player's hurtbox radius in metres: a zone hits a body that touches it.</summary>
    public float BodyRadius { get; init; } = 0.35f;

    /// <summary>The boss's body radius in metres (its collision shape, from the boss's data): the player can't stand or pass inside it.</summary>
    public float CasterBodyRadius { get; init; } = 0.35f;

    /// <summary>The narrowest a safe spot may be, in metres, beyond what the player's body needs: a sliver thinner than this doesn't count.</summary>
    public float MinSafeWidth { get; init; } = 0.2f;

    /// <summary>
    /// The first tick after a zone appears that a player can act on: the reaction time plus the dealt hit-stop, or the
    /// commit lock of a swing started as the zone appears, whichever is later.
    /// </summary>
    public int EffectiveReactionTicks => Math.Max(ReactionTicks + DealtHitStopTicks, CommitLockTicks);

    /// <summary>How far the player's centre stays from the boss's centre: the two bodies touching.</summary>
    public float BlockedRadius => CasterBodyRadius + BodyRadius;

    /// <summary>
    /// Rules from the player's loaded data and the boss's body radius. The dealt hit-stop is the longest of any attack in
    /// <paramref name="attacks"/> and of any hit of <paramref name="skills"/> at any rank and picks, and the commit lock the
    /// longest <see cref="CommitLock(AttackData)"/> of its ground attacks and <see cref="CommitLock(ResolvedSkill)"/> of the
    /// skills that can start on the ground, ultimates left out. The skills are resolved with <paramref name="effects"/> (gear).
    /// </summary>
    public static BossAvoidabilityRules FromPlayer(DodgeTuning dodge, MovementTuning movement, ReactionTuning reactions,
        AttackChainTuning attacks, float bodyRadius, float casterBodyRadius = 0.35f, int reactionTicks = 15, IEnumerable<SkillData>? skills = null,
        IReadOnlyList<SkillEffect>? effects = null)
    {
        var all = attacks.Left.Concat(attacks.Right).Concat(attacks.Air).Append(attacks.DownAttack).Append(attacks.Slam);
        // Airborne players can't dodge at all, so only ground swings count (the check assumes a player on the ground).
        var ground = attacks.Left.Concat(attacks.Right).Append(attacks.DownAttack);
        var variants = (skills ?? []).Where(s => s is not null).SelectMany(s => s.AllVariants(effects ?? [])).ToList();
        var skillHitStop = variants.SelectMany(v => v.Hits).Select(h => h.Hit.HitStopTicks).DefaultIfEmpty(0).Max();
        // An ultimate is a rare commitment the player picks (a full Wrath gauge), so bosses aren't tuned around its length.
        var skillLock = variants.Where(v => v.Data.StartsOn != SkillStart.Air && v.Data.Role != SkillRole.Ultimate)
            .Select(CommitLock).DefaultIfEmpty(0).Max();
        return new BossAvoidabilityRules
        {
            ReactionTicks = reactionTicks,
            DealtHitStopTicks = Math.Max(skillHitStop, all.Where(a => a is not null).Select(a => a.HitStopTicks).DefaultIfEmpty(0).Max()),
            CommitLockTicks = Math.Max(skillLock, ground.Where(a => a is not null).Select(CommitLock).DefaultIfEmpty(0).Max()),
            Dodge = dodge,
            Reactions = reactions,
            RunSpeed = movement.RunSpeed,
            RunAcceleration = movement.GroundAcceleration,
            BodyRadius = bodyRadius,
            CasterBodyRadius = casterBodyRadius,
        };
    }

    /// <summary>
    /// Ticks from a swing's start until its player can dodge: its first dodge-cancel tick (its whole length when a dodge
    /// can't cancel it), plus its own hit-stop, which freezes the swing's clock when it lands.
    /// </summary>
    public static int CommitLock(AttackData attack)
    {
        var free = attack.CancelledBy.HasFlag(AttackCancels.Dodge) && !attack.CancelWindow.IsEmpty
            ? attack.CancelWindow.Start
            : attack.StartupTicks + attack.ActiveTicks + attack.RecoveryTicks;
        return free + attack.HitStopTicks;
    }

    /// <summary>
    /// <see cref="CommitLock(AttackData)"/> for a skill: its first dodge-cancel tick (its whole length when a dodge can't
    /// cancel it), plus the hit-stop of every hit that goes live before then, as each landed hit freezes its clock.
    /// </summary>
    public static int CommitLock(ResolvedSkill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        var frames = skill.Frames;
        var free = frames.CancelledBy.HasFlag(AttackCancels.Dodge) && !frames.CancelWindow.IsEmpty ? frames.CancelWindow.Start : frames.TotalTicks;
        return free + skill.Hits.Where(h => h.Hit.Window.Start < free).Sum(h => h.Hit.HitStopTicks);
    }

    /// <summary>
    /// Whether a player who started <paramref name="skill"/> on world tick 0 is safe from a zone that appears on world tick
    /// <paramref name="zoneAt"/> and lands on <paramref name="landAt"/>: super armored on that tick, or able to dodge early enough
    /// (from the skill's first dodge-cancel tick, or its end, and not before the reaction time after the zone appeared) that the
    /// dodge's invulnerability covers it. With <paramref name="hitsLand"/> every hit lands and freezes the skill's clock for its
    /// hit-stop; without, none does. For skills left out of the commit lock (ultimates).
    /// </summary>
    public bool SafeDuringSkill(ResolvedSkill skill, int zoneAt, int landAt, bool hitsLand)
    {
        ArgumentNullException.ThrowIfNull(skill);
        var frames = skill.Frames;
        var freeFrom = frames.CancelledBy.HasFlag(AttackCancels.Dodge) && !frames.CancelWindow.IsEmpty ? frames.CancelWindow.Start : frames.TotalTicks;
        var freezes = hitsLand
            ? skill.Hits.GroupBy(h => h.Hit.Window.Start).ToDictionary(g => g.Key, g => g.Max(h => h.Hit.HitStopTicks))
            : new Dictionary<int, int>();
        var dodge = (Dodge ?? new DodgeTuning()).Sanitized(out _);
        var tick = 0;
        var frozen = freezes.GetValueOrDefault(0);
        int? free = null;
        for (var world = 0; world < landAt; world++)
        {
            if (free is null && tick >= freeFrom) free = world;
            if (frozen > 0)
            {
                frozen--;
                continue;
            }
            tick++;
            frozen = freezes.GetValueOrDefault(tick);
        }
        if (free is null && tick >= freeFrom) free = landAt;
        var armored = tick < frames.TotalTicks && skill.Data.ProtectedSuperArmorWindow.Contains(tick);
        return armored || (free is { } f && Math.Max(f, zoneAt + ReactionTicks) + dodge.StartupTicks <= landAt);
    }

    /// <summary>A copy with bad values fixed, one problem line each (the dodge and reactions sanitized too).</summary>
    public BossAvoidabilityRules Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var d = new BossAvoidabilityRules();
        int Ticks(int value, int max, int fallback, string name)
        {
            if (value >= 0 && value <= max) return value;
            found.Add($"{name} {value} must be 0 to {max}; using {fallback}");
            return fallback;
        }
        float Positive(float value, float max, float fallback, string name, bool allowZero)
        {
            if (float.IsFinite(value) && (allowZero ? value >= 0f : value > 0f) && value <= max) return value;
            found.Add($"{name} {value} is out of range; using {fallback}");
            return fallback;
        }
        var dodge = (Dodge ?? d.Dodge).Sanitized(out var dodgeProblems);
        found.AddRange(dodgeProblems.Select(p => $"{nameof(Dodge)}.{p}"));
        var reactions = (Reactions ?? d.Reactions).Sanitized(out var reactionProblems);
        found.AddRange(reactionProblems.Select(p => $"{nameof(Reactions)}.{p}"));
        problems = found;
        return new BossAvoidabilityRules
        {
            ReactionTicks = Ticks(ReactionTicks, MaxReactionTicks, d.ReactionTicks, nameof(ReactionTicks)),
            DealtHitStopTicks = Ticks(DealtHitStopTicks, HitReaction.MaxHitStopTicks, d.DealtHitStopTicks, nameof(DealtHitStopTicks)),
            CommitLockTicks = Ticks(CommitLockTicks, MaxReactionTicks, d.CommitLockTicks, nameof(CommitLockTicks)),
            Dodge = dodge,
            Reactions = reactions,
            RunSpeed = Positive(RunSpeed, 1000f, d.RunSpeed, nameof(RunSpeed), false),
            RunAcceleration = Positive(RunAcceleration, 100_000f, d.RunAcceleration, nameof(RunAcceleration), false),
            BodyRadius = Positive(BodyRadius, MaxBodyRadius, d.BodyRadius, nameof(BodyRadius), true),
            CasterBodyRadius = Positive(CasterBodyRadius, MaxBodyRadius, d.CasterBodyRadius, nameof(CasterBodyRadius), true),
            MinSafeWidth = Positive(MinSafeWidth, MaxBodyRadius, d.MinSafeWidth, nameof(MinSafeWidth), true),
        };
    }

    /// <summary>
    /// How far a standing player who starts on tick 0 gets clear of a zone whose first active tick is tick
    /// <paramref name="ticks"/>: running from a standstill (accelerating to <see cref="RunSpeed"/>) until then, or running
    /// and then dodging so that the dodge's invulnerability starts by the first active tick, which counts the run plus
    /// the dodge's whole distance (covered before the invulnerability ends), whichever is farther.
    /// </summary>
    public float Reach(int ticks)
    {
        if (ticks <= 0) return 0f;
        var run = Run(ticks);
        return ticks < Dodge.StartupTicks ? run : MathF.Max(run, Run(ticks - Dodge.StartupTicks) + Dodge.Distance);
    }

    private float Run(int ticks)
    {
        const float dt = 1f / 60f;
        float speed = 0f, run = 0f;
        for (var i = 0; i < ticks; i++)
        {
            speed = MathF.Min(speed + RunAcceleration * dt, RunSpeed);
            run += speed * dt;
        }
        return run;
    }
}

/// <summary>The worst place to stand inside some zones: the body centre there, and how far it has to go to the nearest safe spot.</summary>
public readonly record struct EscapePoint(Vector2 Point, float Distance);

/// <summary>
/// Two knockdowns too close together: the one at <paramref name="SecondStep"/> of <paramref name="SecondPhase"/> can
/// land <paramref name="GapTicks"/> ticks after the one at <paramref name="FirstStep"/> of <paramref name="FirstPhase"/>,
/// sooner than the <paramref name="GuardTicks"/> until the player's knockdown-loop guard ends.
/// </summary>
public sealed record KnockdownLoopFound(int FirstPhase, int FirstStep, int SecondPhase, int SecondStep, int GapTicks, int GuardTicks);

/// <summary>
/// An attack a player getting up can't avoid: the step at <paramref name="SecondStep"/> of <paramref name="SecondPhase"/>
/// can start while the player is still down from the knockdown at <paramref name="FirstStep"/> of <paramref name="FirstPhase"/>,
/// leaving <paramref name="ReactionTicks"/> from its zones appearing until the player can act, and fails with that.
/// </summary>
public sealed record KnockdownFollowUpFound(int FirstPhase, int FirstStep, int SecondPhase, int SecondStep, int ReactionTicks, AttackAvoidability Result);

/// <summary>What the check found for one attack. A single zone passes when it is i-frameable or escapable; a multi-zone attack must be escapable (a reachable spot no zone covers). No two zones hitting on the same tick may overlap.</summary>
/// <param name="IFrameable">One dodge, pressed after the reaction time, has its invulnerable ticks over every active tick of every zone.</param>
/// <param name="Escapable">For every group of zones active together, the player gets from the worst point to a safe spot by the group's first active tick (a run, or a run and a dodge whose invulnerability covers the rest).</param>
/// <param name="WorstEscape">The escape distance in metres of the group that falls shortest (or has the least to spare).</param>
/// <param name="Reach">How far the player gets for that group.</param>
/// <param name="OverlapDelay">The delay of two zones that hit on the same tick and overlap (a body in both is hit twice), or null.</param>
/// <param name="MultiZone">The attack has more than one zone.</param>
public sealed record AttackAvoidability(bool IFrameable, bool Escapable, float WorstEscape, float Reach, int? OverlapDelay, bool MultiZone = false)
{
    public bool Passes => (MultiZone ? Escapable : IFrameable || Escapable) && OverlapDelay is null;
}

/// <summary>
/// The boss avoidability check, run when boss data loads (<see cref="BossTuning.Sanitized(BossAvoidabilityRules, out List{string})"/>):
/// a player who reacts in time can avoid every boss attack, by i-frames or by leaving its zones, two knockdowns never
/// land within the knockdown-loop guard, and what follows a knockdown can be avoided by a player getting up. Positions
/// are measured with the caster at the origin facing its locked facing; a target-anchored zone sits on the target's spot,
/// anywhere from the bodies touching to the attack's range ahead of it. The boss's body is no safe spot and no standing
/// point. The arena's walls aren't known here, so a spot outside every zone counts as reachable wherever it is.
/// </summary>
public static class BossAvoidability
{
    // Most cells along the longer side of the sampling grid.
    private const int GridCells = 400;

    // Finest grid cell in metres.
    private const float MinCell = 0.005f;

    // Fewest target spots sampled for attacks mixing caster and target anchors, and the most metres between two.
    private const int MinAnchorSamples = 8;
    private const float MaxAnchorStep = 1f;

    // Float tolerance so a body exactly touching an edge counts as inside (as PlacedZone.Contains).
    private const float Epsilon = 1e-4f;

    /// <summary>
    /// Checks one sanitized attack (<see cref="EnemyAttack.Sanitized"/>) against sanitized rules. <paramref name="reactionTicks"/>
    /// replaces the effective reaction (a player getting up from a knockdown acts later).
    /// </summary>
    public static AttackAvoidability Check(EnemyAttack attack, BossAvoidabilityRules rules, int? reactionTicks = null)
    {
        var zones = attack.Zones;
        var minDelay = zones.Min(z => z.DelayTicks);
        var maxDelay = zones.Max(z => z.DelayTicks);
        var reaction = reactionTicks ?? rules.EffectiveReactionTicks;
        var iFrameable = IFrameable(attack, rules, reaction);

        var placements = Placements(attack, rules);
        int? overlap = null;
        foreach (var delay in zones.Select(z => z.DelayTicks).Distinct())
        {
            var same = zones.Where(z => z.DelayTicks == delay).ToList();
            if (same.Count < 2) continue;
            if (placements.Any(targetSpot => Overlaps(same.Select(z => Place(z, targetSpot)).ToList(), rules.BodyRadius)))
            {
                overlap = delay;
                break;
            }
        }

        var escapable = true;
        float worstEscape = 0f, worstReach = 0f, worstShort = float.NegativeInfinity;
        foreach (var delay in zones.Select(z => z.DelayTicks).Distinct().Order())
        {
            // Zones whose active ticks overlap this group's must all be left by this group's first active tick.
            var together = zones.Where(z => Math.Abs(z.DelayTicks - delay) < attack.ActiveTicks).ToList();
            var reach = rules.Reach(attack.WindupTicks + delay - reaction);
            foreach (var targetSpot in placements)
            {
                var worst = WorstEscape(together.Select(z => Place(z, targetSpot)).ToList(), rules.BodyRadius, rules.BlockedRadius, rules.MinSafeWidth);
                if (worst.Distance - reach > worstShort)
                {
                    worstShort = worst.Distance - reach;
                    worstEscape = worst.Distance;
                    worstReach = reach;
                }
                if (worst.Distance > reach) escapable = false;
            }
        }
        return new AttackAvoidability(iFrameable, escapable, worstEscape, worstReach, overlap, zones.Count > 1);
    }

    /// <summary>
    /// Whether <see cref="Check"/> passes the attack, without sampling its zones when one dodge covers a single zone
    /// (such an attack always passes: one zone can't overlap another). The load-time check uses it; failures still get
    /// <see cref="Check"/> for their problem line.
    /// </summary>
    public static bool Passes(EnemyAttack attack, BossAvoidabilityRules rules, int? reactionTicks = null) =>
        attack.Zones.Count == 1 && IFrameable(attack, rules, reactionTicks ?? rules.EffectiveReactionTicks)
        || Check(attack, rules, reactionTicks).Passes;

    // One dodge pressed after the reaction has its invulnerable ticks over every active tick of every zone: a dodge pressed
    // on tick p (the zones appeared on tick 0) is invulnerable on ticks p + startup to p + startup + invulnerable - 1.
    private static bool IFrameable(EnemyAttack attack, BossAvoidabilityRules rules, int reaction)
    {
        var minDelay = attack.Zones.Min(z => z.DelayTicks);
        var dangerTicks = attack.Zones.Max(z => z.DelayTicks) - minDelay + attack.ActiveTicks;
        return dangerTicks <= rules.Dodge.InvulnerableTicks && attack.WindupTicks + minDelay - rules.Dodge.StartupTicks >= reaction;
    }

    /// <summary>The problem line for an attack that fails, naming each reason.</summary>
    public static string Describe(EnemyAttack attack, AttackAvoidability result, BossAvoidabilityRules rules, int? reactionTicks = null)
    {
        var reasons = new List<string>();
        var reaction = reactionTicks ?? rules.EffectiveReactionTicks;
        if (!result.Escapable && (result.MultiZone || !result.IFrameable))
        {
            if (result.MultiZone)
                reasons.Add($"its zones leave no spot uncovered within reach: from the worst standing point it is {result.WorstEscape:0.00} m away, and the player gets only {result.Reach:0.00} m before they hit");
            else
            {
                reasons.Add($"one dodge can't cover it ({rules.Dodge.InvulnerableTicks} invulnerable ticks after a {reaction}-tick reaction and a {rules.Dodge.StartupTicks}-tick startup)");
                reasons.Add($"from its worst standing point the nearest safe spot is {result.WorstEscape:0.00} m away, and the player gets only {result.Reach:0.00} m before it hits");
            }
        }
        if (result.OverlapDelay is { } delay)
            reasons.Add($"two zones with delay {delay} overlap, so a body in both is hit twice");
        return $"attack {attack.Id} can't be avoided: {string.Join("; ", reasons)}";
    }

    /// <summary>
    /// The worst standing point inside <paramref name="zones"/> for a body of <paramref name="bodyRadius"/>, and its distance
    /// to the nearest safe spot, sampled on a grid (within about a 400th of the zones' spread). A safe spot is where the body
    /// touches no zone, outside the disc of <paramref name="blockedRadius"/> around the origin (the boss's body plus the
    /// player's), in a safe area at least <paramref name="minSafeWidth"/> wide. No one stands inside that disc, and a way
    /// out that would cross it goes around it. <paramref name="walkable"/>, when given, says where a body centre may be (an
    /// arena's floor): points outside it are neither standing points nor safe spots (the way out isn't routed around them).
    /// </summary>
    public static EscapePoint WorstEscape(IReadOnlyList<PlacedZone> zones, float bodyRadius, float blockedRadius = 0f, float minSafeWidth = 0f,
        Func<Vector2, bool>? walkable = null)
    {
        var grid = Grid.Over(zones, bodyRadius, minSafeWidth);
        if (grid.Width == 0) return new EscapePoint(Vector2.Zero, 0f);
        var count = grid.Width * grid.Height;
        var unsafeCell = new bool[count];
        var standing = new bool[count];
        var any = false;
        for (var y = 0; y < grid.Height; y++)
        for (var x = 0; x < grid.Width; x++)
        {
            var i = y * grid.Width + x;
            var p = grid.Point(x, y);
            var blocked = p.Length() < blockedRadius || (walkable is not null && !walkable(p));
            var inZone = false;
            foreach (var zone in zones)
            {
                if (!(zone.SignedDistance(p, bodyRadius) <= Epsilon)) continue;
                inZone = true;
                break;
            }
            unsafeCell[i] = blocked || inZone;
            standing[i] = inZone && !blocked;
            any |= standing[i];
        }
        if (!any) return new EscapePoint(Vector2.Zero, 0f);

        // Safe areas narrower than the minimum width are removed (an opening: keep what a disc of half the width fits in).
        var target = unsafeCell;
        var half = minSafeWidth / 2f / grid.Cell;
        if (half > 0f)
        {
            var toUnsafe = DistanceTransform(Invert(unsafeCell), grid.Width, grid.Height, out _);
            var notCore = new bool[count];
            for (var i = 0; i < count; i++) notCore[i] = unsafeCell[i] || toUnsafe[i] < half * half;
            var toCore = DistanceTransform(notCore, grid.Width, grid.Height, out _);
            target = new bool[count];
            for (var i = 0; i < count; i++) target[i] = toCore[i] > half * half;
        }

        // The straight-line nearest safe cell is exact unless the line crosses the boss; then the walk around it to that
        // cell is an upper bound, and the exact value is searched over the safe area's edge, worst bound first, only
        // while a bound can still beat the worst exact value found.
        var squared = DistanceTransform(target, grid.Width, grid.Height, out var nearest);
        var candidates = new List<(int Cell, float Bound, bool Exact)>();
        for (var i = 0; i < count; i++)
        {
            if (!standing[i]) continue;
            if (squared[i] >= 1e19)
            {
                candidates.Add((i, float.PositiveInfinity, true));
                continue;
            }
            var from = grid.Point(i % grid.Width, i / grid.Width);
            var to = grid.Point(nearest[i] % grid.Width, nearest[i] / grid.Width);
            var path = Path(from, to, blockedRadius);
            candidates.Add((i, path, path <= Vector2.Distance(from, to)));
        }
        candidates.Sort((a, b) => b.Bound.CompareTo(a.Bound));
        List<Vector2>? edge = null;
        var best = candidates[0].Cell;
        var bestDistance = float.NegativeInfinity;
        foreach (var (cell, bound, exact) in candidates)
        {
            if (bound <= bestDistance) break;
            var distance = bound;
            if (!exact)
            {
                edge ??= Edge(target, grid);
                var from = grid.Point(cell % grid.Width, cell / grid.Width);
                foreach (var spot in edge) distance = MathF.Min(distance, Path(from, spot, blockedRadius));
            }
            if (!(distance > bestDistance)) continue;
            best = cell;
            bestDistance = distance;
        }
        return new EscapePoint(grid.Point(best % grid.Width, best / grid.Width), bestDistance);
    }

    // The safe cells next to a cell that isn't safe: the nearest safe spot along any walk is one of them.
    private static List<Vector2> Edge(bool[] notSafe, Grid grid)
    {
        var edge = new List<Vector2>();
        for (var y = 1; y < grid.Height - 1; y++)
        for (var x = 1; x < grid.Width - 1; x++)
        {
            var i = y * grid.Width + x;
            if (notSafe[i]) continue;
            if (notSafe[i - 1] || notSafe[i + 1] || notSafe[i - grid.Width] || notSafe[i + grid.Width]) edge.Add(grid.Point(x, y));
        }
        return edge;
    }

    /// <summary>Whether a body of <paramref name="bodyRadius"/> can touch two of <paramref name="zones"/> at once.</summary>
    public static bool Overlaps(IReadOnlyList<PlacedZone> zones, float bodyRadius)
    {
        var grid = Grid.Over(zones, bodyRadius, 0f);
        for (var y = 0; y < grid.Height; y++)
        for (var x = 0; x < grid.Width; x++)
        {
            var p = grid.Point(x, y);
            var count = 0;
            foreach (var zone in zones)
                if (zone.SignedDistance(p, bodyRadius) <= Epsilon && ++count == 2) return true;
        }
        return false;
    }

    /// <summary>
    /// The first knockdown loop in <paramref name="phases"/>, or null: a <see cref="HitReaction.KnocksDown"/> attack whose
    /// earliest hit can come before the guard after the previous knockdown ends (that one's latest hit, plus its
    /// hit-stop, the knockdown, the get-up and <see cref="ReactionTuning.KnockdownGuardTicks"/>). Start to start of two
    /// steps is windup + active span + recovery + the step's wait, and a phase change (possible after any attack) drops
    /// the wait. Phase and step indices are into <paramref name="phases"/>; every step's attack must be in <paramref name="attacks"/>.
    /// </summary>
    public static KnockdownLoopFound? KnockdownLoop(IReadOnlyList<BossPhase> phases, IReadOnlyDictionary<string, EnemyAttack> attacks,
        BossAvoidabilityRules rules)
    {
        var r = rules.Reactions;
        foreach (var (p, i, first) in Knockdowns(phases, attacks))
        {
            var latestHit = first.WindupTicks + first.ActiveSpanTicks - 1;
            var guardEnds = latestHit + first.Reaction.HitStopTicks + r.KnockdownTicks + r.GetUpTicks + r.KnockdownGuardTicks;
            KnockdownLoopFound? found = null;
            Follow(phases, attacks, p, i, 0, guardEnds, (q, k, t, attack) =>
            {
                var earliest = t + attack.WindupTicks + attack.Zones.Min(z => z.DelayTicks);
                if (earliest >= guardEnds) return Visit.Prune;
                if (!attack.Reaction.KnocksDown) return Visit.Deeper;
                found = new KnockdownLoopFound(p, i, q, k, earliest - latestHit, guardEnds - latestHit);
                return Visit.Stop;
            });
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>
    /// The first step that can start while the player is still down from a knockdown (before that knockdown's latest
    /// hit, plus its hit-stop, the knockdown and the get-up) and that fails <see cref="Check"/> with the reaction raised to
    /// the ticks from its zones appearing until the player can act; or null. Paths through the pattern as in <see cref="KnockdownLoop"/>.
    /// </summary>
    public static KnockdownFollowUpFound? KnockdownFollowUp(IReadOnlyList<BossPhase> phases, IReadOnlyDictionary<string, EnemyAttack> attacks,
        BossAvoidabilityRules rules)
    {
        var r = rules.Reactions;
        var checks = new Dictionary<(string, int), bool>();
        foreach (var (p, i, first) in Knockdowns(phases, attacks))
        {
            var latestHit = first.WindupTicks + first.ActiveSpanTicks - 1;
            var standsUp = latestHit + first.Reaction.HitStopTicks + r.KnockdownTicks + r.GetUpTicks;
            KnockdownFollowUpFound? found = null;
            Follow(phases, attacks, p, i, 0, standsUp, (q, k, t, attack) =>
            {
                var reaction = Math.Max(rules.EffectiveReactionTicks, standsUp - t);
                if (!checks.TryGetValue((attack.Id, reaction), out var passes))
                    checks[(attack.Id, reaction)] = passes = Passes(attack, rules, reaction);
                if (passes) return Visit.Deeper;
                found = new KnockdownFollowUpFound(p, i, q, k, reaction, Check(attack, rules, reaction));
                return Visit.Stop;
            });
            if (found is not null) return found;
        }
        return null;
    }

    private static IEnumerable<(int Phase, int Step, EnemyAttack Attack)> Knockdowns(IReadOnlyList<BossPhase> phases,
        IReadOnlyDictionary<string, EnemyAttack> attacks)
    {
        for (var p = 0; p < phases.Count; p++)
            for (var i = 0; i < phases[p].Pattern.Count; i++)
                if (attacks[phases[p].Pattern[i].AttackId] is { Reaction.KnocksDown: true } attack) yield return (p, i, attack);
    }

    // Depth-first over what can follow the step started on `start`: the next step of its phase after its wait, or the
    // next phase's first step at once. `visit` gets each step reached with its start tick and says whether to go on
    // past it, skip what follows it, or stop the whole walk (false is returned then); nothing starting at or after `horizon` is visited.
    private static bool Follow(IReadOnlyList<BossPhase> phases, IReadOnlyDictionary<string, EnemyAttack> attacks,
        int phase, int step, int start, int horizon, Func<int, int, int, EnemyAttack, Visit> visit)
    {
        var current = attacks[phases[phase].Pattern[step].AttackId];
        var end = start + current.WindupTicks + current.ActiveSpanTicks + current.RecoveryTicks;
        var pattern = phases[phase].Pattern;
        Span<(int Phase, int Step, int Start)> options =
        [
            (phase, (step + 1) % pattern.Count, end + pattern[step].WaitTicks),
            (phase + 1 < phases.Count ? phase + 1 : -1, 0, end),
        ];
        foreach (var (q, k, t) in options)
        {
            if (q < 0 || t >= horizon) continue;
            var next = visit(q, k, t, attacks[phases[q].Pattern[k].AttackId]);
            if (next == Visit.Stop) return false;
            if (next == Visit.Deeper && !Follow(phases, attacks, q, k, t, horizon, visit)) return false;
        }
        return true;
    }

    private enum Visit { Deeper, Prune, Stop }

    // The target spots to place target-anchored zones at: none needed when every zone is on the caster; otherwise from
    // the two bodies touching to the range, at least 8 and at most 1 m apart (where the boss's body stands matters).
    private static List<float> Placements(EnemyAttack attack, BossAvoidabilityRules rules)
    {
        if (attack.Zones.All(z => z.Anchor == ZoneAnchor.Caster)) return [0f];
        var near = rules.BlockedRadius;
        if (attack.Range <= near) return [near];
        var samples = Math.Max(MinAnchorSamples, (int)MathF.Ceiling((attack.Range - near) / MaxAnchorStep));
        return Enumerable.Range(0, samples + 1).Select(i => near + (attack.Range - near) * i / samples).ToList();
    }

    // The caster stands at the origin facing yaw 0; the target spot is `targetSpot` metres ahead.
    private static PlacedZone Place(EnemyAttackZone zone, float targetSpot)
    {
        var caster = new BodyPose(Vector2.Zero, 0f);
        var anchor = zone.Anchor == ZoneAnchor.Target ? new BodyPose(caster.Forward * targetSpot, 0f) : caster;
        return PlacedZone.At(zone.Shape, anchor);
    }

    // The shortest walk from `from` to `to` that stays out of the disc of `radius` around the origin (both ends outside it):
    // straight, or along the tangents and around the disc's edge.
    private static float Path(Vector2 from, Vector2 to, float radius)
    {
        var straight = Vector2.Distance(from, to);
        if (radius <= 0f) return straight;
        var d = to - from;
        var t = d.LengthSquared() < 1e-12f ? 0f : Math.Clamp(-Vector2.Dot(from, d) / d.LengthSquared(), 0f, 1f);
        if ((from + d * t).Length() >= radius) return straight;
        float a = MathF.Max(from.Length(), radius), b = MathF.Max(to.Length(), radius);
        var between = MathF.Acos(Math.Clamp(Vector2.Dot(from, to) / (from.Length() * to.Length()), -1f, 1f));
        var arc = MathF.Max(0f, between - MathF.Acos(radius / a) - MathF.Acos(radius / b));
        return MathF.Sqrt(a * a - radius * radius) + MathF.Sqrt(b * b - radius * radius) + radius * arc;
    }

    private static bool[] Invert(bool[] cells)
    {
        var result = new bool[cells.Length];
        for (var i = 0; i < cells.Length; i++) result[i] = !cells[i];
        return result;
    }

    private readonly record struct Grid(Vector2 Min, float Cell, int Width, int Height)
    {
        public Vector2 Point(int x, int y) => Min + new Vector2((x + 0.5f) * Cell, (y + 0.5f) * Cell);

        // A grid over every zone's footprint grown by the body radius, with a margin outside it wide enough for a safe spot.
        public static Grid Over(IReadOnlyList<PlacedZone> zones, float bodyRadius, float minSafeWidth)
        {
            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            foreach (var zone in zones)
            {
                if (zone.Shape.IsEmpty) continue;
                var s = zone.Shape;
                var extent = (s.Kind == ZoneShapeKind.Rectangle ? MathF.Sqrt(s.Width * s.Width / 4f + s.Length * s.Length) : s.Radius) + bodyRadius;
                min = Vector2.Min(min, zone.Origin - new Vector2(extent));
                max = Vector2.Max(max, zone.Origin + new Vector2(extent));
            }
            if (!float.IsFinite(min.X)) return default;
            var size = max - min;
            var cell = MathF.Max(MathF.Max(size.X, size.Y) / GridCells, MinCell);
            var margin = new Vector2(2f * cell + minSafeWidth);
            min -= margin;
            size += 2f * margin;
            return new Grid(min, cell, (int)MathF.Ceiling(size.X / cell), (int)MathF.Ceiling(size.Y / cell));
        }
    }

    // Exact squared Euclidean distance (in cells) from every cell to the nearest cell that isn't inside, and that cell's
    // index (Felzenszwalb and Huttenlocher). Cells with no such cell get about 1e20.
    private static double[] DistanceTransform(bool[] inside, int width, int height, out int[] nearest)
    {
        const double infinity = 1e20;
        var grid = new double[width * height];
        for (var i = 0; i < grid.Length; i++) grid[i] = inside[i] ? infinity : 0.0;
        var nearestRow = new int[width * height];
        nearest = new int[width * height];
        var n = Math.Max(width, height);
        var f = new double[n];
        var d = new double[n];
        var from = new int[n];
        var v = new int[n];
        var z = new double[n + 1];
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++) f[y] = grid[y * width + x];
            Transform1D(f, height, d, from, v, z);
            for (var y = 0; y < height; y++)
            {
                grid[y * width + x] = d[y];
                nearestRow[y * width + x] = from[y];
            }
        }
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++) f[x] = grid[y * width + x];
            Transform1D(f, width, d, from, v, z);
            for (var x = 0; x < width; x++)
            {
                grid[y * width + x] = d[x];
                nearest[y * width + x] = nearestRow[y * width + from[x]] * width + from[x];
            }
        }
        return grid;
    }

    // The lower envelope of parabolas rooted at each sample (the 1-D pass of the transform); `from` gets each sample's root.
    private static void Transform1D(double[] f, int n, double[] d, int[] from, int[] v, double[] z)
    {
        double Intersection(int q, int p) => (f[q] + (double)q * q - (f[p] + (double)p * p)) / (2.0 * (q - p));
        var k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (var q = 1; q < n; q++)
        {
            var s = Intersection(q, v[k]);
            while (s <= z[k])
            {
                k--;
                s = Intersection(q, v[k]);
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            d[q] = (double)(q - v[k]) * (q - v[k]) + f[v[k]];
            from[q] = v[k];
        }
    }
}
