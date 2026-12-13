using Ashgate.Combat.Enemies;
using Ashgate.Combat.Telegraphs;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Bosses;

/// <summary>One step of a boss pattern: the attack to start (an id from the boss's attacks) and the wait after it.</summary>
/// <param name="AttackId">An id in <see cref="EnemyBrainTuning.Attacks"/> of <see cref="BossTuning.Brain"/>.</param>
/// <param name="WaitTicks">Ticks of the boss's clock, counted after the attack's recovery, before the next step may start.</param>
public sealed record BossPatternStep(string AttackId, int WaitTicks = 0);

/// <summary>
/// One phase of a boss: the HP fraction it starts at and its pattern, played in order and then from the top again.
/// The first phase starts at full HP (its <see cref="HpThreshold"/> is ignored).
/// </summary>
public sealed record BossPhase
{
    /// <summary>The phase starts once HP is at or below this fraction of max HP (0 to 1, exclusive).</summary>
    public float HpThreshold { get; init; } = 1f;

    public IReadOnlyList<BossPatternStep> Pattern { get; init; } = [];

    /// <summary>The HP this phase starts at for <paramref name="maxHp"/>: the threshold rounded up, at least 1.</summary>
    public int ThresholdHp(int maxHp) => Math.Max(1, (int)Math.Ceiling((decimal)HpThreshold * maxHp));
}

/// <summary>
/// A <see cref="BossTuning"/> sanitized and run through the avoidability check once (which can take a few hundred ms),
/// with what that replaced. Bosses built from one instance share the result instead of checking again.
/// </summary>
public sealed class CheckedBossTuning
{
    /// <param name="tuning">Sanitized with <paramref name="rules"/> (null: the default player numbers).</param>
    public CheckedBossTuning(BossTuning tuning, BossAvoidabilityRules? rules = null)
    {
        Tuning = tuning.Sanitized(rules ?? new BossAvoidabilityRules(), out var problems);
        Problems = problems;
    }

    public BossTuning Tuning { get; }

    public IReadOnlyList<string> Problems { get; }
}

/// <summary>
/// Tunable numbers for a <see cref="Boss"/>: its body (<see cref="Body"/>: HP, spawn-in, target numbers), its attacks
/// and brain numbers (<see cref="Brain"/>), its break gauge, its stagger and its phases. <see cref="Sanitized"/>
/// replaces bad values and forces what makes it a boss: no slot, no poise, no hit-stop taken, launchable only while
/// its gauge is broken, and <see cref="StaggerTicks"/> as its stagger.
/// </summary>
public sealed record BossTuning
{
    /// <summary>Longest timer data may set (a minute at 60 ticks).</summary>
    public const int MaxTicks = 3600;

    /// <summary>Largest break gauge data may set.</summary>
    public const int MaxBreakGauge = 100_000;

    public EnemyTuning Body { get; init; } = new() { MaxHp = 2000 };

    public EnemyBrainTuning Brain { get; init; } = new() { SlotClass = SlotClass.None };

    /// <summary>The break gauge when full. Each landed hit lowers it by its break value (default: its damage).</summary>
    public int BreakGauge { get; init; } = 200;

    /// <summary>Ticks of the boss's clock it stays broken once the gauge empties (pattern stopped, launchable).</summary>
    public int BrokenTicks { get; init; } = 240;

    /// <summary>Ticks a perfect guard (or the break) staggers it; shorter than an enemy's stagger (<see cref="TargetTuning.StaggerTicks"/>'s default).</summary>
    public int StaggerTicks { get; init; } = 45;

    /// <summary>What a perfect guard takes off the gauge, besides staggering it.</summary>
    public int PerfectGuardBreak { get; init; } = 40;

    /// <summary>The phases, first to last, with HP thresholds going down.</summary>
    public IReadOnlyList<BossPhase> Phases { get; init; } = [];

