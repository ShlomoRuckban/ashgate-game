namespace Ashgate.Combat.Attacks;

/// <summary>
/// Balance checks for a character's basic chains at perfect timing: every step
/// is cut at its chain window's first tick, the last step of a path runs to its
/// end, and the next repeat starts on the tick after. A hit counts on the
/// attack's first active tick. With <c>withHitStop</c> the timings are in world
/// ticks with every attack landing: its hit-stop freezes the attacker on its
/// first active tick, so the attack lasts that many ticks longer.
/// </summary>
public static class AttackChainBalance
{
    /// <summary>Share of the plain LMB chain's damage per tick any other path may reach.</summary>
    public const double MixedPathShare = 0.95;

    /// <summary>Earliest a finisher's cancel window may open, as a share of its recovery.</summary>
    public const double FinisherPunishShare = 1.0 / 3.0;

    /// <summary>Every path a player can click from step 1 of either button, including stopping early.</summary>
    public static IEnumerable<IReadOnlyList<ChainStep>> Paths(AttackChainTuning tuning)
    {
        foreach (var button in new[] { AttackButton.Left, AttackButton.Right })
            foreach (var path in Extend(tuning, [new ChainStep(button, 1)]))
                yield return path;
    }

    /// <summary>The whole chain of <paramref name="button"/>, step 1 to its finisher.</summary>
    public static IReadOnlyList<ChainStep> Plain(AttackChainTuning tuning, AttackButton button) =>
        Enumerable.Range(1, tuning.ChainOf(button).Count).Select(i => new ChainStep(button, i)).ToList();

    /// <summary>Clicks alternating between the buttons, starting with <paramref name="first"/>, until the chain ends.</summary>
    public static IReadOnlyList<ChainStep> Alternating(AttackChainTuning tuning, AttackButton first)
    {
        var path = new List<ChainStep> { new(first, 1) };
        while (tuning.Next(path[^1], path[^1].Button.Other()) is { } next) path.Add(next);
        return path;
    }

    public static double DamagePerTick(AttackChainTuning tuning, IReadOnlyList<ChainStep> path, bool withHitStop = false)
    {
        var ticks = 0;
        var damage = 0;
        for (var i = 0; i < path.Count; i++)
        {
            var a = tuning[path[i]];
            ticks += Length(a, i == path.Count - 1, withHitStop);
            damage += a.Damage;
        }
        return ticks == 0 ? 0 : (double)damage / ticks;
    }

    /// <summary>Damage dealt in the first <paramref name="ticks"/> ticks of repeating <paramref name="path"/>.</summary>
    public static int DamageOver(AttackChainTuning tuning, IReadOnlyList<ChainStep> path, int ticks, bool withHitStop = false) =>
        Starts(tuning, path, ticks, withHitStop).Where(s => s.Tick + tuning[s.Step].StartupTicks < ticks).Sum(s => tuning[s.Step].Damage);

    /// <summary>The tick each attack starts on (0 = the first) while repeating <paramref name="path"/> for <paramref name="ticks"/> ticks.</summary>
    public static List<(int Tick, ChainStep Step)> Starts(AttackChainTuning tuning, IReadOnlyList<ChainStep> path, int ticks, bool withHitStop = false)
    {
        var starts = new List<(int, ChainStep)>();
        var start = 0;
        for (var i = 0; start < ticks; i = (i + 1) % path.Count)
        {
            starts.Add((start, path[i]));
            start += Length(tuning[path[i]], i == path.Count - 1, withHitStop);
        }
        return starts;
    }

    /// <summary>
    /// What is wrong with the chains, one line per problem (empty when they pass):
    /// a finisher whose cancel window opens before <see cref="FinisherPunishShare"/>
    /// of its recovery, a path other than the full LMB chain dealing more than
    /// <see cref="MixedPathShare"/> of its damage per tick, or alternating
    /// buttons dealing more than the plain LMB chain over <paramref name="ticks"/>.
    /// The path checks run twice: on gameplay ticks and on world ticks with hit-stop.
    /// </summary>
    public static List<string> Problems(AttackChainTuning tuning, int ticks)
    {
        var problems = new List<string>();
        foreach (var finisher in new[] { tuning.Left[^1], tuning.Right[^1] })
        {
            var recoveryStart = finisher.StartupTicks + finisher.ActiveTicks;
            var earliest = recoveryStart + (int)Math.Ceiling(finisher.RecoveryTicks * FinisherPunishShare);
            if (!finisher.CancelWindow.IsEmpty && finisher.CancelWindow.Start < earliest)
                problems.Add($"finisher {finisher.Id} cancel window opens on tick {finisher.CancelWindow.Start}, before tick {earliest}");
        }

        foreach (var withHitStop in new[] { false, true })
        {
            var suffix = withHitStop ? " with hit-stop" : "";
            var plain = Plain(tuning, AttackButton.Left);
            var plainRate = DamagePerTick(tuning, plain, withHitStop);
            foreach (var path in Paths(tuning).Where(p => !p.SequenceEqual(plain)))
            {
                var rate = DamagePerTick(tuning, path, withHitStop);
                if (rate > plainRate * MixedPathShare)
                    problems.Add($"{Name(path)} deals {rate:F3}/tick{suffix}, over {MixedPathShare:P0} of plain LMB {plainRate:F3}");
            }

            var plainDamage = DamageOver(tuning, plain, ticks, withHitStop);
            foreach (var first in new[] { AttackButton.Left, AttackButton.Right })
            {
                var alternating = Alternating(tuning, first);
                var damage = DamageOver(tuning, alternating, ticks, withHitStop);
                if (damage > plainDamage)
                    problems.Add($"alternating {Name(alternating)} deals {damage} in {ticks} ticks{suffix}, plain LMB {plainDamage}");
            }
        }
        return problems;
    }

    public static string Name(IReadOnlyList<ChainStep> path) =>
        string.Join(">", path.Select(s => $"{(s.Button == AttackButton.Left ? "L" : "R")}{s.Step}"));

    private static int Length(AttackData a, bool last, bool withHitStop) =>
        (last || a.ChainWindow.IsEmpty ? a.TotalTicks : a.ChainWindow.Start) + (withHitStop ? a.HitStopTicks : 0);

    private static IEnumerable<IReadOnlyList<ChainStep>> Extend(AttackChainTuning tuning, List<ChainStep> path)
    {
        yield return path;
        foreach (var button in new[] { AttackButton.Left, AttackButton.Right })
            if (tuning.Next(path[^1], button) is { } next)
                foreach (var p in Extend(tuning, [.. path, next])) yield return p;
    }
}
