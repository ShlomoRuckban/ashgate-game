using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Bosses;

/// <summary>
/// The player numbers the boss avoidability check measures against: the reaction time, the worst hit-stop one
/// player swing deals (the attacking player is frozen that long, so it adds to the reaction), the dodge, the run,
/// the body radius and the knockdown times. The defaults match the shipped player data
/// (<c>config/dodge.tres</c>, <c>config/player_reactions.tres</c>, <c>config/warrior_attacks.tres</c>, the 0.35 m hurtbox).
/// </summary>
public sealed record BossAvoidabilityRules
{
    /// <summary>The longest reaction time data may set (ten seconds).</summary>
    public const int MaxReactionTicks = 600;

    /// <summary>The largest body radius data may set, in metres.</summary>
    public const float MaxBodyRadius = 5f;

    /// <summary>Ticks from a zone appearing until a player who reacts in time presses dodge or starts to move.</summary>
    public int ReactionTicks { get; init; } = 15;

    /// <summary>The longest hit-stop one player swing deals (overlapping freezes take the longest, never the sum).</summary>
    public int DealtHitStopTicks { get; init; } = 8;

    public DodgeTuning Dodge { get; init; } = new();

    public ReactionTuning Reactions { get; init; } = new();

    /// <summary>Run speed in m/s (<see cref="MovementTuning.RunSpeed"/>).</summary>
    public float RunSpeed { get; init; } = new MovementTuning().RunSpeed;

    /// <summary>Ground acceleration in m/s² from standing (<see cref="MovementTuning.GroundAcceleration"/>).</summary>
    public float RunAcceleration { get; init; } = new MovementTuning().GroundAcceleration;

    /// <summary>The player's hurtbox radius in metres: a zone hits a body that touches it.</summary>
    public float BodyRadius { get; init; } = 0.35f;

    /// <summary>The reaction time plus the dealt hit-stop: the first tick after a zone appears that a player can act on.</summary>
    public int EffectiveReactionTicks => ReactionTicks + DealtHitStopTicks;

    /// <summary>Rules from the player's loaded data. The dealt hit-stop is the longest of any attack in <paramref name="attacks"/>.</summary>
    public static BossAvoidabilityRules FromPlayer(DodgeTuning dodge, MovementTuning movement, ReactionTuning reactions,
        AttackChainTuning attacks, float bodyRadius, int reactionTicks = 15)
    {
        var all = attacks.Left.Concat(attacks.Right).Concat(attacks.Air)
            .Append(attacks.Launcher).Append(attacks.DownAttack).Append(attacks.Slam);
        return new BossAvoidabilityRules
        {
            ReactionTicks = reactionTicks,
            DealtHitStopTicks = all.Where(a => a is not null).Select(a => a.HitStopTicks).DefaultIfEmpty(0).Max(),
            Dodge = dodge,
            Reactions = reactions,
            RunSpeed = movement.RunSpeed,
            RunAcceleration = movement.GroundAcceleration,
            BodyRadius = bodyRadius,
        };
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
            Dodge = dodge,
            Reactions = reactions,
            RunSpeed = Positive(RunSpeed, 1000f, d.RunSpeed, nameof(RunSpeed), false),
            RunAcceleration = Positive(RunAcceleration, 100_000f, d.RunAcceleration, nameof(RunAcceleration), false),
            BodyRadius = Positive(BodyRadius, MaxBodyRadius, d.BodyRadius, nameof(BodyRadius), true),
        };
    }

    /// <summary>
    /// The farthest a standing player gets in <paramref name="ticks"/> ticks: running from a standstill (accelerating
    /// to <see cref="RunSpeed"/>) or one dodge (its distance spread over its invulnerable ticks, after the startup), whichever is farther.
    /// </summary>
    public float Reach(int ticks)
    {
        if (ticks <= 0) return 0f;
        const float dt = 1f / 60f;
        float speed = 0f, run = 0f;
        for (var i = 0; i < ticks; i++)
        {
            speed = MathF.Min(speed + RunAcceleration * dt, RunSpeed);
            run += speed * dt;
        }
        var dodge = Dodge.DistancePerTick * Math.Clamp(ticks - Dodge.StartupTicks, 0, Dodge.InvulnerableTicks);
        return MathF.Max(run, dodge);
    }
}

