using Ashgate.Combat.Input;

namespace Ashgate.Combat.Skills;

/// <summary>What a skill press asks the motor to do.</summary>
public enum SkillPressOutcome
{
    /// <summary>Nothing fires. A sequence's presses stay for basic attacks (or the slam); a key press stays in the buffer.</summary>
    None,

    /// <summary>Start <see cref="SkillPress.Skill"/> now.</summary>
    Fire,

    /// <summary>
    /// The skill is on cooldown or short of MP where it could otherwise start (<see cref="SkillUser.FallsBack"/>): a
    /// sequence's presses stay for basic attacks; a key press becomes <see cref="SkillPress.FallbackClick"/> (<see cref="SkillInput.UseKey"/>).
    /// </summary>
    FallBack,
}

/// <summary>
/// The answer to one skill input check. <see cref="Press"/> is the sequence's last press or the key press; for a skill
/// whose long-press step names a side (the side swing), its <see cref="InputCommand.Direction"/> is the side to swing to.
/// <see cref="SkillId"/> is null when nothing matched or the key's slot is empty; <see cref="Skill"/> is null when that
/// skill isn't learned.
/// </summary>
public readonly record struct SkillPress(SkillPressOutcome Outcome, InputCommand Press, string? SkillId, ResolvedSkill? Skill, SkillRefusal Refusal)
{
    /// <summary>The LMB click a key press becomes on <see cref="SkillPressOutcome.FallBack"/>, from the key's own tick.</summary>
    public InputCommand FallbackClick => Press with { Kind = CommandKind.AttackLeft, Slot = 0 };
}

/// <summary>A press that may become <see cref="SkillId"/> if its button and direction are still held at the long-press threshold.</summary>
public readonly record struct LongPressCandidate(string SkillId, InputCommand Press);

/// <summary>
/// Turns one player's presses into "start skill X" or "fall back" for the motor (design.md, Skills). Sequence skills
/// fire through <see cref="SequenceMatcher{TId}.TryFire"/>; skillbar keys fire the skill in their slot. Both take the
/// skill from the same resolver and check it with <see cref="SkillUser.CanFire"/>, so a skill fired either way has the
/// same rank, cost and cooldown. A sequence whose last step is a long press never fires on a tap: it is reported as a
/// <see cref="LongPressCandidate"/> instead. The motor starts the skill (<see cref="SkillUser.TryStart"/>) on the tick a
/// press fires. Ticks are the owner's gameplay ticks; a press also expires when the buffer's own window ends.
/// </summary>
public sealed class SkillInput
{
    private readonly Func<string, ResolvedSkill?> _resolve;
    private readonly SequenceMatcher<string> _taps;
    private readonly List<(string Id, InputSequence Sequence)> _longPresses = [];

    /// <param name="skills">The class's sanitized skills; those with a sequence take part.</param>
    /// <param name="resolve">The player's learned skill at its current rank and picks, or null when not learned (<see cref="SkillTree.TryResolve"/>).</param>
    /// <param name="tuning">Sanitized here; the fixes are in <see cref="Problems"/>.</param>
    public SkillInput(IEnumerable<SkillData> skills, Func<string, ResolvedSkill?> resolve, SkillInputTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(tuning);
        _resolve = resolve;
        Tuning = tuning.Sanitized(out var problems);

        var kept = new List<SkillData>();
        foreach (var skill in skills)
        {
            if (skill?.Sequence is null) continue;
            if (kept.Find(k => k.Id == skill.Id) is not null)
            {
                problems.Add($"{skill.Id}: listed twice; the first one keeps the sequence");
                continue;
            }
            if (kept.Find(k => Overlaps(k, skill)) is { } other)
            {
                problems.Add($"{skill.Id}: sequence '{skill.Sequence}' is already {other.Id}'s; refused");
                continue;
            }
            kept.Add(skill);
        }
        _taps = new(kept.Where(s => !s.LongPress).Select(s => new KeyValuePair<string, InputSequence>(s.Id, s.Sequence!)));
        foreach (var s in kept.Where(s => s.LongPress)) _longPresses.Add((s.Id, s.Sequence!));
        Problems = problems;
    }

    public SkillInputTuning Tuning { get; }

