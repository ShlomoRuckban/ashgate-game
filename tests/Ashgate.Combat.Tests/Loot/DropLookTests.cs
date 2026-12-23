using System.Globalization;
using System.Text.RegularExpressions;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Loot;

/// <summary>How ground drops look (beam colour and height per rarity) and the shipped <c>config/ground_loot.tres</c> (M6.2b).</summary>
public partial class DropLookTests
{
    [Fact]
    public void The_defaults_need_no_fixing_and_a_higher_rarity_never_has_a_shorter_beam()
    {
        var look = new DropLook().Sanitized(out var problems);

        Assert.Empty(problems);
        Assert.Equal(DropLook.RarityCount, look.BeamHeights.Count);
        Assert.Equal(DropLook.RarityCount, look.BeamColors.Count);
        for (var i = 1; i < DropLook.RarityCount; i++) Assert.True(look.BeamHeights[i] > look.BeamHeights[i - 1]);
        Assert.Equal(DropLook.RarityCount, look.BeamColors.Distinct().Count());
    }

    [Fact]
    public void Short_lists_are_filled_from_the_defaults_with_one_line_each()
    {
        var look = new DropLook { BeamHeights = [1f, 2f], BeamColors = [new RgbColor(1, 0, 0)] }.Sanitized(out var problems);

        Assert.Equal(2, problems.Count);
        Assert.Equal([1f, 2f, 2.75f, 3.5f, 5f], look.BeamHeights);
        Assert.Equal(new RgbColor(1, 0, 0), look.BeamColor(Rarity.Common));
        Assert.Equal(new DropLook().BeamColor(Rarity.Mythic), look.BeamColor(Rarity.Mythic));
    }

    [Fact]
    public void Bad_values_go_back_to_their_defaults_and_a_shorter_beam_is_raised_to_the_one_below()
    {
        var look = new DropLook
        {
            DropRadius = 0f,
            CueTicks = 0,
            ResultsDelayTicks = -1,
            BeamRadius = 0f,
            BeamAlpha = 1.5f,
            ItemGlow = float.NaN,
            BeamHeights = [2f, float.NaN, 1f, 3.5f, 50f],
            BeamColors = [new RgbColor(1.5f, 0, 0), new RgbColor(0, 1, 0), new RgbColor(0, 0, 1), new RgbColor(1, 0, 1), new RgbColor(float.NaN, 0, 0)],
        }.Sanitized(out var problems);

        Assert.Equal(new DropLook().DropRadius, look.DropRadius);
        Assert.Equal(new DropLook().CueTicks, look.CueTicks);
        Assert.Equal(45, look.ResultsDelayTicks);
        Assert.Equal((0.04f, 0.55f, 0.4f), (look.BeamRadius, look.BeamAlpha, look.ItemGlow));
        // Uncommon NaN -> its default 2; Rare 1 is below 2 -> 2; Mythic 50 -> its default 5.
        Assert.Equal([2f, 2f, 2f, 3.5f, 5f], look.BeamHeights);
        Assert.Equal(new DropLook().BeamColor(Rarity.Common), look.BeamColor(Rarity.Common));
        Assert.Equal(new DropLook().BeamColor(Rarity.Mythic), look.BeamColor(Rarity.Mythic));
        Assert.Equal(11, problems.Count);
    }

    [Fact]
    public void The_shipped_ground_loot_file_loads_with_no_fixes_and_matches_the_code_defaults()
    {
        var f = Tres.Read(Path.Combine(ShippedSkills.ConfigDir, "ground_loot.tres")).Main;
        var d = new DropLook();
        var look = new DropLook
        {
            DropRadius = Tres.Float(f, "DropRadius", d.DropRadius),
            BeamRadius = Tres.Float(f, "BeamRadius", d.BeamRadius),
            BeamAlpha = Tres.Float(f, "BeamAlpha", d.BeamAlpha),
            ItemGlow = Tres.Float(f, "ItemGlow", d.ItemGlow),
            CueTicks = Tres.Int(f, "CueTicks", d.CueTicks),
            ResultsDelayTicks = Tres.Int(f, "ResultsDelayTicks", d.ResultsDelayTicks),
            BeamHeights = f.ContainsKey("BeamHeights") ? Floats(f["BeamHeights"]) : d.BeamHeights,
            BeamColors = f.ContainsKey("BeamColors") ? Colors(f["BeamColors"]) : d.BeamColors,
        };
        var t = new GroundLootTuning();
        var tuning = new GroundLootTuning
        {
            PickupRange = Tres.Float(f, "PickupRange", t.PickupRange),
            PickupHeight = Tres.Float(f, "PickupHeight", t.PickupHeight),
            ScatterRadius = Tres.Float(f, "ScatterRadius", t.ScatterRadius),
            ScatterStep = Tres.Float(f, "ScatterStep", t.ScatterStep),
            MinDropGap = Tres.Float(f, "MinDropGap", t.MinDropGap),
            MaxThrownDropsPerPlayer = Tres.Int(f, "MaxThrownDropsPerPlayer", t.MaxThrownDropsPerPlayer),
        };

        look.Sanitized(out var lookProblems);
        tuning.Sanitized(out var tuningProblems);

        Assert.Empty(lookProblems);
        Assert.Empty(tuningProblems);
        Assert.Equal(d.BeamHeights, look.BeamHeights);
        Assert.Equal(d.BeamColors, look.BeamColors);
        Assert.Equal((d.DropRadius, d.BeamRadius, d.BeamAlpha, d.ItemGlow, d.CueTicks, d.ResultsDelayTicks),
            (look.DropRadius, look.BeamRadius, look.BeamAlpha, look.ItemGlow, look.CueTicks, look.ResultsDelayTicks));
        Assert.Equal((0.04f, 0.55f, 0.4f), (look.BeamRadius, look.BeamAlpha, look.ItemGlow));
        Assert.Equal(t, tuning);
    }

    /// <summary>The numbers inside a packed array's parentheses (the type name's "32" left out).</summary>
    private static float[] Floats(string value) =>
        [.. Numbers().Matches(value[(value.IndexOf('(') + 1)..]).Select(m => float.Parse(m.Value, CultureInfo.InvariantCulture))];

    /// <summary>A <c>PackedColorArray(r, g, b, a, ...)</c> as colours (alpha dropped).</summary>
    private static RgbColor[] Colors(string value)
    {
        var n = Floats(value);
        Assert.Equal(0, n.Length % 4);
        return [.. Enumerable.Range(0, n.Length / 4).Select(i => new RgbColor(n[4 * i], n[4 * i + 1], n[4 * i + 2]))];
    }

    [GeneratedRegex(@"-?\d+(\.\d+)?")]
    private static partial Regex Numbers();
}