    /// <summary>
    /// A copy with bad values fixed, one problem line each. The body and brain are sanitized; the body's poise, launch
    /// rule, hit-stop and stagger and the brain's slot class are forced to a boss's (reported only when the data set
    /// something else than the plain default), and so is its <see cref="EnemyBrainTuning.MinAttackCycleTicks"/> (0: the
    /// waits space the attacks). An attack whose id an earlier one has is dropped (the brain's sanitizing). The broken time
    /// is raised to at least the stagger, and a chunk that empties the whole gauge is reported. The gauge is 1 to <see cref="MaxBreakGauge"/>,
    /// the broken time 1 to <see cref="MaxTicks"/>, the stagger 1 to one below an enemy's default, the perfect-guard
    /// chunk 0 to the gauge. Pattern steps naming an unknown attack are dropped, waits clamped to 0 to <see cref="MaxTicks"/>;
    /// a phase with no step left is dropped, and so is a phase whose threshold isn't above 0, below 1 and below the
    /// threshold of the phase kept before it (in HP). With no phase left the boss never attacks.
    /// The avoidability check runs with the default player numbers (<see cref="Sanitized(BossAvoidabilityRules, out List{string})"/>).
    /// </summary>
    public BossTuning Sanitized(out List<string> problems) => Sanitized(new BossAvoidabilityRules(), out problems);

    /// <summary>
    /// <see cref="Sanitized(out List{string})"/>, then the avoidability check (<see cref="BossAvoidability"/>) against
    /// <paramref name="rules"/>: an attack whose windup is below its colour's minimum lead (instead of raising it, as
    /// for enemies), or that is neither i-frameable nor escapable, or whose zones hitting on the same tick overlap, is
    /// reported, and a phase whose pattern uses it is dropped. Then, while two knockdowns can land within the
    /// knockdown-loop guard, or a step after a knockdown can't be avoided by a player getting up, the phase of the later
    /// step is dropped (the first phase left starts at full HP).
    /// </summary>
    public BossTuning Sanitized(BossAvoidabilityRules rules, out List<string> problems)
    {
        var found = new List<string>();
        var checkRules = (rules ?? new BossAvoidabilityRules()).Sanitized(out var ruleProblems);
        if (rules is null) found.Add("the avoidability rules are missing; using the defaults");
        found.AddRange(ruleProblems.Select(p => $"avoidability rules: {p}"));
        var defaults = new BossTuning();

        var body = (Body ?? defaults.Body).Sanitized(out var bodyProblems);
        if (Body is null) found.Add($"{nameof(Body)} is missing; using the defaults");
        found.AddRange(bodyProblems.Select(p => $"{nameof(Body)}.{p}"));
        var brainSource = Brain ?? defaults.Brain;
        if (Brain is null) found.Add($"{nameof(Brain)} is missing; using the defaults");
        // The pattern's waits space a boss's attacks, so the grunt cycle floor must not raise its cooldowns.
        var cycleDefault = new EnemyBrainTuning().MinAttackCycleTicks;
        if (brainSource.MinAttackCycleTicks != 0 && brainSource.MinAttackCycleTicks != cycleDefault)
            found.Add($"{nameof(Brain)}.{nameof(EnemyBrainTuning.MinAttackCycleTicks)} {brainSource.MinAttackCycleTicks} is ignored; a boss's waits space its attacks (using 0)");
        var brain = (brainSource with { MinAttackCycleTicks = 0 }).Sanitized(out var brainProblems);
        found.AddRange(brainProblems.Select(p => $"{nameof(Brain)}: {p}"));

        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }
        var gauge = Range(BreakGauge, 1, MaxBreakGauge, defaults.BreakGauge, nameof(BreakGauge));
        var broken = Range(BrokenTicks, 1, MaxTicks, defaults.BrokenTicks, nameof(BrokenTicks));
        var enemyStagger = new TargetTuning().StaggerTicks;
        var stagger = Range(StaggerTicks, 1, enemyStagger - 1, defaults.StaggerTicks, nameof(StaggerTicks));
        if (broken < stagger)
        {
            found.Add($"{nameof(BrokenTicks)} {broken} is shorter than {nameof(StaggerTicks)} {stagger}, which the break starts with; raised to {stagger}");
            broken = stagger;
        }
        var chunk = Range(PerfectGuardBreak, 0, gauge, Math.Min(defaults.PerfectGuardBreak, gauge), nameof(PerfectGuardBreak));
        if (chunk >= gauge)
            found.Add($"{nameof(PerfectGuardBreak)} {chunk} empties the whole {nameof(BreakGauge)} {gauge}: one perfect guard breaks the boss");

