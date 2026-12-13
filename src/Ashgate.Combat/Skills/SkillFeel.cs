using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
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

    /// <summary>
    /// Most recovery ticks after a skill's last hit the damage check counts when nothing follows the skill sooner
    /// (no chain window and no <see cref="SkillData.CancelInto"/> target), so a long recovery can't dilute its damage.
    /// </summary>
    public int MaxCountedRecoveryTicks { get; init; } = DefaultMaxCountedRecoveryTicks;

    /// <summary>
    /// Most states the juggle and protected-ticks searches may visit each. Past it a search gives an upper bound
    /// instead (<see cref="SkillFeel.LongestJuggle"/>).
    /// </summary>
    public int MaxSearchStates { get; init; } = DefaultMaxSearchStates;

    public const int DefaultMaxCountedRecoveryTicks = 30;

    public const int DefaultMaxSearchStates = 200_000;

    public const double MaxShare = 10.0;

    public const int MaxJuggleCap = 36_000;

    public const int MaxProtectedCap = 600;

    public const int MaxSearchStatesCap = 2_000_000;

    public const int MaxCountedRecoveryCap = 600;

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
        int Count(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var protectedTicks = Count(MaxProtectedTicks, 1, MaxProtectedCap, d.MaxProtectedTicks, nameof(MaxProtectedTicks));
        var recovery = Count(MaxCountedRecoveryTicks, 0, MaxCountedRecoveryCap, d.MaxCountedRecoveryTicks, nameof(MaxCountedRecoveryTicks));
        var states = Count(MaxSearchStates, 1, MaxSearchStatesCap, d.MaxSearchStates, nameof(MaxSearchStates));

        var result = new SkillFeelTuning
        {
            RotationEmptySeconds = Range(RotationEmptySeconds, 0, 3600, d.RotationEmptySeconds, nameof(RotationEmptySeconds)),
            RotationTolerance = Range(RotationTolerance, 0, 1, d.RotationTolerance, nameof(RotationTolerance)),
            MinDamageShare = minShare,
            MaxDamageShare = maxShare,
            MaxJuggleTicks = juggle,
            MaxProtectedTicks = protectedTicks,
            MaxCountedRecoveryTicks = recovery,
            MaxSearchStates = states,
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }
}

/// <summary>
/// Feel checks on a class's skills (data tests; the numbers are estimates until the playtest). Timings are in
/// gameplay ticks at 60 per second. A skill may start the next one at its cancel window's first tick when it lists
/// that skill in <see cref="SkillData.CancelInto"/>, otherwise on the tick after its last tick; with the chains given,
/// a skill that can start on the ground also through its chain window: a click there starts L1 (or R1), and any skill
/// may cancel that step from its first <see cref="AttackCancels.Skill"/> tick, whichever comes first.
/// </summary>
public static class SkillFeel
{
    public const double TicksPerSecond = 60.0;

