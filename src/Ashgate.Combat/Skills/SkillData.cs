using System.Text.RegularExpressions;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;

namespace Ashgate.Combat.Skills;

/// <summary>Which part of a class's skill tree a skill sits in.</summary>
public enum SkillSection
{
    Base,
    BranchA,
    BranchB,
}

/// <summary>What kind of skill it is, beyond a plain skillbar skill.</summary>
public enum SkillRole
{
    /// <summary>A skillbar skill without a sequence.</summary>
    Normal,

    /// <summary>One of the class's basic set (design.md, Skills): it has an input sequence and can also sit on the skillbar.</summary>
    BasicSet,

    /// <summary>The class's movement skill (the Warrior's shield charge).</summary>
    Movement,

    /// <summary>A branch's ultimate: powered by a full Wrath gauge, no MP and no cooldown of its own.</summary>
    Ultimate,

    /// <summary>
    /// A permanent buff that needs no trigger (design.md, Skill tree): no frames, hits, cost or cooldown, never on the skillbar,
    /// always active once learned. What it does per rank is <see cref="SkillData.Passive"/>.
    /// </summary>
    Passive,
}

/// <summary>Where a skill can start: on the ground, in the air, or both.</summary>
public enum SkillStart
{
    Ground,
    Air,
    Both,
}

/// <summary>The basic attacks whose step 1 may cut a skill short inside its frames' chain window (<see cref="SkillData.CancelledByAttacks"/>).</summary>
[Flags]
public enum SkillAttackCancels
{
    None = 0,

    /// <summary>An LMB click starts L1.</summary>
    Left = 1 << 0,

    /// <summary>An RMB click starts R1.</summary>
    Right = 1 << 1,

    /// <summary>Every flag defined above; sanitizing drops the others.</summary>
    Known = Left | Right,
}

public static class SkillAttackCancelsExtensions
{
    /// <summary>True when a click of <paramref name="button"/> may cut the skill short.</summary>
    public static bool Allows(this SkillAttackCancels cancels, AttackButton button) =>
        (cancels & (button == AttackButton.Left ? SkillAttackCancels.Left : SkillAttackCancels.Right)) != 0;
}

/// <summary>
/// The data one skill is made of (design.md, Skills and Skill tree). Frame data reuses <see cref="AttackData"/>:
/// of <see cref="Frames"/> only the timing, the chain and cancel windows, <see cref="AttackData.CancelledBy"/>,
/// the lunge and the move and turn factors count; the hits carry damage, hitboxes and reactions, so sanitizing
/// zeroes the frames' own damage, hit-stop and knockback. A skill's hits must be live inside the frames' active
/// ticks. <see cref="Resolve"/> turns a rank, a set of modifiers and the user's effects into one use's data (the use
/// snapshot, ADR 0004). Each hit the data defines has one attack id, the same at every rank and pick (<see cref="HitDefinitions"/>).
/// </summary>
public sealed record SkillData
{
    /// <summary>Highest <see cref="MaxRank"/> sanitizing allows.</summary>
    public const int RankCap = 10;

    public const int MaxMpCost = 10_000;

    /// <summary>Longest cooldown sanitizing allows (10 minutes).</summary>
    public const int MaxCooldownTicks = 36_000;

    public const int MinDamagePercent = -100;

    public const int MaxDamagePercent = 1000;

    public const float MinHitboxScale = 0.25f;

    public const float MaxHitboxScale = 4f;

    /// <summary>Damage resistance a super armor window has when the data gives none, in percent (an estimate until playtested).</summary>
    public const int DefaultSuperArmorResistance = 30;

    /// <summary>Longest perfect-guard window a skill's guard may have, in ticks from the skill's start.</summary>
    public const int MaxPerfectGuardTicks = 60;

    /// <summary>
    /// Lower case segments of letters, digits and underscores joined by dots (<c>warrior.lunge</c>). A segment may
    /// not look like a hit marker (<c>h1</c>), so the attack ids (<c>{skill}.h{n}</c>) can't collide; rank markers
    /// (<c>r3</c>) stay reserved for labels (<see cref="ResolvedSkill.Name"/>).
    /// </summary>
    private static readonly Regex IdPattern = new(@"^(?![rh]\d+(\.|$))[a-z0-9_]+(\.(?![rh]\d+(\.|$))[a-z0-9_]+)*$", RegexOptions.CultureInvariant);

    private static readonly Regex ModifierIdPattern = new(@"^(?![rh]\d+$)[a-z0-9_]+$", RegexOptions.CultureInvariant);

    /// <summary>Longest skill id or modifier id: the backend refuses a skill write carrying a longer one.</summary>
    public const int MaxIdLength = 64;

    /// <summary>Unique id, also the start of every attack id the skill's hits get.</summary>
    public string Id { get; init; } = "skill";

    /// <summary>The class whose tree holds the skill.</summary>
    public string ClassId { get; init; } = "warrior";

    public SkillSection Section { get; init; } = SkillSection.Base;

    public SkillRole Role { get; init; } = SkillRole.Normal;

    /// <summary>The input sequence; only a basic-set skill has one.</summary>
    public InputSequence? Sequence { get; init; }

    /// <summary>The sequence's last step is a long press (the side swing).</summary>
    public bool LongPress { get; init; }

    public SkillStart StartsOn { get; init; } = SkillStart.Ground;

    /// <summary>MP cost at rank 1 (<see cref="Ranks"/> gives the higher ranks').</summary>
    public int MpCost { get; init; } = 10;

    /// <summary>
    /// Ticks of the owner's gameplay clock from one start until the next may start, at rank 1; at least the skill's length.
    /// </summary>
    public int CooldownTicks { get; init; } = 180;

    /// <summary>Frame data; see the class summary for which fields count.</summary>
    public AttackData Frames { get; init; } = DefaultFrames;

    public IReadOnlyList<SkillHit> Hits { get; init; } = [];

    /// <summary>Skills this one may cancel into inside its <see cref="AttackData.CancelWindow"/>; never itself.</summary>
    public IReadOnlyList<string> CancelInto { get; init; } = [];

    /// <summary>
    /// Lowest damage per tick the skill feel check allows this skill, as a share of the plain LMB chain's, in place of
    /// <see cref="SkillFeelTuning.MinDamageShare"/>; negative: that one.
    /// </summary>
    public double MinDamageShare { get; init; } = -1;

    /// <summary>
    /// The basic attacks that may cut the skill short inside its frames' <see cref="AttackData.ChainWindow"/>, on the floor
    /// (a click there starts that button's step 1); none: no basic attack cancels it, so it finishes.
    /// </summary>
    public SkillAttackCancels CancelledByAttacks { get; init; }

    /// <summary>
    /// In the air, the skill holds the user's height over its frames' active ticks (no gravity); before and after them it
    /// falls as usual. Not for a ground-only skill.
    /// </summary>
    public bool HoversInAir { get; init; }

    /// <summary>
    /// Ticks a guard blocks frontal hits like the Guard (Q), orange (guard-breaking) ones included, and gives a perfect guard
    /// for <see cref="PerfectGuardTicks"/>.
    /// </summary>
    public TickWindow GuardWindow { get; init; } = TickWindow.None;

    /// <summary>
    /// A hit whose first touch lands 0 to this - 1 ticks after the skill's start, inside <see cref="GuardWindow"/>, is a perfect
    /// guard, as if the guard had been pressed fresh when the skill started. 0 = none.
    /// </summary>
    public int PerfectGuardTicks { get; init; }

    /// <summary>Ticks a landed hit has no effect on the user (no flinch, knockback, knockdown, launch, pull or hit-stop) and deals reduced damage.</summary>
    public TickWindow SuperArmorWindow { get; init; } = TickWindow.None;

    /// <summary>How much of a landed hit's damage <see cref="SuperArmorWindow"/> takes away, in percent (0 to 100).</summary>
    public int SuperArmorResistance { get; init; } = DefaultSuperArmorResistance;

    /// <summary>
    /// A use halted inside <see cref="SuperArmorWindow"/> (the movement skill meeting a target that doesn't move) keeps its super
    /// armor through the recovery it skips to, until it ends; the protected-ticks checks count it to the skill's last tick
    /// (<see cref="ProtectedSuperArmorWindow"/>).
    /// </summary>
    public bool KeepsSuperArmorWhenHalted { get; init; }

    /// <summary>The ticks super armor can cover: <see cref="SuperArmorWindow"/>, through the last tick with <see cref="KeepsSuperArmorWhenHalted"/>.</summary>
    public TickWindow ProtectedSuperArmorWindow =>
        KeepsSuperArmorWhenHalted && !SuperArmorWindow.IsEmpty ? new TickWindow(SuperArmorWindow.Start, Math.Max(SuperArmorWindow.End, TotalTicks - 1)) : SuperArmorWindow;

