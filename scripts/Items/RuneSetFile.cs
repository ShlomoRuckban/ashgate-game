using System.Linq;
using Ashgate.Combat.Items;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// One rune set as a text resource in <c>config/items/</c>, next to the rune items. Mirrors <see cref="RuneSetData"/>, which
/// holds the rules; <see cref="RuneSetData.TrySanitize"/> fixes or refuses bad values.
/// </summary>
public partial class RuneSetFile : Resource
{
    private static readonly RuneSetData Defaults = new();

    /// <summary>Dot-separated lower case segments, for example <c>set.iron_oath</c>; unique. Runes name it in <see cref="ItemFile.RuneSetId"/>.</summary>
    [Export] public string Id { get; set; } = Defaults.Id;

    /// <summary>The name the player sees (placeholder text); empty: the id.</summary>
    [Export] public string DisplayName { get; set; } = "";

    /// <summary>The bonus at 3, 4, 5 and 6 counted runes, in that order; every reached bonus adds up.</summary>
    [Export] public ItemStatsData?[] Bonuses { get; set; } = [];

    /// <summary>The set as engine-free data, not sanitized yet.</summary>
    public RuneSetData ToData() => new()
    {
        Id = Id ?? "",
        Name = DisplayName ?? "",
        Bonuses = (Bonuses ?? []).Select(b => b?.ToStats()).ToList(),
    };
}
