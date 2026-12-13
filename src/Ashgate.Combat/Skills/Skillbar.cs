using Ashgate.Combat.Input;

namespace Ashgate.Combat.Skills;

public enum SkillbarResult
{
    Done,

    /// <summary>The slot isn't 1 to <see cref="Skillbar.SlotCount"/>.</summary>
    BadSlot,

    /// <summary>The player hasn't learned the skill.</summary>
    NotLearned,
}

/// <summary>What a skillbar slot shows on the HUD.</summary>
public enum SkillSlotStatus
{
    Empty,

    /// <summary>Lit. Also an ultimate whose Wrath gauge isn't full, and a skill that can't start where the player is.</summary>
    Ready,

    /// <summary>Dimmed, with <see cref="SkillSlotView.CooldownFraction"/> for the fill.</summary>
    CoolingDown,

    /// <summary>Dimmed: not enough MP for its cost.</summary>
    ShortMp,
}

/// <param name="Slot">1 to <see cref="Skillbar.SlotCount"/>.</param>
/// <param name="SkillId">Null when <see cref="Status"/> is <see cref="SkillSlotStatus.Empty"/>.</param>
/// <param name="CooldownFraction">1 on the cooldown's start tick down to 0 when ready; 0 unless cooling down.</param>
public readonly record struct SkillSlotView(int Slot, string? SkillId, SkillSlotStatus Status, float CooldownFraction)
{
    /// <summary>A slot dims only while its skill is cooling down or MP is short (design.md).</summary>
    public bool Dimmed => Status is SkillSlotStatus.CoolingDown or SkillSlotStatus.ShortMp;
}

/// <summary>
/// One player's skillbar: slots 1 to 9, the keys <see cref="CommandTranslator"/> reads. A slot holds one learned skill,
/// sequence or not, and a skill sits in at most one slot: assigning it to another slot moves it. Slots start empty.
/// </summary>
public sealed class Skillbar
{
    public const int SlotCount = CommandTranslator.SkillSlots;

    private readonly string?[] _slots = new string?[SlotCount];

    /// <summary>Goes up by one on every change, so the HUD can tell when to refresh.</summary>
    public int Revision { get; private set; }

    /// <summary>The skill id in <paramref name="slot"/>, or null for an empty slot or a slot outside 1 to <see cref="SlotCount"/>.</summary>
    public string? SkillAt(int slot) => IsSlot(slot) ? _slots[slot - 1] : null;

    /// <summary>The slot holding <paramref name="skillId"/>, or 0 when it isn't on the bar.</summary>
    public int SlotOf(string skillId)
    {
        if (skillId is null) return 0;
        var index = Array.IndexOf(_slots, skillId);
        return index < 0 ? 0 : index + 1;
    }

    /// <summary>
    /// Puts the learned <paramref name="skillId"/> in <paramref name="slot"/>. It leaves the slot it was in, and the skill
    /// that was in <paramref name="slot"/> leaves the bar.
    /// </summary>
    public SkillbarResult Assign(int slot, string skillId, SkillTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (!IsSlot(slot)) return SkillbarResult.BadSlot;
        if (!tree.IsLearned(skillId)) return SkillbarResult.NotLearned;
        if (_slots[slot - 1] == skillId) return SkillbarResult.Done;
        var old = SlotOf(skillId);
        if (old != 0) _slots[old - 1] = null;
        _slots[slot - 1] = skillId;
        Revision++;
        return SkillbarResult.Done;
    }

    /// <summary>Empties <paramref name="slot"/>; false when it was already empty or isn't a slot.</summary>
    public bool Clear(int slot)
    {
        if (SkillAt(slot) is null) return false;
        _slots[slot - 1] = null;
        Revision++;
        return true;
    }

    /// <summary>
    /// Empties every slot whose skill <paramref name="tree"/> no longer has learned, after a tree reset or anything else
    /// that unlearns skills. Returns the emptied slots in order.
    /// </summary>
    public IReadOnlyList<int> ClearUnlearned(SkillTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var cleared = new List<int>();
        for (var i = 0; i < SlotCount; i++)
        {
            if (_slots[i] is not { } id || tree.IsLearned(id)) continue;
            _slots[i] = null;
            cleared.Add(i + 1);
        }

        if (cleared.Count > 0) Revision++;
        return cleared;
    }

    /// <summary>
    /// What <paramref name="slot"/> shows: empty, ready, cooling down or MP short, from <see cref="SkillUser.CanFire"/>.
    /// Only its cooldown and MP refusals dim, so the place and the Wrath gauge never do (an ultimate's slot stays lit
    /// while the gauge fills). A skill <paramref name="tree"/> no longer has learned shows empty.
    /// </summary>
    public SkillSlotView View(int slot, SkillTree tree, SkillUser user)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(user);
        var id = SkillAt(slot);
        if (id is null || !tree.TryResolve(id, out var skill)) return new(slot, null, SkillSlotStatus.Empty, 0f);
        return user.CanFire(skill, airborne: false, wrathFull: false) switch
        {
            SkillRefusal.Cooldown => new(slot, id, SkillSlotStatus.CoolingDown, user.Cooldowns.FractionLeft(id)),
            SkillRefusal.ShortMp => new(slot, id, SkillSlotStatus.ShortMp, 0f),
            _ => new(slot, id, SkillSlotStatus.Ready, 0f),
        };
    }

    private static bool IsSlot(int slot) => slot is >= 1 and <= SlotCount;
}
