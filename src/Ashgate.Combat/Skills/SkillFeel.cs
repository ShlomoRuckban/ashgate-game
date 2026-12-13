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

        var result = new SkillFeelTuning
        {
            RotationEmptySeconds = Range(RotationEmptySeconds, 0, 3600, d.RotationEmptySeconds, nameof(RotationEmptySeconds)),
            RotationTolerance = Range(RotationTolerance, 0, 1, d.RotationTolerance, nameof(RotationTolerance)),
            MinDamageShare = minShare,
            MaxDamageShare = maxShare,
            MaxJuggleTicks = juggle,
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
    /// and the user is free (the earliest-possible skill first, then list order), with MP regenerating every tick.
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
                pick = i;
                break;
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

    /// <summary>Damage per tick of one use, every hit landing; with hit-stop, each hit's freeze lengthens it (world ticks).</summary>
    public static double DamagePerTick(ResolvedSkill skill, bool withHitStop)
    {
        var ticks = skill.TotalTicks + (withHitStop ? skill.TotalHitStopTicks : 0);
        return ticks == 0 ? 0 : (double)skill.TotalDamage / ticks;
    }

    /// <summary>
    /// The longest a target stays up under the shortest launch cycle, in ticks, looked at until
    /// <paramref name="horizonTicks"/>: every launching skill relaunches as soon as it can (the one whose launch lands
    /// first), and each launch keeps the target up for at most <see cref="JuggleMath.AirtimeBoundTicks"/> with its factor,
    /// whatever basic hits juggle it in between. A skill counts with its worst variant over every rank and pick: the
    /// shortest cooldown, the earliest launch tick and the highest factor. Hit-stop freezes both sides, so it isn't counted.
    /// 0 when no skill launches.
    /// </summary>
    public static int LongestJuggleTicks(IReadOnlyList<SkillData> skills, TargetTuning target, int horizonTicks)
    {
        var launchers = skills
            .Where(s => s.Role != SkillRole.Ultimate)
            .Select(s => (Skill: s, Variants: s.AllVariants().Where(v => v.Launches).ToList()))
            .Where(x => x.Variants.Count > 0)
            .Select(x => new LaunchProfile(
                x.Skill,
                x.Variants.Min(v => v.CooldownTicks),
                x.Variants.Min(v => v.Hits.Where(h => h.Hit.Kind == AttackKind.Launcher).Min(h => h.Hit.Window.Start)),
                JuggleMath.AirtimeBoundTicks(target, heightFactor: x.Variants.Max(v => v.Hits.Where(h => h.Hit.Kind == AttackKind.Launcher).Max(h => h.Hit.LaunchHeightFactor)))))
            .ToList();
        if (launchers.Count == 0) return 0;

        var readyAt = new long[launchers.Count];
        LaunchProfile? current = null;
        long currentStart = 0;
        long stretchStart = -1, stretchEnd = -1;
        var longest = 0L;
        while (true)
        {
            var best = -1;
            long bestStart = 0;
            for (var i = 0; i < launchers.Count; i++)
            {
                var start = Math.Max(readyAt[i], current is null ? 0 : currentStart + NextStartOffset(current.Skill, current.Skill.Frames, launchers[i].Skill.Id));
                if (best < 0 || start + launchers[i].LaunchTick < bestStart + launchers[best].LaunchTick)
                {
                    best = i;
                    bestStart = start;
                }
            }
            var p = launchers[best];
            var launch = bestStart + p.LaunchTick;
            if (launch > horizonTicks) break;
            if (stretchStart < 0 || launch > stretchEnd)
            {
                // The target landed since the last launch.
                stretchStart = launch;
                stretchEnd = launch + p.AirtimeTicks;
            }
            else stretchEnd = Math.Max(stretchEnd, launch + p.AirtimeTicks);
            longest = Math.Max(longest, stretchEnd - stretchStart);
            readyAt[best] = bestStart + Math.Max(1, p.CooldownTicks);
            current = p;
            currentStart = bestStart;
        }
        return (int)Math.Min(int.MaxValue, longest);
    }

    /// <summary>
    /// What is wrong with a class's skills, one line per problem (empty when they pass):
    /// a rotation at rank 1 or at max rank (each skill with its fastest-draining picks) that empties max MP
    /// outside <see cref="SkillFeelTuning.RotationEmptySeconds"/> ± its tolerance, or never; a damaging skill, at any
    /// rank and picks, whose damage per tick is outside the band around the plain LMB chain's (on gameplay ticks and
    /// on world ticks with hit-stop); and a launch cycle that keeps a target up for <see cref="SkillFeelTuning.MaxJuggleTicks"/>
    /// or longer. Ultimates take part in none of them (Wrath gates them). <paramref name="skills"/> should be sanitized.
    /// </summary>
    public static List<string> Problems(IReadOnlyList<SkillData> skills, AttackChainTuning chains, TargetTuning target,
        int maxMp, double regenPerSecond, SkillFeelTuning tuning)
    {
        var problems = new List<string>();
        var normal = skills.Where(s => s.Role != SkillRole.Ultimate).ToList();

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
            foreach (var v in normal.SelectMany(s => s.AllVariants()).Where(v => v.TotalDamage > 0))
            {
                var share = basic > 0 ? DamagePerTick(v, withHitStop) / basic : double.PositiveInfinity;
                if (share < tuning.MinDamageShare || share > tuning.MaxDamageShare)
                    problems.Add($"{v.Name} deals {share:F2} times the plain LMB chain's damage per tick{suffix}, outside {tuning.MinDamageShare}-{tuning.MaxDamageShare}");
            }
        }

        var juggle = LongestJuggleTicks(normal, target, tuning.MaxJuggleTicks * 2);
        if (juggle >= tuning.MaxJuggleTicks)
            problems.Add($"the shortest launch cycle keeps a target up for {juggle} ticks without a landing, {tuning.MaxJuggleTicks} or more");
        return problems;
    }

    private static int NextStartOffset(ResolvedSkill current, ResolvedSkill next) => NextStartOffset(current.Data, current.Frames, next.Id);

    private static int NextStartOffset(SkillData current, AttackData frames, string nextId) =>
        !frames.CancelWindow.IsEmpty && current.CancelInto.Contains(nextId) && nextId != current.Id ? frames.CancelWindow.Start : frames.TotalTicks;

    private sealed record LaunchProfile(SkillData Skill, int CooldownTicks, int LaunchTick, int AirtimeTicks);
}
