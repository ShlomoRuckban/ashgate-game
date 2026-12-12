namespace Ashgate.Combat.Enemies;

/// <summary>Which slots an enemy attacks with. Each class has its own cap per player; bosses use none.</summary>
public enum SlotClass
{
    Melee,
    Ranged,

    /// <summary>Never asks for a slot and may attack at any time (bosses).</summary>
    None,
}

/// <summary>
/// Who may attack whom: per player and per <see cref="SlotClass"/>, at most that class's cap of enemies hold an attack
/// slot (a slot covers winding up and swinging). Enemies that ask while every slot is taken wait in line, and a freed
/// slot goes to the one that has waited longest, so waiting enemies take turns. An enemy is in at most one line or slot
/// at a time. One instance is shared by every enemy that can reach the same players (a room). Ids are opaque.
/// </summary>
public sealed class AttackSlots
{
    /// <summary>The most slots per player and class data may set.</summary>
    public const int MaxSlotsPerPlayer = 16;

    public const int DefaultSlotsPerPlayer = 2;

    /// <summary>One, so with the melee two at most three enemies wind up or attack one player at once (M4 decision).</summary>
    public const int DefaultRangedSlotsPerPlayer = 1;

    private readonly Dictionary<(ulong Player, SlotClass Class), List<ulong>> _holders = [];
    private readonly Dictionary<(ulong Player, SlotClass Class), List<ulong>> _waiting = [];
    private readonly Dictionary<ulong, (ulong Player, SlotClass Class)> _lineOf = [];

    /// <param name="slotsPerPlayer">Melee slots per player, 1 to <see cref="MaxSlotsPerPlayer"/>; anything else becomes <see cref="DefaultSlotsPerPlayer"/> with a problem line.</param>
    /// <param name="rangedSlotsPerPlayer">Ranged slots per player, the same range; anything else becomes <see cref="DefaultRangedSlotsPerPlayer"/>.</param>
    public AttackSlots(int slotsPerPlayer = DefaultSlotsPerPlayer, int rangedSlotsPerPlayer = DefaultRangedSlotsPerPlayer)
    {
        var problems = new List<string>();
        int Cap(int value, int fallback, string name)
        {
            if (value >= 1 && value <= MaxSlotsPerPlayer) return value;
            problems.Add($"{name} {value} must be 1 to {MaxSlotsPerPlayer}; using {fallback}");
            return fallback;
        }
        SlotsPerPlayer = Cap(slotsPerPlayer, DefaultSlotsPerPlayer, nameof(SlotsPerPlayer));
        RangedSlotsPerPlayer = Cap(rangedSlotsPerPlayer, DefaultRangedSlotsPerPlayer, nameof(RangedSlotsPerPlayer));
        Problems = problems;
    }

    /// <summary>Melee slots per player.</summary>
    public int SlotsPerPlayer { get; }

    public int RangedSlotsPerPlayer { get; }

    /// <summary>What the constructor had to fix, for the caller to log.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The cap for <paramref name="slotClass"/> (0 for <see cref="SlotClass.None"/>).</summary>
    public int Cap(SlotClass slotClass) => slotClass switch
    {
        SlotClass.Melee => SlotsPerPlayer,
        SlotClass.Ranged => RangedSlotsPerPlayer,
        _ => 0,
    };

    /// <summary>
    /// Asks for a slot of <paramref name="slotClass"/> on <paramref name="player"/>: joins the back of that line unless
    /// already in it or holding one, and takes a slot if one is free and nobody waited longer. Asking for another player
    /// or class first leaves the old one. <see cref="SlotClass.None"/> always succeeds and registers nothing.
    /// Returns whether the enemy may attack <paramref name="player"/> now.
    /// </summary>
    public bool Request(ulong enemy, ulong player, SlotClass slotClass = SlotClass.Melee)
    {
        if (slotClass == SlotClass.None)
        {
            Release(enemy);
            return true;
        }
        var key = (player, slotClass);
        if (_lineOf.TryGetValue(enemy, out var current) && current != key) Release(enemy);
        if (Holds(enemy, player, slotClass)) return true;
        var line = Line(_waiting, key);
        if (!line.Contains(enemy)) line.Add(enemy);
        _lineOf[enemy] = key;
        Promote(key);
        return Holds(enemy, player, slotClass);
    }

    /// <summary>Whether <paramref name="enemy"/> holds a slot of <paramref name="slotClass"/> on <paramref name="player"/>.</summary>
    public bool Holds(ulong enemy, ulong player, SlotClass slotClass = SlotClass.Melee) =>
        _holders.TryGetValue((player, slotClass), out var h) && h.Contains(enemy);

    /// <summary>Whether <paramref name="enemy"/> holds a slot on anyone.</summary>
    public bool HoldsAny(ulong enemy) => _lineOf.TryGetValue(enemy, out var key) && _holders.TryGetValue(key, out var h) && h.Contains(enemy);

    /// <summary>Whether <paramref name="enemy"/> waits in a line.</summary>
    public bool IsWaiting(ulong enemy) => _lineOf.TryGetValue(enemy, out var key) && _waiting.TryGetValue(key, out var w) && w.Contains(enemy);

    /// <summary>Whether a slot of <paramref name="slotClass"/> on <paramref name="player"/> is free with nobody waiting for it.</summary>
    public bool HasFreeSlot(ulong player, SlotClass slotClass = SlotClass.Melee) =>
        slotClass == SlotClass.None || (Holders(player, slotClass).Count < Cap(slotClass) && Waiting(player, slotClass).Count == 0);

    /// <summary>The enemies holding a slot of <paramref name="slotClass"/> on <paramref name="player"/>, in the order they took it.</summary>
    public IReadOnlyList<ulong> Holders(ulong player, SlotClass slotClass = SlotClass.Melee) =>
        _holders.TryGetValue((player, slotClass), out var h) ? h : [];

    /// <summary>The enemies waiting for a slot of <paramref name="slotClass"/> on <paramref name="player"/>, longest first.</summary>
    public IReadOnlyList<ulong> Waiting(ulong player, SlotClass slotClass = SlotClass.Melee) =>
        _waiting.TryGetValue((player, slotClass), out var w) ? w : [];

    /// <summary>Gives back the enemy's slot, or leaves its line, and hands a freed slot to the next in line. Safe to call when it has neither.</summary>
    public void Release(ulong enemy)
    {
        if (!_lineOf.Remove(enemy, out var key)) return;
        if (_holders.TryGetValue(key, out var h)) h.Remove(enemy);
        if (_waiting.TryGetValue(key, out var w)) w.Remove(enemy);
        Promote(key);
    }

    private void Promote((ulong Player, SlotClass Class) key)
    {
        var holders = Line(_holders, key);
        var line = Line(_waiting, key);
        while (holders.Count < Cap(key.Class) && line.Count > 0)
        {
            holders.Add(line[0]);
            line.RemoveAt(0);
        }
    }

    private static List<ulong> Line(Dictionary<(ulong, SlotClass), List<ulong>> lines, (ulong, SlotClass) key)
    {
        if (!lines.TryGetValue(key, out var line)) lines[key] = line = [];
        return line;
    }
}
