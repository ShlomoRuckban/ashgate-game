using System.Linq;
using Ashgate.Combat.Loot;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// A drop table as a resource: an enemy kind's (<c>EnemyKindData.Drops</c>) or a dungeon's chest table (<c>config/loot/</c>).
/// Mirrors <see cref="DropTable"/>, which holds the rules; <see cref="DropTable.Sanitized"/> checks it against the items.
/// </summary>
public partial class DropTableData : Resource
{
    private static readonly DropTable Defaults = new();

    /// <summary>Picks per drop, each one entry or nothing by weight.</summary>
    [Export(PropertyHint.Range, "0,100,1")] public int Rolls { get; set; } = Defaults.Rolls;

    /// <summary>Each pick's weight for dropping nothing, against the entries' weights.</summary>
    [Export(PropertyHint.Range, "0,100000,1")] public int NothingWeight { get; set; } = Defaults.NothingWeight;

    [Export] public DropEntryData?[] Entries { get; set; } = [];

    /// <summary>Weight of each rarity for gear (and runes without <see cref="RuneRarityWeights"/>), Common first (materials keep their own rarity).</summary>
    [Export] public int[] RarityWeights { get; set; } = [.. Defaults.RarityWeights];

    /// <summary>Runes' own rarity weights, Common first; empty: runes use <see cref="RarityWeights"/>.</summary>
    [Export] public int[] RuneRarityWeights { get; set; } = [];

    /// <summary>The table as engine-free data, not sanitized yet (a missing entry stays null; sanitizing drops it with a line).</summary>
    public DropTable ToTable() => new()
    {
        Rolls = Rolls,
        NothingWeight = NothingWeight,
        Entries = (Entries ?? []).Select(e => e?.ToEntry()).ToList(),
        RarityWeights = [.. RarityWeights ?? []],
        RuneRarityWeights = [.. RuneRarityWeights ?? []],
    };
}
