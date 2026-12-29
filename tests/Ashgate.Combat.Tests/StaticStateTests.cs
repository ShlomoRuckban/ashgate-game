using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Commands;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests;

public class StaticStateTests
{
    // Reviewed statics whose objects could be changed in principle but are only read. A new one needs its own reason.
    private static readonly Dictionary<(Type Type, string Field), string> Reviewed = new()
    {
        [(typeof(AttackChainTuning), "DefaultLeft")] = "default frame data, exposed only as IReadOnlyList<AttackData> and never written",
        [(typeof(AttackChainTuning), "DefaultRight")] = "default frame data, exposed only as IReadOnlyList<AttackData> and never written",
        [(typeof(AttackChainTuning), "DefaultAir")] = "default frame data, exposed only as IReadOnlyList<AttackData> and never written",
        [(typeof(AttackChainTuning), "DefaultDownAttack")] = "an init-only record of frame data",
        [(typeof(AttackChainTuning), "DefaultSlam")] = "an init-only record of frame data",
        [(typeof(SkillData), "DefaultFrames")] = "an init-only record of frame data",
        [(typeof(Rarities), "<All>k__BackingField")] = "the enum's values, exposed as IReadOnlyList and never written",
        [(typeof(BufferedLaunchActions), "Matcher")] = "built once from a fixed sequence list; matching only reads it",
        [(typeof(ItemStats), "None")] = "an init-only record with no stats",
        [(typeof(PassiveEffects), "None")] = "an init-only record with no effects",
        [(typeof(ItemTotals), "None")] = "empty, its dictionary exposed only as IReadOnlyDictionary",
        [(typeof(RuneBoardEffects), "None")] = "empty, its dictionaries exposed only as IReadOnlyDictionary",
        [(typeof(MeleeTactics), "Instance")] = "holds no fields; every choice comes from its arguments",
        [(typeof(CommandCaller), "<Local>k__BackingField")] = "a positional record with init-only values (the offline console's caller)",
    };

    /// <summary>
    /// The engine runs on many threads at once (the freeze search, later the server). Every static field of the engine assembly
    /// (compiler-made lambda caches left out) must be a constant or readonly; a readonly one of a reference type must hold a
    /// string, a delegate with no state of its own, a <see cref="Regex"/>, a <see cref="System.Buffers.SearchValues{T}"/> or a
    /// read-only collection type, or be on the reviewed list. Value-type statics pass as they are. Generic type definitions may
    /// declare no statics, since their closed types aren't checked here. Every reviewed entry must still name a field.
    /// </summary>
    [Fact]
    public void Every_static_field_in_the_engine_is_constant_read_only_or_reviewed()
    {
        var bad = new List<string>();
        foreach (var type in typeof(AttackChain).Assembly.GetTypes())
        {
            if (type.IsDefined(typeof(CompilerGeneratedAttribute))) continue;
            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.IsLiteral) continue;
                var name = $"{type.FullName}.{field.Name}";
                if (type.ContainsGenericParameters) bad.Add($"{name} is a static of a generic type definition");
                else if (!field.IsInitOnly) bad.Add($"{name} is not readonly");
                else if (!field.FieldType.IsValueType && !Allowed(field.GetValue(null)) && !Reviewed.ContainsKey((type, field.Name)))
                    bad.Add($"{name} holds a {field.GetValue(null)!.GetType().Name}, which isn't read-only or reviewed");
            }
        }
        foreach (var (type, field) in Reviewed.Keys)
            if (type.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is null)
                bad.Add($"reviewed entry {type.FullName}.{field} matches no field");
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // A delegate holds state through its target: allowed only for a static method or a lambda on the compiler's field-less singleton.
    private static bool Stateless(Delegate d) => d.Target is null || d.Target.GetType() is var t && t.Name == "<>c"
        && t.IsDefined(typeof(CompilerGeneratedAttribute)) && t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length == 0;

    private static bool Allowed(object? value)
    {
        if (value is Delegate d) return d.GetInvocationList().All(Stateless);
        if (value is null or string or Regex) return true;
        var type = value.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ReadOnlyCollection<>)) return true;
        if (type.Namespace is "System.Collections.Frozen" or "System.Collections.Immutable") return true;
        // The Regex source generator's lookup tables; a SearchValues can't be changed once made.
        for (var t = type; t is not null; t = t.BaseType)
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(System.Buffers.SearchValues<>)) return true;
        // What the compiler makes for a collection expression assigned to IReadOnlyList<T> (<>z__ReadOnlyArray<T> and kin).
        return type.IsDefined(typeof(CompilerGeneratedAttribute)) && type.Name.StartsWith("<>z__ReadOnly", StringComparison.Ordinal);
    }
}