    /// <summary>
    /// Seconds until a rotation empties a full pool: from a full pool, start a skill whenever one is off cooldown
    /// and the user is free (of the skills that can start, the costliest first, then by id, so the list order doesn't
    /// matter), with MP regenerating every tick.
    /// It is empty on the first tick a skill could start but can't pay. Null when that doesn't happen within
    /// <paramref name="horizonTicks"/>. Ultimates take no part. With <paramref name="chains"/>, a skill also leads into the next through its chain window.
    /// </summary>
    public static double? RotationEmptySeconds(IReadOnlyList<ResolvedSkill> skills, int maxMp, double regenPerSecond, int horizonTicks,
        AttackChainTuning? chains = null)
    {
        var rotation = skills.Where(s => s.Data.Role != SkillRole.Ultimate).ToList();
        if (rotation.Count == 0) return null;
        var link = LinkTicks(chains);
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
                if (readyAt[i] > t || (current is not null && currentStart + NextStartOffset(current, rotation[i], link) > t)) continue;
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
    /// The ticks the damage check counts for one use: until the next move with damage can start
    /// (<see cref="ResolvedSkill.ExitTicks"/>, like the basic chain is measured), but at most
    /// <paramref name="maxCountedRecoveryTicks"/> past the last hit.
    /// </summary>
    public static int CountedTicks(ResolvedSkill skill, int maxCountedRecoveryTicks)
    {
        var lastHit = skill.Hits.Count == 0 ? 0 : skill.Hits.Max(h => h.Hit.Window.End + 1);
        return Math.Max(lastHit, Math.Min(skill.ExitTicks, lastHit + Math.Max(0, maxCountedRecoveryTicks)));
    }

    /// <summary>
    /// Damage per tick of one use, every hit landing, over <see cref="CountedTicks"/>; with hit-stop, each hit's
    /// freeze lengthens it (world ticks).
    /// </summary>
    public static double DamagePerTick(ResolvedSkill skill, bool withHitStop, int maxCountedRecoveryTicks = SkillFeelTuning.DefaultMaxCountedRecoveryTicks)
    {
        var ticks = CountedTicks(skill, maxCountedRecoveryTicks) + (withHitStop ? skill.TotalHitStopTicks : 0);
        return ticks == 0 ? 0 : (double)skill.TotalDamage / ticks;
    }

    /// <summary>
    /// Damage per tick of one use, every hit landing, then <paramref name="step"/> (a step 1) started on its chain window's
    /// first tick (not before its last hit has passed), until <paramref name="skillAt"/> into the step, when the next skill
    /// may start; with hit-stop, the skill's and the step's freezes lengthen it (world ticks). 0 without a chain window,
    /// for an air-only skill, or when the window has closed by the tick after the last hit.
    /// </summary>
    public static double LinkedDamagePerTick(ResolvedSkill skill, AttackData step, int skillAt, bool withHitStop)
    {
        if (!HasChainLink(skill.Data, skill.Frames)) return 0;
        var lastHit = skill.Hits.Count == 0 ? 0 : skill.Hits.Max(h => h.Hit.Window.End + 1);
        var stepStart = Math.Max(skill.Frames.ChainWindow.Start, lastHit);
        if (stepStart > skill.Frames.ChainWindow.End) return 0;
        var ticks = stepStart + Math.Max(0, skillAt)
            + (withHitStop ? skill.TotalHitStopTicks + step.HitStopTicks : 0);
        return ticks == 0 ? 0 : (double)(skill.TotalDamage + step.Damage) / ticks;
    }

    /// <summary>
    /// Most steps one search path may take (each step starts one more skill). Past it the search gives an upper
    /// bound instead, so a deep horizon can't overflow the stack.
    /// </summary>
    public const int MaxSearchDepth = 1000;

    /// <summary>
    /// The longest a target stays up without landing, in ticks, at most <paramref name="horizonTicks"/>. Every launcher
    /// hit of every launching skill is its own launch, keeping the target up for at most
    /// <see cref="JuggleMath.AirtimeBoundTicks"/> with its factor, whatever basic hits juggle it in between: from its
    /// earliest launch (its window's first tick) until its latest launch lands (<see cref="LatestLaunchTick"/>). The launches
    /// are timed by a search over the skills' cooldowns and cancels (see <see cref="LongestRun"/>), not one fixed order.
    /// A skill counts with every launch of all its ranks and picks and its shortest cooldown. Hit-stop freezes both
    /// sides, so it isn't counted. 0 when no skill launches. With <paramref name="chains"/>, a skill also leads into the next through its chain window.
    /// </summary>
    public static RunLength LongestJuggle(IReadOnlyList<SkillData> skills, TargetTuning target, int horizonTicks,
        int maxStates = SkillFeelTuning.DefaultMaxSearchStates, int maxDepth = MaxSearchDepth, AttackChainTuning? chains = null)
    {
        var uses = skills
            .Where(s => s.Role != SkillRole.Ultimate)
            .Select(s => (Skill: s, Variants: s.AllVariants().Where(v => v.Launches).ToList()))
            .Where(x => x.Variants.Count > 0)
            .Select(x => RunUse.Of(
                x.Skill,
                x.Variants.Min(v => v.CooldownTicks),
                x.Variants.SelectMany(v => v.Hits.Where(h => h.Hit.Kind == AttackKind.Launcher))
                    .Select(h => (h.Hit.Window.Start, LatestLaunchTick(h.Hit) + JuggleMath.AirtimeBoundTicks(target, heightFactor: h.Hit.LaunchHeightFactor)))
                    .Distinct().OrderBy(s => s.Item1).ThenBy(s => s.Item2).ToList()))
            .ToList();
        return LongestRun(uses, cutByNextStart: false, horizonTicks, maxStates, maxDepth, LinkTicks(chains));
    }

    /// <summary><see cref="LongestJuggle"/>'s ticks.</summary>
    public static int LongestJuggleTicks(IReadOnlyList<SkillData> skills, TargetTuning target, int horizonTicks) =>
        LongestJuggle(skills, target, horizonTicks).Ticks;

    /// <summary>
    /// The latest tick from the skill's start a launcher hit can launch: its live window's last tick, and for a pull-in
    /// the drive's <see cref="SkillHit.KnockbackTicks"/> and the tick after it, as a grounded target is pulled first.
    /// </summary>
    public static int LatestLaunchTick(SkillHit hit) =>
        hit.Window.End + (hit.Mode == KnockbackMode.PullIn ? hit.KnockbackTicks + 1 : 0);

    /// <summary>
    /// The longest run of protected ticks (invulnerable or super armor) chaining the skills and the dodge gives, at
    /// most <paramref name="horizonTicks"/>: the same search as <see cref="LongestJuggle"/> over each skill's two self
    /// windows and its shortest cooldown, and the dodge's invulnerable ticks (<paramref name="dodge"/>, the defaults
    /// when null). Starting the next move ends the running one's windows. A skill whose cancel window lets a dodge
    /// cancel it can dodge from that window's first tick; after a dodge any skill can start, and a
    /// <see cref="SkillRole.Movement"/> skill (the shield charge starts from a dodge) on any of its ticks.
    /// Ultimates take no part. 0 when nothing protects. The chain window's way on through L1 doesn't count: a skill's
    /// windows end when the step starts, and the step protects nothing until the next skill may cancel it.
    /// </summary>
    public static RunLength LongestProtected(IReadOnlyList<SkillData> skills, int horizonTicks, DodgeTuning? dodge = null,
        int maxStates = SkillFeelTuning.DefaultMaxSearchStates, int maxDepth = MaxSearchDepth)
    {
        var uses = skills
            .Where(s => s.Role != SkillRole.Ultimate)
            .Select(s => (Skill: s, Spans: new[] { s.InvulnerableWindow, s.SuperArmorWindow }
                .Where(w => !w.IsEmpty).Select(w => (w.Start, w.End + 1)).OrderBy(w => w.Item1).ToList()))
            .Where(x => x.Spans.Count > 0)
            .Select(x => RunUse.Of(x.Skill, x.Skill.AllVariants().Min(v => v.CooldownTicks), x.Spans))
            .ToList();
        if (uses.Count == 0) return new RunLength(0, true);
        var d = (dodge ?? new DodgeTuning()).Sanitized(out _);
        if (d.InvulnerableTicks > 0)
            uses.Add(new RunUse(null, DodgeId, d.TotalTicks, d.TotalTicks, [(d.StartupTicks, d.StartupTicks + d.InvulnerableTicks)]));
        return LongestRun(uses, cutByNextStart: true, horizonTicks, maxStates, maxDepth, link: null);
    }

    /// <summary><see cref="LongestProtected"/>'s ticks, with the default dodge.</summary>
    public static int LongestProtectedTicks(IReadOnlyList<SkillData> skills, int horizonTicks) =>
        LongestProtected(skills, horizonTicks).Ticks;

    /// <summary>
    /// The longest unbroken run of spans the uses can chain, at most <paramref name="horizonTicks"/>. A use started on
    /// tick s covers [s + start, s + end) for each span; the run goes on while each span starts no later than the
    /// run's end. A use can start once its cooldown is over and the running one lets it (<see cref="NextStartOffset(RunUse, RunUse, int?)"/>);
    /// other skills in between only cost time, so they are left out. A depth-first search with memory tries each use
    /// at its earliest start and with each of its spans starting just as the run would end. With
    /// <paramref name="cutByNextStart"/>, starting the next use ends the running one's spans.
    /// Past <paramref name="maxStates"/> states or <paramref name="maxDepth"/> steps (at most <see cref="MaxSearchDepth"/>) it stops and gives
    /// <see cref="UpperBound"/> instead (not exact).
    /// </summary>
    private static RunLength LongestRun(List<RunUse> uses, bool cutByNextStart, int horizonTicks, int maxStates, int maxDepth, int? link)
    {
        if (uses.Count == 0 || horizonTicks <= 0) return new RunLength(0, true);
        // Relative times below these change no choice that grows the run, so states that differ only there are one.
        var floor = -uses.Max(u => u.Spans.Max(s => s.End)) - 1;
        var startFloor = floor - uses.Max(u => u.TotalTicks);
        var maxSpans = uses.Max(u => u.Spans.Count);
        var memo = new Dictionary<string, long>();
        var onPath = new HashSet<string>();
        var states = 0;
        var stopped = false;

        long Apply(RunUse use, long start, long end, int firstSpan)
        {
            for (var j = firstSpan; j < use.Spans.Count; j++)
            {
                if (start + use.Spans[j].Start > end) break;
                end = Math.Max(end, start + use.Spans[j].End);
            }
            return end;
        }

        // Every value fits in 32 bits (between the floors and the horizon), two chars each.
        string Key(int current, long start, long[] ready, long end)
        {
            var chars = new char[2 * (ready.Length + 2)];
            void Put(int at, long value)
            {
                var bits = (uint)(int)value;
                chars[2 * at] = (char)(bits >> 16);
                chars[2 * at + 1] = (char)bits;
            }
            Put(0, current);
            Put(1, start);
            for (var i = 0; i < ready.Length; i++) Put(i + 2, Math.Clamp(ready[i] - end, floor, horizonTicks + 1L));
            return new string(chars);
        }

        // The most the run can grow past `end`, capped at the horizon.
        long Grow(int current, long currentStart, long[] ready, long end, int depth)
        {
            if (stopped) return 0;
            // A use ready only past the horizon can't start again this run, so all such times are one.
            var key = Key(current, Math.Max(startFloor, currentStart - end), ready, end);
            if (memo.TryGetValue(key, out var known)) return known;
            // The same state again with the run longer: it can repeat forever.
            if (onPath.Contains(key)) return horizonTicks;
            if (++states > maxStates || depth > Math.Min(maxDepth, MaxSearchDepth))
            {
                stopped = true;
                return 0;
            }
            onPath.Add(key);
            var starts = new long[maxSpans + 2];
            long best = 0;
            for (var i = 0; i < uses.Count && best < horizonTicks && !stopped; i++)
            {
                var use = uses[i];
                var earliest = Math.Max(ready[i], currentStart + NextStartOffset(uses[current], use, link));
                var count = 0;
                void Add(long s)
                {
                    if (s < earliest) return;
                    for (var k = 0; k < count; k++)
                        if (starts[k] == s) return;
                    starts[count++] = s;
                }
                foreach (var span in use.Spans) Add(end - span.Start);
                Add(end);
                Add(earliest);
                for (var k = 0; k < count; k++)
                {
                    var s = starts[k];
                    var newEnd = Apply(use, s, cutByNextStart ? Math.Min(end, s) : end, 0);
                    if (newEnd <= end) continue;
                    var next = (long[])ready.Clone();
                    next[i] = s + Math.Max(1, use.CooldownTicks);
                    best = Math.Max(best, Math.Min(horizonTicks, newEnd - end + Grow(i, s, next, newEnd, depth + 1)));
                    if (best >= horizonTicks || stopped) break;
                }
            }
            onPath.Remove(key);
            if (!stopped) memo[key] = best;
            return best;
        }

        long longest = 0;
        for (var i = 0; i < uses.Count && longest < horizonTicks && !stopped; i++)
            for (var j = 0; j < uses[i].Spans.Count && !stopped; j++)
            {
                var runStart = uses[i].Spans[j].Start;
                var end = Apply(uses[i], 0, runStart, j);
                var ready = new long[uses.Count];
                ready[i] = Math.Max(1, uses[i].CooldownTicks);
                longest = Math.Max(longest, end - runStart + Grow(i, 0, ready, end, 0));
            }
        var visited = Math.Min(states, maxStates);
        return stopped
            ? new RunLength(UpperBound(uses, horizonTicks), false, visited)
            : new RunLength((int)Math.Min(horizonTicks, longest), true, visited);
    }

    /// <summary>
    /// A bound no run can pass, at most <paramref name="horizonTicks"/>: the longest L where, in L ticks, every use
    /// starting as often as its cooldown allows (L / cooldown + 1 times) could cover L ticks with its spans.
    /// </summary>
    private static int UpperBound(List<RunUse> uses, int horizonTicks)
    {
        var cover = uses.Select(u =>
        {
            long covered = 0, reached = long.MinValue;
            foreach (var (start, end) in u.Spans)
            {
                var from = Math.Max(start, reached);
                if (end > from) covered += end - from;
                reached = Math.Max(reached, end);
            }
            return (Spacing: Math.Max(1L, u.CooldownTicks), Covered: covered);
        }).ToList();
        for (long length = horizonTicks; length > 0; length--)
            if (cover.Sum(c => (length / c.Spacing + 1) * c.Covered) >= length) return (int)length;
        return 0;
    }

    /// <summary>
    /// What is wrong with a class's skills, one line per problem (empty when they pass):
    /// a rotation at rank 1 or at max rank (each skill with its fastest-draining picks) that empties max MP
    /// outside <see cref="SkillFeelTuning.RotationEmptySeconds"/> ± its tolerance, or never; a damaging skill, at any
    /// rank and picks, whose damage per tick is outside the band around the plain LMB chain's (on gameplay ticks and
    /// on world ticks with hit-stop), alone and followed by a step 1 through its chain window (<see cref="LinkedDamagePerTick"/>); and a launch cycle that keeps a target up for <see cref="SkillFeelTuning.MaxJuggleTicks"/>
    /// or longer; and a chain of skills giving more than <see cref="SkillFeelTuning.MaxProtectedTicks"/> protected ticks
    /// in a row. Ultimates take part in none of them (Wrath gates them). A skill's damage gets one line, for its rank
    /// and picks farthest outside the band; only a <see cref="SkillData.CancelInto"/> target that deals damage and isn't an
    /// ultimate ends its damage window early. <see cref="SkillData.CancelInto"/> ids not in the set are reported and
    /// ignored. The protected-ticks check chains the dodge in (<paramref name="dodge"/>, the defaults when null). A search
    /// past <see cref="SkillFeelTuning.MaxSearchStates"/> checks an upper bound instead, and its line says so.
    /// The branch choice is final, so with branch skills (<see cref="SkillData.Section"/>) the checks run on base +
    /// branch A and on base + branch B, never on both branches together; a line only one of them finds names it.
    /// <paramref name="skills"/> should be sanitized; <paramref name="mp"/> and <paramref name="tuning"/> are sanitized here (a line per fix).
    /// </summary>
    public static List<string> Problems(IReadOnlyList<SkillData> skills, AttackChainTuning chains, TargetTuning target,
        MpTuning mp, SkillFeelTuning tuning, DodgeTuning? dodge = null)
    {
        mp = (mp ?? new MpTuning()).Sanitized(out var mpProblems);
        var problems = mpProblems.Select(line => $"mp: {line}").ToList();
        problems.AddRange(Problems(skills, chains, target, mp.MaxMp, mp.RegenPerSecond, tuning, dodge));
        return problems;
    }

    /// <summary>The checks of <see cref="Problems(IReadOnlyList{SkillData}, AttackChainTuning, TargetTuning, MpTuning, SkillFeelTuning, DodgeTuning?)"/> with the MP numbers given directly.</summary>
    public static List<string> Problems(IReadOnlyList<SkillData> skills, AttackChainTuning chains, TargetTuning target,
        int maxMp, double regenPerSecond, SkillFeelTuning tuning, DodgeTuning? dodge = null)
    {
        var problems = new List<string>();
        tuning = (tuning ?? new SkillFeelTuning()).Sanitized(out var tuningProblems);
        problems.AddRange(tuningProblems.Select(line => $"tuning: {line}"));

        var ids = skills.Select(s => s.Id).ToHashSet();
        foreach (var s in skills)
        {
            var unknown = s.CancelInto.Where(c => !ids.Contains(c)).ToList();
            if (unknown.Count > 0)
                problems.Add($"{s.Id} {nameof(SkillData.CancelInto)} lists {string.Join(", ", unknown.Select(c => $"'{c}'"))}, not in the set; ignored");
        }

        var branches = new[] { (SkillSection.BranchA, "base + branch A"), (SkillSection.BranchB, "base + branch B") }
            .Where(b => skills.Any(s => s.Section == b.Item1))
            .Select(b => (Name: b.Item2, Set: skills.Where(s => s.Section == SkillSection.Base || s.Section == b.Item1).ToList()))
            .ToList();
        if (branches.Count == 0) branches.Add(("", skills.ToList()));
        var found = branches.Select(b => (b.Name, Lines: SetProblems(b.Set, chains, target, maxMp, regenPerSecond, tuning, dodge))).ToList();
        foreach (var (name, lines) in found)
            foreach (var line in lines)
            {
                var everywhere = found.All(f => f.Lines.Contains(line));
                var text = everywhere ? line : $"{name}: {line}";
                if (!problems.Contains(text)) problems.Add(text);
            }
        return problems;
    }

    private static List<string> SetProblems(List<SkillData> skills, AttackChainTuning chains, TargetTuning target,
        int maxMp, double regenPerSecond, SkillFeelTuning tuning, DodgeTuning? dodge)
    {
        var problems = new List<string>();
        // Only skills in the set can be cancelled into, so only they may end a skill early.
        var ids = skills.Select(s => s.Id).ToHashSet();
        var linked = skills.Select(s => s with { CancelInto = s.CancelInto.Where(ids.Contains).ToList() }).ToList();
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
            var seconds = RotationEmptySeconds(rotation, maxMp, regenPerSecond, horizon, chains);
            if (seconds is not { } s)
                problems.Add($"rotation at {name} never empties {maxMp} MP at {regenPerSecond}/s within {horizon / TicksPerSecond:F0} s");
            else if (s < low || s > high)
                problems.Add($"rotation at {name} empties {maxMp} MP in {s:F1} s, outside {low:F1}-{high:F1} s");
        }

        // Only a follow-up that deals damage and isn't Wrath-gated ends a skill's damage window early.
        var damaging = normal.Where(s => s.AllVariants().Any(v => v.TotalDamage > 0)).Select(s => s.Id).ToHashSet();
        var measured = normal.Select(s => s with { CancelInto = s.CancelInto.Where(damaging.Contains).ToList() }).ToList();
        var links = ChainLinks(chains);
        foreach (var withHitStop in new[] { false, true })
        {
            var suffix = withHitStop ? " with hit-stop" : "";
            var basic = AttackChainBalance.DamagePerTick(chains, AttackChainBalance.Plain(chains, AttackButton.Left), withHitStop);
            foreach (var skill in measured)
            {
                double Share(double perTick) => basic > 0 ? perTick / basic : double.PositiveInfinity;
                // One line per skill: the variant farthest outside the band (alone, or then a step 1 through its chain window), and how many are outside.
                var outside = skill.AllVariants().Where(v => v.TotalDamage > 0)
                    .SelectMany(v => links.Where(_ => HasChainLink(v.Data, v.Frames))
                        .Select(l => (Variant: v, Name: $"{v.Name} then {l.Step.Id}", Share: Share(LinkedDamagePerTick(v, l.Step, l.SkillAt, withHitStop))))
                        .Prepend((Variant: v, Name: v.Name, Share: Share(DamagePerTick(v, withHitStop, tuning.MaxCountedRecoveryTicks)))))
                    .Where(x => x.Share < tuning.MinDamageShare || x.Share > tuning.MaxDamageShare)
                    .ToList();
                if (outside.Count == 0) continue;
                var worst = outside.MaxBy(x => Math.Max(x.Share / tuning.MaxDamageShare, tuning.MinDamageShare / Math.Max(x.Share, double.Epsilon)));
                var sets = outside.Select(x => x.Variant).Distinct().Count();
                var others = sets > 1 ? $" ({sets} rank and pick sets of {skill.Id} are outside)" : "";
                problems.Add($"{worst.Name} deals {worst.Share:F2} times the plain LMB chain's damage per tick{suffix}, outside {tuning.MinDamageShare}-{tuning.MaxDamageShare}{others}");
            }
        }

        string Bound(RunLength run) => run.Exact ? "" :
            $" (an upper bound: the search stopped at {tuning.MaxSearchStates} states or {MaxSearchDepth} steps, so it can't show a gap)";

        var juggle = LongestJuggle(normal, target, tuning.MaxJuggleTicks * 2, tuning.MaxSearchStates, chains: chains);
        if (juggle.Ticks >= tuning.MaxJuggleTicks)
            problems.Add($"the shortest launch cycle keeps a target up for {juggle.Ticks} ticks without a landing, {tuning.MaxJuggleTicks} or more{Bound(juggle)}");

        var protectedRun = LongestProtected(normal, tuning.MaxProtectedTicks * 2, dodge, tuning.MaxSearchStates);
        if (protectedRun.Ticks > tuning.MaxProtectedTicks)
            problems.Add($"chaining the skills and the dodge gives {protectedRun.Ticks} protected ticks in a row, more than {tuning.MaxProtectedTicks}{Bound(protectedRun)}");
        return problems;
    }