        // Forced whatever the data says; only a value set on purpose against the rule (not the target default) is reported.
        var target = body.Target;
        var targetDefaults = new TargetTuning();
        if (target.Poise.MaxPoise != 0)
            found.Add($"{nameof(Body)}.{nameof(TargetTuning.Poise)} {nameof(PoiseTuning.MaxPoise)} {target.Poise.MaxPoise}: a boss has no poise (it uses the break gauge); using 0");
        if (target.Launch is not (LaunchRule.WhileGaugeBroken or LaunchRule.Always))
            found.Add($"{nameof(Body)}.{nameof(TargetTuning.Launch)} {target.Launch}: a boss is launchable only while broken; using {LaunchRule.WhileGaugeBroken}");
        if (target.StaggerTicks != targetDefaults.StaggerTicks && target.StaggerTicks != stagger)
            found.Add($"{nameof(Body)}.{nameof(TargetTuning)}.{nameof(TargetTuning.StaggerTicks)} {target.StaggerTicks} is ignored; a boss staggers for {nameof(StaggerTicks)} {stagger}");
        body = body with
        {
            Target = target with
            {
                Poise = target.Poise with { MaxPoise = 0 },
                Launch = LaunchRule.WhileGaugeBroken,
                ReceivesHitStop = false,
                StaggerTicks = stagger,
            },
        };
        if (brain.SlotClass is not (SlotClass.None or SlotClass.Melee))
            found.Add($"{nameof(Brain)}.{nameof(EnemyBrainTuning.SlotClass)} {brain.SlotClass}: a boss takes no attack slot; using {SlotClass.None}");
        brain = brain with { SlotClass = SlotClass.None };

        var ids = new HashSet<string>(brain.Attacks.Select(a => a.Id));
        var unavoidable = UnavoidableAttacks(brainSource, brain, checkRules, found);
        var phases = new List<BossPhase>();
        // The data index of each kept phase, for problem lines.
        var phaseSource = new List<int>();
        var source = Phases ?? [];
        if (source.Count == 0) found.Add($"{nameof(Phases)} is empty; the boss never attacks");
        var previousHp = body.MaxHp;
        for (var i = 0; i < source.Count; i++)
        {
            var phase = source[i];
            var name = $"phase {i}";
            if (phase is null)
            {
                found.Add($"{name} is missing; dropped");
                continue;
            }
            var steps = new List<BossPatternStep>();
            var pattern = phase.Pattern ?? [];
            for (var j = 0; j < pattern.Count; j++)
            {
                var step = pattern[j];
                if (step is null || string.IsNullOrWhiteSpace(step.AttackId) || !ids.Contains(step.AttackId))
                {
                    found.Add($"{name} step {j}: attack {step?.AttackId ?? "(none)"} is not one of the boss's attacks; dropped");
                    continue;
                }
                var wait = step.WaitTicks;
                if (wait < 0 || wait > MaxTicks)
                {
                    var fixedWait = Math.Clamp(wait, 0, MaxTicks);
                    found.Add($"{name} step {j}: {nameof(BossPatternStep.WaitTicks)} {wait} must be 0 to {MaxTicks}; using {fixedWait}");
                    step = step with { WaitTicks = fixedWait };
                }
                steps.Add(step);
            }
            if (steps.Count == 0)
            {
                found.Add($"{name} has an empty pattern; dropped");
                continue;
            }
            var failing = steps.Select(s => s.AttackId).Where(unavoidable.Contains).Distinct().ToList();
            if (failing.Count > 0)
            {
                found.Add($"{name} uses {string.Join(", ", failing)}, which fail{(failing.Count == 1 ? "s" : "")} the avoidability check; dropped");
                continue;
            }
            if (phases.Count == 0)
            {
                if (i > 0) found.Add($"{name} is the first phase left; it starts at full HP");
                phases.Add(phase with { HpThreshold = 1f, Pattern = steps });
                phaseSource.Add(i);
                continue;
            }
            var threshold = phase.HpThreshold;
            if (!(threshold > 0f && threshold < 1f))
            {
                found.Add($"{name}: {nameof(BossPhase.HpThreshold)} {threshold} must be above 0 and below 1; dropped");
                continue;
            }
            var hp = phase.ThresholdHp(body.MaxHp);
            if (hp >= previousHp)
            {
                found.Add($"{name}: {nameof(BossPhase.HpThreshold)} {threshold} ({hp} HP) is not below the phase before it ({previousHp} HP); dropped");
                continue;
            }
            previousHp = hp;
            phases.Add(phase with { Pattern = steps });
            phaseSource.Add(i);
        }

