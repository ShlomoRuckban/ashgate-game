using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Attacks;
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

    // Ticks an action may wait for its press to take effect before the string counts as impossible.
    private const int MaxWait = 40;

    // A window must start within this many world ticks of the string's start; strings run until it is covered.
    private const int WindowStartLimit = 40;

    /// <param name="Skills">
    /// The skills one player fires from inputs (the launcher on <c>S+L</c>, the shield blast on <c>S+R</c>, the side swing on
    /// A + long LMB, the others from skillbar keys 1 to 5), each at the rank and picks with the most hit-stop, with the shipped
    /// skill input tuning and full MP.
    /// </param>
    private sealed record Shipped(AttackChainTuning Attacks, DodgeTuning Dodge, GuardTuning Guard, IReadOnlyList<SkillData> SkillData,
        IReadOnlyDictionary<string, ResolvedSkill> Skills, string LauncherId, SkillInputTuning Input, MpTuning Mp);

    private readonly record struct Hit(long Tick, int HitStop, string Attack);

    [Fact]
    public void The_densest_solo_string_on_one_target_stays_under_the_default_budget()
    {
        var shipped = LoadShipped();
        var budget = ShippedBudget();
        // A string goes on only while it is shorter than this in world ticks, and its next action waits at most MaxWait, so a skill
        // whose cooldown is at least the sum can't start twice in one string: trying it again would only fail. Not the launcher's
        // action: in the air the same S+LMB is the slam, which has no cooldown. The shortest cooldown of any rank and picks counts,
        // not only the played variant's.
        var once = Enum.GetValues<Act>().Where(a => a != Act.Launcher && SkillOf(shipped, a) is { } id
                && shipped.SkillData.Single(s => s.Id == id).AllVariants().Min(v => v.CooldownTicks) >= WindowStartLimit + budget.WindowTicks + MaxWait)
            .ToHashSet();

        // Each first action's strings are searched on their own thread; the results merge in action order, so ties keep the first found.
        var results = Enum.GetValues<Act>().AsParallel().AsOrdered().Select(first =>
        {
            var best = (Frozen: -1, Script: new List<Act>(), Hits: new List<Hit>());
            var strings = 0;

            void Search(List<Act> script)
            {
                foreach (var act in script.Count == 0 ? [first] : Enum.GetValues<Act>())
                {
                    // Moves that land nothing only help as a way into the next attack, so two never follow each other.
                    if (!Lands(act) && script.Count > 0 && !Lands(script[^1])) continue;
                    if (once.Contains(act) && script.Contains(act)) continue;
                    script.Add(act);
                    if (Evaluate(shipped, script) is { } result)
                    {
                        strings++;
                        var frozen = DensestWindow(result.Hits, budget.WindowTicks, WindowStartLimit);
                        if (frozen > best.Frozen) best = (frozen, [.. script], result.Hits);
                        if (result.WorldTicks < WindowStartLimit + budget.WindowTicks) Search(script);
                    }
                    script.RemoveAt(script.Count - 1);
                }
            }

            Search([]);
            return (best, strings);
        }).ToList();
        var strings = results.Sum(r => r.strings);
        var best = results.Select(r => r.best).Aggregate((a, b) => b.Frozen > a.Frozen ? b : a);

        var described = string.Join(" ", best.Hits.Select(h => $"{h.Attack}@{h.Tick}+{h.HitStop}"));
        output.WriteLine($"{strings} strings; densest: {best.Frozen} frozen ticks in {budget.WindowTicks} ({string.Join(",", best.Script)}: {described})");
        Assert.True(strings > 100, $"the search should try many strings, tried {strings}");
        Assert.True(best.Frozen > 0, "the search should find landed hits");
        Assert.True(best.Frozen < budget.FrozenTicks,
            $"densest solo string freezes the target {best.Frozen} ticks in {budget.WindowTicks}, reaching the budget {budget.FrozenTicks}: {described}");

        // Fed through the budget, every hit of that string freezes for its full hit-stop.
        var stop = new HitStop { Budget = budget };
        foreach (var (tick, hitStop, _) in WorldHits(best.Hits)) Assert.Equal(hitStop, stop.StartReceived(tick, hitStop));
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
    }

    /// <summary>
    /// Plays <paramref name="script"/> on a motor from rest, each action pressed on every tick until it
    /// takes effect (so at its earliest tick), then lets the last attack run out. Every attack but the
    /// down attack (which hits only a downed target, and a downed target takes no hit-stop) lands on its
    /// first active tick. Null when an action can't take effect.
    /// </summary>
    private static (List<Hit> Hits, long WorldTicks)? Evaluate(Shipped shipped, List<Act> script)
    {
        var sim = new AttackSim(shipped.Attacks, shipped.Dodge, guard: shipped.Guard, downAttack: true, skills: buffer =>
        {
            var input = new SkillInput(shipped.SkillData, id => shipped.Skills.GetValueOrDefault(id), shipped.Input);
            Assert.Empty(input.Problems);
            return new BufferedSkillActions(buffer, input, new SkillUser(shipped.Mp), SlotSkill, launchSkillId: shipped.LauncherId);
        });
        var start = sim.Now;
        foreach (var act in script)
        {
            if (!Do(sim, act)) return null;
        }
        for (var i = 0; i < MaxWait; i++) Step(sim, default);
        var hits = Hits(sim, shipped.Attacks, shipped.Skills);
        var lastActTick = sim.Now - MaxWait - start;
        return (hits.Select(h => h with { Tick = h.Tick - start }).ToList(), lastActTick + hits.Sum(h => h.HitStop));
    }

    /// <summary>The skill an action fires, or null for a basic move.</summary>
    private static string? SkillOf(Shipped shipped, Act act) => act switch
    {
        Act.Launcher => shipped.LauncherId,
        Act.ShieldBlast => ShieldBlastId,
        Act.SideSwing => SideSwingId,
        _ => Array.FindIndex(KeySkills, k => k.Act == act) is var i and >= 0 ? KeySkills[i].Id : null,
    };

    private static string? SlotSkill(int slot) => slot >= 1 && slot <= KeySkills.Length ? KeySkills[slot - 1].Id : null;

    private static bool Lands(Act act) => act is Act.Left or Act.Right or Act.Launcher or Act.ShieldBlast or Act.SideSwing
        or Act.Lunge or Act.Whirl or Act.Hook or Act.RisingSlash or Act.ShieldCharge;

    private static bool Do(AttackSim sim, Act act)
    {
        if (act == Act.Jump) sim.HoldJump = true;
        if (act == Act.SideSwing) return SideSwing(sim);
        var key = Array.FindIndex(KeySkills, k => k.Act == act);
        if (key >= 0) return KeySkill(sim, key + 1);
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
    private static bool KeySkill(AttackSim sim, int slot)
    {
        for (var i = 0; i < MaxWait; i++)
        {
            var events = sim.Key(slot);
            if (events.HasFlag(MotorEvents.Landed)) sim.HoldJump = false;
            if (events.HasFlag(MotorEvents.SkillStarted) && sim.Motor.Chain.Skill?.Id == SlotSkill(slot)) return true;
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

    /// <summary>Each attack's first active tick and each skill hit's first live tick (gameplay ticks), with its hit-stop; the down attack is left out.</summary>
    private static List<Hit> Hits(AttackSim sim, AttackChainTuning chains, IReadOnlyDictionary<string, ResolvedSkill> skills)
    {
        var hits = new List<Hit>();
        foreach (var r in sim.Log)
        {
            if (r.Skill is { } id)
            {
                foreach (var h in skills[id].Hits)
                    if (r.AttackTick == h.Hit.Window.Start) hits.Add(new Hit(r.Tick, h.Hit.HitStopTicks, h.AttackId));
                continue;
            }
            AttackData? attack = r.Slam ? chains.Slam
                : r.AirStep is { } a ? chains.Air[a - 1]
                : r.Step is { } s ? chains[s] : null;
            if (attack is null || r.Phase != AttackPhase.Active || r.AttackTick != attack.StartupTicks) continue;
            hits.Add(new Hit(r.Tick, attack.HitStopTicks, attack.Id));
        }
        return hits;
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

    /// <summary>The shipped player data; the skills from <paramref name="skillsDir"/> (default <c>config/skills/</c>).</summary>
    private static Shipped LoadShipped(string? skillsDir = null)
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
        var active = skills.Where(s => !s.IsPassive).ToList();
        var played = new HashSet<string>([launcher.Id, ShieldBlastId, SideSwingId, .. KeySkills.Select(k => k.Id)]);
        Assert.Equal(played.Order(), active.Where(s => s.Role != SkillRole.Ultimate).Select(s => s.Id).Order());
        var mostHitStop = active.ToDictionary(s => s.Id, s => s.AllVariants().MaxBy(v => v.TotalHitStopTicks)!);
        var mp = ShippedSkills.Mp();
        mp = mp with { MaxMp = mp.MaxMp + PassiveEffects.AtMaxRank(skills).MaxMp + ShippedSkills.Levels().MaxMpBonusAt(LevelTuning.LevelCap) };
        return new Shipped(tuning, Fill(new DodgeTuning(), dodge), Fill(new GuardTuning(), guard), active, mostHitStop, launcher.Id, ShippedSkills.Input(), mp);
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
