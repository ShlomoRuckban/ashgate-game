using Ashgate.Combat.Items;

namespace Ashgate.Combat.Loot;

/// <summary>A colour as red, green and blue, each 0 to 1.</summary>
public readonly record struct RgbColor(float R, float G, float B)
{
    public bool IsValid => InUnit(R) && InUnit(G) && InUnit(B);

    private static bool InUnit(float v) => float.IsFinite(v) && v >= 0f && v <= 1f;
}

/// <summary>
/// How ground drops look and are cued (M6 plan, assumptions 2 and 9): each rarity's beam colour and height, the drop's size
/// (also the margin its scatter area is moved in from walls and pillars), and how long the pick-up line stays on the HUD.
/// Placeholder values (PROVENANCE.md). <see cref="Sanitized"/> replaces bad values with one line each.
/// </summary>
public sealed record DropLook
{
    public const float MinDropRadius = 0.05f, MaxDropRadius = 1f;
    public const float MinBeamHeight = 0.1f, MaxBeamHeight = 20f;
    public const int MaxCueTicks = 600;
    public const float MinBeamRadius = 0.005f, MaxBeamRadius = 0.5f;
    public const float MaxItemGlow = 16f;

    public static readonly int RarityCount = Enum.GetValues<Rarity>().Length;

    /// <summary>Half the drop's width in metres: its look, and the margin its scatter area keeps from walls and blocked areas.</summary>
    public float DropRadius { get; init; } = 0.25f;

    /// <summary>Beam height in metres, entry i for <see cref="Rarity"/> i, lowest first.</summary>
    public IReadOnlyList<float> BeamHeights { get; init; } = [1.5f, 2f, 2.75f, 3.5f, 5f];

    /// <summary>Beam colour, entry i for <see cref="Rarity"/> i (placeholders: grey, green, blue, purple, orange).</summary>
    public IReadOnlyList<RgbColor> BeamColors { get; init; } =
    [
        new(0.8f, 0.8f, 0.8f),
        new(0.3f, 0.9f, 0.35f),
        new(0.3f, 0.55f, 1f),
        new(0.7f, 0.35f, 1f),
        new(1f, 0.55f, 0.1f),
    ];

    /// <summary>Beam radius in metres (0.04: a beam 0.08 m wide).</summary>
    public float BeamRadius { get; init; } = 0.04f;

    /// <summary>Beam opacity, 0 (invisible) to 1 (opaque).</summary>
    public float BeamAlpha { get; init; } = 0.55f;

    /// <summary>How brightly the drop's box glows in its rarity's colour (emission energy, 0: no glow).</summary>
    public float ItemGlow { get; init; } = 0.4f;

    /// <summary>Physics ticks the "picked up" or "Inventory full" line stays on the HUD.</summary>
    public int CueTicks { get; init; } = 120;

    /// <summary>
    /// Physics ticks the results panel waits after the final room's last drop is gone before it opens, so the "picked up" line can
    /// be read and the player isn't stopped mid-step (0 to <see cref="MaxCueTicks"/>; 0 opens on the next tick).
    /// </summary>
    public int ResultsDelayTicks { get; init; } = 45;

    public float BeamHeight(Rarity rarity) => BeamHeights[(int)rarity];

    public RgbColor BeamColor(Rarity rarity) => BeamColors[(int)rarity];