    private static int NextStartOffset(ResolvedSkill current, ResolvedSkill next, int? link) => NextStartOffset(current.Data, current.Frames, next.Id, link);

    private static int NextStartOffset(SkillData current, AttackData frames, string nextId, int? link)
    {
        var offset = !frames.CancelWindow.IsEmpty && current.CancelInto.Contains(nextId) && nextId != current.Id ? frames.CancelWindow.Start : frames.TotalTicks;
        // Through the chain window: a click starts step 1, and that step's skill cancel lets any skill follow.
        return link is { } l && HasChainLink(current, frames) ? Math.Min(offset, frames.ChainWindow.Start + l) : offset;
    }

    // A click during an attack only starts a ground step on the floor, so an air-only skill's chain window leads nowhere.
    private static bool HasChainLink(SkillData skill, AttackData frames) => !frames.ChainWindow.IsEmpty && skill.StartsOn != SkillStart.Air;

    /// <summary>
    /// The step 1s a skill's chain window leads into (L1 and R1) that a skill may cancel, each with its first tick a
    /// skill may (<see cref="AttackCancels.Skill"/>). Empty without <paramref name="chains"/>.
    /// </summary>
    private static List<(AttackData Step, int SkillAt)> ChainLinks(AttackChainTuning? chains)
    {
        var links = new List<(AttackData, int)>();
        if (chains is null) return links;
        foreach (var chain in new[] { chains.Left, chains.Right })
        {
            if (chain.Count == 0 || chain[0].CancelWindow.IsEmpty) continue;
            var step = chain[0];
            for (var t = step.CancelWindow.Start; t <= step.CancelWindow.End; t++)
                if (step.CanCancel(t, AttackCancels.Skill))
                {
                    links.Add((step, t));
                    break;
                }
        }
        return links;
    }

