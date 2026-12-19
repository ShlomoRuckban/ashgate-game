using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Attacks;
using Ashgate.Combat.Tests.Skills;
using Ashgate.Combat.Timing;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Timing;

/// <summary>
/// The solo freeze search leaves ultimates out (Wrath gates them). This checks the strings around one: up to two ground
/// actions (clicks, S+LMB, S+RMB and every key skill of the base and the branch), then the branch's ultimate pressed until it
/// starts, then up to two more pressed from its first cancel tick (<see cref="ResolvedSkill.ExitTicks"/>), three actions at
/// most besides the ultimate; all landing on one target, they must freeze that target for each hit's full hit-stop through
/// the shipped budget.
/// </summary>
public sealed class UltimateFreezeBudgetTests(ITestOutputHelper output)
{
    private const int MaxWait = 40;
    private const int UltimateSlot = 9;
    private static readonly Vector2 Back = new(0, -1);

    private enum Kind { Left, Right, Launcher, ShieldBlast, Key }

    private readonly record struct Act(Kind Kind, int Slot = 0)
    {
        public override string ToString() => Kind == Kind.Key ? $"key{Slot}" : Kind.ToString();
    }

    private readonly record struct Hit(long Tick, int HitStop, string Attack);

    private sealed record Set(SkillSection Branch, AttackChainTuning Attacks, DodgeTuning Dodge, IReadOnlyList<SkillData> Data,
        IReadOnlyDictionary<string, ResolvedSkill> Skills, string[] Keys, string Ultimate, string Launcher, SkillInputTuning Input, MpTuning Mp)
    {
        public string? SlotSkill(int slot) => slot == UltimateSlot ? Ultimate : slot >= 1 && slot <= Keys.Length ? Keys[slot - 1] : null;

        public List<Act> Acts =>
        [
            new(Kind.Left), new(Kind.Right), new(Kind.Launcher), new(Kind.ShieldBlast),
            .. Enumerable.Range(1, Keys.Length).Select(slot => new Act(Kind.Key, slot)),
        ];
    }

    [Fact]
    public void A_string_cancelled_into_an_ultimate_keeps_every_hit_stop_within_the_budget()
    {
        var budget = new FreezeBudget();
        var sets = Sets();
        Assert.Equal(2, sets.Count);
        foreach (var set in sets)
        {
            var tried = 0;
            var after = 0;
            var worst = (Frozen: -1, Script: "", Hits: new List<Hit>());
            var clipped = new List<string>();
            foreach (var (before, follow) in Scripts(set.Acts))
            {
                if (Play(set, before, follow) is not { } hits) continue;
                tried++;
                if (follow.Count > 0) after++;
                var name = string.Join(",", [.. before.Select(a => a.ToString()), "ultimate", .. follow.Select(a => a.ToString())]);
                var stop = new HitStop { Budget = budget };
                var world = WorldHits(hits);
                foreach (var h in world)
                {
                    var given = stop.StartReceived(h.Tick, h.HitStop);
                    if (given != h.HitStop) clipped.Add($"{name}: {h.Attack} at {h.Tick} froze {given} of {h.HitStop}");
                }
                var frozen = DensestWindow(world, budget.WindowTicks);
                if (frozen > worst.Frozen) worst = (frozen, name, world);
            }
            output.WriteLine($"{set.Branch}: {tried} strings ({after} with actions after the ultimate); densest {worst.Frozen} in {budget.WindowTicks} ({worst.Script}: "
                + string.Join(" ", worst.Hits.Select(h => $"{h.Attack}@{h.Tick}+{h.HitStop}")) + ")");
            Assert.True(tried > 50, $"{set.Branch}: only {tried} strings could be played");
            Assert.True(after > 50, $"{set.Branch}: only {after} strings with actions after the ultimate could be played");
            Assert.True(clipped.Count == 0, $"{set.Branch}: " + string.Join("; ", clipped.Take(5)));
        }
    }

    [Fact]
    public void The_check_finds_a_freeze_the_budget_clips()
    {
        // The same strings with the budget lowered to just under the ultimates' own freezes must report clipped hits.
        var set = Sets()[0];
        var hits = Play(set, [new Act(Kind.Left)], []);
        Assert.NotNull(hits);
        var world = WorldHits(hits);
        Assert.Contains(world, h => h.Attack.StartsWith(set.Ultimate, StringComparison.Ordinal));
        var stop = new HitStop { Budget = new FreezeBudget { FrozenTicks = 8, WindowTicks = 60 } };
        Assert.Contains(world, h => stop.StartReceived(h.Tick, h.HitStop) < h.HitStop);
    }

    private static IEnumerable<List<Act>> Strings(List<Act> acts)
    {
        yield return [];
        foreach (var a in acts)
        {
            yield return [a];
            foreach (var b in acts) yield return [a, b];
        }
    }

    /// <summary>Up to two actions before the ultimate and up to two after it, three at most in all.</summary>
    private static IEnumerable<(List<Act> Before, List<Act> After)> Scripts(List<Act> acts)
    {
        var strings = Strings(acts).ToList();
        foreach (var before in strings)
            foreach (var after in strings)
                if (before.Count + after.Count <= 3) yield return (before, after);
    }

