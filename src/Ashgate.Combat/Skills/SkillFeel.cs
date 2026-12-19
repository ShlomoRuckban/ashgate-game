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
    /// <summary>
    /// Seconds a full MP pool lasts at a rotation's sustained drain after its opening (<see cref="SkillFeel.RotationDrain.FullPoolSeconds"/>:
    /// every played skill's cost over its cooldown, less regen). Not the time to empty the pool from the start: when the
    /// opening burst (every played skill's cost once) is above max MP, that ends in the opening whatever the costs.
    /// </summary>
    public double RotationEmptySeconds { get; init; } = 20.0;

    /// <summary>How far the rotation's time may stray from <see cref="RotationEmptySeconds"/>, as a share of it.</summary>
    public double RotationTolerance { get; init; } = 0.5;

    /// <summary>
    /// Most seconds a full pool may last at the sustained drain for a player at the level cap with every passive at max
    /// rank (<see cref="FeelPool.Cap"/>): the level's and the passives' MP lengthen it past the starting band.
    /// </summary>
    public double MaxSustainedSecondsAtCap { get; init; } = 30.0;

    /// <summary>
    /// Most skills the rotation plays besides those that fire without a slot (the basic set): the
    /// skillbar's slots. The movement skill and passives take no part. With more, the ones that drain MP fastest at rank 1 take part.
    /// </summary>
    public int RotationSlots { get; init; } = Skillbar.SlotCount;

    /// <summary>
    /// Lowest damage per tick a damaging skill may deal, as a share of the plain LMB chain's, unless the skill sets its own
    /// (<see cref="SkillData.MinDamageShare"/>).
    /// </summary>
    public double MinDamageShare { get; init; } = 0.5;

    /// <summary>Highest damage per tick a skill may deal, as a share of the plain LMB chain's.</summary>
    public double MaxDamageShare { get; init; } = 2.5;

    /// <summary>
    /// Highest damage per tick a movement skill's run may deal with its blasts (<see cref="SkillData.RunBlast"/>), as a share of the
    /// plain LMB chain's, so the free run can't out-damage attacking.
    /// </summary>
    public double MaxRunDamageShare { get; init; } = 0.25;

    /// <summary>
    /// Longest run of protected ticks (invulnerable, super armor or a skill's guard window) chaining the skills by their cancels may give,
    /// in ticks of the user's clock (plan assumption 17).
    /// </summary>
    public int MaxProtectedTicks { get; init; } = 60;

    /// <summary>
    /// Most recovery ticks after a skill's last hit the damage check counts when nothing follows the skill sooner
    /// (no chain window and no <see cref="SkillData.CancelInto"/> target), so a long recovery can't dilute its damage.
    /// </summary>
    public int MaxCountedRecoveryTicks { get; init; } = DefaultMaxCountedRecoveryTicks;

    /// <summary>
    /// Most states the protected-ticks search may visit. Past it the search gives an upper bound
    /// instead (<see cref="SkillFeel.LongestProtected"/>).
    /// </summary>
    public int MaxSearchStates { get; init; } = DefaultMaxSearchStates;

    /// <summary>
    /// Most protected ticks one ultimate may give (<see cref="SkillFeel.UltimateProtectedTicks"/>): its protected span with the
    /// hit-stop of the hits inside it, plus a following dodge's invulnerability. Ultimates skip <see cref="MaxProtectedTicks"/>
    /// (a full Wrath gauge gates them), so this bounds them on their own.
    /// </summary>
    public int MaxUltimateProtectedTicks { get; init; } = 90;

    /// <summary>Longest startup an ultimate may have, in ticks.</summary>
    public int MaxUltimateStartupTicks { get; init; } = 30;

    /// <summary>Longest recovery an ultimate may have, in ticks.</summary>
    public int MaxUltimateRecoveryTicks { get; init; } = 30;

    public const int DefaultMaxCountedRecoveryTicks = 30;

    public const int DefaultMaxSearchStates = 200_000;

    public const double MaxShare = 10.0;

    public const int MaxProtectedCap = 600;

    public const int MaxSearchStatesCap = 2_000_000;

    public const int MaxCountedRecoveryCap = 600;

    public const int MaxRotationSlots = 100;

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
        int Count(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var protectedTicks = Count(MaxProtectedTicks, 1, MaxProtectedCap, d.MaxProtectedTicks, nameof(MaxProtectedTicks));
        var recovery = Count(MaxCountedRecoveryTicks, 0, MaxCountedRecoveryCap, d.MaxCountedRecoveryTicks, nameof(MaxCountedRecoveryTicks));
        var states = Count(MaxSearchStates, 1, MaxSearchStatesCap, d.MaxSearchStates, nameof(MaxSearchStates));
        var slots = Count(RotationSlots, 0, MaxRotationSlots, d.RotationSlots, nameof(RotationSlots));
        var ultimateProtected = Count(MaxUltimateProtectedTicks, 1, MaxProtectedCap, d.MaxUltimateProtectedTicks, nameof(MaxUltimateProtectedTicks));
        var ultimateStartup = Count(MaxUltimateStartupTicks, 0, MaxProtectedCap, d.MaxUltimateStartupTicks, nameof(MaxUltimateStartupTicks));
        var ultimateRecovery = Count(MaxUltimateRecoveryTicks, 0, MaxProtectedCap, d.MaxUltimateRecoveryTicks, nameof(MaxUltimateRecoveryTicks));

        var result = new SkillFeelTuning
        {
            RotationEmptySeconds = Range(RotationEmptySeconds, 0, 3600, d.RotationEmptySeconds, nameof(RotationEmptySeconds)),
            RotationTolerance = Range(RotationTolerance, 0, 1, d.RotationTolerance, nameof(RotationTolerance)),
            MaxSustainedSecondsAtCap = Range(MaxSustainedSecondsAtCap, 0, 3600, d.MaxSustainedSecondsAtCap, nameof(MaxSustainedSecondsAtCap)),
            RotationSlots = slots,
            MinDamageShare = minShare,
            MaxDamageShare = maxShare,
            MaxRunDamageShare = Range(MaxRunDamageShare, 0, MaxShare, d.MaxRunDamageShare, nameof(MaxRunDamageShare)),
            MaxProtectedTicks = protectedTicks,
            MaxCountedRecoveryTicks = recovery,
            MaxSearchStates = states,
            MaxUltimateProtectedTicks = ultimateProtected,
            MaxUltimateStartupTicks = ultimateStartup,
            MaxUltimateRecoveryTicks = ultimateRecovery,
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }
}