    /// <summary>Tuning fixes and refused sequences, one line each.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>
    /// Fires the sequence skill the buffer's chain completes at <paramref name="now"/> if its last press is unconsumed,
    /// at most <see cref="SkillInputTuning.BufferTicks"/> old, and the skill can fire here (the ground or air rule is
    /// part of the match). Firing ends the chain (<see cref="InputBuffer.EndChain"/>). Otherwise the buffer is untouched,
    /// so the presses fall back to basic attacks, and <paramref name="result"/> says why the best match didn't fire.
    /// Firing uses the presses up, so the motor calls this only on a tick a skill may start, as for the launcher today.
    /// <paramref name="maxAge"/> lowers the age limit (the motor passes the ticks since the feet touched the floor, so a
    /// press made in the air never fires a skill on the ground); <paramref name="allowed"/> is the motor's own check
    /// (a running skill may cancel only into its <see cref="SkillData.CancelInto"/> skills). A skill it refuses doesn't fire,
    /// and its presses stay, as for any other refusal.
    /// </summary>
    public bool TryFireSequence(InputBuffer buffer, long now, SkillUser user, bool airborne, bool wrathFull, out SkillPress result,
        int maxAge = int.MaxValue, Func<ResolvedSkill, bool>? allowed = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(user);
        result = default;
        if (buffer.NewestIsConsumed) return false;
        var chain = buffer.Chain(now);
        if (chain.Count == 0 || now - chain[^1].Tick > Math.Min(Tuning.BufferTicks, maxAge)) return false;
        var press = chain[^1];

        if (_taps.TryFire(buffer, now, id => _resolve(id) is { } s && user.CanFire(s, airborne, wrathFull) == SkillRefusal.None && (allowed?.Invoke(s) ?? true),
                out var fired))
        {
            result = new(SkillPressOutcome.Fire, press, fired, _resolve(fired), SkillRefusal.None);
            return true;
        }
        if (_taps.TryMatch(chain, out var best))
        {
            var skill = _resolve(best);
            var outcome = user.FallsBack(skill, airborne, wrathFull) ? SkillPressOutcome.FallBack : SkillPressOutcome.None;
            result = new(outcome, press, best, skill, user.CanFire(skill, airborne, wrathFull));
        }
        return false;
    }