    /// <summary>
    /// A copy with every bad value at its default and one line per fix: the radii, the beam alpha, the glow and the cue length in
    /// their ranges; one beam
    /// height and colour per rarity (a short list is filled from the defaults, a long one cut); each height in range and at least
    /// the one below it (a higher rarity never has a shorter beam); each colour component 0 to 1.
    /// </summary>
    public DropLook Sanitized(out List<string> problems)
    {
        var d = new DropLook();
        var found = new List<string>();
        problems = found;

        var radius = DropRadius;
        if (!float.IsFinite(radius) || radius < MinDropRadius || radius > MaxDropRadius)
        {
            found.Add($"{nameof(DropRadius)} {radius} must be {MinDropRadius} to {MaxDropRadius}; using {d.DropRadius}");
            radius = d.DropRadius;
        }
        var beamRadius = BeamRadius;
        if (!float.IsFinite(beamRadius) || beamRadius < MinBeamRadius || beamRadius > MaxBeamRadius)
        {
            found.Add($"{nameof(BeamRadius)} {beamRadius} must be {MinBeamRadius} to {MaxBeamRadius}; using {d.BeamRadius}");
            beamRadius = d.BeamRadius;
        }
        var alpha = BeamAlpha;
        if (!float.IsFinite(alpha) || alpha < 0f || alpha > 1f)
        {
            found.Add($"{nameof(BeamAlpha)} {alpha} must be 0 to 1; using {d.BeamAlpha}");
            alpha = d.BeamAlpha;
        }
        var glow = ItemGlow;
        if (!float.IsFinite(glow) || glow < 0f || glow > MaxItemGlow)
        {
            found.Add($"{nameof(ItemGlow)} {glow} must be 0 to {MaxItemGlow}; using {d.ItemGlow}");
            glow = d.ItemGlow;
        }
        var cue = CueTicks;
        if (cue < 1 || cue > MaxCueTicks)
        {
            found.Add($"{nameof(CueTicks)} {cue} must be 1 to {MaxCueTicks}; using {d.CueTicks}");
            cue = d.CueTicks;
        }
        var resultsDelay = ResultsDelayTicks;
        if (resultsDelay < 0 || resultsDelay > MaxCueTicks)
        {
            found.Add($"{nameof(ResultsDelayTicks)} {resultsDelay} must be 0 to {MaxCueTicks}; using {d.ResultsDelayTicks}");
            resultsDelay = d.ResultsDelayTicks;
        }

        var heightsIn = BeamHeights ?? [];
        if (heightsIn.Count != RarityCount)
            found.Add($"{nameof(BeamHeights)} has {heightsIn.Count} entries, one per rarity is {RarityCount}; the missing ones use the defaults");
        var heights = new float[RarityCount];
        for (var i = 0; i < RarityCount; i++)
        {
            var h = i < heightsIn.Count ? heightsIn[i] : d.BeamHeights[i];
            if (!float.IsFinite(h) || h < MinBeamHeight || h > MaxBeamHeight)
            {
                found.Add($"{nameof(BeamHeights)} {(Rarity)i} {h} must be {MinBeamHeight} to {MaxBeamHeight}; using {d.BeamHeights[i]}");
                h = d.BeamHeights[i];
            }
            if (i > 0 && h < heights[i - 1])
            {
                found.Add($"{nameof(BeamHeights)} {(Rarity)i} {h} is shorter than {(Rarity)(i - 1)}'s {heights[i - 1]}; using {heights[i - 1]}");
                h = heights[i - 1];
            }
            heights[i] = h;
        }

        var colorsIn = BeamColors ?? [];
        if (colorsIn.Count != RarityCount)
            found.Add($"{nameof(BeamColors)} has {colorsIn.Count} entries, one per rarity is {RarityCount}; the missing ones use the defaults");
        var colors = new RgbColor[RarityCount];
        for (var i = 0; i < RarityCount; i++)
        {
            var c = i < colorsIn.Count ? colorsIn[i] : d.BeamColors[i];
            if (!c.IsValid)
            {
                found.Add($"{nameof(BeamColors)} {(Rarity)i} {c} must have each part 0 to 1; using {d.BeamColors[i]}");
                c = d.BeamColors[i];
            }
            colors[i] = c;
        }

        return found.Count == 0 ? this : new DropLook
        {
            DropRadius = radius,
            BeamRadius = beamRadius,
            BeamAlpha = alpha,
            ItemGlow = glow,
            CueTicks = cue,
            ResultsDelayTicks = resultsDelay,
            BeamHeights = heights,
            BeamColors = colors,
        };
    }
}