/// <summary>The worst place to stand inside some zones: the body centre there, and how far it is from the nearest spot where a body touches none of them.</summary>
public readonly record struct EscapePoint(Vector2 Point, float Distance);

/// <summary>
/// Two knockdowns too close together: the one at <paramref name="SecondStep"/> of <paramref name="SecondPhase"/> can
/// land <paramref name="GapTicks"/> ticks after the one at <paramref name="FirstStep"/> of <paramref name="FirstPhase"/>,
/// sooner than the <paramref name="GuardTicks"/> until the player's knockdown-loop guard ends.
/// </summary>
public sealed record KnockdownLoopFound(int FirstPhase, int FirstStep, int SecondPhase, int SecondStep, int GapTicks, int GuardTicks);

/// <summary>What the check found for one attack. It passes when it is i-frameable or escapable, and no two zones hitting on the same tick overlap.</summary>
/// <param name="IFrameable">One dodge, pressed after the reaction time, has its invulnerable ticks over every active tick of every zone.</param>
/// <param name="Escapable">For every group of zones active together, the player leaves all of them from the worst point within lead − reaction ticks.</param>
/// <param name="WorstEscape">The escape distance in metres of the group that falls shortest (or has the least to spare).</param>
/// <param name="Reach">How far the player gets in that group's lead − reaction ticks.</param>
/// <param name="OverlapDelay">The delay of two zones that hit on the same tick and overlap (a body in both is hit twice), or null.</param>
public sealed record AttackAvoidability(bool IFrameable, bool Escapable, float WorstEscape, float Reach, int? OverlapDelay)
{
    public bool Passes => (IFrameable || Escapable) && OverlapDelay is null;
}

/// <summary>
/// The boss avoidability check, run when boss data loads (<see cref="BossTuning.Sanitized(BossAvoidabilityRules, out List{string})"/>):
/// a player who reacts in time can avoid every boss attack, by i-frames or by leaving its zones, and two knockdowns
/// never land within the knockdown-loop guard. Positions are measured with the caster at the origin facing its locked
/// facing; a target-anchored zone sits on the target's spot, anywhere from the caster to the attack's range ahead of it.
/// The arena's walls aren't known here, so a spot outside every zone counts as reachable wherever it is.
/// </summary>
public static class BossAvoidability
{
    // Most cells along the longer side of the sampling grid.
    private const int GridCells = 400;

    // Finest grid cell in metres.
    private const float MinCell = 0.005f;

    // Target spots sampled from the caster to the range, for attacks mixing caster and target anchors.
    private const int AnchorSamples = 8;

