namespace Ashgate.Combat.Enemies;

/// <summary>
/// Who may attack whom: at most <see cref="SlotsPerPlayer"/> enemies hold an attack slot on the same player (a slot
/// covers winding up and swinging). Enemies that ask while every slot is taken wait in line, and a freed slot goes to
/// the one that has waited longest, so waiting enemies take turns. An enemy is in at most one line or slot at a time.
/// One instance is shared by every enemy that can reach the same players (a room). Ids are opaque.
/// </summary>
public sealed class AttackSlots
{
    /// <summary>The most slots per player data may set.</summary>
    public const int MaxSlotsPerPlayer = 16;

    public const int DefaultSlotsPerPlayer = 2;

    private readonly Dictionary<ulong, List<ulong>> _holders = [];
    private readonly Dictionary<ulong, List<ulong>> _waiting = [];
    private readonly Dictionary<ulong, ulong> _playerOf = [];

    /// <param name="slotsPerPlayer">1 to <see cref="MaxSlotsPerPlayer"/>; anything else becomes <see cref="DefaultSlotsPerPlayer"/> with a problem line.</param>
    public AttackSlots(int slotsPerPlayer = DefaultSlotsPerPlayer)
    {
        var problems = new List<string>();
        if (slotsPerPlayer < 1 || slotsPerPlayer > MaxSlotsPerPlayer)
        {
            problems.Add($"{nameof(SlotsPerPlayer)} {slotsPerPlayer} must be 1 to {MaxSlotsPerPlayer}; using {DefaultSlotsPerPlayer}");
            slotsPerPlayer = DefaultSlotsPerPlayer;
        }
        SlotsPerPlayer = slotsPerPlayer;
        Problems = problems;
    }

    public int SlotsPerPlayer { get; }

    /// <summary>What the constructor had to fix, for the caller to log.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>
    /// Asks for a slot on <paramref name="player"/>: joins the back of its line unless already in it or holding one,
    /// and takes a slot if one is free and nobody waited longer. Asking for another player first leaves the old one.
    /// Returns whether the enemy now holds a slot on <paramref name="player"/>.
    /// </summary>
    public bool Request(ulong enemy, ulong player)
    {
        if (_playerOf.TryGetValue(enemy, out var current) && current != player) Release(enemy);
        if (Holds(enemy, player)) return true;
        var line = Line(_waiting, player);
        if (!line.Contains(enemy)) line.Add(enemy);
        _playerOf[enemy] = player;
        Promote(player);
        return Holds(enemy, player);
    }

    /// <summary>Whether <paramref name="enemy"/> holds a slot on <paramref name="player"/>.</summary>
    public bool Holds(ulong enemy, ulong player) => _holders.TryGetValue(player, out var h) && h.Contains(enemy);

    /// <summary>Whether <paramref name="enemy"/> holds a slot on anyone.</summary>
    public bool HoldsAny(ulong enemy) => _playerOf.TryGetValue(enemy, out var p) && Holds(enemy, p);

    /// <summary>Whether <paramref name="enemy"/> waits in a line.</summary>
    public bool IsWaiting(ulong enemy) => _playerOf.TryGetValue(enemy, out var p) && _waiting.TryGetValue(p, out var w) && w.Contains(enemy);

    /// <summary>The enemies holding a slot on <paramref name="player"/>, in the order they took it.</summary>
    public IReadOnlyList<ulong> Holders(ulong player) => _holders.TryGetValue(player, out var h) ? h : [];

    /// <summary>The enemies waiting for a slot on <paramref name="player"/>, longest first.</summary>
    public IReadOnlyList<ulong> Waiting(ulong player) => _waiting.TryGetValue(player, out var w) ? w : [];

    /// <summary>Gives back the enemy's slot, or leaves its line, and hands a freed slot to the next in line. Safe to call when it has neither.</summary>
    public void Release(ulong enemy)
    {
        if (!_playerOf.Remove(enemy, out var player)) return;
        if (_holders.TryGetValue(player, out var h)) h.Remove(enemy);
        if (_waiting.TryGetValue(player, out var w)) w.Remove(enemy);
        Promote(player);
    }

    private void Promote(ulong player)
    {
        var holders = Line(_holders, player);
        var line = Line(_waiting, player);
        while (holders.Count < SlotsPerPlayer && line.Count > 0)
        {
            holders.Add(line[0]);
            line.RemoveAt(0);
        }
    }

    private static List<ulong> Line(Dictionary<ulong, List<ulong>> lines, ulong player)
    {
        if (!lines.TryGetValue(player, out var line)) lines[player] = line = [];
        return line;
    }
}
