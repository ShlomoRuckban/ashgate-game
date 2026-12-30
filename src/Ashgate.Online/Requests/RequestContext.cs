using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;

namespace Ashgate.Online.Requests;

/// <summary>
/// What the server knows about where the player is and what is going on, filled by the server from its own state for each
/// request, never from the request.
/// </summary>
/// <param name="Tick">The server's tick (the rate limit and a drop's landing tick).</param>
public sealed record RequestContext(long Tick)
{
    /// <summary>A dungeon run is going (from its start until its scene is left, the results included).</summary>
    public bool RunActive { get; init; }

    /// <summary>The player is in town, where nothing can be dropped.</summary>
    public bool InTown { get; init; }

    /// <summary>The player is in a networked dungeon: a drop is refused unless <see cref="Thrown"/> keeps it in a reserved slot.</summary>
    public bool InDungeon { get; init; }

    /// <summary>
    /// The floor's thrown items (plan assumption 17): when set, a drop stays in its bag slot, reserved and frozen, with a copy
    /// on the floor (<see cref="Loot.ThrownItems.Throw"/>). Null: today's drop, which takes the item out of the bag.
    /// </summary>
    public Loot.ThrownItems? Thrown { get; init; }

    /// <summary>
    /// The character's writes can't land (stopped, or waiting for good behind a blocked trade): no throw. Fill it from
    /// <see cref="Storage.CharacterSaves.CanGiveAway"/>, negated.
    /// </summary>
    public bool SavesBlocked { get; init; }

    /// <summary>The floor is about to be cleared (the run's end panel is open or the run failed), so a drop would be lost.</summary>
    public bool FloorClosing { get; init; }

    /// <summary>Where a drop would land; null when the scene has no ground loot.</summary>
    public DropSpot? Drop { get; init; }
}

/// <summary>
/// Where a dropped item lands: the scene's <see cref="Floor"/>, the player's <see cref="Feet"/> in the server's world and
/// the floor rectangle they stand in (<see cref="Area"/>, null when they stand on none).
/// </summary>
public sealed record DropSpot(GroundLoot Floor, Vector3 Feet, GroundBounds? Area);