    /// <summary>Ticks hits don't touch the user.</summary>
    public TickWindow InvulnerableWindow { get; init; } = TickWindow.None;

    /// <summary>Movement along the user's facing over stretches of the skill's ticks, on top of the frames' lunge (<see cref="SkillMove"/>).</summary>
    public IReadOnlyList<SkillMove> Moves { get; init; } = [];

    /// <summary>
    /// A <see cref="SkillRole.Movement"/> skill's run (the shield charge's second phase, design.md Combat): while its keys stay held
    /// past its last active tick, the user goes on at <see cref="RunPerTick"/>, with no super armor and no more MP or cooldown, and
    /// this hit goes off every <see cref="RunBlastIntervalTicks"/> ticks from the run's first tick, each time a new activation; its
    /// <see cref="SkillHit.Window"/> counts from the blast's start. Null: no run.
    /// </summary>
    public SkillHit? RunBlast { get; init; }

    /// <summary>Ticks from one run blast to the next.</summary>
    public int RunBlastIntervalTicks { get; init; } = 12;

    public const int MaxRunBlastIntervalTicks = 600;

    /// <summary>
    /// The run ends into the recovery (like a halt) after this many ticks in a row covering under <see cref="RunStallShare"/> of
    /// <see cref="RunPerTick"/> along the facing: pressing into a wall would otherwise blast whatever is pinned there for free.
    /// </summary>
    public int RunStallTicks { get; init; } = 6;

    public const int MaxRunStallTicks = 600;

    /// <summary>The share of <see cref="RunPerTick"/> a run tick must cover to count as progress (<see cref="RunStallTicks"/>).</summary>
    public float RunStallShare { get; init; } = 0.5f;

    /// <summary>
    /// An <see cref="SkillRole.Ultimate"/>'s timed buff on its user, started on its first active tick (design.md, Combat:
    /// resources). Null: none. Only an ultimate has one.
    /// </summary>
    public UltimateBuff? Buff { get; init; }

    /// <summary>The skill has a run (<see cref="RunBlast"/>).</summary>
    public bool HasRun => RunBlast is not null;

    /// <summary>Metres per tick the run goes: what <see cref="Moves"/> cover on the last active tick (the charge's speed).</summary>
    public float RunPerTick => MovePerTickAt(ActiveTicks.End);

    private float MovePerTickAt(int tick) => Moves.Where(m => m.Ticks.Contains(tick)).Sum(m => m.PerTick);

    /// <summary>The run blast's attack id: the hit number after every other hit the data defines (<see cref="HitDefinitions"/>).</summary>
    public string RunBlastId => HitId(HitPrefix, Definitions().Count() + 1);

    /// <summary>
    /// The rune this copy of the skill carries (<see cref="WithRune"/>, <see cref="SanitizedVariant"/>), or null for the skill's
    /// own data. Not read from files and not kept by <see cref="Sanitized"/>: it is set on sanitized data.
    /// </summary>
    public SkillRune? Rune { get; init; }

    /// <summary>A Mythic rune's variant: every hit is the rune's, so its ids carry the rune's tag.</summary>
    private bool IsVariant => Rune is { Change: null };

    /// <summary>What the ids of the data's own hits start with: the skill id, or for a variant the skill id and the rune's tag.</summary>
    private string HitPrefix => IsVariant ? RunePrefix(Rune!.Tag) : Id;

    private string RunePrefix(string tag) => $"{Id}{SkillRune.Separator}{tag}";

