using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;

namespace Ashgate.Online.Requests;

/// <summary>
/// The server's own state of one player that requests act on: their items (in the server's <see cref="ItemSession"/>), level,
/// skill tree, skillbar and enhancement generator, plus what the server froze. <see cref="Revision"/> goes up once for each
/// request or level change that changed something, so the client can tell a new state from the one it has. Level changes
/// go through <see cref="AddExp"/> or <see cref="SetLevel"/>, which set the equipment's and rune board's level at once and
/// learn the kept skill rows the new level allows (<see cref="SkillTree.RestoreKept"/>); a
/// level changed straight on <see cref="Level"/> reaches them at the player's next request (<see cref="RequestHandler.Handle"/>).
/// </summary>
public sealed class ServerPlayer
{
    private readonly Dictionary<long, HashSet<FreezeReason>> _frozenItems = [];
    private readonly HashSet<FreezeReason> _frozen = [];
    private readonly Queue<long> _requestTicks = new();

    /// <exception cref="ArgumentException"><paramref name="bar"/> isn't built on <paramref name="tree"/>.</exception>
    public ServerPlayer(PlayerItems items, LevelProgress level, SkillTree tree, Skillbar bar, LootRng enhancement)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(enhancement);
        if (!ReferenceEquals(bar.Tree, tree)) throw new ArgumentException("the skillbar must be built on this player's tree", nameof(bar));
        Items = items;
        Level = level;
        Tree = tree;
        Bar = bar;
        Enhancement = enhancement;
        items.Inventory.NoMergeInto = IsReservedForThrow;
        SyncItemLevel();
    }

    public long PlayerId => Items.PlayerId;

    public PlayerItems Items { get; }

    /// <summary>Change it through <see cref="AddExp"/> and <see cref="SetLevel"/> so the items follow at once; a change made on it straight is caught up at the next request.</summary>
    public LevelProgress Level { get; }

    public SkillTree Tree { get; }

    public Skillbar Bar { get; }

    /// <summary>This player's enhancement generator (the server's, never the client's).</summary>
    public LootRng Enhancement { get; }

    /// <summary>
    /// Goes up by one for each request or level change that changed this player's state; 0 at the start. EXP gained straight on
    /// the shared <see cref="Level"/> within one level isn't counted (server EXP goes through <see cref="AddExp"/>, M8.6g).
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// Raises <see cref="Revision"/>. Whoever calls it sends the player the new item and skill state: the client answers a
    /// request only once it holds the state of the result's revision, so a raise with no state sent leaves every later answer waiting.
    /// </summary>
    internal void Changed() => Revision++;

    /// <summary>
    /// Adds EXP; any level gained reaches the equipment and the rune board at once. Returns the levels gained, or null when refused:
    /// the player is frozen for <see cref="FreezeReason.Leaving"/>, whose save is already taken, so the change would be lost.
    /// </summary>
    public int? AddExp(long amount)
    {
        if (_frozen.Contains(FreezeReason.Leaving)) return null;
        var before = (Level.Level, Level.Exp);
        var gained = Level.AddExp(amount);
        if ((Level.Level, Level.Exp) != before)
        {
            SyncItemLevel();
            Changed();
        }
        return gained;
    }

    /// <summary>
    /// Sets the level and EXP (<see cref="LevelProgress.SetLevel"/>); the equipment and the rune board take the new level at
    /// once. What else a lower level costs (the tree reset, the branch) stays with the caller, as the dev console's level command does.
    /// False when refused, as <see cref="AddExp"/> refuses.
    /// </summary>
    public bool SetLevel(int level, long exp)
    {
        if (_frozen.Contains(FreezeReason.Leaving)) return false;
        var before = (Level.Level, Level.Exp);
        Level.SetLevel(level, exp);
        if ((Level.Level, Level.Exp) == before) return true;
        SyncItemLevel();
        Changed();
        return true;
    }

    /// <summary>
    /// Catches up a level changed straight on the shared <see cref="LevelProgress"/>: gives the equipment and the rune board
    /// <see cref="Level"/>'s level if they don't have it yet, and learns the kept rows a level not restored at yet allows (other
    /// glue may have set the gear's level already). Raises <see cref="Revision"/> and returns true when either changed something.
    /// </summary>
    internal bool CatchUpItemLevel()
    {
        var gearBehind = Items.Equipment.Level != Level.Level || Items.RuneBoard.Level != Level.Level;
        if (!gearBehind && _restoredAt == Level.Level) return false;
        var tree = Tree.Revision;
        SyncItemLevel();
        if (!gearBehind && Tree.Revision == tree) return false;
        Changed();
        return true;
    }

    // The level the kept rows were last restored at.
    private int _restoredAt;

    private void SyncItemLevel()
    {
        Items.Equipment.SetLevel(Level.Level);
        Items.RuneBoard.SetLevel(Level.Level);
        RestoreKeptSkills();
        _restoredAt = Level.Level;
    }

    /// <summary>Learns the kept skill rows the level and the tree now allow, as stored (<see cref="SkillTree.RestoreKept"/>).</summary>
    internal void RestoreKeptSkills() => Tree.RestoreKept(Level.Level, Level.SkillPointsEarned);

    /// <summary>Freezes item <paramref name="itemId"/> for <paramref name="reason"/>: any request that would change it is refused.</summary>
    public void FreezeItem(long itemId, FreezeReason reason)
    {
        if (reason == FreezeReason.None) throw new ArgumentOutOfRangeException(nameof(reason), reason, "a freeze needs a reason");
        if (!_frozenItems.TryGetValue(itemId, out var reasons)) _frozenItems[itemId] = reasons = [];
        reasons.Add(reason);
    }

    /// <summary>Lifts <paramref name="reason"/>'s freeze on item <paramref name="itemId"/>; a freeze of another reason stays.</summary>
    public void ThawItem(long itemId, FreezeReason reason)
    {
        if (!_frozenItems.TryGetValue(itemId, out var reasons)) return;
        reasons.Remove(reason);
        if (reasons.Count == 0) _frozenItems.Remove(itemId);
    }

    /// <summary>Why item <paramref name="itemId"/> is frozen (the lowest reason when several hold), or <see cref="FreezeReason.None"/>.</summary>
    public FreezeReason ItemFreeze(long itemId) => _frozenItems.TryGetValue(itemId, out var reasons) ? reasons.Min() : FreezeReason.None;

    /// <summary>
    /// True when item <paramref name="itemId"/> is a thrown item's reserved bag slot (<see cref="FreezeReason.ThrownDrop"/>):
    /// nothing is added into it (<see cref="Inventory.NoMergeInto"/>), so it never blocks a pick-up or a chest of its kind.
    /// </summary>
    public bool IsReservedForThrow(long itemId) => _frozenItems.TryGetValue(itemId, out var reasons) && reasons.Contains(FreezeReason.ThrownDrop);

    /// <summary>The ids of every frozen item.</summary>
    public IReadOnlyCollection<long> FrozenItems => _frozenItems.Keys;

    /// <summary>Freezes the player for <paramref name="reason"/>: every request is refused until each reason is lifted.</summary>
    public void Freeze(FreezeReason reason)
    {
        if (reason == FreezeReason.None) throw new ArgumentOutOfRangeException(nameof(reason), reason, "a freeze needs a reason");
        _frozen.Add(reason);
    }

    /// <summary>Lifts <paramref name="reason"/>'s freeze on the player; a freeze of another reason stays.</summary>
    public void Thaw(FreezeReason reason) => _frozen.Remove(reason);

    /// <summary>Why the player is frozen (the lowest reason when several hold), or <see cref="FreezeReason.None"/>.</summary>
    public FreezeReason PlayerFreeze => _frozen.Count == 0 ? FreezeReason.None : _frozen.Min();

    /// <summary>
    /// Counts a request on <paramref name="tick"/> against at most <paramref name="perSecond"/> in any 60 ticks; false (not
    /// counted) when that many were already taken in the last 60 ticks. Holds at most <paramref name="perSecond"/> ticks.
    /// </summary>
    internal bool TakeRequest(long tick, int perSecond)
    {
        while (_requestTicks.Count > 0 && (_requestTicks.Count > perSecond || _requestTicks.Peek() <= tick - RequestLimits.WindowTicks))
            _requestTicks.Dequeue();
        if (_requestTicks.Count >= perSecond) return false;
        _requestTicks.Enqueue(tick);
        return true;
    }
}