    /// <summary>The fewest ticks from a chain window's start to the next skill, through a step 1 (<see cref="ChainLinks"/>), or null.</summary>
    private static int? LinkTicks(AttackChainTuning? chains) => ChainLinks(chains) is { Count: > 0 } links ? links.Min(l => l.SkillAt) : null;

    private const string DodgeId = "(dodge)";

    private static int NextStartOffset(RunUse current, RunUse next, int? link)
    {
        if (current.Skill is null) return next.Skill?.Role == SkillRole.Movement ? 0 : current.TotalTicks;
        var frames = current.Skill.Frames;
        if (next.Skill is null)
            return !frames.CancelWindow.IsEmpty && frames.CancelledBy.HasFlag(AttackCancels.Dodge) ? frames.CancelWindow.Start : frames.TotalTicks;
        return NextStartOffset(current.Skill, frames, next.Id, link);
    }

    /// <summary>
    /// A move in a run search (a skill, or the dodge when <see cref="Skill"/> is null): its length, its shortest
    /// cooldown and its spans (start, exclusive end) in ticks from its start, by start.
    /// </summary>
    private sealed record RunUse(SkillData? Skill, string Id, int TotalTicks, int CooldownTicks, IReadOnlyList<(int Start, int End)> Spans)
    {
        public static RunUse Of(SkillData skill, int cooldownTicks, IReadOnlyList<(int Start, int End)> spans) =>
            new(skill, skill.Id, skill.TotalTicks, cooldownTicks, spans);
    }
}

/// <summary>
/// The longest run a feel search found, in ticks; when not <see cref="Exact"/>, an upper bound (the search hit its
/// budget). <see cref="States"/> is how many states the search visited, at most its budget.
/// </summary>
public readonly record struct RunLength(int Ticks, bool Exact, int States = 0);

