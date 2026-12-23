using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Items;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Attacks;
using Ashgate.Combat.Tests.Items;
using Ashgate.Combat.Tests.Skills;
using Ashgate.Combat.Timing;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Timing;

/// <summary>
/// The freeze budget's default must leave solo hit feel alone: no string the shipped Warrior
/// data (config/*.tres) allows one player to land on one target may reach it.
/// </summary>
public partial class SoloFreezeDensityTests(ITestOutputHelper output)
{
    private enum Act
    {
        Left,
        Right,
        Launcher,
        ShieldBlast,
        SideSwing,
        Lunge,
        Whirl,
        Hook,
        RisingSlash,
        ShieldCharge,
        Branch1,
        Branch2,
        Branch3,
        DownAttack,
        Hop,
        Jump,
        Dodge,
        Guard,
    }

    private static readonly Vector2 Back = new(0, -1);
    private static readonly Vector2 Left = new(-1, 0);

    private const string ShieldBlastId = "warrior.shield_blast";
    private const string SideSwingId = "warrior.side_swing";

    /// <summary>The skills without a sequence, each fired from its own skillbar key (slot = index + 1).</summary>
    private static readonly (Act Act, string Id)[] KeySkills =
    [
        (Act.Lunge, "warrior.lunge"),
        (Act.Whirl, "warrior.whirl"),
        (Act.Hook, "warrior.hook"),
        (Act.RisingSlash, "warrior.rising_slash"),
        (Act.ShieldCharge, "warrior.shield_charge"),
    ];

    /// <summary>The actions that fire the chosen branch's skills, from the keys after <see cref="KeySkills"/>, in skill id order.</summary>
    private static readonly Act[] BranchActs = [Act.Branch1, Act.Branch2, Act.Branch3];

    // Ticks an action may wait for its press to take effect before the string counts as impossible.
    private const int MaxWait = 40;

    // A window must start within this many world ticks of the string's start; strings run until it is covered.
    private const int WindowStartLimit = 40;

    /// <param name="Skills">
    /// The skills one player fires from inputs (the launcher on <c>S+L</c>, the shield blast on <c>S+R</c>, the side swing on
    /// A + long LMB, the others from skillbar keys 1 to 5, the branch's from the next keys), each at the rank and picks with the
    /// most hit-stop, with the shipped skill input tuning and full MP.
    /// </param>
    /// <param name="Branch">The chosen branch's skill ids (base skills only when empty), fired by <see cref="BranchActs"/>.</param>
    /// <param name="Effects">What every use gets from items (none without them); <paramref name="Skills"/> and <paramref name="Mp"/> already include it.</param>
    /// <param name="Runed">Whether the runed skills are rune versions and the items are at their caps (<see cref="ShippedRunes"/>).</param>
    private sealed record Shipped(AttackChainTuning Attacks, DodgeTuning Dodge, GuardTuning Guard, IReadOnlyList<SkillData> SkillData,
        IReadOnlyDictionary<string, ResolvedSkill> Skills, string LauncherId, SkillInputTuning Input, MpTuning Mp, IReadOnlyList<string> Branch,
        IReadOnlyList<SkillEffect> Effects, bool Runed = false)
    {
        public string Name => (Branch.Count == 0 ? "base" : $"base + {string.Join(", ", Branch)}")
            + (Runed ? ", with runes and items at the caps" : Effects.Count > 0 ? ", with gear" : "");

        /// <summary>The skill on skillbar <paramref name="slot"/>: the base key skills, then the branch's.</summary>
        public string? SlotSkill(int slot) =>
            slot >= 1 && slot <= KeySkills.Length ? KeySkills[slot - 1].Id
            : slot > KeySkills.Length && slot - KeySkills.Length <= Branch.Count ? Branch[slot - KeySkills.Length - 1] : null;

        /// <summary>The actions this player has: every basic move and base skill, and the branch actions its branch fills.</summary>
        public Act[] Acts => Enum.GetValues<Act>().Where(a => Array.IndexOf(BranchActs, a) is var i && (i < 0 || i < Branch.Count)).ToArray();
    }

    private readonly record struct Hit(long Tick, int HitStop, string Attack);

    /// <summary>
    /// One part of the search: a one-action string (<see cref="Opening"/> is its result, null when it can't be played), or with
    /// <see cref="Deep"/> every string that starts with <see cref="Prefix"/> then <see cref="Root"/>.
    /// </summary>
    private sealed record Job(int Set, Shipped Shipped, HashSet<Act> Once, List<Act> Prefix, Act Root, bool Deep,
        (List<Hit> Hits, long WorldTicks)? Opening, StateCopy Copier);

    /// <param name="Tries">The strings the job tried on from copies, played or not (what the spot check counts); 0 when searched from rest.</param>
    private sealed record JobResult(int Set, int Frozen, List<Act> Script, List<Hit> Hits, int Strings, int Tries = 0);

    // Jobs run a second time in parallel and once more one after another, to check the parallel search is deterministic.
    private const int DeterminismSample = 4;

    // Every this many tries, the search also plays the string from rest.
    private const int SpotCheckEvery = 1000;

    /// <summary>The search over every shipped set, split into jobs, and the two ways of searching a job.</summary>
    private sealed class FreezeSearch
    {
        public FreezeSearch()
        {
            // The branch choice is final, so each branch is searched with the base skills on its own (base alone when no branch has skills).
            Sets = ShippedSets();
            Budget = ShippedBudget();
            // A string goes on only while it is shorter than this in world ticks, and its next action waits at most MaxWait, so a skill
            // whose cooldown is at least the sum can't start twice in one string: trying it again would only fail. Not the launcher's
            // action: in the air the same S+LMB is the slam, which has no cooldown. The shortest cooldown of any rank and picks counts,
            // not only the played variant's.
            HashSet<Act> Once(Shipped shipped) => shipped.Acts.Where(a => a != Act.Launcher && SkillOf(shipped, a) is { } id
                    && shipped.SkillData.Single(s => s.Id == id).AllVariants(shipped.Effects).Min(v => v.CooldownTicks) >= WindowStartLimit + Budget.WindowTicks + MaxWait)
                .ToHashSet();

            // Each one-action string is a job, and each two-action string that can go on is a job that searches everything after it, so
            // the strings spread over the threads. The jobs keep the depth-first order and the results merge in it, so ties keep the first found.
            // No window reaches the cut-off, so the run-out after a string stops there (see Evaluate).
            CutOff = WindowStartLimit + Budget.WindowTicks;
            for (var set = 0; set < Sets.Count; set++)
            {
                var shipped = Sets[set];
                var once = Once(shipped);
                var copier = Copier(shipped);
                foreach (var first in shipped.Acts)
                {
                    var opening = Evaluate(shipped, [first], CutOff);
                    Jobs.Add(new Job(set, shipped, once, [], first, false, opening, copier));
                    if (opening is null || !GoesOn(opening.Value)) continue;
                    Jobs.AddRange(shipped.Acts.Select(second => new Job(set, shipped, once, [first], second, true, null, copier)));
                }
            }
        }

        public List<Shipped> Sets { get; }

        public FreezeBudget Budget { get; }

        public long CutOff { get; }

        public List<Job> Jobs { get; } = [];