    /// <summary>Checks one sanitized attack (<see cref="EnemyAttack.Sanitized"/>) against sanitized rules.</summary>
    public static AttackAvoidability Check(EnemyAttack attack, BossAvoidabilityRules rules)
    {
        var zones = attack.Zones;
        var minDelay = zones.Min(z => z.DelayTicks);
        var maxDelay = zones.Max(z => z.DelayTicks);
        var reaction = rules.EffectiveReactionTicks;
        var dodge = rules.Dodge;

        // The dodge pressed on tick p (the zones appeared on tick 0) is invulnerable on ticks p + startup to p + startup + invulnerable - 1.
        var dangerTicks = maxDelay - minDelay + attack.ActiveTicks;
        var firstActive = attack.WindupTicks + minDelay;
        var iFrameable = dangerTicks <= dodge.InvulnerableTicks && firstActive - dodge.StartupTicks >= reaction;

        var placements = Placements(attack);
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
                var worst = WorstEscape(together.Select(z => Place(z, targetSpot)).ToList(), rules.BodyRadius);
                if (worst.Distance - reach > worstShort)
                {
                    worstShort = worst.Distance - reach;
                    worstEscape = worst.Distance;
                    worstReach = reach;
                }
                if (worst.Distance > reach) escapable = false;
            }
        }
        return new AttackAvoidability(iFrameable, escapable, worstEscape, worstReach, overlap);
    }

    /// <summary>The problem line for an attack that fails, naming each reason.</summary>
    public static string Describe(EnemyAttack attack, AttackAvoidability result, BossAvoidabilityRules rules)
    {
        var reasons = new List<string>();
        if (!result.IFrameable && !result.Escapable)
        {
            reasons.Add($"one dodge can't cover it ({rules.Dodge.InvulnerableTicks} invulnerable ticks after a {rules.EffectiveReactionTicks}-tick reaction and a {rules.Dodge.StartupTicks}-tick startup)");
            var gap = attack.Zones.Count > 1 ? "the nearest spot no zone covers" : "outside its zone";
            reasons.Add($"from its worst standing point {gap} is {result.WorstEscape:0.00} m away, and the player gets only {result.Reach:0.00} m before it hits");
        }
        if (result.OverlapDelay is { } delay)
            reasons.Add($"two zones with delay {delay} overlap, so a body in both is hit twice");
        return $"attack {attack.Id} can't be avoided: {string.Join("; ", reasons)}";
    }

    /// <summary>
    /// The worst standing point inside <paramref name="zones"/> for a body of <paramref name="bodyRadius"/>, and its distance
    /// to the nearest spot where the body touches none of them, sampled on a grid (within about a hundredth of the zones' size).
    /// </summary>
    public static EscapePoint WorstEscape(IReadOnlyList<PlacedZone> zones, float bodyRadius)
    {
        var grid = Grid.Over(zones, bodyRadius);
        if (grid.Width == 0) return new EscapePoint(Vector2.Zero, 0f);
        var inside = new bool[grid.Width * grid.Height];
        var any = false;
        for (var y = 0; y < grid.Height; y++)
        for (var x = 0; x < grid.Width; x++)
        {
            var p = grid.Point(x, y);
            foreach (var zone in zones)
            {
                if (!(zone.SignedDistance(p, bodyRadius) <= Epsilon)) continue;
                inside[y * grid.Width + x] = true;
                any = true;
                break;
            }
        }
        if (!any) return new EscapePoint(Vector2.Zero, 0f);
        var squared = DistanceTransform(inside, grid.Width, grid.Height);
        var best = 0;
        for (var i = 1; i < squared.Length; i++)
            if (squared[i] > squared[best]) best = i;
        return new EscapePoint(grid.Point(best % grid.Width, best / grid.Width), (float)Math.Sqrt(squared[best]) * grid.Cell);
    }

    /// <summary>Whether a body of <paramref name="bodyRadius"/> can touch two of <paramref name="zones"/> at once.</summary>
    public static bool Overlaps(IReadOnlyList<PlacedZone> zones, float bodyRadius)
    {
        var grid = Grid.Over(zones, bodyRadius);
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
        for (var p = 0; p < phases.Count; p++)
        {
            var pattern = phases[p].Pattern;
            for (var i = 0; i < pattern.Count; i++)
            {
                var first = attacks[pattern[i].AttackId];
                if (!first.Reaction.KnocksDown) continue;
                var latestHit = first.WindupTicks + first.ActiveSpanTicks - 1;
                var guardEnds = latestHit + first.Reaction.HitStopTicks + r.KnockdownTicks + r.GetUpTicks + r.KnockdownGuardTicks;
                var found = NextKnockdown(phases, attacks, p, i, 0, latestHit, guardEnds);
                if (found is { } hit) return new KnockdownLoopFound(p, i, hit.Phase, hit.Step, hit.Gap, guardEnds - latestHit);
            }
        }
        return null;
    }

    // Depth-first over what can follow the step started on `start`: the next step of its phase after its wait, or the
    // next phase's first step at once. Stops at a knockdown step or once nothing later could land before `guardEnds`.
    private static (int Phase, int Step, int Gap)? NextKnockdown(IReadOnlyList<BossPhase> phases,
        IReadOnlyDictionary<string, EnemyAttack> attacks, int phase, int step, int start, int latestHit, int guardEnds)
    {
        var current = attacks[phases[phase].Pattern[step].AttackId];
        var end = start + current.WindupTicks + current.ActiveSpanTicks + current.RecoveryTicks;
        var pattern = phases[phase].Pattern;
        var next = (step + 1) % pattern.Count;
        var options = new List<(int Phase, int Step, int Start)> { (phase, next, end + pattern[step].WaitTicks) };
        if (phase + 1 < phases.Count) options.Add((phase + 1, 0, end));
        foreach (var (q, k, t) in options)
        {
            var attack = attacks[phases[q].Pattern[k].AttackId];
            var earliest = t + attack.WindupTicks + attack.Zones.Min(z => z.DelayTicks);
            if (earliest >= guardEnds) continue;
            if (attack.Reaction.KnocksDown) return (q, k, earliest - latestHit);
            var deeper = NextKnockdown(phases, attacks, q, k, t, latestHit, guardEnds);
            if (deeper is not null) return deeper;
        }
        return null;
    }

    // Float tolerance so a body exactly touching an edge counts as inside (as PlacedZone.Contains).
    private const float Epsilon = 1e-4f;

    // The target spots to place target-anchored zones at: one when every zone uses the same anchor (the layout is rigid).
    private static List<float> Placements(EnemyAttack attack)
    {
        var anchors = attack.Zones.Select(z => z.Anchor).Distinct().Count();
        if (anchors < 2) return [0f];
        return Enumerable.Range(0, AnchorSamples + 1).Select(i => attack.Range * i / AnchorSamples).ToList();
    }

    // The caster stands at the origin facing yaw 0; the target spot is `targetSpot` metres ahead.
    private static PlacedZone Place(EnemyAttackZone zone, float targetSpot)
    {
        var caster = new BodyPose(Vector2.Zero, 0f);
        var anchor = zone.Anchor == ZoneAnchor.Target ? new BodyPose(caster.Forward * targetSpot, 0f) : caster;
        return PlacedZone.At(zone.Shape, anchor);
    }

    private readonly record struct Grid(Vector2 Min, float Cell, int Width, int Height)
    {
        public Vector2 Point(int x, int y) => Min + new Vector2((x + 0.5f) * Cell, (y + 0.5f) * Cell);

        // A grid over every zone's footprint grown by the body radius, with two cells of margin outside it.
        public static Grid Over(IReadOnlyList<PlacedZone> zones, float bodyRadius)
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
            var margin = new Vector2(2f * cell);
            min -= margin;
            size += 2f * margin;
            return new Grid(min, cell, (int)MathF.Ceiling(size.X / cell), (int)MathF.Ceiling(size.Y / cell));
        }
    }

    // Exact squared Euclidean distance (in cells) from every cell to the nearest cell that isn't inside (Felzenszwalb and Huttenlocher).
    private static double[] DistanceTransform(bool[] inside, int width, int height)
    {
        const double infinity = 1e20;
        var grid = new double[width * height];
        for (var i = 0; i < grid.Length; i++) grid[i] = inside[i] ? infinity : 0.0;
        var n = Math.Max(width, height);
        var f = new double[n];
        var d = new double[n];
        var v = new int[n];
        var z = new double[n + 1];
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++) f[y] = grid[y * width + x];
            Transform1D(f, height, d, v, z);
            for (var y = 0; y < height; y++) grid[y * width + x] = d[y];
        }
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++) f[x] = grid[y * width + x];
            Transform1D(f, width, d, v, z);
            for (var x = 0; x < width; x++) grid[y * width + x] = d[x];
        }
        return grid;
    }

    // The lower envelope of parabolas rooted at each sample (the 1-D pass of the transform).
    private static void Transform1D(double[] f, int n, double[] d, int[] v, double[] z)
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
        }
    }
}
