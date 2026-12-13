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

    /// <summary><see cref="SkillInput.TryFireSequence"/> on this player's buffer at <see cref="Now"/>.</summary>
    public bool TryFireSequence(bool airborne, int maxAge, Func<ResolvedSkill, bool> allowed, out SkillPress press) =>
        Input.TryFireSequence(_buffer, Now, User, airborne, WrathFull, out press, maxAge, allowed);

    /// <summary>
    /// <see cref="SkillInput.ReadKey"/> on this player's buffer at <see cref="Now"/>, a key firing only when
    /// <paramref name="allowed"/> lets its skill start now; changes nothing.
    /// </summary>
    public SkillPress ReadKey(bool airborne, Func<ResolvedSkill, bool>? allowed = null) =>
        Input.ReadKey(_buffer, Now, _slotSkill, User, airborne, WrathFull, allowed);

    /// <summary><see cref="SkillInput.UseKey"/>: uses up the key press the motor acts on; a fallback keeps older keys still waiting to fire.</summary>
    public void UseKey(SkillPress press, bool airborne = false)
    {
        var now = Now;
        var wrathFull = WrathFull;
        SkillInput.UseKey(_buffer, press, c => Input.WouldFire(c, now, _slotSkill, User, airborne, wrathFull));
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
