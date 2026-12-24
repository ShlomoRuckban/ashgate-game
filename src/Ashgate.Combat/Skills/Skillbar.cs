using Ashgate.Combat.Input;

namespace Ashgate.Combat.Skills;

public enum SkillbarResult
{
    Done,

    /// <summary>The slot isn't 1 to <see cref="Skillbar.SlotCount"/>.</summary>
    BadSlot,

    /// <summary>The player hasn't learned the skill.</summary>
    NotLearned,

    /// <summary>The skill can't sit in a slot (<see cref="SkillData.Slottable"/>: the side swing).</summary>
    NotSlottable,
}

/// <summary>What a skillbar slot shows on the HUD.</summary>
public enum SkillSlotStatus
{
    Empty,

    /// <summary>Lit. Also a skill that can't start where the player is.</summary>
    Ready,

    /// <summary>Dimmed, with <see cref="SkillSlotView.CooldownFraction"/> for the fill.</summary>
    CoolingDown,

    /// <summary>Dimmed: not enough MP for its cost.</summary>
    ShortMp,

    /// <summary>Dimmed: an ultimate while the Wrath gauge isn't full (design.md, Skills).</summary>
    WrathNotFull,
}

/// <param name="Slot">1 to <see cref="Skillbar.SlotCount"/>.</param>
/// <param name="SkillId">Null when <see cref="Status"/> is <see cref="SkillSlotStatus.Empty"/>.</param>
/// <param name="CooldownFraction">1 on the cooldown's start tick down to 0 when ready; 0 unless cooling down.</param>
public readonly record struct SkillSlotView(int Slot, string? SkillId, SkillSlotStatus Status, float CooldownFraction)
{
    /// <summary>A slot dims only while its skill is cooling down or MP is short, or an ultimate's Wrath gauge isn't full (design.md).</summary>
    public bool Dimmed => Status is SkillSlotStatus.CoolingDown or SkillSlotStatus.ShortMp or SkillSlotStatus.WrathNotFull;
}

/// <summary>
/// One player's skillbar over that player's <see cref="SkillTree"/>: slots 1 to 9, the keys <see cref="CommandTranslator"/>
/// reads. A slot holds one learned skill, sequence or not, and a skill sits in at most one slot: assigning it to another
/// slot moves it. Slots start empty. A skill the tree unlearns (a reset) leaves its slot before any member answers, also
/// when it was learned again since, so a stale slot can never show or fire.
/// </summary>
public sealed class Skillbar
{
    public const int SlotCount = CommandTranslator.SkillSlots;

    private readonly string?[] _slots = new string?[SlotCount];
    private readonly int[] _stamps = new int[SlotCount];
    private int _revision;
    private int _treeRevision;

    public Skillbar(SkillTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        Tree = tree;
        _treeRevision = tree.Revision;
    }

    public SkillTree Tree { get; }

    /// <summary>Goes up by one on every change, a tree reset clearing slots included, so the HUD can tell when to refresh.</summary>
    public int Revision
    {
        get
        {
            Sync();
            return _revision;
        }
    }

    /// <summary>The skill id in <paramref name="slot"/>, or null for an empty slot or a slot outside 1 to <see cref="SlotCount"/>.</summary>
    public string? SkillAt(int slot)
    {
        Sync();
        return IsSlot(slot) ? _slots[slot - 1] : null;
    }

    /// <summary>The slot holding <paramref name="skillId"/>, or 0 when it isn't on the bar.</summary>
    public int SlotOf(string skillId)
    {
        Sync();
        if (skillId is null) return 0;
        var index = Array.IndexOf(_slots, skillId);
        return index < 0 ? 0 : index + 1;
    }

    /// <summary>
    /// Puts the learned <paramref name="skillId"/> in <paramref name="slot"/>. It leaves the slot it was in, and the skill
    /// that was in <paramref name="slot"/> leaves the bar. A skill that isn't <see cref="SkillData.Slottable"/> is refused
    /// whether learned or not, and nothing changes.
    /// </summary>
    public SkillbarResult Assign(int slot, string skillId)
    {
        Sync();
        if (!IsSlot(slot)) return SkillbarResult.BadSlot;
        if (Tree.SkillOf(skillId) is { Slottable: false }) return SkillbarResult.NotSlottable;
        if (!Tree.IsLearned(skillId)) return SkillbarResult.NotLearned;
        if (_slots[slot - 1] == skillId) return SkillbarResult.Done;
        var old = SlotOf(skillId);
        if (old != 0) _slots[old - 1] = null;
        _slots[slot - 1] = skillId;
        _stamps[slot - 1] = Tree.LearnedStamp(skillId);
        _revision++;
        Assigned?.Invoke(slot, skillId);
        return SkillbarResult.Done;
    }

    /// <summary>Raised with the slot and the skill after <see cref="Assign"/> put a skill in a slot.</summary>
    public event Action<int, string>? Assigned;

    /// <summary>Empties <paramref name="slot"/>; false when it was already empty or isn't a slot.</summary>
    public bool Clear(int slot)
    {
        if (SkillAt(slot) is null) return false;
        _slots[slot - 1] = null;
        _revision++;
        return true;
    }

    /// <summary>
    /// What <paramref name="slot"/> shows: empty, ready, cooling down, MP short or (an ultimate) Wrath not full, from
    /// <see cref="SkillUser.CanFire"/> with <paramref name="wrathFull"/> (<c>WrathGauge.IsFull</c>). Those refusals dim; the
    /// place never does, so a slot shows the same on the ground and in the air.
    /// </summary>
    public SkillSlotView View(int slot, SkillUser user, bool wrathFull)
    {
        ArgumentNullException.ThrowIfNull(user);
        var id = SkillAt(slot);
        if (id is null || !Tree.TryResolve(id, out var skill)) return new(slot, null, SkillSlotStatus.Empty, 0f);
        return user.CanFire(skill, airborne: false, wrathFull) switch
        {
            SkillRefusal.Cooldown => new(slot, id, SkillSlotStatus.CoolingDown, user.Cooldowns.FractionLeft(id)),
            SkillRefusal.ShortMp => new(slot, id, SkillSlotStatus.ShortMp, 0f),
            SkillRefusal.WrathNotFull => new(slot, id, SkillSlotStatus.WrathNotFull, 0f),
            _ => new(slot, id, SkillSlotStatus.Ready, 0f),
        };
    }

    private void Sync()
    {
        if (Tree.Revision == _treeRevision) return;
        _treeRevision = Tree.Revision;
        var cleared = false;
        for (var i = 0; i < SlotCount; i++)
        {
            if (_slots[i] is not { } id || Tree.LearnedStamp(id) == _stamps[i]) continue;
            _slots[i] = null;
            cleared = true;
        }

        if (cleared) _revision++;
    }

    private static bool IsSlot(int slot) => slot is >= 1 and <= SlotCount;
}