        var attacksById = brain.Attacks.ToDictionary(a => a.Id);
        while (true)
        {
            int drop;
            if (BossAvoidability.KnockdownLoop(phases, attacksById, checkRules) is { } loop)
            {
                var first = $"phase {phaseSource[loop.FirstPhase]}";
                var second = $"phase {phaseSource[loop.SecondPhase]}";
                var firstId = phases[loop.FirstPhase].Pattern[loop.FirstStep].AttackId;
                var secondId = phases[loop.SecondPhase].Pattern[loop.SecondStep].AttackId;
                found.Add($"{second} step {loop.SecondStep}: knockdown {secondId} can land {loop.GapTicks} ticks after knockdown {firstId} "
                    + $"({first} step {loop.FirstStep}), inside the knockdown-loop guard ({loop.GuardTicks} ticks); {second} dropped");
                drop = loop.SecondPhase;
            }
            else if (BossAvoidability.KnockdownFollowUp(phases, attacksById, checkRules) is { } next)
            {
                var first = $"phase {phaseSource[next.FirstPhase]}";
                var second = $"phase {phaseSource[next.SecondPhase]}";
                var firstId = phases[next.FirstPhase].Pattern[next.FirstStep].AttackId;
                var attack = attacksById[phases[next.SecondPhase].Pattern[next.SecondStep].AttackId];
                found.Add($"{second} step {next.SecondStep}: after knockdown {firstId} ({first} step {next.FirstStep}) the player can act only "
                    + $"{next.ReactionTicks} ticks after its zones appear; {BossAvoidability.Describe(attack, next.Result, checkRules, next.ReactionTicks)}; {second} dropped");
                drop = next.SecondPhase;
            }
            else break;
            phases.RemoveAt(drop);
            phaseSource.RemoveAt(drop);
            if (drop == 0 && phases.Count > 0)
            {
                found.Add($"phase {phaseSource[0]} is the first phase left; it starts at full HP");
                phases[0] = phases[0] with { HpThreshold = 1f };
            }
        }
        if (source.Count > 0 && phases.Count == 0) found.Add("no phase is left; the boss never attacks");

        problems = found;
        return this with
        {
            Body = body,
            Brain = brain,
            BreakGauge = gauge,
            BrokenTicks = broken,
            StaggerTicks = stagger,
            PerfectGuardBreak = chunk,
            Phases = phases,
        };
    }

    // The ids of the kept attacks that fail the avoidability check, one problem line each. A windup below the colour's
    // minimum is read from the data before the brain's sanitizing raised it (the first attack that kept each id).
    private static HashSet<string> UnavoidableAttacks(EnemyBrainTuning source, EnemyBrainTuning brain, BossAvoidabilityRules rules,
        List<string> found)
    {
        var raw = new Dictionary<string, EnemyAttack>();
        foreach (var attack in source.Attacks ?? [])
        {
            if (attack?.Sanitized(out _) is not { } clean) continue;
            raw.TryAdd(clean.Id, attack);
        }
        var failing = new HashSet<string>();
        foreach (var attack in brain.Attacks)
        {
            var minLead = TelegraphZone.MinLeadTicks(attack.Colour);
            if (raw.TryGetValue(attack.Id, out var data) && data.WindupTicks < minLead)
            {
                found.Add($"attack {attack.Id}: a boss's {attack.Colour} lead {data.WindupTicks} is below the minimum {minLead}");
                failing.Add(attack.Id);
                continue;
            }
            if (BossAvoidability.Passes(attack, rules)) continue;
            var result = BossAvoidability.Check(attack, rules);
            found.Add(BossAvoidability.Describe(attack, result, rules));
            failing.Add(attack.Id);
        }
        return failing;
    }
}
