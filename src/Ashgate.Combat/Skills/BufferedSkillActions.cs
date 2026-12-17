using Ashgate.Combat.Input;

namespace Ashgate.Combat.Skills;

/// <summary>
/// Where <see cref="Movement.CharacterMotor"/> gets one player's skill presses and resources from: the
/// <see cref="InputBuffer"/> the presses wait in, the player's <see cref="SkillInput"/> (sequences and keys), its
/// <see cref="SkillUser"/> (MP, cooldowns, air uses), the skillbar's slot lookup and the Wrath gauge. Set
/// <see cref="Now"/> to the character's current gameplay tick before each motor step.
/// </summary>
public sealed class BufferedSkillActions
{
    private static readonly Func<int, string?> NoSlots = static _ => null;

    private readonly InputBuffer _buffer;
    private readonly Func<int, string?> _slotSkill;
    private readonly Func<bool>? _wrathFull;

    /// <param name="slotSkill">The skill in a skillbar slot, or null for an empty one (<see cref="Skillbar.SkillAt"/>); without it every slot is empty.</param>
    /// <param name="launchSkillId">The launch skill (<c>S+LMB</c> on the ground): starting it also reports the launcher.</param>
    /// <param name="wrathFull">Whether the Wrath gauge is full (<c>WrathGauge.IsFull</c>); without it never.</param>
    /// <param name="movementSkillId">The class's movement skill (the Warrior's shield charge), which a long forward dodge on the ground becomes; without it none.</param>
    public BufferedSkillActions(InputBuffer buffer, SkillInput input, SkillUser user, Func<int, string?>? slotSkill = null, string? launchSkillId = null,
        Func<bool>? wrathFull = null, string? movementSkillId = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(user);
        _buffer = buffer;
        Input = input;
        User = user;
        _slotSkill = slotSkill ?? NoSlots;
        LaunchSkillId = launchSkillId;
        _wrathFull = wrathFull;
        MovementSkillId = movementSkillId;
    }

    public long Now { get; set; }

    public SkillInput Input { get; }

    public SkillUser User { get; }

    public string? LaunchSkillId { get; }

    public string? MovementSkillId { get; }

    public bool WrathFull => _wrathFull?.Invoke() ?? false;

    /// <summary>
    /// How many presses were used up without starting their skill (<see cref="SkillPressOutcome.Spent"/>: cooldown or short
    /// MP), plus a learned movement skill's long press refused for the same reasons (<see cref="CountRefusedLongPress"/>),
    /// so a HUD can show a "not ready" cue when it goes up.
    /// </summary>
    public int SpentPresses { get; private set; }

    /// <summary>The skill of the latest spent press, or null before the first.</summary>
    public string? LastSpentSkillId { get; private set; }

    /// <summary><see cref="SkillInput.TryFireSequence"/> on this player's buffer at <see cref="Now"/>; a spent sequence counts in <see cref="SpentPresses"/>.</summary>
    public bool TryFireSequence(bool airborne, int maxAge, Func<ResolvedSkill, bool> allowed, out SkillPress press)
    {
        var fired = Input.TryFireSequence(_buffer, Now, User, airborne, WrathFull, out press, maxAge, allowed);
        if (press.Outcome == SkillPressOutcome.Spent) CountSpent(press);
        return fired;
    }

    /// <summary>
    /// <see cref="SkillInput.ReadKey"/> on this player's buffer at <see cref="Now"/>, a key firing only when
    /// <paramref name="allowed"/> lets its skill start now; changes nothing.
    /// </summary>
    public SkillPress ReadKey(bool airborne, Func<ResolvedSkill, bool>? allowed = null) =>
        Input.ReadKey(_buffer, Now, _slotSkill, User, airborne, WrathFull, allowed);

    /// <summary><see cref="SkillInput.UseKey"/>: uses up the key press the motor acts on; a spent one counts in <see cref="SpentPresses"/>.</summary>
    public void UseKey(SkillPress press)
    {
        SkillInput.UseKey(_buffer, press);
        if (press.Outcome == SkillPressOutcome.Spent) CountSpent(press);
    }

    /// <summary>Counts a long press refused for its skill's cooldown or MP in <see cref="SpentPresses"/>; it uses nothing up.</summary>
    public void CountRefusedLongPress(SkillPress press)
    {
        if (press.Refusal.DimsSlot()) CountSpent(press);
    }

    private void CountSpent(SkillPress press)
    {
        SpentPresses++;
        LastSpentSkillId = press.SkillId;
    }

    /// <summary><see cref="SkillInput.UseKeysFor"/>: a sequence fired <paramref name="skillId"/>, so its waiting key presses go.</summary>
    public void UseKeysFor(string skillId) => SkillInput.UseKeysFor(_buffer, _slotSkill, skillId);

    /// <summary><see cref="SkillInput.TryFindLongPress(InputBuffer, long, InputCommand, bool, out LongPressCandidate)"/>: the long-press skill the click that just started an action may become.</summary>
    public bool TryFindLongPress(InputCommand click, bool airborne, out LongPressCandidate candidate) =>
        Input.TryFindLongPress(_buffer, Now, click, airborne, out candidate);

    /// <summary>The movement skill a dodge started on the ground by <paramref name="press"/> may become, when there is one and it is learned.</summary>
    public bool TryFindMovementLongPress(InputCommand press, out LongPressCandidate candidate)
    {
        candidate = default;
        return MovementSkillId is { } id && Input.TryLongPressFor(id, press, airborne: false, out candidate);
    }

    /// <summary><see cref="SkillInput.ReadLongPress"/>: whether <paramref name="candidate"/>'s skill can fire now; changes nothing.</summary>
    public SkillPress ReadLongPress(LongPressCandidate candidate, bool airborne) => Input.ReadLongPress(candidate, User, airborne, WrathFull);

    /// <summary>Uses up every waiting key press, wherever clicks are dropped.</summary>
    public void DropKeys() => SkillInput.DropKeys(_buffer);
}
