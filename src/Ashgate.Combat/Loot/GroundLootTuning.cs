namespace Ashgate.Combat.Loot;

/// <summary>
/// Ground loot numbers (M6 plan, assumption 9): how far a player reaches to pick up, and how drops from one death spread.
/// Distances in metres; the defaults are estimates, unmeasured. <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record GroundLootTuning
{
    /// <summary>Highest <see cref="PickupRange"/>, <see cref="PickupHeight"/> and <see cref="ScatterRadius"/>.</summary>
    public const float MaxDistance = 20f;

    /// <summary>Lowest and highest <see cref="ScatterStep"/>.</summary>
    public const float MinScatterStep = 0.01f, MaxScatterStep = 1f;

    /// <summary>Farthest a drop can be from the player, measured horizontally, and still be picked up.</summary>
    public float PickupRange { get; init; } = 2f;

    /// <summary>Largest height difference between the player and a drop they can pick up.</summary>
    public float PickupHeight { get; init; } = 1.5f;

    /// <summary>Farthest a drop lands from the death point, horizontally.</summary>
    public float ScatterRadius { get; init; } = 1.5f;

    /// <summary>Drops land on a grid of this spacing around the death point, so placing them needs no trigonometry.</summary>
    public float ScatterStep { get; init; } = 0.05f;

    /// <summary>Highest <see cref="MaxFloorDrops"/>.</summary>
    public const int MaxFloorDropsLimit = 10_000;

    /// <summary>
    /// Most drops on one floor before dropping from the inventory is refused (kill drops always land), so a player can't flood
    /// the floor by throwing a stack one item at a time.
    /// </summary>
    public int MaxFloorDrops { get; init; } = 64;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public GroundLootTuning Sanitized(out List<string> problems)
    {
        var d = new GroundLootTuning();
        var found = new List<string>();

        float Range(float value, float min, float max, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var result = new GroundLootTuning
        {
            PickupRange = Range(PickupRange, 0f, MaxDistance, d.PickupRange, nameof(PickupRange)),
            PickupHeight = Range(PickupHeight, 0f, MaxDistance, d.PickupHeight, nameof(PickupHeight)),
            ScatterRadius = Range(ScatterRadius, 0f, MaxDistance, d.ScatterRadius, nameof(ScatterRadius)),
            ScatterStep = Range(ScatterStep, MinScatterStep, MaxScatterStep, d.ScatterStep, nameof(ScatterStep)),
            MaxFloorDrops = MaxFloorDrops is >= 1 and <= MaxFloorDropsLimit ? MaxFloorDrops : FixCount(),
        };
        int FixCount()
        {
            found.Add($"{nameof(MaxFloorDrops)} {MaxFloorDrops} must be 1 to {MaxFloorDropsLimit}; using {d.MaxFloorDrops}");
            return d.MaxFloorDrops;
        }
        problems = found;
        return found.Count == 0 ? this : result;
    }
}
