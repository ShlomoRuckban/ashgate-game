using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Items;

namespace Ashgate.Combat.Tests;

public class StaticStateTests
{
    // Arrays shared as read-only defaults today. Their elements could still be written, so new ones need a reason to be here.
    private static readonly HashSet<(Type Type, string Field)> AllowedArrays =
    [
        (typeof(AttackChainTuning), "DefaultLeft"),
        (typeof(AttackChainTuning), "DefaultRight"),
        (typeof(AttackChainTuning), "DefaultAir"),
        (typeof(Rarities), "<All>k__BackingField"),
    ];

    /// <summary>
    /// The engine runs on many threads at once (the freeze search, later the server), so the assembly holds no state of its own: every
    /// static field is a constant, or read-only and not a collection that can be changed. Lambda caches the compiler makes are left out.
    /// </summary>
    [Fact]
    public void Every_static_field_in_the_engine_is_constant_or_read_only_and_not_a_mutable_collection()
    {
        var bad = new List<string>();
        foreach (var type in typeof(AttackChain).Assembly.GetTypes())
        {
            if (type.IsDefined(typeof(CompilerGeneratedAttribute)) || type.ContainsGenericParameters) continue;
            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.IsLiteral) continue;
                var name = $"{type.FullName}.{field.Name}";
                if (!field.IsInitOnly)
                {
                    bad.Add($"{name} is not readonly");
                    continue;
                }
                if (Mutable(field.GetValue(null)) && !AllowedArrays.Contains((type, field.Name))) bad.Add($"{name} holds a mutable {field.GetValue(null)!.GetType().Name}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    private static bool Mutable(object? value) => value switch
    {
        null or string => false,
        Array => true,
        IList list => !list.IsReadOnly,
        IDictionary map => !map.IsReadOnly,
        _ => value.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>)
            && !(bool)i.GetProperty(nameof(ICollection<int>.IsReadOnly))!.GetValue(value)!),
    };
}