    /// <summary>
    /// Checks the unconsumed skillbar key presses at most <see cref="SkillInputTuning.BufferTicks"/> old, for the skill
    /// <paramref name="slotSkill"/> gives for each one's slot (null for an empty slot): the newest that would fire or fall
    /// back decides, so a newer key that does nothing (an empty slot, a ground skill in the air) doesn't hide an older one
    /// that can act. With none, the result is the newest press's <see cref="SkillPressOutcome.None"/>. Changes nothing, so the motor can
    /// read keys on every tick and call <see cref="UseKey"/> only on the tick it starts the skill or takes the fallback
    /// click; until then the press waits like any buffered press.
    /// <list type="bullet">
    /// <item><see cref="SkillPressOutcome.Fire"/>: the skill can start now.</item>
    /// <item><see cref="SkillPressOutcome.FallBack"/>: cooldown or short MP where the skill could start; the press counts
    /// as <see cref="SkillPress.FallbackClick"/>.</item>
    /// <item><see cref="SkillPressOutcome.None"/>: no press, an empty slot, any other refusal, or the side swing with
    /// neither A nor D held.</item>
    /// </list>
    /// </summary>
    public SkillPress ReadKey(InputBuffer buffer, long now, Func<int, string?> slotSkill, SkillUser user, bool airborne, bool wrathFull)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(slotSkill);
        ArgumentNullException.ThrowIfNull(user);
        var maxAge = Tuning.BufferTicks;
        SkillPress newest = default;
        var seen = false;
        SkillPress acting = default;
        var found = buffer.TryPeekNewest(now, c =>
        {
            if (c.Kind != CommandKind.Skill || now - c.Tick > maxAge) return false;
            var read = Read(c, slotSkill, user, airborne, wrathFull);
            if (!seen) newest = read;
            seen = true;
            if (read.Outcome == SkillPressOutcome.None) return false;
            acting = read;
            return true;
        }, out _);
        return found ? acting : newest;
    }

    private SkillPress Read(InputCommand press, Func<int, string?> slotSkill, SkillUser user, bool airborne, bool wrathFull)
    {
        var id = slotSkill(press.Slot);
        if (id is null) return new(SkillPressOutcome.None, press, null, null, SkillRefusal.NotLearned);
        var skill = _resolve(id);
        var refusal = user.CanFire(skill, airborne, wrathFull);
        if (skill is not null && !HoldsSide(skill.Data, press.Direction)) return new(SkillPressOutcome.None, press, id, skill, refusal);

        var outcome = refusal == SkillRefusal.None ? SkillPressOutcome.Fire
            : user.FallsBack(skill, airborne, wrathFull) ? SkillPressOutcome.FallBack
            : SkillPressOutcome.None;
        return new(outcome, press, id, skill, refusal);
    }

    /// <summary>
    /// Uses up a key press <see cref="ReadKey"/> returned, on the tick the motor acts on it: the press and every older key
    /// press, and for <see cref="SkillPressOutcome.Fire"/> also every attack click pressed up to now, as a fired sequence
    /// does. Does nothing for <see cref="SkillPressOutcome.None"/>.
    /// </summary>
    public static void UseKey(InputBuffer buffer, SkillPress press)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (press.Outcome == SkillPressOutcome.None) return;
        var pressTick = press.Press.Tick;
        buffer.ConsumeAll(c => c.Kind == CommandKind.Skill && c.Tick <= pressTick);
        if (press.Outcome == SkillPressOutcome.Fire) buffer.EndChain(0);
    }

    /// <summary>
    /// Uses up every waiting key press whose slot holds <paramref name="skillId"/>; called when a sequence fires that skill,
    /// so mashing its sequence and its key together doesn't leave the key to fall back to a stray LMB click.
    /// </summary>
    public static void UseKeysFor(InputBuffer buffer, Func<int, string?> slotSkill, string skillId)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(slotSkill);
        buffer.ConsumeAll(c => c.Kind == CommandKind.Skill && slotSkill(c.Slot) == skillId);
    }

    /// <summary>Uses up every skillbar key press not used yet, whatever its age: wherever clicks are dropped, keys are too.</summary>
    public static void DropKeys(InputBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        buffer.ConsumeAll(c => c.Kind == CommandKind.Skill);
    }

    /// <summary>
    /// The long-press skill whose sequence <paramref name="chain"/> (oldest first, ending with the press that just
    /// started an action) completes, if it is learned and may start where the player is. A long-press step that names A
    /// or D accepts either side; the press's direction is the side. Cooldown and MP are checked at the threshold
    /// (<see cref="SkillUser.CanFire"/>), not here. Changes nothing.
    /// </summary>
    public bool TryFindLongPress(IReadOnlyList<InputCommand> chain, bool airborne, out LongPressCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(chain);
        candidate = default;
        if (chain.Count == 0) return false;
        foreach (var (id, sequence) in _longPresses)
        {
            if (!MatchesLongPress(sequence, chain) || _resolve(id) is not { } skill || !StartsHere(skill.Data.StartsOn, airborne)) continue;
            candidate = new(id, chain[^1]);
            return true;
        }
        return false;
    }

    private static bool StartsHere(SkillStart start, bool airborne) => start switch
    {
        SkillStart.Ground => !airborne,
        SkillStart.Air => airborne,
        _ => true,
    };

    private static bool IsSide(Direction? d) => d is Direction.Left or Direction.Right;

    private static bool MatchesLongPress(InputSequence sequence, IReadOnlyList<InputCommand> chain) =>
        sequence.MatchesEndOf(chain) || IsSide(sequence.Steps[^1].Direction) && Mirrored(sequence).MatchesEndOf(chain);

    // From a key only a side long press needs a held direction (A or D); any other goes along the camera (plan assumption 5).
    private static bool HoldsSide(SkillData data, Direction held) =>
        !data.LongPress || data.Sequence is null || !IsSide(data.Sequence.Steps[^1].Direction) || IsSide(held);

    private static InputSequence Mirrored(InputSequence sequence)
    {
        var steps = sequence.Steps.ToArray();
        var last = steps[^1];
        steps[^1] = last with { Direction = last.Direction == Direction.Left ? Direction.Right : Direction.Left };
        return new InputSequence(steps);
    }

    // Two skills can't share a sequence; a long-press step on A or D also takes D or A.
    private static bool Overlaps(SkillData a, SkillData b) =>
        a.Sequence!.Equals(b.Sequence)
        || a.LongPress && IsSide(a.Sequence.Steps[^1].Direction) && Mirrored(a.Sequence).Equals(b.Sequence)
        || b.LongPress && IsSide(b.Sequence!.Steps[^1].Direction) && Mirrored(b.Sequence).Equals(a.Sequence);
}
