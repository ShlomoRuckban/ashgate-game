namespace Ashgate.Online.Rooms;

/// <summary>
/// The spots around a room's entry that moved players are put on, so two bodies are never put on one spot (their push apart
/// could put one back outside, to be moved again). Spot 0 is the entry; then one <see cref="Spacing"/> to its right, one to its
/// left, two to its right and so on, up to <see cref="Count"/> spots, keeping only those inside the room's bounds.
/// </summary>
public sealed record EntrySpots
{
    /// <summary>The player's body is a 0.35 m capsule, so two bodies 1 m apart keep a 0.3 m gap (estimate).</summary>
    public const float DefaultSpacing = 1f;

    /// <summary>As many as the largest party data allows (8, twice the default 4), so each member can get its own spot.</summary>
    public const int DefaultCount = 8;

    /// <summary>Closer than two bodies' width, so spots would overlap.</summary>
    public const float MinSpacing = 0.7f;

    public const float MaxSpacing = 5f;

    public const int MaxCount = 32;

    public float Spacing { get; init; } = DefaultSpacing;

    public int Count { get; init; } = DefaultCount;

    /// <summary>Another body nearer a spot than this (on the ground, within <see cref="SameFloorHeight"/>) makes it taken.</summary>
    public float TakenDistance => Spacing * 0.75f;

    /// <summary>A body more than this above or below a spot is on another floor and doesn't take it.</summary>
    public const float SameFloorHeight = 1.5f;

    /// <summary>A copy with a non-finite or out-of-range value replaced by its default, one problem line each.</summary>
    public EntrySpots Sanitized(out List<string> problems)
    {
        problems = [];
        var spacing = Spacing;
        if (!float.IsFinite(spacing) || spacing < MinSpacing || spacing > MaxSpacing)
        {
            problems.Add($"{nameof(Spacing)} {spacing} must be {MinSpacing} to {MaxSpacing} m; using {DefaultSpacing}");
            spacing = DefaultSpacing;
        }
        var count = Count;
        if (count < 1 || count > MaxCount)
        {
            problems.Add($"{nameof(Count)} {count} must be 1 to {MaxCount}; using {DefaultCount}");
            count = DefaultCount;
        }
        return new EntrySpots { Spacing = spacing, Count = count };
    }

    /// <summary>Spot <paramref name="index"/>'s offset to the entry's right, in metres (negative: to its left).</summary>
    public float Offset(int index) => (index + 1) / 2 * Spacing * (index % 2 == 1 ? 1 : -1);
}
