using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Skills;

/// <summary>
/// Thresholds of the skill feel checks (<see cref="SkillFeel"/>). Estimates, unmeasured, until the release playtest;
/// <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record SkillFeelTuning
{
    /// <summary>Seconds a full rotation of the skills takes to empty a full MP pool at the regen rate.</summary>
    public double RotationEmptySeconds { get; init; } = 20.0;

    /// <summary>How far the rotation's time may stray from <see cref="RotationEmptySeconds"/>, as a share of it.</summary>
    public double RotationTolerance { get; init; } = 0.5;

    /// <summary>Lowest damage per tick a damaging skill may deal, as a share of the plain LMB chain's.</summary>
    public double MinDamageShare { get; init; } = 0.5;

    /// <summary>Highest damage per tick a skill may deal, as a share of the plain LMB chain's.</summary>
    public double MaxDamageShare { get; init; } = 2.5;

    /// <summary>
    /// Longest the shortest launch cycle may keep a target off the ground without a landing, in ticks of the
    /// target's clock. The cycle relaunches with every launching skill as soon as it can.
    /// </summary>
    public int MaxJuggleTicks { get; init; } = 600;

    /// <summary>
    /// Longest run of protected ticks (invulnerable or super armor) chaining the skills by their cancels may give,
    /// in ticks of the user's clock (plan assumption 17).
    /// </summary>
    public int MaxProtectedTicks { get; init; } = 60;

    public const double MaxShare = 10.0;

    public const int MaxJuggleCap = 36_000;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public SkillFeelTuning Sanitized(out List<string> problems)
    {
        var d = new SkillFeelTuning();
        var found = new List<string>();

        double Range(double value, double min, double max, double fallback, string name)
        {
            if (double.IsFinite(value) && value > min && value <= max) return value;
            found.Add($"{name} {value} must be above {min} and at most {max}; using {fallback}");
            return fallback;
        }

        var minShare = Range(MinDamageShare, 0, MaxShare, d.MinDamageShare, nameof(MinDamageShare));
        var maxShare = Range(MaxDamageShare, 0, MaxShare, d.MaxDamageShare, nameof(MaxDamageShare));
        if (minShare > maxShare)
        {
            found.Add($"{nameof(MinDamageShare)} {minShare} is above {nameof(MaxDamageShare)} {maxShare}; using {d.MinDamageShare} and {d.MaxDamageShare}");
            minShare = d.MinDamageShare;
            maxShare = d.MaxDamageShare;
        }
        var juggle = MaxJuggleTicks;
        if (juggle < 1 || juggle > MaxJuggleCap)
        {
            found.Add($"{nameof(MaxJuggleTicks)} {juggle} must be 1 to {MaxJuggleCap}; using {d.MaxJuggleTicks}");
            juggle = d.MaxJuggleTicks;
        }
        var protectedTicks = MaxProtectedTicks;
        if (protectedTicks < 1 || protectedTicks > MaxJuggleCap)
        {
            found.Add($"{nameof(MaxProtectedTicks)} {protectedTicks} must be 1 to {MaxJuggleCap}; using {d.MaxProtectedTicks}");
            protectedTicks = d.MaxProtectedTicks;
        }

        var result = new SkillFeelTuning
        {
            RotationEmptySeconds = Range(RotationEmptySeconds, 0, 3600, d.RotationEmptySeconds, nameof(RotationEmptySeconds)),
            RotationTolerance = Range(RotationTolerance, 0, 1, d.RotationTolerance, nameof(RotationTolerance)),
            MinDamageShare = minShare,
            MaxDamageShare = maxShare,
            MaxJuggleTicks = juggle,
            MaxProtectedTicks = protectedTicks,
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }
}

/// <summary>
/// Feel checks on a class's skills (data tests; the numbers are estimates until the playtest). Timings are in
/// gameplay ticks at 60 per second. A skill may start the next one at its cancel window's first tick when it lists
/// that skill in <see cref="SkillData.CancelInto"/>, otherwise on the tick after its last tick.
/// </summary>
public static class SkillFeel
{
    public const double TicksPerSecond = 60.0;

    /// <summary>
    /// Seconds until a rotation empties a full pool: from a full pool, start a skill whenever one is off cooldown
    /// and the user is free (of the skills that can start, the costliest first, then by id, so the list order doesn't
    /// matter), with MP regenerating every tick.
    /// It is empty on the first tick a skill could start but can't pay. Null when that doesn't happen within
    /// <paramref name="horizonTicks"/>. Ultimates take no part.
    /// </summary>
    public static double? RotationEmptySeconds(IReadOnlyList<ResolvedSkill> skills, int maxMp, double regenPerSecond, int horizonTicks)
    {
        var rotation = skills.Where(s => s.Data.Role != SkillRole.Ultimate).ToList();
        if (rotation.Count == 0) return null;
        var readyAt = new long[rotation.Count];
        double mp = maxMp;
        var regen = regenPerSecond / TicksPerSecond;
        ResolvedSkill? current = null;
        long currentStart = 0;
        for (long t = 0; t <= horizonTicks; t++)
        {
            var pick = -1;
            for (var i = 0; i < rotation.Count; i++)
            {
                if (readyAt[i] > t || (current is not null && currentStart + NextStartOffset(current, rotation[i]) > t)) continue;
                if (pick < 0 || rotation[i].MpCost > rotation[pick].MpCost
                    || (rotation[i].MpCost == rotation[pick].MpCost && string.CompareOrdinal(rotation[i].Id, rotation[pick].Id) < 0))
                    pick = i;
            }
            if (pick >= 0)
            {
                var s = rotation[pick];
                if (mp < s.MpCost) return t / TicksPerSecond;
                mp -= s.MpCost;
                readyAt[pick] = t + Math.Max(1, s.CooldownTicks);
                current = s;
                currentStart = t;
            }
            mp = Math.Min(maxMp, mp + regen);
        }
        return null;
    }

    /// <summary>
    /// Damage per tick of one use, every hit landing, over the ticks until the user can leave it
    /// (<see cref="ResolvedSkill.ExitTicks"/>); with hit-stop, each hit's freeze lengthens it (world ticks).
    /// </summary>
    public static double DamagePerTick(ResolvedSkill skill, bool withHitStop)
    {
        var ticks = skill.ExitTicks + (withHitStop ? skill.TotalHitStopTicks : 0);
        return ticks == 0 ? 0 : (double)skill.TotalDamage / ticks;
    }

    /// <summary>
    /// The longest a target stays up without landing, in ticks, at most <paramref name="horizonTicks"/>. Every launcher
    /// hit of every launching skill is its own launch, keeping the target up for at most
    /// <see cref="JuggleMath.AirtimeBoundTicks"/> with its factor, whatever basic hits juggle it in between: from its
    /// earliest launch (its window's first tick) until its latest launch lands (<see cref="LatestLaunchTick"/>). The launches
    /// are timed by a search over the skills' cooldowns and cancels (see <see cref="LongestRun"/>), not one fixed order.
    /// A skill counts with every launch of all its ranks and picks and its shortest cooldown. Hit-stop freezes both
    /// sides, so it isn't counted. 0 when no skill launches.
    /// </summary>
    public static int LongestJuggleTicks(IReadOnlyList<SkillData> skills, TargetTuning target, int horizonTicks)
    {
        var uses = skills
            .Where(s => s.Role != SkillRole.Ultimate)
            .Select(s => (Skill: s, Variants: s.AllVariants().Where(v => v.Launches).ToList()))
            .Where(x => x.Variants.Count > 0)
            .Select(x => new RunUse(
                x.Skill,
                x.Variants.Min(v => v.CooldownTicks),
                x.Variants.SelectMany(v => v.Hits.Where(h => h.Hit.Kind == AttackKind.Launcher))
                    .Select(h => (h.Hit.Window.Start, LatestLaunchTick(h.Hit) + JuggleMath.AirtimeBoundTicks(target, heightFactor: h.Hit.LaunchHeightFactor)))
                    .Distinct().OrderBy(s => s.Item1).ThenBy(s => s.Item2).ToList()))
            .ToList();
        return LongestRun(uses, cutByNextStart: false, horizonTicks);
    }

    /// <summary>
    /// The latest tick from the skill's start a launcher hit can launch: its live window's last tick, and for a pull-in
    /// the drive's <see cref="SkillHit.KnockbackTicks"/> and the tick after it, as a grounded target is pulled first.
    /// </summary>
    public static int LatestLaunchTick(SkillHit hit) =>
        hit.Window.End + (hit.Mode == KnockbackMode.PullIn ? hit.KnockbackTicks + 1 : 0);

    /// <summary>
    /// The longest run of protected ticks (invulnerable or super armor) chaining the skills gives, at most
    /// <paramref name="horizonTicks"/>: the same search as <see cref="LongestJuggleTicks"/> over each skill's two self
    /// windows and its shortest cooldown, where starting the next skill ends the running one's windows. Ultimates take
    /// no part. 0 when no skill protects.
    /// </summary>
    public static int LongestProtectedTicks(IReadOnlyList<SkillData> skills, int horizonTicks)
    {
        var uses = skills
            .Where(s => s.Role != SkillRole.Ultimate)
            .Select(s => (Skill: s, Spans: new[] { s.InvulnerableWindow, s.SuperArmorWindow }
                .Where(w => !w.IsEmpty).Select(w => (w.Start, w.End + 1)).OrderBy(w => w.Item1).ToList()))
            .Where(x => x.Spans.Count > 0)
            .Select(x => new RunUse(x.Skill, x.Skill.AllVariants().Min(v => v.CooldownTicks), x.Spans))
            .ToList();
        return LongestRun(uses, cutByNextStart: true, horizonTicks);
    }

    /// <summary>
    /// The longest unbroken run of spans the uses can chain, at most <paramref name="horizonTicks"/>. A use started on
    /// tick s covers [s + start, s + end) for each span; the run goes on while each span starts no later than the
    /// run's end. A skill can start once its cooldown is over and the running skill lets it (<see cref="NextStartOffset"/>);
    /// other skills in between only cost time, so they are left out. A depth-first search with memory tries each use
    /// at its earliest start and with each of its spans starting just as the run would end. With
    /// <paramref name="cutByNextStart"/>, starting the next skill ends the running one's spans.
    /// </summary>
    private static int LongestRun(List<RunUse> uses, bool cutByNextStart, int horizonTicks)
    {
        if (uses.Count == 0 || horizonTicks <= 0) return 0;
        // Relative times below these change no choice that grows the run, so states that differ only there are one.
        var floor = -uses.Max(u => u.Spans.Max(s => s.End)) - 1;
        var startFloor = floor - uses.Max(u => u.Skill.TotalTicks);
        var memo = new Dictionary<string, long>();
        var onPath = new HashSet<string>();

        long Apply(RunUse use, long start, long end, int firstSpan)
        {
            for (var j = firstSpan; j < use.Spans.Count; j++)
            {
                if (start + use.Spans[j].Start > end) break;
                end = Math.Max(end, start + use.Spans[j].End);
            }
            return end;
        }

        // The most the run can grow past `end`, capped at the horizon.
        long Grow(int current, long currentStart, long[] ready, long end)
        {
            // A skill ready only past the horizon can't start again this run, so all such times are one.
            var key = $"{current}|{Math.Max(startFloor, currentStart - end)}|{string.Join(',', ready.Select(r => Math.Clamp(r - end, floor, horizonTicks + 1L)))}";
            if (memo.TryGetValue(key, out var known)) return known;
            // The same state again with the run longer: it can repeat forever.
            if (!onPath.Add(key)) return horizonTicks;
            long best = 0;
            for (var i = 0; i < uses.Count && best < horizonTicks; i++)
            {
                var use = uses[i];
                var earliest = Math.Max(ready[i], currentStart + NextStartOffset(uses[current].Skill, uses[current].Skill.Frames, use.Skill.Id));
                var starts = use.Spans.Select(s => end - s.Start).Append(end).Append(earliest).Where(s => s >= earliest).Distinct();
                foreach (var s in starts)
                {
                    var newEnd = Apply(use, s, cutByNextStart ? Math.Min(end, s) : end, 0);
                    if (newEnd <= end) continue;
                    var next = (long[])ready.Clone();
                    next[i] = s + Math.Max(1, use.CooldownTicks);
                    best = Math.Max(best, Math.Min(horizonTicks, newEnd - end + Grow(i, s, next, newEnd)));
                    if (best >= horizonTicks) break;
                }
            }
            onPath.Remove(key);
            memo[key] = best;
            return best;
        }

        long longest = 0;
        for (var i = 0; i < uses.Count && longest < horizonTicks; i++)
            for (var j = 0; j < uses[i].Spans.Count; j++)
            {
                var runStart = uses[i].Spans[j].Start;
                var end = Apply(uses[i], 0, runStart, j);
                var ready = new long[uses.Count];
                ready[i] = Math.Max(1, uses[i].CooldownTicks);
                longest = Math.Max(longest, end - runStart + Grow(i, 0, ready, end));
            }
        return (int)Math.Min(horizonTicks, longest);
    }

    /// <summary>
    /// What is wrong with a class's skills, one line per problem (empty when they pass):
    /// a rotation at rank 1 or at max rank (each skill with its fastest-draining picks) that empties max MP
    /// outside <see cref="SkillFeelTuning.RotationEmptySeconds"/> ± its tolerance, or never; a damaging skill, at any
    /// rank and picks, whose damage per tick is outside the band around the plain LMB chain's (on gameplay ticks and
    /// on world ticks with hit-stop); and a launch cycle that keeps a target up for <see cref="SkillFeelTuning.MaxJuggleTicks"/>
    /// or longer; and a chain of skills giving more than <see cref="SkillFeelTuning.MaxProtectedTicks"/> protected ticks
    /// in a row. Ultimates take part in none of them (Wrath gates them). A skill's damage gets one line, for its rank
    /// and picks farthest outside the band. <see cref="SkillData.CancelInto"/> ids not in the set are reported and
    /// ignored. <paramref name="skills"/> should be sanitized; <paramref name="tuning"/> is sanitized here.
    /// </summary>
    public static List<string> Problems(IReadOnlyList<SkillData> skills, AttackChainTuning chains, TargetTuning target,
        int maxMp, double regenPerSecond, SkillFeelTuning tuning)
    {
        var problems = new List<string>();
        tuning = (tuning ?? new SkillFeelTuning()).Sanitized(out var tuningProblems);
        problems.AddRange(tuningProblems.Select(line => $"tuning: {line}"));

        // Only skills in the set can be cancelled into, so only they may end a skill early.
        var ids = skills.Select(s => s.Id).ToHashSet();
        var linked = skills.Select(s =>
        {
            var unknown = s.CancelInto.Where(c => !ids.Contains(c)).ToList();
            if (unknown.Count == 0) return s;
            problems.Add($"{s.Id} {nameof(SkillData.CancelInto)} lists {string.Join(", ", unknown.Select(c => $"'{c}'"))}, not in the set; ignored");
            return s with { CancelInto = s.CancelInto.Where(ids.Contains).ToList() };
        }).ToList();
        var normal = linked.Where(s => s.Role != SkillRole.Ultimate).ToList();

        var low = tuning.RotationEmptySeconds * (1 - tuning.RotationTolerance);
        var high = tuning.RotationEmptySeconds * (1 + tuning.RotationTolerance);
        var horizon = (int)Math.Ceiling(high * TicksPerSecond * 2);
        var rotations = new (string Name, List<ResolvedSkill> Skills)[]
        {
            ("rank 1", normal.Select(s => s.Resolve(1)).ToList()),
            ("max rank", normal.Select(s => s.AllVariants().Where(v => v.Rank == s.MaxRank)
                .OrderByDescending(v => (double)v.MpCost / Math.Max(1, v.CooldownTicks)).First()).ToList()),
        };
        foreach (var (name, rotation) in rotations)
        {
            if (rotation.Count == 0) continue;
            var seconds = RotationEmptySeconds(rotation, maxMp, regenPerSecond, horizon);
            if (seconds is not { } s)
                problems.Add($"rotation at {name} never empties {maxMp} MP at {regenPerSecond}/s within {horizon / TicksPerSecond:F0} s");
            else if (s < low || s > high)
                problems.Add($"rotation at {name} empties {maxMp} MP in {s:F1} s, outside {low:F1}-{high:F1} s");
        }

        foreach (var withHitStop in new[] { false, true })
        {
            var suffix = withHitStop ? " with hit-stop" : "";
            var basic = AttackChainBalance.DamagePerTick(chains, AttackChainBalance.Plain(chains, AttackButton.Left), withHitStop);
            foreach (var skill in normal)
            {
                // One line per skill: the variant farthest outside the band, and how many are outside.
                var outside = skill.AllVariants().Where(v => v.TotalDamage > 0)
                    .Select(v => (Variant: v, Share: basic > 0 ? DamagePerTick(v, withHitStop) / basic : double.PositiveInfinity))
                    .Where(x => x.Share < tuning.MinDamageShare || x.Share > tuning.MaxDamageShare)
                    .ToList();
                if (outside.Count == 0) continue;
                var worst = outside.MaxBy(x => Math.Max(x.Share / tuning.MaxDamageShare, tuning.MinDamageShare / Math.Max(x.Share, double.Epsilon)));
                var others = outside.Count > 1 ? $" ({outside.Count} rank and pick sets of {skill.Id} are outside)" : "";
                problems.Add($"{worst.Variant.Name} deals {worst.Share:F2} times the plain LMB chain's damage per tick{suffix}, outside {tuning.MinDamageShare}-{tuning.MaxDamageShare}{others}");
            }
        }

        var juggle = LongestJuggleTicks(normal, target, tuning.MaxJuggleTicks * 2);
        if (juggle >= tuning.MaxJuggleTicks)
            problems.Add($"the shortest launch cycle keeps a target up for {juggle} ticks without a landing, {tuning.MaxJuggleTicks} or more");

        var protectedTicks = LongestProtectedTicks(normal, tuning.MaxProtectedTicks * 2);
        if (protectedTicks > tuning.MaxProtectedTicks)
            problems.Add($"chaining the skills gives {protectedTicks} protected ticks in a row, more than {tuning.MaxProtectedTicks}");
        return problems;
    }

    private static int NextStartOffset(ResolvedSkill current, ResolvedSkill next) => NextStartOffset(current.Data, current.Frames, next.Id);

    private static int NextStartOffset(SkillData current, AttackData frames, string nextId) =>
        !frames.CancelWindow.IsEmpty && current.CancelInto.Contains(nextId) && nextId != current.Id ? frames.CancelWindow.Start : frames.TotalTicks;

    /// <summary>A skill in a run search: its shortest cooldown and its spans (start, exclusive end) in ticks from its start, by start.</summary>
    private sealed record RunUse(SkillData Skill, int CooldownTicks, IReadOnlyList<(int Start, int End)> Spans);
}
