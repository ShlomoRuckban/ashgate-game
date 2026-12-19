using System.Collections;
using System.Text.Json.Serialization.Metadata;

namespace Ashgate.BackendClient;

/// <summary>
/// Finds a null inside a list of a read body. The serializer's nullability checks cover properties only, and no list in
/// the contract allows null items.
/// </summary>
internal static class NullElements
{
    /// <summary>Where the first null list item is (<c>skills[2]</c>), or null when there is none.</summary>
    public static string? FindIn(object value, string where = "body")
    {
        if (value is string)
        {
            return null;
        }
        if (value is IEnumerable items)
        {
            var i = 0;
            foreach (var item in items)
            {
                if (item is null)
                {
                    return $"{where}[{i}]";
                }
                if (FindIn(item, $"{where}[{i}]") is { } inner)
                {
                    return inner;
                }
                i++;
            }
            return null;
        }
        var info = BackendHttp.Json.GetTypeInfo(value.GetType());
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return null;
        }
        foreach (var prop in info.Properties)
        {
            if (prop.Get?.Invoke(value) is { } child && FindIn(child, $"{where}.{prop.Name}") is { } inner)
            {
                return inner;
            }
        }
        return null;
    }
}