    /// <summary>A copy of the skill with a Rare or Epic rune's change after the picks (sanitized first with <see cref="SanitizedRuneChange"/>).</summary>
    public SkillData WithRune(string tag, SkillModifier change)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        ArgumentNullException.ThrowIfNull(change);
        return this with { Rune = new SkillRune(tag, change) };
    }

    /// <summary>
    /// Whether the skill may sit in a skillbar slot. A skill whose long-press step needs A or D held (the side swing) may not
    /// (design.md, Skills): a key can't say which side.
    /// </summary>
    public bool Slottable { get; init; } = true;

    public int MaxRank { get; init; } = 5;

    /// <summary>
    /// Entry i is rank i + 2's base data (<see cref="SkillRank"/>); at most <see cref="MaxRank"/> - 1 entries. A rank
    /// without an entry has the rank below's numbers.
    /// </summary>
    public IReadOnlyList<SkillRank> Ranks { get; init; } = [];

    /// <summary>The milestone ranks, each offering two modifiers.</summary>
    public IReadOnlyList<SkillMilestone> Milestones { get; init; } = [];

    /// <summary>
    /// A <see cref="SkillRole.Passive"/> skill's effects: entry i is rank i + 1's (absolute values); a rank without an
    /// entry has the rank below's. Only a passive has them.
    /// </summary>
    public IReadOnlyList<PassiveEffects> Passive { get; init; } = [];

    public bool IsPassive => Role == SkillRole.Passive;

    /// <summary>The passive's effects at <paramref name="rank"/> (none at rank 0, or for a skill that isn't passive).</summary>
    public PassiveEffects PassiveAt(int rank)
    {
        var effects = PassiveEffects.None;
        if (!IsPassive) return effects;
        for (var r = 1; r <= Math.Min(rank, MaxRank); r++)
            if (r - 1 < Passive.Count && Passive[r - 1] is { } row) effects = row;
        return effects;
    }

    /// <summary>
    /// The perfect-guard window after effects changed it to <paramref name="ticks"/>: 0 when the data has none (an effect
    /// lengthens a window, never makes one), else kept from 1 tick up to the guard window's end and shorter than the
    /// Guard (Q)'s reachable window, as <see cref="Sanitized"/> keeps the data's.
    /// </summary>
    public int PerfectGuardTicksWith(int ticks)
    {
        if (PerfectGuardTicks <= 0 || GuardWindow.IsEmpty) return 0;
        var longest = Math.Min(GuardWindow.End + 1, GuardWindow.Start + Limits.GuardPerfectGuardTicks - 1);
        return Math.Clamp(ticks, 1, Math.Max(PerfectGuardTicks, longest));
    }

    /// <summary>The limits <see cref="Sanitized"/> applied; <see cref="Resolve"/> keeps scaled hits inside them.</summary>
    public SkillLimits Limits { get; init; } = new();

    public int TotalTicks => Frames.TotalTicks;

    /// <summary>The ticks the hits may be live: the frames' active ticks.</summary>
    public TickWindow ActiveTicks => new(Frames.StartupTicks, Frames.StartupTicks + Frames.ActiveTicks - 1);

    private static readonly AttackData DefaultFrames = new()
    {
        Id = "skill", StartupTicks = 6, ActiveTicks = 3, RecoveryTicks = 21, ChainWindow = TickWindow.None,
        CancelWindow = new(15, 29), CancelledBy = AttackCancels.Dodge | AttackCancels.Guard, Damage = 0,
    };

    /// <summary>True when a step of the sequence needs a held direction (forward, back, left or right).</summary>
    public bool HasDirectedSequence => Sequence?.Steps.Any(s => s.Direction is { } d && d != Direction.None) == true;

    /// <summary>
    /// The modifier with <paramref name="modifierId"/> and the milestone rank it belongs to, or null when
    /// the skill has none by that id.
    /// </summary>
    public (SkillModifier Modifier, int Rank)? FindModifier(string modifierId)
    {
        foreach (var m in Milestones)
            foreach (var o in m.Options)
                if (o.Id == modifierId) return (o, m.Rank);
        return null;
    }

    /// <summary>
    /// One use of the skill (the use snapshot): <paramref name="rank"/>'s base data, then the chosen
    /// <paramref name="modifiers"/> (ids, any order), then <paramref name="effects"/> in order (none when null).
    /// Refused (false, with the reason) when the rank is outside 1 to <see cref="MaxRank"/>, a modifier is
    /// unknown or belongs to a milestone above the rank, or two modifiers come from the same milestone.
    /// A reached milestone with no pick yet is fine.
    /// </summary>
    public bool TryResolve(int rank, IReadOnlyCollection<string> modifiers, IReadOnlyList<SkillEffect>? effects, out ResolvedSkill skill, out string reason)
    {
        skill = null!;
        if (IsPassive)
        {
            reason = $"{Id}: a passive skill never starts (its effects are {nameof(PassiveAt)})";
            return false;
        }
        if (rank < 1 || rank > MaxRank)
        {
            reason = $"{Id}: rank {rank} must be 1 to {MaxRank}";
            return false;
        }
        var chosen = new List<(SkillModifier Modifier, int Rank)>();
        foreach (var id in modifiers)
        {
            if (FindModifier(id) is not { } found)
            {
                reason = $"{Id}: no modifier '{id}'";
                return false;
            }
            if (found.Rank > rank)
            {
                reason = $"{Id}: modifier '{id}' needs rank {found.Rank}, the skill is rank {rank}";
                return false;
            }
            if (chosen.Any(c => c.Rank == found.Rank))
            {
                reason = $"{Id}: modifier '{id}' is a second pick at milestone rank {found.Rank}";
                return false;
            }
            chosen.Add(found);
        }
        chosen.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        skill = Build(rank, chosen, effects ?? []);
        reason = "";
        return true;
    }

    /// <summary><see cref="TryResolve(int, IReadOnlyCollection{string}, IReadOnlyList{SkillEffect}?, out ResolvedSkill, out string)"/> with no effects.</summary>
    public bool TryResolve(int rank, IReadOnlyCollection<string> modifiers, out ResolvedSkill skill, out string reason) =>
        TryResolve(rank, modifiers, null, out skill, out reason);

    /// <summary><see cref="TryResolve(int, IReadOnlyCollection{string}, out ResolvedSkill, out string)"/>, throwing <see cref="ArgumentException"/> when it refuses.</summary>
    public ResolvedSkill Resolve(int rank, params string[] modifiers) => Resolve(rank, [], modifiers);

    /// <summary>One use with <paramref name="effects"/>, throwing <see cref="ArgumentException"/> when it refuses.</summary>
    public ResolvedSkill Resolve(int rank, IReadOnlyList<SkillEffect> effects, params string[] modifiers) =>
        TryResolve(rank, modifiers, effects, out var skill, out var reason) ? skill : throw new ArgumentException(reason);

    /// <summary>The attack id of hit <paramref name="number"/> (from 1) of skill <paramref name="skillId"/>: <c>{skill}.h{n}</c>.</summary>
    public static string HitId(string skillId, int number) => $"{skillId}.h{number}";

    /// <summary>
    /// Every hit the data defines, each under its own attack id, in the fixed order the ids count in: the skill's
    /// hits, then each rank's extra hits (rank 2 up), then each milestone's modifiers' extra hits (by milestone rank,
    /// then option order), then the <see cref="RunBlast"/>, then a Rare or Epic <see cref="Rune"/>'s extra hits under
    /// <c>{skill}+{tag}.h{n}</c>. A Mythic variant's hits all carry its tag (<c>{skill}+{tag}.h{n}</c>), so no rune hit shares an
    /// id with the skill's own data. Each comes with its data as written; one use's numbers come from <see cref="Resolve(int, string[])"/>.
    /// </summary>
    public IReadOnlyList<ResolvedSkillHit> HitDefinitions()
    {
        var hits = Definitions().Select(d => new ResolvedSkillHit(HitId(HitPrefix, d.Number), d.Hit)).ToList();
        if (RunBlast is { } blast) hits.Add(new ResolvedSkillHit(HitId(HitPrefix, hits.Count + 1), blast));
        if (Rune is { Change: { } change } rune)
            hits.AddRange(change.ExtraHits.Select((h, i) => new ResolvedSkillHit(HitId(RunePrefix(rune.Tag), i + 1), h)));
        return hits;
    }

    /// <summary>
    /// Most hits one use can have: the skill's, every rank's extra hits and, per milestone, the option with the most; a Rare or
    /// Epic <see cref="Rune"/>'s extra hits on top.
    /// </summary>
    public int MostHits => Hits.Count + Ranks.Sum(r => r?.ExtraHits?.Count ?? 0)
        + Milestones.Sum(m => m.Options.Select(o => o.ExtraHits?.Count ?? 0).DefaultIfEmpty(0).Max())
        + (Rune?.Change?.ExtraHits.Count ?? 0);

    private IEnumerable<(int Number, SkillHit Hit, int Rank, SkillModifier? Modifier)> Definitions()
    {
        var n = 0;
        foreach (var hit in Hits) yield return (++n, hit, 1, null);
        for (var i = 0; i < Ranks.Count; i++)
            foreach (var hit in Ranks[i]?.ExtraHits ?? [])
                yield return (++n, hit, i + 2, null);
        foreach (var m in Milestones.OrderBy(m => m.Rank))
            foreach (var o in m.Options)
                foreach (var hit in o.ExtraHits ?? [])
                    yield return (++n, hit, m.Rank, o);
    }

    /// <summary>Every rank with every allowed set of picks (none or one per reached milestone), with no effects; none for a passive.</summary>
    public IEnumerable<ResolvedSkill> AllVariants() => AllVariants([]);

    /// <summary>Every rank with every allowed set of picks, each with <paramref name="effects"/>; none for a passive.</summary>
    public IEnumerable<ResolvedSkill> AllVariants(IReadOnlyList<SkillEffect> effects)
    {
        if (IsPassive) yield break;
        for (var rank = 1; rank <= MaxRank; rank++)
        {
            var reached = Milestones.Where(m => m.Rank <= rank).OrderBy(m => m.Rank).ToList();
            foreach (var picks in Picks(reached, 0))
                yield return Build(rank, picks, effects ?? []);
        }
    }

    private static IEnumerable<List<(SkillModifier, int)>> Picks(List<SkillMilestone> milestones, int index)
    {
        if (index == milestones.Count)
        {
            yield return [];
            yield break;
        }
        foreach (var rest in Picks(milestones, index + 1))
        {
            yield return rest;
            foreach (var option in milestones[index].Options)
                yield return [(option, milestones[index].Rank), .. rest];
        }
    }

    /// <summary>
    /// <paramref name="rank"/>'s base data: its MP cost, cooldown and the damage of each of its hits (the skill's hits,
    /// then the ranks' extra hits up to it), each value the rank below's where the rank leaves it null.
    /// </summary>
    public (int MpCost, int CooldownTicks, IReadOnlyList<int> HitDamage) AtRank(int rank)
    {
        var mp = MpCost;
        var cooldown = CooldownTicks;
        var damage = Hits.Select(h => h.Damage).ToList();
        for (var r = 2; r <= Math.Min(rank, MaxRank); r++)
        {
            if (r - 2 >= Ranks.Count || Ranks[r - 2] is not { } row) continue;
            mp = row.MpCost ?? mp;
            cooldown = row.CooldownTicks ?? cooldown;
            damage.AddRange((row.ExtraHits ?? []).Select(h => h.Damage));
            for (var i = 0; i < Math.Min(row.HitDamage?.Count ?? 0, damage.Count); i++)
                if (row.HitDamage![i] is { } value) damage[i] = value;
        }
        return (mp, cooldown, damage);
    }

    private ResolvedSkill Build(int rank, List<(SkillModifier Modifier, int Rank)> chosen, IReadOnlyList<SkillEffect> effects)
    {
        var mods = chosen.Select(c => c.Modifier).ToList();
        var (rankMp, rankCooldown, rankDamage) = AtRank(rank);
        // A Rare or Epic rune's change applies after the picks; it adds hits and changes launch, pull and hitboxes only.
        var runeChange = Rune?.Change;

        var damagePercent = mods.Sum(m => m.DamagePercent);
        var factorAdd = mods.Sum(m => m.LaunchHeightFactorAdd) + (runeChange?.LaunchHeightFactorAdd ?? 0f);
        var hitboxScale = mods.Aggregate(1f, (s, m) => s * m.HitboxScale) * (runeChange?.HitboxScale ?? 1f);
        // A later milestone's pull wins over an earlier one's, and the rune's over the picks'.
        var pull = runeChange?.PullIn ?? mods.LastOrDefault(m => m.PullIn is not null)?.PullIn;

        // The rank's hits come first, in the order AtRank gives their damage; a pick's extra hits keep their own damage.
        var definitions = Definitions().Where(d => d.Modifier is null ? d.Rank <= rank : mods.Contains(d.Modifier)).ToList();
        static int Rounded(double value) => (int)Math.Clamp(Math.Floor(value + 0.5), 0, SkillHit.MaxDamage);
        SkillHit Resolved(SkillHit h, int damage, bool runBlast = false)
        {
            // Poise and break damage follow the rank's damage over the hit's own, then the picks' percent.
            var rankScale = h.Damage > 0 ? (double)damage / h.Damage : 1.0;
            var pickScale = (100.0 + damagePercent) / 100.0;
            var (size, offset) = SkillHit.FitHitbox(h.HitboxSize * hitboxScale, h.HitboxOffset, Limits);
            var hit = h with
            {
                Damage = Rounded(damage * pickScale),
                PoiseDamage = h.PoiseDamage is { } poise ? Rounded(poise * rankScale * pickScale) : null,
                BreakDamage = h.BreakDamage is { } breakDamage ? Rounded(breakDamage * rankScale * pickScale) : null,
                HitboxSize = size,
                HitboxOffset = offset,
            };
            if (hit.Kind == AttackKind.Launcher && factorAdd != 0f)
                hit = hit with { LaunchHeightFactor = AttackSpec.ClampLaunchHeightFactor(hit.LaunchHeightFactor + factorAdd) };
            // The free run never pulls enemies in.
            if (pull is not null && !runBlast)
                hit = hit with { Mode = KnockbackMode.PullIn, PullStopDistance = pull.StopDistance, KnockbackDistance = pull.Distance };
            var picked = hit;
            foreach (var effect in effects) hit = effect.Hit(this, hit);
            return Kept(hit, h, picked);
        }
        var hits = definitions.Select((d, i) => new ResolvedSkillHit(HitId(HitPrefix, d.Number), Resolved(d.Hit, i < rankDamage.Count ? rankDamage[i] : d.Hit.Damage))).ToList();
        // A rune's extra hits come last and keep their own damage, like a pick's.
        if (runeChange is not null)
            hits.AddRange(runeChange.ExtraHits.Select((h, i) => new ResolvedSkillHit(HitId(RunePrefix(Rune!.Tag), i + 1), Resolved(h, h.Damage))));
        // The run blast keeps its own damage at every rank, and its kind and push; otherwise the picks and effects apply to it as to every hit.
        var blast = RunBlast is { } runBlast ? new ResolvedSkillHit(RunBlastId, Resolved(runBlast, runBlast.Damage, runBlast: true)) : null;

        var ultimate = Role == SkillRole.Ultimate;
        var mp = rankMp + mods.Sum(m => m.MpCost);
        var cooldown = rankCooldown + mods.Sum(m => m.CooldownTicks);
        foreach (var effect in effects)
        {
            mp = effect.MpCost(this, mp);
            cooldown = effect.CooldownTicks(this, cooldown);
        }
        mp = ultimate ? 0 : Math.Clamp(mp, 0, MaxMpCost);
        // A perfect-guard skill's cooldown stands in for the Guard's fresh press, so no effect may take it under that.
        var floor = PerfectGuardTicks > 0 ? Math.Max(TotalTicks, Limits.GuardFreshPressTicks) : TotalTicks;
        cooldown = ultimate ? 0 : Math.Clamp(cooldown, floor, Math.Max(floor, MaxCooldownTicks));
        var lunge = Math.Clamp(Frames.LungeDistance + mods.Sum(m => m.LungeDistance), 0f, AttackData.MaxLungeDistance);
        var perfectGuard = PerfectGuardTicks;
        foreach (var effect in effects) perfectGuard = effect.PerfectGuardWindow(this, perfectGuard);

        return new ResolvedSkill(this, rank, mods.Select(m => m.Id).ToList(), Frames with { LungeDistance = lunge }, hits, mp, cooldown)
        {
            PerfectGuardTicks = PerfectGuardTicksWith(perfectGuard),
            RunBlast = blast,
        };
    }

    /// <summary>
    /// <paramref name="hit"/> kept inside the skill's limits after the effects: damage, poise and break 0 to
    /// <see cref="SkillHit.MaxDamage"/>, the hitbox fitted, the launch height factor clamped; its live ticks and kind
    /// stay <paramref name="definition"/>'s, and whether it breaks guards and how it pushes stay <paramref name="picked"/>'s
    /// (the hit after the picks, before the effects).
    /// </summary>
    private SkillHit Kept(SkillHit hit, SkillHit definition, SkillHit picked)
    {
        static int Damage(int value) => Math.Clamp(value, 0, SkillHit.MaxDamage);
        var size = hit.HitboxSize;
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || !float.IsFinite(size.Z) || size.X <= 0 || size.Y <= 0 || size.Z <= 0)
            size = definition.HitboxSize;
        var offset = hit.HitboxOffset;
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z)) offset = definition.HitboxOffset;
        var (fittedSize, fittedOffset) = SkillHit.FitHitbox(size, offset, Limits);
        return hit with
        {
            Window = definition.Window,
            Kind = definition.Kind,
            GuardBreak = picked.GuardBreak,
            Mode = picked.Mode,
            Damage = Damage(hit.Damage),
            PoiseDamage = hit.PoiseDamage is { } poise ? Damage(poise) : null,
            BreakDamage = hit.BreakDamage is { } breakDamage ? Damage(breakDamage) : null,
            HitboxSize = fittedSize,
            HitboxOffset = fittedOffset,
            LaunchHeightFactor = AttackSpec.ClampLaunchHeightFactor(hit.LaunchHeightFactor),
        };
    }

    /// <summary>
    /// A copy where every invalid value is back at its default, with one line per fix. Beyond the per-field
    /// checks: a skill never cancels into itself; a directed sequence gets <see cref="AttackData.TurnSpeedFactor"/> 0
    /// (holding the direction would turn the user); a long press needs a sequence and a sequence needs the
    /// basic set, with W, A, S or D held on every step; a long press on A or D can't be slotted; a ground-only skill doesn't hover; an ultimate costs no MP and has no cooldown at any rank; a rank's
    /// hit damage list is no longer than its hits; and where a rank's cooldown with the negative picks reached would be
    /// under the skill's length, that rank's picks and then its cooldown are raised until it isn't, so sanitizing the
    /// result again finds nothing. A basic-set skill needs a sequence, and one that can start in the air may not end on a step <c>S+LMB</c>
    /// matches (that stays the air slam). Hitboxes, hit counts and milestones stay inside <paramref name="limits"/>
    /// (the defaults when null), which the copy keeps.
    /// </summary>
    public SkillData Sanitized(out List<string> problems, SkillLimits? limits = null)
    {
        var d = new SkillData();
        var found = new List<string>();
        limits = (limits ?? new SkillLimits()).Sanitized(out var limitProblems);
        found.AddRange(limitProblems.Select(line => $"limits: {line}"));
        var id = Id is { Length: <= MaxIdLength } && IdPattern.IsMatch(Id) ? Id : d.Id;
        if (id != Id) found.Add($"{nameof(Id)} '{Id}' must be dot-separated lower case segments (letters, digits, _) of at most {MaxIdLength} characters, none like r3 or h1; using '{id}'");

        void Add(string line) => found.Add($"{id} {line}");

        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        T Known<T>(T value, T fallback, string name) where T : struct, Enum
        {
            if (Enum.IsDefined(value)) return value;
            Add($"{name} {value} is unknown; using {fallback}");
            return fallback;
        }

        var classId = string.IsNullOrWhiteSpace(ClassId) ? d.ClassId : ClassId;
        if (classId != ClassId) Add($"{nameof(ClassId)} is empty; using '{classId}'");
        var role = Known(Role, d.Role, nameof(Role));
        if (role == SkillRole.Passive)
        {
            var passive = SanitizedPassive(id, classId, Known(Section, d.Section, nameof(Section)), limits, Add);
            problems = found;
            return passive;
        }
        if (Passive is { Count: > 0 }) Add($"{nameof(Passive)} effects are only for a {SkillRole.Passive} skill; dropped");

        if (Frames is null) Add($"{nameof(Frames)} are missing; using the default frames");
        var frames = (Frames ?? DefaultFrames).Sanitized(out var frameProblems);
        found.AddRange(frameProblems.Select(line => $"{id} frames: {line}"));
        frames = frames with { Id = id, Damage = 0, HitStopTicks = 0, KnockbackDistance = 0f };
        if (frames.CancelledBy.HasFlag(AttackCancels.Skill))
        {
            var cancels = frames.CancelledBy & ~AttackCancels.Skill;
            Add($"frames {nameof(AttackData.CancelledBy)} must not include {nameof(AttackCancels.Skill)} (skill-to-skill cancels go in {nameof(CancelInto)}); using {cancels}");
            frames = frames with { CancelledBy = cancels };
        }

        var sequence = Sequence;
        if (sequence is not null && role != SkillRole.BasicSet)
        {
            Add($"{nameof(Sequence)} '{sequence}' is only for a basic-set skill; using none");
            sequence = null;
        }
        if (sequence is not null && sequence.Steps.Any(s => s.Direction is null or Direction.None))
        {
            // An undirected step would take plain clicks (plan assumption 3: every basic-set step has a direction).
            Add($"{nameof(Sequence)} '{sequence}' needs W, A, S or D held on every step; using none");
            sequence = null;
        }
        if (sequence is null && role == SkillRole.BasicSet)
        {
            Add($"a {SkillRole.BasicSet} skill needs a {nameof(Sequence)}; using {SkillRole.Normal}");
            role = SkillRole.Normal;
        }
        var startsOn = Known(StartsOn, d.StartsOn, nameof(StartsOn));
        if (startsOn != SkillStart.Ground && sequence is not null
            && sequence.Steps[^1] is { Button: SequenceButton.Left, Direction: null or Direction.Back })
        {
            Add($"{nameof(StartsOn)} {startsOn} with a sequence ending on '{sequence.Steps[^1]}' would take S+LMB in the air from the air slam; using {SkillStart.Ground}");
            startsOn = SkillStart.Ground;
        }
        var attackCancels = CancelledByAttacks & SkillAttackCancels.Known;
        if (attackCancels != CancelledByAttacks)
            Add($"{nameof(CancelledByAttacks)} {(int)CancelledByAttacks} has unknown flags; using {attackCancels}");
        var hovers = HoversInAir;
        if (hovers && startsOn == SkillStart.Ground)
        {
            Add($"{nameof(HoversInAir)} needs a skill that can start in the air ({nameof(StartsOn)} {SkillStart.Air} or {SkillStart.Both}); using false");
            hovers = false;
        }
        var longPress = LongPress;
        if (longPress && sequence is null)
        {
            Add($"{nameof(LongPress)} needs a sequence; using false");
            longPress = false;
        }
        var slottable = Slottable;
        if (slottable && longPress && sequence!.Steps[^1].Direction is Direction.Left or Direction.Right)
        {
            Add($"{nameof(Slottable)} must be false for a long press on A or D (a key can't say which side); using false");
            slottable = false;
        }
        if (sequence?.Steps.Any(s => s.Direction is { } dir && dir != Direction.None) == true && frames.TurnSpeedFactor != 0f)
        {
            Add($"frames {nameof(AttackData.TurnSpeedFactor)} {frames.TurnSpeedFactor} must be 0 with a directed sequence (holding the direction would turn the user); using 0");
            frames = frames with { TurnSpeedFactor = 0f };
        }

        var mp = Range(MpCost, 0, MaxMpCost, d.MpCost, nameof(MpCost));
        int Clamped(int value, int min, int max, string name)
        {
            var clamped = Math.Clamp(value, min, max);
            if (clamped != value) Add($"{name} {value} must be {min} to {max}; using {clamped}");
            return clamped;
        }
        var resistance = Clamped(SuperArmorResistance, 0, 100, nameof(SuperArmorResistance));
        var minShare = MinDamageShare < 0 ? -1 : MinDamageShare;
        if (double.IsNaN(minShare) || minShare > SkillFeelTuning.MaxShare)
        {
            Add($"{nameof(MinDamageShare)} {MinDamageShare} must be 0 to {SkillFeelTuning.MaxShare} (negative: the feel tuning's); using the feel tuning's");
            minShare = -1;
        }
        var perfectGuard = Clamped(PerfectGuardTicks, 0, MaxPerfectGuardTicks, nameof(PerfectGuardTicks));
        var cooldown = Range(CooldownTicks, 0, MaxCooldownTicks, d.CooldownTicks, nameof(CooldownTicks));
        if (role == SkillRole.Ultimate)
        {
            if (mp != 0) Add($"{nameof(MpCost)} {mp} must be 0 for an ultimate (Wrath powers it); using 0");
            if (cooldown != 0) Add($"{nameof(CooldownTicks)} {cooldown} must be 0 for an ultimate; using 0");
            mp = 0;
            cooldown = 0;
        }

        var active = new TickWindow(frames.StartupTicks, frames.StartupTicks + frames.ActiveTicks - 1);
        IReadOnlyList<SkillHit> HitList(IReadOnlyList<SkillHit>? hits, string name)
        {
            var list = new List<SkillHit>();
            if (hits is null) return list;
            for (var i = 0; i < hits.Count; i++)
            {
                list.Add((hits[i] ?? new SkillHit()).Sanitized($"{name} {i + 1}", active, limits, out var p));
                found.AddRange(p.Select(line => $"{id} {line}"));
            }
            return list;
        }

        // Hits left before a skill at its highest rank with its most hits per pick reaches the limit.
        var hitRoom = limits.MaxHits;
        IReadOnlyList<SkillHit> Room(IReadOnlyList<SkillHit> hits, string name)
        {
            if (hits.Count <= hitRoom) return hits;
            Add($"{name} {hits.Count} hits go past {limits.MaxHits} hits per skill; keeping {hitRoom}");
            return hits.Take(hitRoom).ToList();
        }
        var baseHits = Room(HitList(Hits, "hit"), $"{nameof(Hits)}:");
        hitRoom -= baseHits.Count;

        var last = frames.TotalTicks - 1;
        TickWindow Window(TickWindow w, string name)
        {
            if (w.IsEmpty) return TickWindow.None;
            var clipped = new TickWindow(Math.Max(w.Start, 0), Math.Min(w.End, last));
            if (clipped == w) return w;
            var result = clipped.IsEmpty ? TickWindow.None : clipped;
            Add($"{name} {w.Start}-{w.End} must lie within ticks 0-{last}; using {(result.IsEmpty ? "none" : $"{result.Start}-{result.End}")}");
            return result;
        }

        var guardWindow = Window(GuardWindow, nameof(GuardWindow));
        if (perfectGuard > 0 && guardWindow.IsEmpty)
        {
            Add($"{nameof(PerfectGuardTicks)} {perfectGuard} has no {nameof(GuardWindow)} to perfect-guard in; using 0");
            perfectGuard = 0;
        }
        else if (perfectGuard > 0 && guardWindow.Start >= perfectGuard)
        {
            Add($"{nameof(PerfectGuardTicks)} {perfectGuard} ends before {nameof(GuardWindow)} opens on tick {guardWindow.Start} (both count from the skill's start); using 0");
            perfectGuard = 0;
        }
        if (perfectGuard > guardWindow.End + 1)
        {
            // The perfect window counts world ticks and the guard window the skill's own, so the user's hit-stop would stretch
            // a guard window that ends inside the perfect window past its data length; nothing past the guard's end counts anyway.
            Add($"{nameof(PerfectGuardTicks)} {perfectGuard} runs past {nameof(GuardWindow)}'s end on tick {guardWindow.End}; using {guardWindow.End + 1}");
            perfectGuard = guardWindow.End + 1;
        }
        if (perfectGuard > 0 && perfectGuard - guardWindow.Start >= limits.GuardPerfectGuardTicks)
        {
            // The reachable part must stay shorter than the Guard (Q)'s window; with none left, no perfect guard at all.
            var longest = limits.GuardPerfectGuardTicks - 1;
            var clamped = longest > 0 ? guardWindow.Start + longest : 0;
            Add($"{nameof(PerfectGuardTicks)} {perfectGuard} gives {perfectGuard - guardWindow.Start} perfect-guard ticks inside "
                + $"{nameof(GuardWindow)}, which must be fewer than the Guard's {limits.GuardPerfectGuardTicks}; using {clamped}");
            perfectGuard = clamped;
        }

        var moves = new List<SkillMove>();
        for (var i = 0; i < (Moves ?? []).Count; i++)
        {
            var name = $"move {i + 1}";
            if (Moves![i] is not { } move)
            {
                Add($"{name} is missing; dropped");
                continue;
            }
            var ticks = Window(move.Ticks, $"{name} ticks");
            if (ticks.IsEmpty)
            {
                Add($"{name} has no ticks inside the skill; dropped");
                continue;
            }
            var distance = move.Distance;
            if (!float.IsFinite(distance) || Math.Abs(distance) > AttackData.MaxLungeDistance)
            {
                var fixedDistance = float.IsFinite(distance) ? Math.Clamp(distance, -AttackData.MaxLungeDistance, AttackData.MaxLungeDistance) : 0f;
                Add($"{name} distance {distance} must be -{AttackData.MaxLungeDistance} to {AttackData.MaxLungeDistance}; using {fixedDistance}");
                distance = fixedDistance;
            }
            moves.Add(new SkillMove { Ticks = ticks, Distance = distance });
        }

        SkillHit? runBlast = null;
        var blastInterval = d.RunBlastIntervalTicks;
        var stallTicks = d.RunStallTicks;
        var stallShare = d.RunStallShare;
        if (RunBlast is { } blast)
        {
            var lastActive = frames.StartupTicks + frames.ActiveTicks - 1;
            var runSpeed = moves.Where(m => m.Ticks.Contains(lastActive)).Sum(m => m.PerTick);
            if (role != SkillRole.Movement)
                Add($"{nameof(RunBlast)} is only for a {SkillRole.Movement} skill (its run); dropped");
            else if (!(runSpeed > 0f))
                Add($"{nameof(RunBlast)} needs a forward move on the last active tick {lastActive} (the run goes at that speed); dropped");
            else if (frames.RecoveryTicks < 1)
                Add($"{nameof(RunBlast)} needs at least one recovery tick (the run holds the skill there); dropped");
            else
            {
                blastInterval = Range(RunBlastIntervalTicks, 1, MaxRunBlastIntervalTicks, d.RunBlastIntervalTicks, nameof(RunBlastIntervalTicks));
                stallTicks = Range(RunStallTicks, 1, MaxRunStallTicks, d.RunStallTicks, nameof(RunStallTicks));
                if (float.IsFinite(RunStallShare) && RunStallShare is > 0f and <= 1f) stallShare = RunStallShare;
                else Add($"{nameof(RunStallShare)} {RunStallShare} must be above 0 and at most 1; using {d.RunStallShare}");
                runBlast = blast.Sanitized("run blast", new TickWindow(0, blastInterval - 1), limits, out var blastProblems);
                found.AddRange(blastProblems.Select(line => $"{id} {line}"));
                // The run is free (no MP, no cooldown): its blasts never launch or pull enemies in.
                if (runBlast.Kind == AttackKind.Launcher)
                {
                    Add($"{nameof(RunBlast)} can't be a {AttackKind.Launcher}; using {AttackKind.Basic}");
                    runBlast = runBlast with { Kind = AttackKind.Basic };
                }
                if (runBlast.Mode == KnockbackMode.PullIn)
                {
                    Add($"{nameof(RunBlast)} can't pull in; using {KnockbackMode.Aside}");
                    runBlast = runBlast with { Mode = KnockbackMode.Aside };
                }
                // The freeze density search doesn't count the run's blasts, so they never freeze anyone.
                if (runBlast.HitStopTicks != 0)
                {
                    Add($"{nameof(RunBlast)} {nameof(SkillHit.HitStopTicks)} {runBlast.HitStopTicks} must be 0; using 0");
                    runBlast = runBlast with { HitStopTicks = 0 };
                }
            }
        }

        var cancelInto = new List<string>();
        foreach (var target in CancelInto ?? [])
        {
            if (string.IsNullOrWhiteSpace(target)) Add($"{nameof(CancelInto)} has an empty id; dropped");
            else if (target == id) Add($"{nameof(CancelInto)} lists the skill itself (it would cancel into itself); dropped");
            else if (cancelInto.Contains(target)) Add($"{nameof(CancelInto)} lists '{target}' twice; dropped");
            else cancelInto.Add(target);
        }

        var buff = Buff;
        if (buff is not null && role != SkillRole.Ultimate)
        {
            Add($"{nameof(Buff)} is only for an {SkillRole.Ultimate}; dropped");
            buff = null;
        }
        if (buff is not null)
        {
            buff = buff with
            {
                DamagePercent = Clamped(buff.DamagePercent, 0, UltimateBuff.MaxPercent, $"{nameof(Buff)} {nameof(UltimateBuff.DamagePercent)}"),
                DamageResistancePercent = Clamped(buff.DamageResistancePercent, 0, UltimateBuff.MaxResistancePercent,
                    $"{nameof(Buff)} {nameof(UltimateBuff.DamageResistancePercent)}"),
                DurationTicks = Clamped(buff.DurationTicks, 1, UltimateBuff.MaxDurationTicks, $"{nameof(Buff)} {nameof(UltimateBuff.DurationTicks)}"),
            };
            if (buff.DamagePercent == 0 && buff.DamageResistancePercent == 0)
            {
                Add($"{nameof(Buff)} changes nothing; dropped");
                buff = null;
            }
        }

        var maxRank = Range(MaxRank, 1, RankCap, d.MaxRank, nameof(MaxRank));
        var ranks = new List<SkillRank>();
        var rankList = Ranks ?? [];
        if (rankList.Count > maxRank - 1) Add($"{nameof(Ranks)} has {rankList.Count} entries, more than ranks 2-{maxRank}; dropping the rest");
        var hitsAtRank = baseHits.Count;
        for (var i = 0; i < Math.Min(rankList.Count, maxRank - 1); i++)
        {
            var r = rankList[i] ?? new SkillRank();
            var name = $"rank {i + 2}";
            var extra = Room(HitList(r.ExtraHits, $"{name} extra hit"), $"{name} extra hits:");
            hitRoom -= extra.Count;
            hitsAtRank += extra.Count;

            int? Value(int? value, int max, string field)
            {
                if (value is not { } v) return null;
                if (role == SkillRole.Ultimate && v != 0)
                {
                    Add($"{name} {field} {v} must be 0 for an ultimate; using 0");
                    return 0;
                }
                if (v >= 0 && v <= max) return v;
                Add($"{name} {field} {v} must be 0 to {max}; using the rank below's");
                return null;
            }

            var damage = (r.HitDamage ?? []).ToList();
            if (damage.Count > hitsAtRank)
            {
                Add($"{name} {nameof(SkillRank.HitDamage)} has {damage.Count} entries, more than its {hitsAtRank} hits; dropping the rest");
                damage = damage.Take(hitsAtRank).ToList();
            }
            for (var h = 0; h < damage.Count; h++)
            {
                if (damage[h] is not { } v || (v >= 0 && v <= SkillHit.MaxDamage)) continue;
                Add($"{name} {nameof(SkillRank.HitDamage)} hit {h + 1} {v} must be 0 to {SkillHit.MaxDamage}; using the rank below's");
                damage[h] = null;
            }
            ranks.Add(new SkillRank
            {
                MpCost = Value(r.MpCost, MaxMpCost, nameof(SkillRank.MpCost)),
                CooldownTicks = Value(r.CooldownTicks, MaxCooldownTicks, nameof(SkillRank.CooldownTicks)),
                HitDamage = damage,
                ExtraHits = extra,
            });
        }

        var milestones = new List<SkillMilestone>();
        var modifierIds = new HashSet<string>();
        foreach (var m in (Milestones ?? []).Where(m => m is not null).OrderBy(m => m.Rank))
        {
            if (m.Rank < 2 || m.Rank > maxRank)
            {
                Add($"milestone rank {m.Rank} must be 2 to {maxRank}; dropped");
                continue;
            }
            if (milestones.Any(x => x.Rank == m.Rank))
            {
                Add($"milestone rank {m.Rank} is listed twice; dropped");
                continue;
            }
            var options = (m.Options ?? []).Where(o => o is not null).ToList();
            if (options.Count != 2)
            {
                Add($"milestone rank {m.Rank} has {options.Count} modifiers, must have 2; dropped");
                continue;
            }
            var sanitized = options.Select(o => SanitizeModifier(o, $"milestone rank {m.Rank}", Add, HitList)).ToList();
            var duplicate = sanitized.FirstOrDefault(o => o.Id.Length > MaxIdLength || !ModifierIdPattern.IsMatch(o.Id) || modifierIds.Contains(o.Id) || sanitized.Count(x => x.Id == o.Id) > 1);
            if (duplicate is not null)
            {
                Add($"milestone rank {m.Rank} modifier id '{duplicate.Id}' must be unique in the skill and at most {MaxIdLength} lower case letters, digits and _ (not like r3 or h1); dropped");
                continue;
            }
            if (milestones.Count == limits.MaxMilestones)
            {
                Add($"milestone rank {m.Rank} goes past {limits.MaxMilestones} milestones per skill; dropped");
                continue;
            }
            foreach (var o in sanitized) modifierIds.Add(o.Id);
            sanitized = sanitized.Select(o => o with { ExtraHits = Room(o.ExtraHits, $"milestone rank {m.Rank} modifier '{o.Id}' extra hits:") }).ToList();
            hitRoom -= sanitized.Max(o => o.ExtraHits.Count);
            milestones.Add(new SkillMilestone { Rank = m.Rank, Options = sanitized });
        }

        if (role != SkillRole.Ultimate && cooldown < frames.TotalTicks)
        {
            Add($"{nameof(CooldownTicks)} {cooldown} is shorter than the skill's {frames.TotalTicks} ticks; using {frames.TotalTicks}");
            cooldown = frames.TotalTicks;
        }

        if (role != SkillRole.Ultimate)
        {
            // The shortest cooldown at each rank (every negative pick reached so far taken) must stay at least the skill's
            // length: that rank's own negative picks give way first, then the rank's cooldown is raised.
            var length = frames.TotalTicks;
            var rankCooldown = cooldown;
            var picks = 0;
            for (var rank = 2; rank <= maxRank; rank++)
            {
                if (rank - 2 < ranks.Count && ranks[rank - 2].CooldownTicks is { } own) rankCooldown = own;
                var mi = milestones.FindIndex(m => m.Rank == rank);
                var pickMin = mi >= 0 ? Math.Min(0, milestones[mi].Options.Min(o => o.CooldownTicks)) : 0;
                var deficit = length - (rankCooldown + picks + pickMin);
                if (deficit > 0 && pickMin < 0)
                {
                    var floor = pickMin + Math.Min(deficit, -pickMin);
                    milestones[mi] = milestones[mi] with
                    {
                        Options = milestones[mi].Options.Select(o =>
                        {
                            if (o.CooldownTicks >= floor) return o;
                            Add($"milestone rank {rank} modifier '{o.Id}' {nameof(SkillModifier.CooldownTicks)} {o.CooldownTicks} would take the cooldown under the skill's {length} ticks; using {floor}");
                            return o with { CooldownTicks = floor };
                        }).ToList(),
                    };
                    deficit -= floor - pickMin;
                    pickMin = floor;
                }
                if (deficit > 0)
                {
                    var raised = rankCooldown + deficit;
                    Add($"rank {rank} {nameof(SkillRank.CooldownTicks)} {rankCooldown} with the picks' {picks + pickMin} would take the cooldown under the skill's {length} ticks; using {raised}");
                    while (ranks.Count < rank - 1) ranks.Add(new SkillRank());
                    ranks[rank - 2] = ranks[rank - 2] with { CooldownTicks = raised };
                    rankCooldown = raised;
                }
                picks += pickMin;
            }
        }

        var result = new SkillData
        {
            Id = id,
            ClassId = classId,
            Section = Known(Section, d.Section, nameof(Section)),
            Role = role,
            Sequence = sequence,
            LongPress = longPress,
            StartsOn = startsOn,
            MpCost = mp,
            CooldownTicks = cooldown,
            Frames = frames,
            Hits = baseHits,
            CancelInto = cancelInto,
            CancelledByAttacks = attackCancels,
            MinDamageShare = minShare,
            HoversInAir = hovers,
            GuardWindow = guardWindow,
            PerfectGuardTicks = perfectGuard,
            SuperArmorWindow = Window(SuperArmorWindow, nameof(SuperArmorWindow)),
            SuperArmorResistance = resistance,
            KeepsSuperArmorWhenHalted = KeepsSuperArmorWhenHalted,
            InvulnerableWindow = Window(InvulnerableWindow, nameof(InvulnerableWindow)),
            Moves = moves,
            RunBlast = runBlast,
            RunBlastIntervalTicks = blastInterval,
            RunStallTicks = stallTicks,
            RunStallShare = stallShare,
            Buff = buff,
            Slottable = slottable,
            MaxRank = maxRank,
            Ranks = ranks,
            Milestones = milestones,
            Limits = limits,
        };

        if (result.PerfectGuardTicks > 0 && role != SkillRole.Ultimate)
        {
            // Q's perfect guard needs a fresh press; a skill's opens on every start, so its cooldown stands in for that wait.
            // Measured without the perfect window, whose use-time floor would hide a short data cooldown.
            var shortest = (result with { PerfectGuardTicks = 0 }).AllVariants().Min(v => v.CooldownTicks);
            if (shortest < limits.GuardFreshPressTicks)
            {
                Add($"{nameof(PerfectGuardTicks)} {result.PerfectGuardTicks} needs a cooldown of at least the Guard's {limits.GuardFreshPressTicks} fresh-press ticks at every rank and pick, but the shortest is {shortest}; using 0");
                result = result with { PerfectGuardTicks = 0 };
            }
        }

        problems = found;
        return result;
    }

    /// <summary>
    /// A Rare or Epic rune's <paramref name="change"/> to this (sanitized) skill made safe, with one line per fix in
    /// <paramref name="add"/> (prefixed by <paramref name="name"/>). A rune adds hits, raises the launch, pulls in and enlarges
    /// hitboxes only (plan assumption 12): damage, cooldown, MP and lunge changes are dropped (runes change those numbers through
    /// their stats), a lower launch is 0 and a smaller hitbox 1. Extra hits are kept live inside the skill's active ticks and its
    /// limits, and cut where the skill at its most hits (<see cref="MostHits"/>) would pass <see cref="SkillLimits.MaxHits"/>.
    /// </summary>
    public SkillModifier SanitizedRuneChange(SkillModifier change, string name, Action<string> add)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(add);
        var limits = Limits.Sanitized(out _);
        var active = ActiveTicks;
        IReadOnlyList<SkillHit> HitList(IReadOnlyList<SkillHit>? hits, string where)
        {
            var list = new List<SkillHit>();
            for (var i = 0; i < (hits ?? []).Count; i++)
            {
                list.Add((hits![i] ?? new SkillHit()).Sanitized($"{where} {i + 1}", active, limits, out var p));
                foreach (var line in p) add($"{name} {line}");
            }
            return list;
        }

        void Dropped(bool present, string field)
        {
            if (present) add($"{name} {field}: a rune changes its skill's numbers through its stats; dropped");
        }

        Dropped(change.DamagePercent != 0, nameof(SkillModifier.DamagePercent));
        Dropped(change.CooldownTicks != 0, nameof(SkillModifier.CooldownTicks));
        Dropped(change.MpCost != 0, nameof(SkillModifier.MpCost));
        if (change.LungeDistance != 0f) add($"{name} {nameof(SkillModifier.LungeDistance)} {change.LungeDistance}: a rune doesn't move the user; dropped");
        var clean = SanitizeModifier(change with { Id = "rune" }, name, add, HitList);
        if (clean.LaunchHeightFactorAdd < 0f)
        {
            add($"{name} {nameof(SkillModifier.LaunchHeightFactorAdd)} {clean.LaunchHeightFactorAdd} must not lower the launch; using 0");
            clean = clean with { LaunchHeightFactorAdd = 0f };
        }
        if (clean.HitboxScale < 1f)
        {
            add($"{name} {nameof(SkillModifier.HitboxScale)} {clean.HitboxScale} must not shrink the hitboxes; using 1");
            clean = clean with { HitboxScale = 1f };
        }
        var room = Math.Max(0, limits.MaxHits - (this with { Rune = null }).MostHits);
        if (clean.ExtraHits.Count > room)
        {
            add($"{name} {clean.ExtraHits.Count} extra hits take {Id} past {limits.MaxHits} hits per skill; keeping {room}");
            clean = clean with { ExtraHits = clean.ExtraHits.Take(room).ToList() };
        }
        clean = clean with { DamagePercent = 0, CooldownTicks = 0, MpCost = 0, LungeDistance = 0f };
        if (clean.ExtraHits.Count == 0 && clean.LaunchHeightFactorAdd == 0f && clean.PullIn is null && clean.HitboxScale == 1f)
            add($"{name} changes nothing");
        return clean;
    }

    /// <summary>
    /// A Mythic rune's <paramref name="variant"/> of this (sanitized) skill, sanitized with this skill's limits and carrying the
    /// rune (<see cref="Rune"/>, tag <paramref name="tag"/>), with one line per fix in <paramref name="add"/>. Null, with a
    /// line, when it isn't a variant of this skill: another id, class, section or role, another sequence or long press, another
    /// answer to whether it may sit in a skillbar slot or needs a held direction, other ranks or milestone picks (the
    /// player's picks must fit it), another start (ground or air), or other MP costs or cooldowns at any rank or pick. Never
    /// for a passive.
    /// </summary>
    public SkillData? SanitizedVariant(SkillData variant, string tag, string name, Action<string> add)
    {
        ArgumentNullException.ThrowIfNull(variant);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        ArgumentNullException.ThrowIfNull(add);
        var clean = (variant with { Rune = null }).Sanitized(out var problems, Limits);
        foreach (var line in problems) add($"{name} variant: {line}");

        string? Differs()
        {
            if (IsPassive) return $"{Id} is a passive, which never starts";
            if (clean.Id != Id) return $"its id '{clean.Id}' isn't '{Id}'";
            if (clean.ClassId != ClassId || clean.Section != Section) return "it belongs to another class or section";
            if (clean.Role != Role) return $"its role {clean.Role} isn't {Role}";
            if (!Equals(clean.Sequence, Sequence) || clean.LongPress != LongPress) return $"its sequence '{clean.Sequence}' isn't '{Sequence}'{(clean.LongPress != LongPress ? " (or its long press differs)" : "")}";
            if (clean.Slottable != Slottable) return $"{nameof(Slottable)} {clean.Slottable} isn't {Slottable}";
            if (clean.HasDirectedSequence != HasDirectedSequence) return "it differs in needing a held direction";
            if (clean.MaxRank != MaxRank) return $"{nameof(MaxRank)} {clean.MaxRank} isn't {MaxRank}";
            if (clean.StartsOn != StartsOn) return $"it starts {clean.StartsOn}, not {StartsOn}";
            // MP and cooldowns stay the skill's at every rank and pick, so a variant can't change how often or cheaply it is used.
            static string Costs(SkillData s) => $"{s.MpCost}/{s.CooldownTicks};"
                + string.Join(";", s.Ranks.Select(r => $"{r.MpCost}/{r.CooldownTicks}")) + "|"
                + string.Join(";", s.Milestones.OrderBy(m => m.Rank).SelectMany(m => m.Options).Select(o => $"{o.MpCost}/{o.CooldownTicks}"));
            static string Picks(SkillData s) => string.Join(";", s.Milestones.OrderBy(m => m.Rank).Select(m => $"{m.Rank}:{string.Join(",", m.Options.Select(o => o.Id))}"));
            if (Picks(clean) != Picks(this)) return $"its milestone picks ({Picks(clean)}) aren't the skill's ({Picks(this)})";
            if (Costs(clean) != Costs(this)) return $"its MP costs and cooldowns ({Costs(clean)}) aren't the skill's ({Costs(this)})";
            return null;
        }

        if (Differs() is { } why)
        {
            add($"{name} variant: {why}; refused");
            return null;
        }
        return clean with { Rune = new SkillRune(tag) };
    }

    /// <summary>
    /// A passive's copy: only its id, class, section, <see cref="MaxRank"/> and <see cref="Passive"/> effects count. Anything a
    /// skill that starts would use (a sequence, MP, a cooldown, hits, ranks, milestones, windows, moves, cancels) gets one
    /// line and is dropped; the frames are ignored and it is never slottable.
    /// </summary>
    private SkillData SanitizedPassive(string id, string classId, SkillSection section, SkillLimits limits, Action<string> add)
    {
        void Unused(bool present, string field)
        {
            if (present) add($"{field} is for a skill that starts, not a {SkillRole.Passive} one; dropped");
        }

        Unused(Sequence is not null, nameof(Sequence));
        Unused(LongPress, nameof(LongPress));
        Unused(MpCost != 0, nameof(MpCost));
        Unused(CooldownTicks != 0, nameof(CooldownTicks));
        Unused(Hits is { Count: > 0 }, nameof(Hits));
        Unused(CancelInto is { Count: > 0 }, nameof(CancelInto));
        Unused(CancelledByAttacks != SkillAttackCancels.None, nameof(CancelledByAttacks));
        Unused(HoversInAir, nameof(HoversInAir));
        Unused(GuardWindow is { IsEmpty: false }, nameof(GuardWindow));
        Unused(PerfectGuardTicks != 0, nameof(PerfectGuardTicks));
        Unused(SuperArmorWindow is { IsEmpty: false }, nameof(SuperArmorWindow));
        Unused(InvulnerableWindow is { IsEmpty: false }, nameof(InvulnerableWindow));
        Unused(Moves is { Count: > 0 }, nameof(Moves));
        Unused(RunBlast is not null, nameof(RunBlast));
        Unused(Ranks is { Count: > 0 }, $"{nameof(Ranks)} (a passive's ranks are {nameof(Passive)})");
        Unused(Milestones is { Count: > 0 }, nameof(Milestones));

        var maxRank = MaxRank;
        if (maxRank < 1 || maxRank > RankCap)
        {
            maxRank = new SkillData().MaxRank;
            add($"{nameof(MaxRank)} {MaxRank} must be 1 to {RankCap}; using {maxRank}");
        }
        var rows = Passive ?? [];
        if (rows.Count > maxRank) add($"{nameof(Passive)} has {rows.Count} entries, more than ranks 1-{maxRank}; dropping the rest");
        if (rows.Count > 0 && rows.Count < maxRank)
            add(rows.Count + 1 == maxRank
                ? $"rank {maxRank} has no {nameof(Passive)} entry; it repeats rank {rows.Count}'s"
                : $"ranks {rows.Count + 1}-{maxRank} have no {nameof(Passive)} entry; they repeat rank {rows.Count}'s");
        var passive = new List<PassiveEffects>();
        for (var i = 0; i < Math.Min(rows.Count, maxRank); i++)
        {
            if (rows[i] is not { } row)
            {
                add($"rank {i + 1} {nameof(Passive)} effects are missing; using the rank below's");
                passive.Add(i == 0 ? PassiveEffects.None : passive[i - 1]);
                continue;
            }
            passive.Add(row.Sanitized($"rank {i + 1}", add));
        }
        while (passive.Count > 0 && passive.Count < maxRank) passive.Add(passive[^1]);
        if (passive.All(p => p.IsNone)) add($"a {SkillRole.Passive} skill with no {nameof(Passive)} effects does nothing");

        return new SkillData
        {
            Id = id,
            ClassId = classId,
            Section = section,
            Role = SkillRole.Passive,
            MpCost = 0,
            CooldownTicks = 0,
            Frames = DefaultFrames.Sanitized(out _) with { Id = id },
            Slottable = false,
            MaxRank = maxRank,
            Passive = passive,
            Limits = limits,
        };
    }

    private static SkillModifier SanitizeModifier(SkillModifier o, string where, Action<string> add, Func<IReadOnlyList<SkillHit>?, string, IReadOnlyList<SkillHit>> hitList)
    {
        var name = $"{where} modifier '{o.Id}'";

        int Range(int value, int min, int max, string field)
        {
            if (value >= min && value <= max) return value;
            add($"{name} {field} {value} must be {min} to {max}; using 0");
            return 0;
        }

        float Finite(float value, float min, float max, float fallback, string field)
        {
            if (float.IsFinite(value) && value >= min && value <= max) return value;
            add($"{name} {field} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var factorSpan = AttackSpec.MaxLaunchHeightFactor - AttackSpec.MinLaunchHeightFactor;
        PullInChange? pull = o.PullIn;
        if (pull is not null)
        {
            var stop = Finite(pull.StopDistance, HitReaction.MinPullStopDistance, HitReaction.MaxPullStopDistance, HitReaction.MinPullStopDistance, $"{nameof(SkillModifier.PullIn)} {nameof(PullInChange.StopDistance)}");
            var distance = pull.Distance;
            if (!float.IsFinite(distance) || distance <= 0f)
            {
                // A 0 m pull would only wipe every hit's knockback.
                add($"{name} {nameof(SkillModifier.PullIn)} {nameof(PullInChange.Distance)} {distance} must be above 0; dropping the pull-in");
                pull = null;
            }
            else
            {
                if (distance > HitReaction.MaxKnockbackDistance)
                {
                    add($"{name} {nameof(SkillModifier.PullIn)} {nameof(PullInChange.Distance)} {distance} must be at most {HitReaction.MaxKnockbackDistance}; using {HitReaction.MaxKnockbackDistance}");
                    distance = HitReaction.MaxKnockbackDistance;
                }
                pull = new PullInChange(stop, distance);
            }
        }

        return new SkillModifier
        {
            Id = o.Id ?? "",
            DamagePercent = Range(o.DamagePercent, MinDamagePercent, MaxDamagePercent, nameof(SkillModifier.DamagePercent)),
            ExtraHits = hitList(o.ExtraHits, $"{name} extra hit"),
            LaunchHeightFactorAdd = Finite(o.LaunchHeightFactorAdd, -factorSpan, factorSpan, 0f, nameof(SkillModifier.LaunchHeightFactorAdd)),
            PullIn = pull,
            CooldownTicks = Range(o.CooldownTicks, -MaxCooldownTicks, MaxCooldownTicks, nameof(SkillModifier.CooldownTicks)),
            MpCost = Range(o.MpCost, -MaxMpCost, MaxMpCost, nameof(SkillModifier.MpCost)),
            HitboxScale = Finite(o.HitboxScale, MinHitboxScale, MaxHitboxScale, 1f, nameof(SkillModifier.HitboxScale)),
            LungeDistance = Finite(o.LungeDistance, -AttackData.MaxLungeDistance, AttackData.MaxLungeDistance, 0f, nameof(SkillModifier.LungeDistance)),
        };
    }
}