    /// <summary>Each base-plus-branch set with its ultimate, its key skills on keys 1 to 8 and the ultimate on key 9.</summary>
    private static List<Set> Sets()
    {
        var all = ShippedSkills.Load(out var problems);
        Assert.Empty(problems);
        var launch = InputSequence.Parse(BufferedLaunchActions.Sequence);
        var blast = InputSequence.Parse("S+R");
        var mp = ShippedSkills.Mp() with { MaxMp = 100_000 };
        var sets = new List<Set>();
        foreach (var branch in new[] { SkillSection.BranchA, SkillSection.BranchB })
        {
            var data = all.Where(s => !s.IsPassive && (s.Section == SkillSection.Base || s.Section == branch)).ToList();
            var ultimate = data.SingleOrDefault(s => s.Role == SkillRole.Ultimate);
            if (ultimate is null) continue;
            // The side swing needs a held direction (no key); the launch and the blast fire from their sequences.
            var keys = data.Where(s => s.Role != SkillRole.Ultimate && !launch.Equals(s.Sequence) && !blast.Equals(s.Sequence)
                    && s.Id != "warrior.side_swing")
                .Select(s => s.Id).Order(StringComparer.Ordinal).ToArray();
            Assert.True(keys.Length < UltimateSlot, $"{branch}: {keys.Length} key skills don't fit before key {UltimateSlot}");
            var launcher = data.Single(s => launch.Equals(s.Sequence) && s.StartsOn != SkillStart.Air).Id;
            var skills = data.ToDictionary(s => s.Id, s => s.AllVariants().MaxBy(v => v.TotalHitStopTicks)!);
            sets.Add(new Set(branch, ShippedSkills.Attacks(), ShippedSkills.Dodge(), data, skills, keys, ultimate.Id, launcher, ShippedSkills.Input(), mp));
        }
        return sets;
    }

    /// <summary>
    /// Plays <paramref name="before"/> from rest, each action pressed on every tick until it starts, then key 9 until the
    /// ultimate starts; then idles to the ultimate's first cancel tick and plays <paramref name="after"/> the same way, and
    /// lets everything run out. Every hit lands on its first live tick (gameplay ticks). Null when an action or the ultimate
    /// can't start.
    /// </summary>
    private static List<Hit>? Play(Set set, List<Act> before, List<Act> after)
    {
        var sim = new AttackSim(set.Attacks, set.Dodge, skills: buffer =>
        {
            var input = new SkillInput(set.Data, id => set.Skills.GetValueOrDefault(id), set.Input);
            return new BufferedSkillActions(buffer, input, new SkillUser(set.Mp), set.SlotSkill, launchSkillId: set.Launcher, wrathFull: () => true);
        });
        foreach (var act in before)
            if (!Do(sim, set, act)) return null;
        if (!Key(sim, set, UltimateSlot)) return null;
        var ultimate = set.Skills[set.Ultimate];
        if (after.Count > 0)
        {
            while (sim.Motor.Chain.Skill == ultimate && sim.Motor.Chain.Tick < ultimate.ExitTicks - 1) sim.Tick();
            foreach (var act in after)
                if (!Do(sim, set, act)) return null;
        }
        // Long enough for the ultimate or the last action after it to run out.
        for (var i = 0; i < Math.Max(ultimate.Frames.TotalTicks, set.Skills.Values.Max(s => s.TotalTicks)) + MaxWait; i++) sim.Tick();
        var hits = new List<Hit>();
        foreach (var r in sim.Log)
        {
            if (r.Skill is { } id)
            {
                foreach (var h in set.Skills[id].Hits)
                    if (r.AttackTick == h.Hit.Window.Start) hits.Add(new Hit(r.Tick, h.Hit.HitStopTicks, h.AttackId));
                continue;
            }
            if (r.Step is not { } step || r.Phase != AttackPhase.Active || r.AttackTick != set.Attacks[step].StartupTicks) continue;
            hits.Add(new Hit(r.Tick, set.Attacks[step].HitStopTicks, set.Attacks[step].Id));
        }
        return hits;
    }

    private static bool Do(AttackSim sim, Set set, Act act)
    {
        if (act.Kind == Kind.Key) return Key(sim, set, act.Slot);
        for (var i = 0; i < MaxWait; i++)
        {
            var events = act.Kind switch
            {
                Kind.Left => sim.Tick(default, 0f, CommandKind.AttackLeft),
                Kind.Right => sim.Tick(default, 0f, CommandKind.AttackRight),
                Kind.Launcher => sim.Tick(Back, 0f, CommandKind.AttackLeft),
                _ => sim.Tick(Back, 0f, CommandKind.AttackRight),
            };
            if (act.Kind is Kind.Left or Kind.Right ? events.HasFlag(MotorEvents.AttackStarted) : events.HasFlag(MotorEvents.SkillStarted))
                return true;
        }
        return false;
    }

    private static bool Key(AttackSim sim, Set set, int slot)
    {
        for (var i = 0; i < MaxWait; i++)
            if (sim.Key(slot).HasFlag(MotorEvents.SkillStarted) && sim.Motor.Chain.Skill?.Id == set.SlotSkill(slot)) return true;
        return false;
    }

    /// <summary>The hits on the world tick: attacker and target both freeze for each hit-stop, so each lands that much later.</summary>
    private static List<Hit> WorldHits(List<Hit> hits)
    {
        var frozen = 0L;
        var world = new List<Hit>();
        foreach (var h in hits.OrderBy(h => h.Tick))
        {
            world.Add(h with { Tick = h.Tick + frozen });
            frozen += h.HitStop;
        }
        return world;
    }

    private static int DensestWindow(List<Hit> world, int window)
    {
        var frozen = new HashSet<long>();
        foreach (var (tick, hitStop, _) in world)
            for (var t = tick + 1; t <= tick + hitStop; t++) frozen.Add(t);
        if (frozen.Count == 0) return 0;
        var best = 0;
        for (var first = frozen.Min() - window; first <= frozen.Max(); first++)
            best = Math.Max(best, frozen.Count(t => t >= first && t < first + window));
        return best;
    }
}
