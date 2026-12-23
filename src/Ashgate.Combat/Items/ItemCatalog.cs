using System.Diagnostics.CodeAnalysis;

namespace Ashgate.Combat.Items;

/// <summary>
/// Every item definition by id, each sanitized (<see cref="ItemData.TrySanitize"/>). A refused item, and the second of two
/// items with one id, is left out with a line in <see cref="Problems"/>. Holds the sanitized item and enhancement tunings too.
/// </summary>
public sealed class ItemCatalog
{
    private readonly Dictionary<string, ItemData> _items = [];

    public ItemCatalog(IEnumerable<ItemData> items, ItemTuning? tuning = null, EnhancementTuning? enhancement = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        Tuning = (tuning ?? new ItemTuning()).Sanitized(out var tuningProblems);
        Enhancement = (enhancement ?? new EnhancementTuning()).Sanitized(out var enhancementProblems);
        var found = new List<string>(tuningProblems.Select(line => $"tuning: {line}"));
        found.AddRange(enhancementProblems.Select(line => $"enhancement: {line}"));
        foreach (var raw in items)
        {
            if (raw is null)
            {
                found.Add("an item is missing; skipped");
                continue;
            }
            if (!raw.TrySanitize(Tuning, out var item, out var problems))
            {
                found.AddRange(problems);
                continue;
            }
            if (_items.ContainsKey(item.Id))
            {
                found.Add($"{item.Id} is listed twice; the second one is refused");
                continue;
            }
            found.AddRange(problems);
            _items.Add(item.Id, item);
        }
        Problems = found;
    }

    public ItemTuning Tuning { get; }

    public EnhancementTuning Enhancement { get; }

    public IReadOnlyList<string> Problems { get; }

    public IReadOnlyCollection<ItemData> Items => _items.Values;

    public bool TryGet(string? id, [NotNullWhen(true)] out ItemData? item)
    {
        item = null;
        return id is not null && _items.TryGetValue(id, out item);
    }
}