        private bool GoesOn((List<Hit> Hits, long WorldTicks) result) => result.WorldTicks < CutOff;

        /// <summary>Every job searched in parallel, results in job order.</summary>
        public List<JobResult> RunAll(Func<Job, JobResult> run) =>
            // Handed out one job at a time: the jobs' costs differ a lot and the costly ones sit together in the list.
            Partitioner.Create(Jobs, loadBalance: true).AsParallel().AsOrdered().Select(run).ToList();

        // Each string goes on from a copy of the state its prefix left, instead of being played again from rest.
        public JobResult Run(Job job)
        {
            var acts = job.Shipped.Acts;
            var best = (Frozen: -1, Script: new List<Act>(), Hits: new List<Hit>());
            var strings = 0;
            var tried = 0;

            void Count(List<Act> script, (List<Hit> Hits, long WorldTicks) result)
            {
                strings++;
                var frozen = DensestWindow(result.Hits, Budget.WindowTicks, WindowStartLimit);
                if (frozen > best.Frozen) best = (frozen, [.. script], result.Hits);
            }

            // Every so many tries, the string is also played from rest, and must play the same or fail the same.
            void SpotCheck(List<Act> script, (List<Hit> Hits, long WorldTicks)? result)
            {
                if (++tried % SpotCheckEvery != 0) return;
                var fresh = Evaluate(job.Shipped, script, CutOff);
                Assert.True(fresh is null ? result is null : result is { } r && r.WorldTicks == fresh.Value.WorldTicks && r.Hits.SequenceEqual(fresh.Value.Hits),
                    $"{string.Join(",", script)} played on from a copy differs from playing it from rest");
            }

            void Search(List<Act> script, IReadOnlyList<Act> next, Played before)
            {
                foreach (var act in next)
                {
                    // Moves that land nothing only help as a way into the next attack, so two never follow each other.
                    if (!Lands(act) && script.Count > 0 && !Lands(script[^1])) continue;
                    if (job.Once.Contains(act) && script.Contains(act)) continue;
                    script.Add(act);
                    var played = job.Copier.Copy(before);
                    if (played.Then(job.Shipped, act))
                    {
                        // The run-out changes the sim, so a string that may go on runs out on a copy. Its world ticks only grow.
                        var mayGoOn = job.Deep && played.WorldTicks < CutOff;
                        var result = (mayGoOn ? job.Copier.Copy(played) : played).RunOut(job.Shipped, CutOff);
                        SpotCheck(script, result);
                        Count(script, result);
                        if (mayGoOn && GoesOn(result)) Search(script, acts, played);
                    }
                    else SpotCheck(script, null);
                    script.RemoveAt(script.Count - 1);
                }
            }

            // A one-action job's string was already played to decide on the deeper jobs.
            if (!job.Deep)
            {
                if (job.Opening is { } opening) Count([job.Root], opening);
            }
            else if (Played.Of(job.Shipped, job.Prefix) is { } prefix) Search([.. job.Prefix], [job.Root], prefix);
            return new JobResult(job.Set, best.Frozen, best.Script, best.Hits, strings, tried);
        }

        // The first search's way: every string played from rest (through Played, as Evaluate is). The checks in the tests hold Run to it.
        public JobResult RunByReplay(Job job)
        {
            var acts = job.Shipped.Acts;
            var best = (Frozen: -1, Script: new List<Act>(), Hits: new List<Hit>());
            var strings = 0;

            void Count(List<Act> script, (List<Hit> Hits, long WorldTicks) result)
            {
                strings++;
                var frozen = DensestWindow(result.Hits, Budget.WindowTicks, WindowStartLimit);
                if (frozen > best.Frozen) best = (frozen, [.. script], result.Hits);
            }

            void Search(List<Act> script, IReadOnlyList<Act> next)
            {
                foreach (var act in next)
                {
                    // Moves that land nothing only help as a way into the next attack, so two never follow each other.
                    if (!Lands(act) && script.Count > 0 && !Lands(script[^1])) continue;
                    if (job.Once.Contains(act) && script.Contains(act)) continue;
                    script.Add(act);
                    if (Evaluate(job.Shipped, script, CutOff) is { } result)
                    {
                        Count(script, result);
                        if (job.Deep && GoesOn(result)) Search(script, acts);
                    }
                    script.RemoveAt(script.Count - 1);
                }
            }

            // A one-action job's string was already played to decide on the deeper jobs.
            if (!job.Deep)
            {
                if (job.Opening is { } opening) Count([job.Root], opening);
            }
            else Search([.. job.Prefix], [job.Root]);
            return new JobResult(job.Set, best.Frozen, best.Script, best.Hits, strings);
        }
    }

