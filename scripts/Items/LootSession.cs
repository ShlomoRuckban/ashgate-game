using System.Collections.Generic;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Enemies;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// The session's items and loot generators (<see cref="ItemSession"/>), kept outside the player node, which each scene builds
/// anew, so inventory and equipment survive the switch between the test room and the dungeon. Keyed by the stable
/// <c>PlayerController.PlayerId</c> (1 and up). Seeds it draws come from the global RNG, which the scenario runner seeds; the
/// runner resets it before each scenario. Test hooks: <see cref="SetSeed"/> (also the dev console's <c>loot_seed</c>),
/// <see cref="SetDrops"/> and <see cref="SetChestTable"/> replace a drop table for the session, and
/// <see cref="UseCatalog"/> starts a session on another item list.
/// </summary>
public static class LootSession
{
    private static ItemSession? _current;
    private static readonly Dictionary<EnemyKindData, DropTable> DropOverrides = new(ReferenceEqualityComparer.Instance);
    private static DropTable? _chestOverride;
    private static bool _hasChestOverride;

    /// <summary>The session, made on the loaded item data on first use.</summary>
    public static ItemSession Current => _current ??= new ItemSession(ItemLibrary.Current.Catalog, DrawSeed);

    /// <summary>The items of <paramref name="playerId"/> (1 and up).</summary>
    public static PlayerItems For(long playerId) => Current.For(playerId);

    /// <summary>
    /// Sets the session seed, every player's enhancement seed and the next run's seed, once (<see cref="ItemSession.SetSeed"/>).
    /// </summary>
    public static void SetSeed(ulong seed) => Current.SetSeed(seed);

    /// <summary>A new, empty session on <paramref name="catalog"/> (scenarios that need test items); table overrides are kept.</summary>
    public static void UseCatalog(ItemCatalog catalog) => _current = new ItemSession(catalog, DrawSeed);

    /// <summary>
    /// Replaces <paramref name="kind"/>'s drop table for the session with <paramref name="table"/>, sanitized against the
    /// session's items (its lines pushed as warnings). Enemies of the kind roll it from then on.
    /// </summary>
    public static void SetDrops(EnemyKindData kind, DropTable table)
    {
        var name = $"{(kind.ResourcePath.Length > 0 ? kind.ResourcePath : "enemy kind")} drops (session override)";
        DropOverrides[kind] = table.Sanitized(Current.Catalog, name, out var problems);
        foreach (var line in problems) GD.PushWarning($"[items] {line}");
    }

    /// <summary>
    /// Replaces every dungeon's chest table for the session with <paramref name="table"/> as a chest table
    /// (<see cref="RunChests.TrySanitizeTable"/>; a refused one, or null, gives no chest table).
    /// </summary>
    public static void SetChestTable(DropTable? table)
    {
        _hasChestOverride = true;
        _chestOverride = null;
        if (table is null) return;
        if (RunChests.TrySanitizeTable(table, Current.Catalog, "chest table (session override)", out var chest, out var problems)) _chestOverride = chest;
        foreach (var line in problems) GD.PushWarning($"[items] {line}");
    }

    /// <summary><paramref name="kind"/>'s drop table: the session's override, or the loaded one (none drops nothing).</summary>
    public static DropTable DropsOf(EnemyKindData? kind) =>
        kind is not null && DropOverrides.TryGetValue(kind, out var table) ? table : ItemLibrary.Current.DropsOf(kind);

    /// <summary>A dungeon's chest table: the session's override, or <paramref name="data"/> as a chest table (null: none).</summary>
    public static DropTable? ChestTableOf(DropTableData? data) => _hasChestOverride ? _chestOverride : ItemLibrary.Current.ChestTableOf(data);

    /// <summary>
    /// One roll of <paramref name="kind"/>'s drop table (<see cref="DropsOf"/>) on the ground loot generator in use now: the
    /// running dungeon run's, or the session's outside a run.
    /// </summary>
    public static IReadOnlyList<LootDrop> RollDrops(EnemyKindData? kind) => DropsOf(kind).Roll(Current.GroundLoot, Current.Catalog);

    /// <summary>Forgets every player's items, the seeds and the overrides (a new session on the loaded items on next use).</summary>
    public static void Reset()
    {
        _current = null;
        DropOverrides.Clear();
        _chestOverride = null;
        _hasChestOverride = false;
    }

    /// <summary>64 bits from the global RNG (two draws).</summary>
    private static ulong DrawSeed() => ((ulong)GD.Randi() << 32) | GD.Randi();
}
