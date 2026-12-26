using System;
using System.Collections.Generic;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Enemies;
using Ashgate.Skills;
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
    // Keyed by the kind's file, so a kind loaded again (another scene, another instance) keeps its override; a kind with
    // no file is keyed by the object.
    private static readonly Dictionary<string, DropTable> DropOverrides = new(StringComparer.Ordinal);
    private static readonly Dictionary<EnemyKindData, DropTable> UnsavedDropOverrides = new(ReferenceEqualityComparer.Instance);
    private static DropTable? _chestOverride;
    private static bool _hasChestOverride;

    private static RuneSkills? _runeSkills;

    /// <summary>The session, made on the loaded item data and rune sets on first use.</summary>
    public static ItemSession Current => _current ??= new ItemSession(ItemLibrary.Current.Catalog, DrawSeed, ItemLibrary.Current.Sets);

    /// <summary>
    /// What each rune of the session's items does to its skill's hits: the loaded check, or the one <see cref="UseCatalog"/> made
    /// for its items.
    /// </summary>
    public static RuneSkills RuneSkills => _runeSkills ?? ItemLibrary.Current.RuneSkills;

    /// <summary>The items of <paramref name="playerId"/> (1 and up).</summary>
    public static PlayerItems For(long playerId) => Current.For(playerId);

    /// <summary>
    /// Sets the session seed, every player's enhancement seed and the next run's seed, once (<see cref="ItemSession.SetSeed"/>).
    /// </summary>
    public static void SetSeed(ulong seed) => Current.SetSeed(seed);

    /// <summary>
    /// A new, empty session on <paramref name="catalog"/> and <paramref name="sets"/> (null: the loaded sets), for scenarios that
    /// need test items; its runes are checked against the class's skills again (<see cref="RuneSkills"/>, whose problems the
    /// caller reads). Seeds set before are gone too, and table overrides are cleared (they were checked against the old items):
    /// set both after this.
    /// </summary>
    public static void UseCatalog(ItemCatalog catalog, RuneSetCatalog? sets = null)
    {
        ClearOverrides();
        sets ??= ItemLibrary.Current.Sets;
        _current = new ItemSession(catalog, DrawSeed, sets);
        _runeSkills = new RuneSkills(catalog, sets, SkillCatalog.Current.Skills);
    }

    /// <summary>
    /// Replaces <paramref name="kind"/>'s drop table for the session with <paramref name="table"/>, sanitized against the
    /// session's items (its lines pushed as warnings). Enemies of the kind roll it from then on, in every scene: a kind from a
    /// file is matched by its file path.
    /// </summary>
    public static void SetDrops(EnemyKindData kind, DropTable table)
    {
        var path = kind.ResourcePath ?? "";
        var sanitized = table.Sanitized(Current.Catalog, $"{(path.Length > 0 ? path : "enemy kind")} drops (session override)", out var problems);
        if (path.Length > 0) DropOverrides[path] = sanitized;
        else UnsavedDropOverrides[kind] = sanitized;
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
    public static DropTable DropsOf(EnemyKindData? kind)
    {
        if (kind is null) return ItemLibrary.Current.DropsOf(kind);
        var path = kind.ResourcePath ?? "";
        var found = path.Length > 0 ? DropOverrides.TryGetValue(path, out var table) : UnsavedDropOverrides.TryGetValue(kind, out table);
        return found ? table! : ItemLibrary.Current.DropsOf(kind);
    }

    /// <summary>A dungeon's chest table: the session's override, or <paramref name="data"/> as a chest table (null: none).</summary>
    public static DropTable? ChestTableOf(DropTableData? data) => _hasChestOverride ? _chestOverride : ItemLibrary.Current.ChestTableOf(data);

    /// <summary>
    /// One roll of <paramref name="kind"/>'s drop table (<see cref="DropsOf"/>) on the ground loot generator in use now: the
    /// running dungeon run's, or the session's outside a run.
    /// </summary>
    public static IReadOnlyList<LootDrop> RollDrops(EnemyKindData? kind) => DropsOf(kind).Roll(Current.GroundLoot, Current.Catalog);

    /// <summary>
    /// A new session holding only <paramref name="playerId"/>'s items as the game server sent them (<paramref name="items"/>,
    /// their ids kept: the ids start at <paramref name="nextId"/>), for display in the online world. Null, with the session
    /// left empty, when no save could have that shape (<paramref name="problem"/>).
    /// </summary>
    public static PlayerItems? UseServerItems(long playerId, StoredItems items, long nextId, Action<string> log, out string? problem)
    {
        Reset();
        Current.StartIds(nextId);
        return Current.TryLoad(playerId, items, log, out var loaded, out problem) ? loaded : null;
    }

    /// <summary>Forgets every player's items, the seeds and the overrides (a new session on the loaded items on next use).</summary>
    public static void Reset()
    {
        _current = null;
        _runeSkills = null;
        ClearOverrides();
    }

    private static void ClearOverrides()
    {
        DropOverrides.Clear();
        UnsavedDropOverrides.Clear();
        _chestOverride = null;
        _hasChestOverride = false;
    }

    /// <summary>64 bits from the global RNG (two draws).</summary>
    private static ulong DrawSeed() => ((ulong)GD.Randi() << 32) | GD.Randi();
}