    /// <summary>
    /// A stable hash of every job's densest frozen ticks, strings tried and densest string, in job order. Two runs with the same
    /// per-set totals can still differ in it, so changes to the search compare it before and after.
    /// </summary>
    private static string Fingerprint(List<JobResult> results) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(string.Join('\n', results.Select(r => $"{r.Frozen} {r.Strings} {string.Join(",", r.Script)}")))))[..16];

    private static bool Same(JobResult a, JobResult b) => a.Frozen == b.Frozen && a.Strings == b.Strings && a.Script.SequenceEqual(b.Script);

    private static string Differs(int job, JobResult first, JobResult other) =>
        $"job {job} found {first.Frozen} over {first.Strings} strings ({string.Join(",", first.Script)}) once and "
        + $"{other.Frozen} over {other.Strings} ({string.Join(",", other.Script)}) another time";

    [Fact]
    public void The_densest_solo_string_on_one_target_stays_under_the_default_budget()
    {
        var search = new FreezeSearch();
        var (sets, jobs) = (search.Sets, search.Jobs);
        // The jobs run on many threads and share these objects (the data every sim is built from), so the search must write none.
        var shared = jobs.Select(j => j.Copier).Distinct().SelectMany(c => c.Shared).Distinct(ReferenceEqualityComparer.Instance).ToList();
        var sharedChanges = StateCopy.Watch(shared);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var all = search.RunAll(search.Run);
        var searched = clock.Elapsed;

        void AssertSame(int job, JobResult other) => Assert.True(Same(all[job], other), Differs(job, all[job], other));

        // The jobs share no state, so a sample (deep jobs from the cheaper half by strings tried) run again in parallel and one after
        // another must find the same strings.
        var deep = Enumerable.Range(0, jobs.Count).Where(i => jobs[i].Deep).ToList();
        var deepByCost = deep.Where(i => all[i].Strings > 0).OrderBy(i => all[i].Strings).ToList();
        var sample = Enumerable.Range(1, DeterminismSample).Select(k => deepByCost[k * (deepByCost.Count / 2) / DeterminismSample]).Distinct().ToList();
        var again = sample.AsParallel().AsOrdered().Select(i => search.Run(jobs[i])).ToList();
        var alone = sample.Select(i => search.Run(jobs[i])).ToList();
        for (var k = 0; k < sample.Count; k++)
        {
            AssertSame(sample[k], again[k]);
            AssertSame(sample[k], alone[k]);
        }

        // The search that plays every string from rest must find what the copies found: on that sample, on one job of each set, and on
        // every deep job that tried no string (where a copy that broke the prefix would hide).
        var perSet = Enumerable.Range(0, sets.Count).Select(set => deepByCost.Where(i => jobs[i].Set == set).ToList())
            .Select(own => own[own.Count / 4]).ToList();
        var empty = deep.Where(i => all[i].Strings == 0).ToList();
        var checkedByReplay = sample.Concat(perSet).Concat(empty).Distinct().ToList();
        var replayed = checkedByReplay.AsParallel().AsOrdered().Select(i => search.RunByReplay(jobs[i])).ToList();
        for (var k = 0; k < checkedByReplay.Count; k++) AssertSame(checkedByReplay[k], replayed[k]);
        var checkedAt = clock.Elapsed;

        // So must it on the job that holds each set's densest string. Searching again every job that ties it costs minutes on CI.
        var setBest = Enumerable.Range(0, sets.Count).Select(set => all.Where(r => r.Set == set).Max(r => r.Frozen)).ToList();
        var winners = Enumerable.Range(0, sets.Count).Select(set => Enumerable.Range(0, jobs.Count).First(i => jobs[i].Set == set && all[i].Frozen == setBest[set]))
            .Except(checkedByReplay).ToList();
        var winnersReplayed = winners.AsParallel().AsOrdered().Select(i => search.RunByReplay(jobs[i])).ToList();
        for (var k = 0; k < winners.Count; k++) AssertSame(winners[k], winnersReplayed[k]);
        var winnersAt = clock.Elapsed;
        output.WriteLine($"search {searched.TotalSeconds:F0} s over {jobs.Count} jobs (server GC {System.Runtime.GCSettings.IsServerGC}); "
            + $"determinism check and replay of {checkedByReplay.Count} jobs {(checkedAt - searched).TotalSeconds:F0} s "
            + $"({sample.Count} sampled, {empty.Count} that tried none; {checkedByReplay.Sum(i => all[i].Strings)} strings); "
            + $"replay of the {winners.Count} jobs holding each set's densest string {(winnersAt - checkedAt).TotalSeconds:F0} s "
            + $"({winners.Sum(i => all[i].Strings)} strings)");

        // Only the opt-in old search test catches strings skipped in these jobs, and wrong results in those under SpotCheckEvery tries.
        var copiesOnly = deep.Except(checkedByReplay).Except(winners).ToList();
        var unsampled = copiesOnly.Where(i => all[i].Tries < SpotCheckEvery).ToList();
        output.WriteLine($"not replayed from rest: {copiesOnly.Count} deep jobs ({copiesOnly.Sum(i => all[i].Strings)} strings), "
            + $"{unsampled.Count} of them under {SpotCheckEvery} tries, so never spot checked ({unsampled.Sum(i => all[i].Strings)} strings)");

        // The shared set is taken after a warm-up; data the shared objects build later would be copied per sim instead of shared.
        // Two fresh sims that played each set's densest string must share nothing the warm-up's sims didn't.
        var lateShared = new List<string>();
        for (var set = 0; set < sets.Count; set++)
        {
            var shipped = sets[set];
            var best = Enumerable.Range(0, jobs.Count).First(i => jobs[i].Set == set && all[i].Frozen == setBest[set]);
            Played Densest()
            {
                var played = Played.Of(shipped, all[best].Script);
                Assert.NotNull(played);
                played.RunOut(shipped, search.CutOff);
                return played;
            }
            var now = StateCopy.SharedBetween(Densest(), Densest()).Shared;
            lateShared.AddRange(now.Where(o => !jobs[best].Copier.Shared.Contains(o)).Select(o => $"set {set}: {o.GetType()}"));
        }
        output.WriteLine($"{lateShared.Count} objects shared by two sims of each set's densest string that the warm-up didn't share");
        Assert.True(lateShared.Count == 0, $"data built after the warm-up is shared but was copied: {string.Join("; ", lateShared.Take(5))}");

        var written = sharedChanges();
        output.WriteLine($"{written.Count} of the {shared.Count} objects the jobs share were written during the search");
        Assert.True(written.Count == 0, $"the search wrote {written.Count} objects its jobs share, the first: {string.Join("; ", written.Take(5))}");

        output.WriteLine($"fingerprint of every job's result: {Fingerprint(all)}");
        AssertEachSetUnderTheBudget(search, all);
    }

    /// <summary>Runs only when ASHGATE_OLD_FREEZE_SEARCH is 1; otherwise it shows as skipped, never as passed.</summary>
    private sealed class OldFreezeSearchFactAttribute : FactAttribute
    {
        public const string Variable = "ASHGATE_OLD_FREEZE_SEARCH";

        public OldFreezeSearchFactAttribute()
        {
            if (Environment.GetEnvironmentVariable(Variable) != "1")
            {
                Skip = $"Old freeze search (minutes): set {Variable}=1 to run it, in Release, before and after a change to the searched data or the simulation code.";
            }
        }
    }

    /// <summary>
    /// The first search's way (every string played from rest) on every job, which the main test does on only some jobs: it must find
    /// what the copies find on each job, and stay under the budget on its own.
    /// </summary>
    [OldFreezeSearchFact]
    public void The_old_search_finds_what_the_copies_find_on_every_job_and_stays_under_the_budget()
    {
        var search = new FreezeSearch();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var old = search.RunAll(search.RunByReplay);
        var oldTime = clock.Elapsed;
        var copies = search.RunAll(search.Run);
        output.WriteLine($"old search {oldTime.TotalSeconds:F0} s, search on copies {(clock.Elapsed - oldTime).TotalSeconds:F0} s, over {search.Jobs.Count} jobs");

        var differing = Enumerable.Range(0, search.Jobs.Count).Where(i => !Same(old[i], copies[i])).ToList();
        foreach (var i in differing) output.WriteLine($"old search, then copies: {Differs(i, old[i], copies[i])}");
        output.WriteLine($"{differing.Count} jobs differ between the old search and the copies");
        output.WriteLine($"fingerprint of every job's result: old search {Fingerprint(old)}, copies {Fingerprint(copies)}");
        AssertEachSetUnderTheBudget(search, old);
        Assert.True(differing.Count == 0, $"{differing.Count} jobs differ between the old search and the copies, the first (old search, then copies): {(differing.Count > 0 ? Differs(differing[0], old[differing[0]], copies[differing[0]]) : "")}");
    }

    /// <summary>For each set, writes its strings tried and densest string, and checks that string stays under the budget.</summary>
    private void AssertEachSetUnderTheBudget(FreezeSearch search, List<JobResult> all)
    {
        var (sets, budget, cutOff) = (search.Sets, search.Budget, search.CutOff);
        for (var set = 0; set < sets.Count; set++)
        {
            var results = all.Where(r => r.Set == set).ToList();
            var strings = results.Sum(r => r.Strings);
            var best = results.Aggregate((a, b) => b.Frozen > a.Frozen ? b : a);
            var name = sets[set].Name;

            var described = string.Join(" ", best.Hits.Select(h => $"{h.Attack}@{h.Tick}+{h.HitStop}"));
            output.WriteLine($"{name}: {strings} strings; densest: {best.Frozen} frozen ticks in {budget.WindowTicks} ({string.Join(",", best.Script)}: {described})");
            Assert.True(strings > 100, $"{name}: the search should try many strings, tried {strings}");
            Assert.True(best.Frozen > 0, $"{name}: the search should find landed hits");
            Assert.True(best.Frozen < budget.FrozenTicks,
                $"{name}: densest solo string freezes the target {best.Frozen} ticks in {budget.WindowTicks}, reaching the budget {budget.FrozenTicks}: {described}");

            // Played from rest, the densest string lands what the search counted for it.
            var cut = Assert.NotNull(Evaluate(sets[set], best.Script, cutOff));
            Assert.True(cut.Hits.SequenceEqual(best.Hits) && DensestWindow(cut.Hits, budget.WindowTicks, WindowStartLimit) == best.Frozen,
                $"{name}: {string.Join(",", best.Script)} played from rest differs from what the search counted");

            // Fed through the budget, every hit of that string freezes for its full hit-stop, the run-out's hits past the cut-off too.
            var full = Assert.NotNull(Evaluate(sets[set], best.Script)).Hits;
            var stop = new HitStop { Budget = budget };
            foreach (var (tick, hitStop, _) in WorldHits(full)) Assert.Equal(hitStop, stop.StartReceived(tick, hitStop));
        }
    }

    /// <summary>
    /// One <see cref="Shipped"/> per branch with skills (base + that branch), or the base skills alone when no branch has any; each
    /// once without gear, once with the shipped gear at its strongest (<see cref="ShippedItems.StrongestGear"/>), which shortens
    /// cooldowns and MP costs and adds max MP, and once with runes: each runed skill at its rune version with the most hit-stop
    /// (<see cref="ShippedRunes.SoloFreezeVersions"/>, which stands for the others) and every use and max MP at the items' caps.
    /// </summary>
    private static List<Shipped> ShippedSets()
    {
        var skills = ShippedSkills.Load(out _);
        var branches = new[] { SkillSection.BranchA, SkillSection.BranchB }.Where(b => ShippedSkills.HasBranchSkills(skills, b)).Select(b => (SkillSection?)b).ToList();
        if (branches.Count == 0) branches.Add(null);
        var gear = ShippedItems.StrongestGear();
        var runes = ShippedRunes.SoloFreezeVersions(skills);
        return [.. branches.Select(b => LoadShipped(branch: b)), .. branches.Select(b => LoadShipped(branch: b, gear: gear)),
            .. branches.Select(b => LoadShipped(branch: b, runes: runes))];
    }

    [Fact]
    public void Each_branch_is_searched_with_the_base_skills_and_never_with_the_other_branch()
    {
        var sets = ShippedSets();
        Assert.Contains(sets, s => s.Branch.Count > 0);
        foreach (var shipped in sets)
        {
            var sections = shipped.SkillData.Select(s => s.Section).Distinct().Where(s => s != SkillSection.Base).ToList();
            Assert.Single(sections);
            Assert.Equal(shipped.Branch.Count, shipped.Acts.Count(a => BranchActs.Contains(a)));
            Assert.All(shipped.Branch, id => Assert.Equal(sections[0], shipped.SkillData.Single(s => s.Id == id).Section));
        }
        // Each set is searched once more with the strongest gear and once with runes and the items' caps: more MP, every played use
        // cheaper and sooner ready.
        var plain = sets.Where(s => s.Effects.Count == 0).ToList();
        var geared = sets.Where(s => s.Effects.Count > 0 && !s.Runed).ToList();
        var runed = sets.Where(s => s.Runed).ToList();
        Assert.Equal(plain.Select(s => s.Branch), geared.Select(s => s.Branch));
        Assert.Equal(plain.Select(s => s.Branch), runed.Select(s => s.Branch));
        var gear = ShippedItems.StrongestGear().Stats;
        foreach (var (without, with, extraMp) in plain.Zip(geared).Select(p => (p.First, p.Second, gear.MaxMp))
                     .Concat(plain.Zip(runed).Select(p => (p.First, p.Second, ShippedRunes.CapMaxMp()))))
        {
            Assert.Equal(without.Mp.MaxMp + extraMp, with.Mp.MaxMp);
            Assert.All(with.Skills, s => Assert.True(s.Value.CooldownTicks <= without.Skills[s.Key].CooldownTicks && s.Value.MpCost <= without.Skills[s.Key].MpCost,
                $"{s.Key}: cooldown {without.Skills[s.Key].CooldownTicks} -> {s.Value.CooldownTicks}, MP {without.Skills[s.Key].MpCost} -> {s.Value.MpCost}"));
            Assert.Contains(with.Skills, s => s.Value.CooldownTicks < without.Skills[s.Key].CooldownTicks);
            Assert.Contains(with.Skills, s => s.Value.MpCost < without.Skills[s.Key].MpCost);
        }
        // The runed sets play every runed skill of theirs at its chosen rune version.
        var versions = ShippedRunes.SoloFreezeVersions(ShippedSkills.Load(out _));
        foreach (var set in runed)
        {
            var mine = set.SkillData.Where(s => versions.ContainsKey(s.Id)).ToList();
            Assert.NotEmpty(mine);
            Assert.All(mine, s => Assert.Equal(versions[s.Id].Rune?.Tag, s.Rune?.Tag));
            Assert.Contains(mine, s => s.Rune is not null);
        }
    }

    /// <summary>
    /// The runed search catches a rune that freezes too much: a rune version of the multi-hit key skill whose extra hits carry
    /// large hit-stops reaches the budget on its own.
    /// </summary>
    [Fact]
    public void A_rune_extra_hit_with_large_hit_stops_reaches_the_budget_in_the_runed_search()
    {
        var budget = ShippedBudget();
        var whirl = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.whirl");
        var hit = whirl.Hits[1] with { HitStopTicks = 12 };
        var change = whirl.SanitizedRuneChange(new SkillModifier
        {
            ExtraHits = [hit with { Window = new(8, 8) }, hit with { Window = new(12, 12) }],
        }, "test", line => Assert.Fail(line));
        var runes = new Dictionary<string, SkillData> { [whirl.Id] = whirl.WithRune("rune.test.rare", change) };
        var shipped = LoadShipped(runes: runes);
        var result = Assert.NotNull(Evaluate(shipped, [Act.Whirl]));
        Assert.Contains(result.Hits, h => h.Attack.StartsWith("warrior.whirl+rune.test.rare.h", StringComparison.Ordinal));
        Assert.True(DensestWindow(result.Hits, budget.WindowTicks, WindowStartLimit) >= budget.FrozenTicks);
        Assert.True(DensestWindow(Assert.NotNull(Evaluate(LoadShipped(), [Act.Whirl])).Hits, budget.WindowTicks, WindowStartLimit) < budget.FrozenTicks);
    }

    /// <summary>The budget the game loads (config/freeze_budget.tres), which must already be valid.</summary>
    private static FreezeBudget ShippedBudget()
    {
        var fields = ReadTres(Path.Combine(RepoRoot(), "config", "freeze_budget.tres"))["resource"];
        Assert.True(fields.ContainsKey(nameof(FreezeBudget.FrozenTicks)) && fields.ContainsKey(nameof(FreezeBudget.WindowTicks)),
            "config/freeze_budget.tres should set both numbers");
        var budget = Fill(new FreezeBudget(), fields);
        Assert.Equal(budget, budget.Sanitized(out _));
        return budget;
    }

    /// <summary>The old-search rule finds this test's files by path, so a part of the class moved elsewhere would escape it.</summary>
    [Fact]
    public void Every_part_of_this_test_class_lives_where_the_old_search_rule_looks()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Ashgate.sln"))) root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Ashgate.sln not found");
        var project = Path.Combine(root, "tests", "Ashgate.Combat.Tests");
        var parts = Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(project, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("bin/", StringComparison.Ordinal) && !f.StartsWith("obj/", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(File.ReadAllText(Path.Combine(project, f)), @"\bpartial\s+class\s+SoloFreezeDensityTests\b"))
            .ToList();
        Assert.Contains("Timing/SoloFreezeDensityTests.cs", parts);
        var outside = parts.Where(f => !Regex.IsMatch(f, @"^Timing/SoloFreezeDensity[^/]*\.cs$")).ToList();
        Assert.True(outside.Count == 0, $"parts of SoloFreezeDensityTests outside Timing/SoloFreezeDensity*.cs: {string.Join(", ", outside)}");
    }

    [Fact]
    public void The_shipped_budget_is_the_default()
    {
        // The default stands for the shipped file wherever no data is loaded (enemies built in code, tests).
        Assert.Equal(new FreezeBudget(), ShippedBudget());
    }

    [Fact]
    public void The_plain_lmb_chain_is_found_and_freezes_its_hit_stops()
    {
        var shipped = LoadShipped();
        var result = Evaluate(shipped, [Act.Left, Act.Left, Act.Left]);
        Assert.NotNull(result);
        Assert.Equal(["L1", "L2", "L3"], result.Value.Hits.Select(h => h.Attack));
        var hitStops = shipped.Attacks.Left.Sum(a => a.HitStopTicks);
        Assert.Equal(hitStops, DensestWindow(result.Value.Hits, 600, WindowStartLimit));
    }

    [Fact]
    public void A_skill_files_hit_stop_is_what_the_search_counts_for_it()
    {
        Assert.Equal(6, Assert.Single(Evaluate(LoadShipped(), [Act.Launcher])!.Value.Hits).HitStop);
        var copy = ShippedSkills.CopyWithLauncherHitStop(12);
        try
        {
            var result = Evaluate(LoadShipped(copy), [Act.Launcher]);
            Assert.NotNull(result);
            var hit = Assert.Single(result.Value.Hits);
            Assert.Equal(("warrior.launcher.h1", 12), (hit.Attack, hit.HitStop));
            Assert.Equal(12, DensestWindow(result.Value.Hits, 600, WindowStartLimit));
        }
        finally
        {
            Directory.Delete(copy, recursive: true);
        }
    }

    [Fact]
    public void The_shield_blast_and_the_side_swing_are_in_the_search_with_their_hit_stop()
    {
        var shipped = LoadShipped();
        var blast = Evaluate(shipped, [Act.ShieldBlast]);
        Assert.NotNull(blast);
        Assert.Equal(("warrior.shield_blast.h1", shipped.Skills[ShieldBlastId].Hits[0].Hit.HitStopTicks), (blast.Value.Hits.Single().Attack, blast.Value.Hits.Single().HitStop));
        var swing = Evaluate(shipped, [Act.SideSwing]);
        Assert.NotNull(swing);
        var swingHit = Assert.Single(swing.Value.Hits, h => h.Attack == "warrior.side_swing.h1");
        Assert.Equal(shipped.Skills[SideSwingId].Hits[0].Hit.HitStopTicks, swingHit.HitStop);
    }

    [Fact]
    public void Every_key_skill_is_in_the_search_with_each_hit_and_its_hit_stop()
    {
        var shipped = LoadShipped();
        foreach (var (act, id) in KeySkills)
        {
            var result = Evaluate(shipped, [act]);
            Assert.NotNull(result);
            var expected = shipped.Skills[id].Hits.Select(h => (h.AttackId, h.Hit.HitStopTicks));
            Assert.Equal(expected, result.Value.Hits.Select(h => (h.Attack, h.HitStop)));
        }
        // The multi-hit skill is played at its rank with the most hits.
        Assert.Equal(5, shipped.Skills["warrior.whirl"].Hits.Count);

        foreach (var set in ShippedSets())
            for (var i = 0; i < set.Branch.Count; i++)
            {
                var result = Evaluate(set, [BranchActs[i]]);
                Assert.NotNull(result);
                // In landing order: a rank's extra cut may land between the skill's own hits (Rapid Cuts).
                var expected = set.Skills[set.Branch[i]].Hits.OrderBy(h => h.Hit.Window.Start).Select(h => (h.AttackId, h.Hit.HitStopTicks));
                Assert.Equal(expected, result.Value.Hits.Select(h => (h.Attack, h.HitStop)));
            }
    }

    /// <summary>
    /// The search's shortcuts must not change what it finds: for every string of up to three actions of each searched set, the
    /// run-out cut at the window's end gives the same densest window and the same "goes on" as the full run-out, and the
    /// densest window counted from running totals equals counting every window tick by tick.
    /// </summary>
    [Fact]
    public void The_cut_off_run_out_and_the_window_count_find_what_the_full_run_out_finds()
    {
        var budget = ShippedBudget();
        long cutOff = WindowStartLimit + budget.WindowTicks;
        var compared = 0;
        foreach (var shipped in ShippedSets())
        {
            var acts = shipped.Acts;
            foreach (var a in acts)
            foreach (var b in acts.Prepend((Act)(-1)))
            foreach (var c in acts.Prepend((Act)(-1)))
            {
                if ((int)b < 0 && (int)c >= 0) continue;
                List<Act> script = [a, .. new[] { b, c }.Where(x => (int)x >= 0)];
                var full = Evaluate(shipped, script);
                var cut = Evaluate(shipped, script, cutOff);
                Assert.Equal(full is null, cut is null);
                if (full is not { } f || cut is not { } k) continue;
                compared++;
                var name = string.Join(",", script);
                Assert.True(f.WorldTicks < cutOff == k.WorldTicks < cutOff, $"{name}: {f.WorldTicks} world ticks in full, {k.WorldTicks} cut");
                Assert.True(DensestWindow(f.Hits, budget.WindowTicks, WindowStartLimit) == DensestWindow(k.Hits, budget.WindowTicks, WindowStartLimit), name);
                Assert.True(DensestWindow(f.Hits, budget.WindowTicks, WindowStartLimit) == DensestWindowTickByTick(f.Hits, budget.WindowTicks, WindowStartLimit), name);
            }
        }
        output.WriteLine($"{compared} strings compared");
        Assert.True(compared > 1000, $"only {compared} strings could be played");
    }

    /// <summary>
    /// Every string of up to three actions of each set, played on from copies, plays what it plays from rest, and the copies leave
    /// the states they were taken from as they were.
    /// </summary>
    [Fact]
    public void A_string_played_on_from_a_copy_plays_what_it_plays_from_rest()
    {
        var compared = 0;
        foreach (var shipped in ShippedSets())
        {
            var copier = Copier(shipped);
            var acts = shipped.Acts;
            var empty = Played.New(shipped);
            foreach (var a in acts)
            {
                var one = copier.Copy(empty);
                if (!one.Then(shipped, a))
                {
                    Assert.Null(Evaluate(shipped, [a]));
                    continue;
                }
                foreach (var b in acts)
                {
                    var two = copier.Copy(one);
                    if (!two.Then(shipped, b))
                    {
                        Assert.Null(Evaluate(shipped, [a, b]));
                        continue;
                    }
                    foreach (var c in acts)
                    {
                        var three = copier.Copy(two);
                        var played = three.Then(shipped, c) ? copier.Copy(three).RunOut(shipped, null) : ((List<Hit>, long)?)null;
                        var fresh = Evaluate(shipped, [a, b, c]);
                        var name = $"{shipped.Name}: {a},{b},{c}";
                        Assert.True(fresh is null == played is null, name);
                        if (fresh is not { } f || played is not { } p) continue;
                        compared++;
                        Assert.True(f.WorldTicks == p.Item2 && f.Hits.SequenceEqual(p.Item1), $"{name}: {Describe(f.Hits)} from rest, {Describe(p.Item1)} from a copy");
                    }
                    Assert.Equal(Evaluate(shipped, [a, b]), two.RunOut(shipped, null), HitsEqual);
                }
                Assert.Equal(Evaluate(shipped, [a]), one.RunOut(shipped, null), HitsEqual);
            }
        }
        output.WriteLine($"{compared} strings compared");
        Assert.True(compared > 1000, $"only {compared} strings could be played");

        static string Describe(List<Hit> hits) => string.Join(" ", hits.Select(h => $"{h.Attack}@{h.Tick}+{h.HitStop}"));
    }

    private static readonly IEqualityComparer<(List<Hit> Hits, long WorldTicks)?> HitsEqual = EqualityComparer<(List<Hit> Hits, long WorldTicks)?>.Create(
        (x, y) => x is null ? y is null : y is not null && x.Value.WorldTicks == y.Value.WorldTicks && x.Value.Hits.SequenceEqual(y.Value.Hits));

    /// <summary>The densest window as the search first counted it: every frozen tick in a set, every window counted tick by tick.</summary>
    private static int DensestWindowTickByTick(List<Hit> hits, int window, int startLimit)
    {
        var frozen = new HashSet<long>();
        foreach (var (tick, hitStop, _) in WorldHits(hits))
        {
            for (var t = tick + 1; t <= tick + hitStop; t++) frozen.Add(t);
        }
        var best = 0;
        for (long first = 0; first <= startLimit; first++)
        {
            best = Math.Max(best, frozen.Count(t => t >= first && t < first + window));
        }
        return best;
    }

    /// <summary>
    /// Plays <paramref name="script"/> on a motor from rest, each action pressed on every tick until it
    /// takes effect (so at its earliest tick), then lets the last attack run out. Every attack but the
    /// down attack (which hits only a downed target, and a downed target takes no hit-stop) lands on its
    /// first active tick. Null when an action can't take effect.
    /// </summary>
    /// <param name="cutOff">
    /// When given, the run-out stops once the string's world ticks (last action's tick plus the hit-stops so far) reach it: every
    /// later hit lands at or after it, and the world ticks only grow, so the hits before it and whether the string is shorter stay exact.
    /// </param>
    private static (List<Hit> Hits, long WorldTicks)? Evaluate(Shipped shipped, List<Act> script, long? cutOff = null) =>
        Played.Of(shipped, script)?.RunOut(shipped, cutOff);

    /// <summary>A string played so far on a motor from rest: its sim, and the hits and hit-stops its actions landed.</summary>
    private sealed class Played
    {
        private Played(AttackSim sim)
        {
            Sim = sim;
            Start = sim.Now;
        }

        public AttackSim Sim { get; }

        public long Start { get; }

        public List<Hit> Hits { get; } = [];

        public int HitStops { get; private set; }

        /// <summary>The last action's tick plus the hit-stops so far.</summary>
        public long WorldTicks => Sim.Now - Start + HitStops;

        public static Played New(Shipped shipped)
        {
            var sim = new AttackSim(shipped.Attacks, shipped.Dodge, guard: shipped.Guard, downAttack: true, skills: buffer =>
            {
                var input = new SkillInput(shipped.SkillData, id => shipped.Skills.GetValueOrDefault(id), shipped.Input);
                Assert.Empty(input.Problems);
                return new BufferedSkillActions(buffer, input, new SkillUser(shipped.Mp), shipped.SlotSkill, launchSkillId: shipped.LauncherId);
            });
            // Cleared after each action (TakeHits), so one array of this size is enough for nearly every string.
            sim.Log.Capacity = 2 * MaxWait;
            return new Played(sim);
        }

        /// <summary><paramref name="script"/> played from rest, or null when an action can't take effect.</summary>
        public static Played? Of(Shipped shipped, IEnumerable<Act> script)
        {
            var played = New(shipped);
            foreach (var act in script)
            {
                if (!played.Then(shipped, act)) return null;
            }
            return played;
        }

        /// <summary>Plays <paramref name="act"/> next; false when it can't take effect.</summary>
        public bool Then(Shipped shipped, Act act)
        {
            if (!Do(Sim, shipped, act)) return false;
            HitStops += TakeHits(Hits, Sim, Start, shipped.Attacks, shipped.Skills);
            return true;
        }

        /// <summary>Lets the last attack run out (see <see cref="Evaluate"/>); this changes the sim.</summary>
        public (List<Hit> Hits, long WorldTicks) RunOut(Shipped shipped, long? cutOff)
        {
            var lastActTick = Sim.Now - Start;
            for (var i = 0; i < MaxWait && !(lastActTick + HitStops >= cutOff); i++)
            {
                Step(Sim, default);
                HitStops += TakeHits(Hits, Sim, Start, shipped.Attacks, shipped.Skills);
            }
            return (Hits, lastActTick + HitStops);
        }
    }

    /// <summary>Copies a <see cref="Played"/> of <paramref name="shipped"/>, sharing what every sim built from it shares (the data).</summary>
    private static StateCopy Copier(Shipped shipped)
    {
        // Each sim plays every action once first, so whatever the shared data makes on first use is in both and stays shared.
        Played Warm()
        {
            var played = Played.New(shipped);
            foreach (var act in shipped.Acts) played.Then(shipped, act);
            played.RunOut(shipped, null);
            return played;
        }
        return StateCopy.SharedBetween(Warm(), Warm());
    }

    /// <summary>The skill an action fires, or null for a basic move.</summary>
    private static string? SkillOf(Shipped shipped, Act act) => act switch
    {
        Act.Launcher => shipped.LauncherId,
        Act.ShieldBlast => ShieldBlastId,
        Act.SideSwing => SideSwingId,
        _ => KeySlot(shipped, act) is var slot and > 0 ? shipped.SlotSkill(slot) : null,
    };

    /// <summary>The skillbar key an action presses (base key skills, then the branch's), or 0 for any other action.</summary>
    private static int KeySlot(Shipped shipped, Act act)
    {
        var key = Array.FindIndex(KeySkills, k => k.Act == act);
        if (key >= 0) return key + 1;
        var branch = Array.IndexOf(BranchActs, act);
        return branch >= 0 && branch < shipped.Branch.Count ? KeySkills.Length + branch + 1 : 0;
    }

    private static bool Lands(Act act) => act is Act.Left or Act.Right or Act.Launcher or Act.ShieldBlast or Act.SideSwing
        or Act.Lunge or Act.Whirl or Act.Hook or Act.RisingSlash or Act.ShieldCharge or Act.Branch1 or Act.Branch2 or Act.Branch3;

    private static bool Do(AttackSim sim, Shipped shipped, Act act)
    {
        if (act == Act.Jump) sim.HoldJump = true;
        if (act == Act.SideSwing) return SideSwing(sim);
        if (Array.IndexOf(BranchActs, act) >= 0 && KeySlot(shipped, act) == 0) return false;
        if (KeySlot(shipped, act) is var slot and > 0) return KeySkill(sim, shipped, slot);
        for (var i = 0; i < MaxWait; i++)
        {
            var events = act switch
            {
                Act.Left => Step(sim, default, CommandKind.AttackLeft),
                Act.Right => Step(sim, default, CommandKind.AttackRight),
                Act.Launcher => Step(sim, Back, CommandKind.AttackLeft),
                Act.ShieldBlast => Step(sim, Back, CommandKind.AttackRight),
                Act.DownAttack => Step(sim, default, CommandKind.DownAttack),
                Act.Hop or Act.Jump => Step(sim, default, CommandKind.Jump),
                Act.Dodge => Step(sim, default, CommandKind.Dodge),
                _ => Guard(sim),
            };
            var done = act switch
            {
                Act.Left or Act.Right => events.HasFlag(MotorEvents.AttackStarted),
                Act.Launcher => (events & (MotorEvents.LauncherStarted | MotorEvents.SlamStarted)) != 0,
                Act.ShieldBlast => events.HasFlag(MotorEvents.SkillStarted) && sim.Motor.Chain.Skill?.Id == ShieldBlastId,
                Act.DownAttack => events.HasFlag(MotorEvents.DownAttackStarted),
                Act.Hop or Act.Jump => events.HasFlag(MotorEvents.Jumped),
                Act.Dodge => events.HasFlag(MotorEvents.DodgeStarted),
                _ => events.HasFlag(MotorEvents.GuardStarted),
            };
            if (!done) continue;
            sim.GuardHeld = false;
            return true;
        }
        return false;
    }

    /// <summary>A held with LMB clicked until an action starts, then both held until the side swing starts from it; false if it never does.</summary>
    private static bool SideSwing(AttackSim sim)
    {
        sim.HoldAttack = true;
        try
        {
            var started = false;
            for (var i = 0; i < MaxWait && !started; i++)
            {
                var events = Step(sim, Left, CommandKind.AttackLeft);
                if (SwingStarted(events)) return true;
                started = events.HasFlag(MotorEvents.AttackStarted);
            }
            for (var i = 0; started && i < MaxWait; i++)
            {
                if (SwingStarted(Step(sim, Left))) return true;
            }
            return false;
        }
        finally
        {
            sim.HoldAttack = false;
        }

        bool SwingStarted(MotorEvents events) => events.HasFlag(MotorEvents.SkillStarted) && sim.Motor.Chain.Skill?.Id == SideSwingId;
    }

    /// <summary>The key of <paramref name="slot"/> pressed on every tick until its skill starts; false if it never does.</summary>
    private static bool KeySkill(AttackSim sim, Shipped shipped, int slot)
    {
        for (var i = 0; i < MaxWait; i++)
        {
            var events = sim.Key(slot);
            if (events.HasFlag(MotorEvents.Landed)) sim.HoldJump = false;
            if (events.HasFlag(MotorEvents.SkillStarted) && sim.Motor.Chain.Skill?.Id == shipped.SlotSkill(slot)) return true;
        }
        return false;
    }

    private static MotorEvents Guard(AttackSim sim)
    {
        sim.GuardHeld = true;
        return Step(sim, default, CommandKind.Guard);
    }

    private static MotorEvents Step(AttackSim sim, Vector2 move, params CommandKind[] presses)
    {
        var events = sim.Tick(move, 0f, presses);
        if (events.HasFlag(MotorEvents.Landed)) sim.HoldJump = false;
        return events;
    }

    /// <summary>
    /// Adds the hits of the sim's log, then clears it (so the log's array is reused, not grown): each attack's first active tick and
    /// each skill hit's first live tick (gameplay ticks after <paramref name="start"/>), with its hit-stop; the down attack is left
    /// out. Returns their hit-stops' sum.
    /// </summary>
    private static int TakeHits(List<Hit> hits, AttackSim sim, long start, AttackChainTuning chains, IReadOnlyDictionary<string, ResolvedSkill> skills)
    {
        var hitStops = 0;
        foreach (var r in sim.Log)
        {
            if (r.Skill is { } id)
            {
                var skillHits = skills[id].Hits;
                for (var k = 0; k < skillHits.Count; k++)
                {
                    var h = skillHits[k];
                    if (r.AttackTick != h.Hit.Window.Start) continue;
                    hits.Add(new Hit(r.Tick - start, h.Hit.HitStopTicks, h.AttackId));
                    hitStops += h.Hit.HitStopTicks;
                }
                continue;
            }
            AttackData? attack = r.Slam ? chains.Slam
                : r.AirStep is { } a ? chains.Air[a - 1]
                : r.Step is { } s ? chains[s] : null;
            if (attack is null || r.Phase != AttackPhase.Active || r.AttackTick != attack.StartupTicks) continue;
            hits.Add(new Hit(r.Tick - start, attack.HitStopTicks, attack.Id));
            hitStops += attack.HitStopTicks;
        }
        sim.Log.Clear();
        return hitStops;
    }

    /// <summary>
    /// The hits on the world tick: attacker and target both freeze for each hit-stop, so every hit
    /// lands that much later in world ticks than in the attacker's gameplay ticks.
    /// </summary>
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

    /// <summary>Most target-frozen world ticks in any window of <paramref name="window"/> ticks starting by <paramref name="startLimit"/>.</summary>
    private static int DensestWindow(List<Hit> hits, int window, int startLimit)
    {
        // frozenBefore[t]: frozen world ticks below t, over the ticks any window can reach.
        var end = startLimit + window;
        var frozen = new bool[end];
        foreach (var (tick, hitStop, _) in WorldHits(hits))
        {
            for (var t = Math.Max(tick + 1, 0); t <= tick + hitStop && t < end; t++) frozen[t] = true;
        }
        var frozenBefore = new int[end + 1];
        for (var t = 0; t < end; t++) frozenBefore[t + 1] = frozenBefore[t] + (frozen[t] ? 1 : 0);
        var best = 0;
        for (var first = 0; first <= startLimit; first++)
        {
            best = Math.Max(best, frozenBefore[first + window] - frozenBefore[first]);
        }
        return best;
    }

    /// <summary>
    /// The shipped player data; the skills from <paramref name="skillsDir"/> (default <c>config/skills/</c>): the base section's,
    /// plus <paramref name="branch"/>'s when given; with <paramref name="gear"/>, every use takes its effects and max MP adds its max MP.
    /// With <paramref name="runes"/> (by skill id), those skills are those rune versions and every use and max MP are at the items'
    /// caps instead (<see cref="ShippedRunes.CapEffects"/>, <see cref="ShippedRunes.CapMaxMp"/>).
    /// </summary>
    private static Shipped LoadShipped(string? skillsDir = null, SkillSection? branch = null, ItemTotals? gear = null,
        IReadOnlyDictionary<string, SkillData>? runes = null)
    {
        var config = Path.Combine(RepoRoot(), "config");
        var attacks = ReadTres(Path.Combine(config, "warrior_attacks.tres"));
        var dodge = ReadTres(Path.Combine(config, "dodge.tres"))["resource"];
        var guard = ReadTres(Path.Combine(config, "guard.tres"))["resource"];
        var chain = attacks["resource"];

        AttackData Attack(string reference) => ToAttack(attacks[Regex.Match(reference, "SubResource\\(\"([^\"]+)\"\\)").Groups[1].Value]);
        AttackData[] Chain(string key) => [.. Regex.Matches(chain[key], "SubResource\\(\"[^\"]+\"\\)").Select(m => Attack(m.Value))];

        var tuning = new AttackChainTuning
        {
            BufferTicks = Int(chain, "BufferTicks"),
            Left = Chain("Left"),
            Right = Chain("Right"),
            DownAttack = Attack(chain["DownAttack"]),
            Air = Chain("Air"),
            AirAttackGravityFactor = Float(chain, "AirAttackGravityFactor"),
            AirAttackMaxFallSpeed = Float(chain, "AirAttackMaxFallSpeed"),
            Slam = Attack(chain["Slam"]),
            SlamMinHeight = Float(chain, "SlamMinHeight"),
            SlamFallSpeed = Float(chain, "SlamFallSpeed"),
        }.Sanitized(out var problems);
        Assert.Empty(problems);
        var skills = ShippedSkills.Load(out var skillProblems, skillsDir);
        Assert.Empty(skillProblems);
        var launch = InputSequence.Parse(BufferedLaunchActions.Sequence);
        var launcher = Assert.Single(skills, s => launch.Equals(s.Sequence) && s.StartsOn != SkillStart.Air);
        // Every shipped skill one player can fire must be played here: a new one needs its own action above.
        // Passives never start and add no hits; at max rank only their max MP matters, on top of the level-cap MP.
        // One player owns the base section and at most one branch (the choice is final): the other branch's skills are left out.
        skills = skills.Where(s => s.Section == SkillSection.Base || s.Section == branch).Select(s => runes?.GetValueOrDefault(s.Id) ?? s).ToList();
        var active = skills.Where(s => !s.IsPassive).ToList();
        var branchSkills = active.Where(s => branch is not null && s.Section == branch && s.Role != SkillRole.Ultimate).Select(s => s.Id).Order(StringComparer.Ordinal).ToList();
        Assert.True(branchSkills.Count <= BranchActs.Length, $"{branch} has {branchSkills.Count} skills; the search has {BranchActs.Length} branch actions");
        var played = new HashSet<string>([launcher.Id, ShieldBlastId, SideSwingId, .. KeySkills.Select(k => k.Id), .. branchSkills]);
        Assert.Equal(played.Order(), active.Where(s => s.Role != SkillRole.Ultimate).Select(s => s.Id).Order());
        var effects = runes is not null ? ShippedRunes.CapEffects() : gear?.SkillEffects ?? [];
        var itemMp = runes is not null ? ShippedRunes.CapMaxMp() : gear?.Stats.MaxMp ?? 0;
        var mostHitStop = active.ToDictionary(s => s.Id, s => s.AllVariants(effects).MaxBy(v => v.TotalHitStopTicks)!);
        var mp = ShippedSkills.Mp();
        mp = mp with { MaxMp = mp.MaxMp + PassiveEffects.AtMaxRank(skills).MaxMp + ShippedSkills.Levels().MaxMpBonusAt(LevelTuning.LevelCap) + itemMp };
        return new Shipped(tuning, Fill(new DodgeTuning(), dodge), Fill(new GuardTuning(), guard), active, mostHitStop, launcher.Id, ShippedSkills.Input(), mp, branchSkills,
            effects, runes is not null);
    }

    private static AttackData ToAttack(Dictionary<string, string> f)
    {
        var d = new AttackData();
        int I(string key, int fallback) => f.ContainsKey(key) ? Int(f, key) : fallback;
        return d with
        {
            Id = f["Id"].Trim('"'),
            StartupTicks = I("StartupTicks", d.StartupTicks),
            ActiveTicks = I("ActiveTicks", d.ActiveTicks),
            RecoveryTicks = I("RecoveryTicks", d.RecoveryTicks),
            ChainWindow = new TickWindow(I("ChainWindowStart", d.ChainWindow.Start), I("ChainWindowEnd", d.ChainWindow.End)),
            CancelWindow = new TickWindow(I("CancelWindowStart", d.CancelWindow.Start), I("CancelWindowEnd", d.CancelWindow.End)),
            CancelledBy = (AttackCancels)I("CancelledBy", (int)d.CancelledBy),
            Damage = I("Damage", d.Damage),
            HitStopTicks = I("HitStopTicks", d.HitStopTicks),
            KnockbackTicks = I("KnockbackTicks", d.KnockbackTicks),
            LungeDistance = f.ContainsKey("LungeDistance") ? Float(f, "LungeDistance") : d.LungeDistance,
            KnockbackDistance = f.ContainsKey("KnockbackDistance") ? Float(f, "KnockbackDistance") : d.KnockbackDistance,
        };
    }

    /// <summary>Sets each number in <paramref name="fields"/> on the record property of the same name.</summary>
    private static T Fill<T>(T record, Dictionary<string, string> fields) where T : class
    {
        foreach (var (key, value) in fields)
        {
            var property = typeof(T).GetProperty(key);
            if (property is null) continue;
            var parsed = property.PropertyType == typeof(int)
                ? (object)int.Parse(value, CultureInfo.InvariantCulture)
                : float.Parse(value, CultureInfo.InvariantCulture);
            property.SetValue(record, parsed);
        }
        return record;
    }

    private static int Int(Dictionary<string, string> f, string key) => int.Parse(f[key], CultureInfo.InvariantCulture);

    private static float Float(Dictionary<string, string> f, string key) => float.Parse(f[key], CultureInfo.InvariantCulture);

    /// <summary>The sections of a text resource by sub-resource id ("resource" for the main one), each as key = value.</summary>
    private static Dictionary<string, Dictionary<string, string>> ReadTres(string path)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                current = null;
                if (line.StartsWith("[resource]")) sections["resource"] = current = [];
                else if (SubResourceId().Match(line) is { Success: true } m) sections[m.Groups[1].Value] = current = [];
                continue;
            }
            var eq = line.IndexOf(" = ", StringComparison.Ordinal);
            if (current is null || eq < 0) continue;
            current[line[..eq]] = line[(eq + 3)..];
        }
        return sections;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Ashgate.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("Ashgate.sln not found above the test assembly");
    }

    [GeneratedRegex("^\\[sub_resource [^\\]]*id=\"([^\"]+)\"")]
    private static partial Regex SubResourceId();
}