/// <summary>Which player's MP pool the rotation check of <see cref="SkillFeel.Problems(IReadOnlyList{SkillData}, AttackChainTuning, MpTuning, SkillFeelTuning, DodgeTuning?, FeelPool, int?)"/> measures.</summary>
public enum FeelPool
{
    /// <summary>A starting player's: the max MP given, no passives; held to <see cref="SkillFeelTuning.RotationEmptySeconds"/> ± its tolerance.</summary>
    Start,

    /// <summary>A player at the level cap: the max MP given plus the passives' at max rank; held to at most <see cref="SkillFeelTuning.MaxSustainedSecondsAtCap"/>.</summary>
    Cap,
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
    /// <paramref name="horizonTicks"/>. Ultimates and the movement skill take no part: Wrath gates the one, and the other is for
    /// getting around, not for fighting. With <paramref name="chains"/>, a skill also leads into the next through its chain window.
    /// </summary>
    public static double? RotationEmptySeconds(IReadOnlyList<ResolvedSkill> skills, int maxMp, double regenPerSecond, int horizonTicks,
        AttackChainTuning? chains = null)
    {
        var rotation = skills.Where(s => s.Data.Role is not (SkillRole.Ultimate or SkillRole.Movement)).ToList();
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
    /// Damage per tick of the run's blasts on one target, every blast landing (one per <see cref="SkillData.RunBlastIntervalTicks"/>);
    /// with hit-stop, each blast's freeze lengthens it. 0 without a run.
    /// </summary>
    public static double RunDamagePerTick(ResolvedSkill skill, bool withHitStop)
    {
        if (skill.RunBlast is not { } blast) return 0;
        var ticks = skill.Data.RunBlastIntervalTicks + (withHitStop ? blast.Hit.HitStopTicks : 0);
        return ticks <= 0 ? 0 : (double)blast.Hit.Damage / ticks;
    }

    /// <summary>
    /// Most steps one search path may take (each step starts one more skill). Past it the search gives an upper
    /// bound instead, so a deep horizon can't overflow the stack.
    /// </summary>
    public const int MaxSearchDepth = 1000;

    /// <summary>
    /// The longest run of protected ticks (invulnerable, super armor or a skill's guard window) chaining the skills and the dodge gives, at
    /// most <paramref name="horizonTicks"/>: a search (<see cref="LongestRun"/>) over each skill's three self windows and its
    /// shortest cooldown at any rank and picks, and the dodge's invulnerable ticks (<paramref name="dodge"/>, the defaults
    /// when null). Starting the next move ends the running one's windows. A skill whose cancel window lets a dodge
    /// cancel it can dodge from that window's first tick; after a dodge any skill can start, and a
    /// <see cref="SkillRole.Movement"/> skill (the shield charge starts from a long dodge) on its tick
    /// <paramref name="longPressTicks"/> - 1 (the <see cref="SkillInputTuning"/> default when null). Super armor counts as
    /// <see cref="SkillData.ProtectedSuperArmorWindow"/> (a halted use may keep it to its last tick). Ultimates take no part. 0 when nothing protects. The chain window's way on through L1 doesn't count: a skill's
    /// windows end when the step starts, and the step protects nothing until the next skill may cancel it.
    /// <paramref name="effects"/> (gear) change the cooldowns as they do in a use snapshot.
    /// </summary>
    public static RunLength LongestProtected(IReadOnlyList<SkillData> skills, int horizonTicks, DodgeTuning? dodge = null,
        int maxStates = SkillFeelTuning.DefaultMaxSearchStates, int maxDepth = MaxSearchDepth, int? longPressTicks = null,
        IReadOnlyList<SkillEffect>? effects = null)
    {
        var uses = skills
            .Where(s => s.Role != SkillRole.Ultimate)
            .Select(s => (Skill: s, Spans: Merged(new[] { s.InvulnerableWindow, s.ProtectedSuperArmorWindow, s.GuardWindow })))
            .Where(x => x.Spans.Count > 0)
            .Select(x => RunUse.Of(x.Skill, x.Skill.AllVariants(effects ?? []).Min(v => v.CooldownTicks), x.Spans))
            .ToList();
        if (uses.Count == 0) return new RunLength(0, true);
        var d = (dodge ?? new DodgeTuning()).Sanitized(out _);
        var movementAt = Math.Min(Math.Max(longPressTicks ?? new SkillInputTuning().LongPressTicks, SkillInputTuning.MinLongPressTicks) - 1, d.TotalTicks);
        if (d.InvulnerableTicks > 0)
            uses.Add(new RunUse(null, DodgeId, d.TotalTicks, d.TotalTicks, [(d.StartupTicks, d.StartupTicks + d.InvulnerableTicks)], movementAt));
        return LongestRun(uses, cutByNextStart: true, horizonTicks, maxStates, maxDepth, link: null);
    }

    /// <summary>
    /// The windows as spans [start, end + 1), sorted by start, with overlapping or touching ones joined. The sort is required:
    /// <see cref="LongestRun"/> stops at the first span that starts past the run's end. Joining changes no result when the
    /// search finishes within its state budget; it keeps the span lists short.
    /// </summary>
    private static List<(int Start, int End)> Merged(IEnumerable<TickWindow> windows)
    {
        var spans = new List<(int Start, int End)>();
        foreach (var w in windows.Where(w => !w.IsEmpty).OrderBy(w => w.Start))
        {
            if (spans.Count > 0 && w.Start <= spans[^1].End) spans[^1] = (spans[^1].Start, Math.Max(spans[^1].End, w.End + 1));
            else spans.Add((w.Start, w.End + 1));
        }
        return spans;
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
    /// What is wrong with a class's skills, one line per problem (empty when they pass): a skill with a rank and picks
    /// costing more than max MP;
    /// a rotation of <see cref="RotationSet"/> at rank 1 or at max rank (each skill with its fastest-draining picks) whose sustained
    /// drain empties a full pool (<see cref="RotationDrain.FullPoolSeconds"/>) outside <see cref="SkillFeelTuning.RotationEmptySeconds"/>
    /// ± its tolerance (<paramref name="pool"/> <see cref="FeelPool.Start"/>) or after <see cref="SkillFeelTuning.MaxSustainedSecondsAtCap"/>
    /// (<see cref="FeelPool.Cap"/>), or never; a damaging skill, at any
    /// rank and picks, whose damage per tick is outside the band around the plain LMB chain's (on gameplay ticks and
    /// on world ticks with hit-stop), alone and followed by a step 1 through its chain window (<see cref="LinkedDamagePerTick"/>);
    /// and a chain of skills giving more than <see cref="SkillFeelTuning.MaxProtectedTicks"/> protected ticks in a row.
    /// How long launches keep a target up isn't checked: skills may juggle a target without limit (design.md). Ultimates take part in none of them (Wrath gates them);
    /// instead each ultimate, at any rank and picks, must keep its startup and recovery within <see cref="SkillFeelTuning.MaxUltimateStartupTicks"/>
    /// and <see cref="SkillFeelTuning.MaxUltimateRecoveryTicks"/> and its <see cref="UltimateProtectedTicks"/> within
    /// <see cref="SkillFeelTuning.MaxUltimateProtectedTicks"/>,
    /// and passives take part only through their effects at max rank (damage on skills and the chain alike, and max MP in the
    /// <see cref="FeelPool.Cap"/> pool only). A skill's damage gets one line, for its rank
    /// and picks farthest outside the band; only a <see cref="SkillData.CancelInto"/> target that deals damage and isn't an
    /// ultimate ends its damage window early. <see cref="SkillData.CancelInto"/> ids not in the set are reported and
    /// ignored. The protected-ticks check chains the dodge in (<paramref name="dodge"/>, the defaults when null), turning into the
    /// movement skill on its long-press tick (<paramref name="longPressTicks"/>, the default when null). A search
    /// past <see cref="SkillFeelTuning.MaxSearchStates"/> checks an upper bound instead, and its line says so.
    /// The branch choice is final, so with branch skills (<see cref="SkillData.Section"/>) the checks run on base +
    /// branch A and on base + branch B, never on both branches together; a line only one of them finds names it.
    /// <paramref name="skills"/> should be sanitized; <paramref name="mp"/> and <paramref name="tuning"/> are sanitized here (a line per fix).
    /// </summary>
    public static List<string> Problems(IReadOnlyList<SkillData> skills, AttackChainTuning chains,
        MpTuning mp, SkillFeelTuning tuning, DodgeTuning? dodge = null, FeelPool pool = FeelPool.Start, int? longPressTicks = null)
    {
        mp = (mp ?? new MpTuning()).Sanitized(out var mpProblems);
        var problems = mpProblems.Select(line => $"mp: {line}").ToList();
        problems.AddRange(Problems(skills, chains, mp.MaxMp, mp.RegenPerSecond, tuning, dodge, pool, longPressTicks));
        return problems;
    }

    /// <summary>The checks of <see cref="Problems(IReadOnlyList{SkillData}, AttackChainTuning, MpTuning, SkillFeelTuning, DodgeTuning?, FeelPool, int?)"/> with the MP numbers given directly.</summary>
    public static List<string> Problems(IReadOnlyList<SkillData> skills, AttackChainTuning chains,
        int maxMp, double regenPerSecond, SkillFeelTuning tuning, DodgeTuning? dodge = null, FeelPool pool = FeelPool.Start, int? longPressTicks = null)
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

        foreach (var s in skills.Where(s => s.Role != SkillRole.Ultimate))
        {
            var dearest = s.AllVariants().MaxBy(v => v.MpCost);
            if (dearest is not null && dearest.MpCost > maxMp)
                problems.Add($"{dearest.Name} costs {dearest.MpCost} MP, more than max MP {maxMp}: it can never fire");
        }

        // Cancelling one perfect-guard skill into another would chain fresh perfect windows past each skill's cooldown.
        var perfectGuards = skills.Where(s => s.PerfectGuardTicks > 0).Select(s => s.Id).ToHashSet();
        foreach (var s in skills.Where(s => s.PerfectGuardTicks > 0))
        {
            var chained = s.CancelInto.Where(perfectGuards.Contains).ToList();
            if (chained.Count > 0)
                problems.Add($"{s.Id} has a perfect-guard window and {nameof(SkillData.CancelInto)} lists {string.Join(", ", chained.Select(c => $"'{c}'"))}, which has one too");
        }

        var d = (dodge ?? new DodgeTuning()).Sanitized(out _);
        foreach (var ultimate in skills.Where(s => s.Role == SkillRole.Ultimate).SelectMany(s => s.AllVariants()))
        {
            var f = ultimate.Frames;
            if (f.StartupTicks > tuning.MaxUltimateStartupTicks)
                problems.Add($"{ultimate.Name} has a {f.StartupTicks}-tick startup, more than {tuning.MaxUltimateStartupTicks}");
            if (f.RecoveryTicks > tuning.MaxUltimateRecoveryTicks)
                problems.Add($"{ultimate.Name} has a {f.RecoveryTicks}-tick recovery, more than {tuning.MaxUltimateRecoveryTicks}");
            var guarded = UltimateProtectedTicks(ultimate, d);
            if (guarded > tuning.MaxUltimateProtectedTicks)
                problems.Add($"{ultimate.Name} protects {guarded} ticks with its hit-stop and a following dodge, more than {tuning.MaxUltimateProtectedTicks}");
        }

        var branches = new[] { (SkillSection.BranchA, "base + branch A"), (SkillSection.BranchB, "base + branch B") }
            .Where(b => skills.Any(s => s.Section == b.Item1))
            .Select(b => (Name: b.Item2, Set: skills.Where(s => s.Section == SkillSection.Base || s.Section == b.Item1).ToList()))
            .ToList();
        if (branches.Count == 0) branches.Add(("", skills.ToList()));
        var found = branches.Select(b => (b.Name, Lines: SetProblems(b.Set, chains, maxMp, regenPerSecond, tuning, dodge, pool, longPressTicks))).ToList();
        foreach (var (name, lines) in found)
            foreach (var line in lines)
            {
                var everywhere = found.All(f => f.Lines.Contains(line));
                var text = everywhere ? line : $"{name}: {line}";
                if (!problems.Contains(text)) problems.Add(text);
            }
        return problems;
    }

    /// <summary>
    /// An upper bound on the protected ticks one use of <paramref name="skill"/> gives: from its first protected tick
    /// (invulnerable, super armor or guard) to its last, gaps counted, plus the hit-stop of every hit live inside that span,
    /// plus <paramref name="dodge"/>'s invulnerable ticks when a dodge may cancel the skill (as if the dodge followed seamlessly).
    /// 0 when nothing protects.
    /// </summary>
    public static int UltimateProtectedTicks(ResolvedSkill skill, DodgeTuning dodge)
    {
        ArgumentNullException.ThrowIfNull(skill);
        var data = skill.Data;
        var windows = new[] { data.GuardWindow, data.ProtectedSuperArmorWindow, data.InvulnerableWindow }.Where(w => !w.IsEmpty).ToList();
        if (windows.Count == 0) return 0;
        var start = windows.Min(w => w.Start);
        var end = windows.Max(w => w.End);
        var stretch = skill.Hits.Where(h => h.Hit.Window.Start <= end && h.Hit.Window.End >= start).Sum(h => h.Hit.HitStopTicks);
        var dodges = skill.Frames.CancelledBy.HasFlag(AttackCancels.Dodge) && !skill.Frames.CancelWindow.IsEmpty;
        return end - start + 1 + stretch + (dodges ? (dodge ?? new DodgeTuning()).InvulnerableTicks : 0);
    }

    private static List<string> SetProblems(List<SkillData> skills, AttackChainTuning chains,
        int maxMp, double regenPerSecond, SkillFeelTuning tuning, DodgeTuning? dodge, FeelPool pool, int? longPressTicks)
    {
        var problems = new List<string>();
        // Passives take part through their effects at max rank: their damage on skills and basic attacks alike, and their MP
        // only in the level cap's pool (a starting player owns none of them).
        var passives = PassiveEffects.AtMaxRank(skills);
        if (pool == FeelPool.Cap) maxMp += passives.MaxMp;
        var effects = passives.SkillEffects;
        chains = WithDamagePercent(chains, passives.DamagePercent);
        skills = skills.Where(s => !s.IsPassive).ToList();
        // Only skills in the set can be cancelled into, so only they may end a skill early.
        var ids = skills.Select(s => s.Id).ToHashSet();
        var linked = skills.Select(s => s with { CancelInto = s.CancelInto.Where(ids.Contains).ToList() }).ToList();
        var normal = linked.Where(s => s.Role != SkillRole.Ultimate).ToList();

        var low = pool == FeelPool.Cap ? 0 : tuning.RotationEmptySeconds * (1 - tuning.RotationTolerance);
        var high = pool == FeelPool.Cap ? tuning.MaxSustainedSecondsAtCap : tuning.RotationEmptySeconds * (1 + tuning.RotationTolerance);
        foreach (var r in Drains(normal, maxMp, regenPerSecond, tuning.RotationSlots))
        {
            if (r.Skills == 0) continue;
            if (double.IsPositiveInfinity(r.FullPoolSeconds))
                problems.Add($"rotation at {r.Name} never empties {maxMp} MP: its sustained drain {r.DrainPerSecond:F1} MP/s is within regen {regenPerSecond}/s");
            else if (r.FullPoolSeconds < low || r.FullPoolSeconds > high)
                problems.Add($"rotation at {r.Name}: a full pool of {maxMp} MP lasts {r.FullPoolSeconds:F1} s at the sustained drain "
                    + $"({r.DrainPerSecond:F1} MP/s - regen {regenPerSecond}/s), outside {low:F1}-{high:F1} s");
        }

        problems.AddRange(DamageShares(normal, chains, tuning, effects));

        string Bound(RunLength run) => run.Exact ? "" :
            $" (an upper bound: the search stopped at {tuning.MaxSearchStates} states or {MaxSearchDepth} steps, so it can't show a gap)";

        var protectedRun = LongestProtected(normal, tuning.MaxProtectedTicks * 2, dodge, tuning.MaxSearchStates, longPressTicks: longPressTicks);
        if (protectedRun.Ticks > tuning.MaxProtectedTicks)
            problems.Add($"chaining the skills and the dodge gives {protectedRun.Ticks} protected ticks in a row, more than {tuning.MaxProtectedTicks}{Bound(protectedRun)}");
        return problems;
    }

    /// <summary>
    /// Only the damage share part of <see cref="Problems(IReadOnlyList{SkillData}, AttackChainTuning, MpTuning, SkillFeelTuning, DodgeTuning?, FeelPool, int?)"/>
    /// for one skill set (the passives at max rank, as there): each skill's damage per tick against the plain LMB chain's,
    /// between its floor and <see cref="SkillFeelTuning.MaxDamageShare"/>, and a run's under <see cref="SkillFeelTuning.MaxRunDamageShare"/>.
    /// For a rune's version of a skill (<see cref="SkillData.Rune"/>) put in place of the skill's own data.
    /// </summary>
    public static List<string> DamageShareProblems(IReadOnlyList<SkillData> skills, AttackChainTuning chains, SkillFeelTuning tuning)
    {
        tuning = (tuning ?? new SkillFeelTuning()).Sanitized(out _);
        var passives = PassiveEffects.AtMaxRank(skills);
        var active = skills.Where(s => !s.IsPassive).ToList();
        var ids = active.Select(s => s.Id).ToHashSet();
        var normal = active.Select(s => s with { CancelInto = s.CancelInto.Where(ids.Contains).ToList() }).Where(s => s.Role != SkillRole.Ultimate).ToList();
        return DamageShares(normal, WithDamagePercent(chains, passives.DamagePercent), tuning, passives.SkillEffects);
    }

    private static List<string> DamageShares(List<SkillData> normal, AttackChainTuning chains, SkillFeelTuning tuning, IReadOnlyList<SkillEffect> effects)
    {
        var problems = new List<string>();
        // Only a follow-up that deals damage and isn't Wrath-gated ends a skill's damage window early.
        var damaging = normal.Where(s => s.AllVariants(effects).Any(v => v.TotalDamage > 0)).Select(s => s.Id).ToHashSet();
        var measured = normal.Select(s => s with { CancelInto = s.CancelInto.Where(damaging.Contains).ToList() }).ToList();
        var links = ChainLinks(chains);
        foreach (var withHitStop in new[] { false, true })
        {
            var suffix = withHitStop ? " with hit-stop" : "";
            var basic = AttackChainBalance.DamagePerTick(chains, AttackChainBalance.Plain(chains, AttackButton.Left), withHitStop);
            foreach (var skill in measured)
            {
                double Share(double perTick) => basic > 0 ? perTick / basic : double.PositiveInfinity;
                var floor = skill.MinDamageShare >= 0 ? skill.MinDamageShare : tuning.MinDamageShare;
                // One line per skill: the variant farthest outside the band (alone, or then a step 1 through its chain window), and how many are outside.
                var outside = skill.AllVariants(effects).Where(v => v.TotalDamage > 0)
                    .SelectMany(v => links.Where(l => HasChainLink(v.Data, v.Frames) && v.Data.CancelledByAttacks.Allows(l.Button))
                        .Select(l => (Variant: v, Name: $"{v.Name} then {l.Step.Id}", Share: Share(LinkedDamagePerTick(v, l.Step, l.SkillAt, withHitStop))))
                        .Prepend((Variant: v, Name: v.Name, Share: Share(DamagePerTick(v, withHitStop, tuning.MaxCountedRecoveryTicks)))))
                    .Where(x => x.Share < floor || x.Share > tuning.MaxDamageShare)
                    .ToList();
                if (outside.Count == 0) continue;
                var worst = outside.MaxBy(x => Math.Max(x.Share / tuning.MaxDamageShare, floor / Math.Max(x.Share, double.Epsilon)));
                var sets = outside.Select(x => x.Variant).Distinct().Count();
                var others = sets > 1 ? $" ({sets} rank and pick sets of {skill.Id} are outside)" : "";
                problems.Add($"{worst.Name} deals {worst.Share:F2} times the plain LMB chain's damage per tick{suffix}, outside {floor}-{tuning.MaxDamageShare}{others}");
            }
            foreach (var skill in normal.Where(s => s.HasRun))
            {
                var over = skill.AllVariants(effects)
                    .Select(v => (Variant: v, Share: basic > 0 ? RunDamagePerTick(v, withHitStop) / basic : double.PositiveInfinity))
                    .Where(x => x.Share > tuning.MaxRunDamageShare)
                    .ToList();
                if (over.Count == 0) continue;
                var worst = over.MaxBy(x => x.Share);
                var others = over.Count > 1 ? $" ({over.Count} rank and pick sets of {skill.Id} are above)" : "";
                problems.Add($"{worst.Variant.Name}'s run deals {worst.Share:F2} times the plain LMB chain's damage per tick{suffix} with its blasts, above {tuning.MaxRunDamageShare}{others}");
            }
        }
        return problems;
    }

    /// <summary>The chains with every attack's damage raised by <paramref name="percent"/> (a damage passive, as basic attacks get it when they open).</summary>
    private static AttackChainTuning WithDamagePercent(AttackChainTuning chains, int percent)
    {
        if (percent == 0) return chains;
        AttackData Raised(AttackData a) => a with { Damage = DamageBonus.Apply(a.Damage, percent) };
        return chains with
        {
            Left = chains.Left.Select(Raised).ToArray(),
            Right = chains.Right.Select(Raised).ToArray(),
            Air = chains.Air.Select(Raised).ToArray(),
            DownAttack = Raised(chains.DownAttack),
            Slam = Raised(chains.Slam),
        };
    }

    /// <summary>
    /// The skills a rotation plays: every one that fires without a slot (a sequence), plus at most
    /// <paramref name="slots"/> others, those draining the most MP per tick at rank 1 first (then by id). Ultimates and the movement skill take no part.
    /// Each use is resolved with <paramref name="effects"/>; the skills played are chosen without them.
    /// </summary>
    private static (string Name, List<ResolvedSkill> Skills)[] Rotations(IReadOnlyList<SkillData> skills, int slots, IReadOnlyList<SkillEffect> effects)
    {
        var played = RotationSet(skills, slots);
        return
        [
            ("rank 1", played.Select(s => s.Resolve(1, effects)).ToList()),
            ("max rank", played.Select(s => s.AllVariants(effects).Where(v => v.Rank == s.MaxRank)
                .OrderByDescending(v => (double)v.MpCost / Math.Max(1, v.CooldownTicks)).First()).ToList()),
        ];
    }

    /// <summary>
    /// A rotation's MP use: <see cref="BurstMp"/> is every skill's cost once (the opening, all off cooldown);
    /// <see cref="DrainPerSecond"/> is every skill's cost over its cooldown, and <see cref="NetPerSecond"/> that less regen;
    /// <see cref="FullPoolSeconds"/> is how long a full pool lasts at the net drain (infinity when regen keeps up).
    /// </summary>
    public readonly record struct RotationDrain(string Name, int Skills, int BurstMp, double DrainPerSecond, double NetPerSecond, double FullPoolSeconds);

    /// <summary>
    /// The MP use of the rank 1 and max rank rotations the rotation check plays and judges by <see cref="RotationDrain.FullPoolSeconds"/>
    /// (<see cref="Problems(IReadOnlyList{SkillData}, AttackChainTuning, MpTuning, SkillFeelTuning, DodgeTuning?)"/>), each use's MP cost
    /// and cooldown changed by <paramref name="effects"/> (gear) as in a use snapshot.
    /// </summary>
    public static List<RotationDrain> RotationDrains(IReadOnlyList<SkillData> skills, int maxMp, double regenPerSecond, SkillFeelTuning tuning,
        IReadOnlyList<SkillEffect>? effects = null)
    {
        tuning = (tuning ?? new SkillFeelTuning()).Sanitized(out _);
        return Drains(skills.Where(s => s.Role != SkillRole.Ultimate).ToList(), maxMp, regenPerSecond, tuning.RotationSlots, effects ?? []);
    }

    private static List<RotationDrain> Drains(IReadOnlyList<SkillData> normal, int maxMp, double regenPerSecond, int slots,
        IReadOnlyList<SkillEffect>? effects = null) =>
        Rotations(normal, slots, effects ?? []).Select(r =>
        {
            var drain = r.Skills.Sum(s => s.MpCost * TicksPerSecond / Math.Max(1, s.CooldownTicks));
            var net = drain - regenPerSecond;
            return new RotationDrain(r.Name, r.Skills.Count, r.Skills.Sum(s => s.MpCost), drain, net,
                net > 0 ? maxMp / net : double.PositiveInfinity);
        }).ToList();

    public static List<SkillData> RotationSet(IReadOnlyList<SkillData> skills, int slots)
    {
        // Passives never start, so they are never played; their max MP is the caller's to add to the pool.
        var normal = skills.Where(s => s.Role is not (SkillRole.Ultimate or SkillRole.Movement) && !s.IsPassive).ToList();
        static bool Slotless(SkillData s) => s.Sequence is not null;
        var slotted = normal.Where(s => !Slotless(s))
            .Select(s => (Skill: s, Use: s.Resolve(1)))
            .OrderByDescending(x => (double)x.Use.MpCost / Math.Max(1, x.Use.CooldownTicks))
            .ThenBy(x => x.Skill.Id, StringComparer.Ordinal)
            .Take(Math.Max(0, slots))
            .Select(x => x.Skill)
            .ToHashSet();
        return normal.Where(s => Slotless(s) || slotted.Contains(s)).ToList();
    }

    private static int NextStartOffset(ResolvedSkill current, ResolvedSkill next, int? link) => NextStartOffset(current.Data, current.Frames, next.Id, link);

    private static int NextStartOffset(SkillData current, AttackData frames, string nextId, int? link)
    {
        var offset = !frames.CancelWindow.IsEmpty && current.CancelInto.Contains(nextId) && nextId != current.Id ? frames.CancelWindow.Start : frames.TotalTicks;
        // Through the chain window: a click starts step 1, and that step's skill cancel lets any skill follow. The link is the
        // shortest of L1's and R1's even for a skill allowing only one: conservative, the next skill can only start earlier.
        return link is { } l && HasChainLink(current, frames) ? Math.Min(offset, frames.ChainWindow.Start + l) : offset;
    }

    // A click during an attack only starts a ground step on the floor, so an air-only skill's chain window leads nowhere.
    private static bool HasChainLink(SkillData skill, AttackData frames) =>
        !frames.ChainWindow.IsEmpty && skill.CancelledByAttacks != SkillAttackCancels.None && skill.StartsOn != SkillStart.Air;

    /// <summary>
    /// The step 1s a skill's chain window leads into (L1 and R1) that a skill may cancel, each with its first tick a
    /// skill may (<see cref="AttackCancels.Skill"/>). Empty without <paramref name="chains"/>.
    /// </summary>
    private static List<(AttackButton Button, AttackData Step, int SkillAt)> ChainLinks(AttackChainTuning? chains)
    {
        var links = new List<(AttackButton, AttackData, int)>();
        if (chains is null) return links;
        foreach (var (button, chain) in new[] { (AttackButton.Left, chains.Left), (AttackButton.Right, chains.Right) })
        {
            if (chain.Count == 0 || chain[0].CancelWindow.IsEmpty) continue;
            var step = chain[0];
            for (var t = step.CancelWindow.Start; t <= step.CancelWindow.End; t++)
                if (step.CanCancel(t, AttackCancels.Skill))
                {
                    links.Add((button, step, t));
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
        if (current.Skill is null) return next.Skill?.Role == SkillRole.Movement ? current.MovementSkillAt : current.TotalTicks;
        var frames = current.Skill.Frames;
        if (next.Skill is null)
            return !frames.CancelWindow.IsEmpty && frames.CancelledBy.HasFlag(AttackCancels.Dodge) ? frames.CancelWindow.Start : frames.TotalTicks;
        return NextStartOffset(current.Skill, frames, next.Id, link);
    }

    /// <summary>
    /// A move in a run search (a skill, or the dodge when <see cref="Skill"/> is null): its length, its shortest
    /// cooldown and its spans (start, exclusive end) in ticks from its start, by start. The dodge's
    /// <see cref="MovementSkillAt"/> is the tick it becomes the movement skill.
    /// </summary>
    private sealed record RunUse(SkillData? Skill, string Id, int TotalTicks, int CooldownTicks, IReadOnlyList<(int Start, int End)> Spans,
        int MovementSkillAt = 0)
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

