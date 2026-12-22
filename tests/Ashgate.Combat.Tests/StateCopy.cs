using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ashgate.Combat.Tests;

/// <summary>
/// Deep copies of an object graph: each object is cloned whole, then every field that may hold a reference is pointed at its copy.
/// <see cref="Shared"/> is fixed when it is made, so data cached lazily later in shared objects would be copied, not shared.
/// </summary>
internal sealed class StateCopy(IReadOnlySet<object> shared)
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly Func<object, object> Shallow = (Func<object, object>)Delegate.CreateDelegate(typeof(Func<object, object>),
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!);

    private static readonly ConcurrentDictionary<Type, FieldInfo[]> DeepFields = new();
    private static readonly ConcurrentDictionary<Type, bool> HoldsReferences = new();
    private static readonly ConcurrentDictionary<Type, Plan> Plans = new();

    /// <summary>
    /// How a copy of one type is finished: <see cref="Fix"/> points its fields at their copies (null when none may hold a reference),
    /// <see cref="Lookup"/> says whether a hashed collection still finds one of its keys (null when its keys' hashes can't change).
    /// </summary>
    private sealed record Plan(Action<object, Copier>? Fix, Func<object, object, bool>? Lookup);

    /// <summary>Objects the copies keep instead of copying: the data the graph was built from, which it only reads.</summary>
    public IReadOnlySet<object> Shared { get; } = shared;

    /// <summary>
    /// The objects that two graphs built the same way both reach: what they were built from and the runtime's own singletons.
    /// Everything else each graph made for itself.
    /// </summary>
    public static StateCopy SharedBetween(object first, object second)
    {
        var a = Reach(first);
        a.IntersectWith(Reach(second));
        return new StateCopy(a);
    }

    /// <summary>Every object reachable from <paramref name="root"/> through fields, array elements and delegate targets.</summary>
    public static HashSet<object> Reach(object root)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (o is string || !seen.Add(o) || Kept(o)) continue;
            foreach (var child in Children(o)) stack.Push(child);
        }
        return seen;
    }

    public T Copy<T>(T root) where T : class => (T)new Copier(this).CopyGraph(root);

    /// <summary>
    /// Takes every field value of each of <paramref name="objects"/> (each element of an array), one level deep. The returned
    /// function names each object that has changed since: a different value, or a field pointing at a different object.
    /// </summary>
    public static Func<List<string>> Watch(IEnumerable<object> objects)
    {
        var taken = objects.Where(o => o is not string && !Kept(o)).Select(o => (Object: o, Values: ValuesOf(o))).ToList();
        return () => [.. taken.Select(t => (t.Object, Field: Changed(t.Object, t.Values))).Where(t => t.Field is not null)
            .Select(t => $"{t.Object.GetType()}.{t.Field}")];
    }

    private static readonly ConcurrentDictionary<Type, FieldInfo[]> AllFields = new();

    private static FieldInfo[] AllFieldsOf(Type type) => AllFields.GetOrAdd(type, t =>
    {
        var fields = new List<FieldInfo>();
        for (var tt = t; tt is not null; tt = tt.BaseType) fields.AddRange(tt.GetFields(Fields));
        return [.. fields];
    });

    private static object?[] ValuesOf(object o) => o is Array array
        ? [.. array.Cast<object?>()]
        : [.. AllFieldsOf(o.GetType()).Select(f => f.GetValue(o))];

    /// <summary>The first field (or array index) of <paramref name="o"/> that no longer holds what <paramref name="before"/> took; null when none.</summary>
    private static string? Changed(object o, object?[] before)
    {
        var now = ValuesOf(o);
        if (now.Length != before.Length) return "Length";
        for (var i = 0; i < now.Length; i++)
        {
            var same = now[i] is { } v && v.GetType().IsValueType ? v.Equals(before[i]) : ReferenceEquals(now[i], before[i]);
            if (!same) return o is Array ? $"[{i}]" : AllFieldsOf(o.GetType())[i].Name;
        }
        return null;
    }

    private static IEnumerable<object> Children(object o)
    {
        if (o is Delegate d)
        {
            if (d.Target is { } target) yield return target;
            yield break;
        }
        if (o is Array array)
        {
            if (!NeedsVisit(array.GetType().GetElementType()!)) yield break;
            foreach (var e in array)
            {
                if (e is null) continue;
                if (e.GetType().IsValueType) { foreach (var c in Children(e)) yield return c; }
                else yield return e;
            }
            yield break;
        }
        foreach (var f in DeepFieldsOf(o.GetType()))
        {
            if (f.GetValue(o) is not { } v) continue;
            if (f.FieldType.IsValueType) { foreach (var c in Children(v)) yield return c; }
            else yield return v;
        }
    }

    private static bool Kept(object o) => o is string or Type or MemberInfo or Pointer;

    /// <summary>Whether a value of <paramref name="type"/> may hold a reference (a struct only through its fields).</summary>
    private static bool NeedsVisit(Type type) => !type.IsValueType || HoldsReferences.GetOrAdd(type, t => DeepFieldsOf(t).Length > 0);

    /// <summary>The fields of <paramref name="type"/> and its bases that may hold a reference.</summary>
    private static FieldInfo[] DeepFieldsOf(Type type) => DeepFields.GetOrAdd(type, t =>
    {
        if (t.IsPrimitive || t.IsEnum || t.IsPointer) return [];
        var fields = new List<FieldInfo>();
        for (var tt = t; tt is not null; tt = tt.BaseType)
        {
            foreach (var f in tt.GetFields(Fields))
            {
                var ft = f.FieldType;
                if (ft == typeof(GCHandle)) throw new NotSupportedException($"{t}.{f.Name}: a GCHandle can't be copied");
                if (ft == typeof(string) || ft.IsPrimitive || ft.IsEnum || ft.IsPointer) continue;
                if (ft.IsValueType && !NeedsVisit(ft)) continue;
                fields.Add(f);
            }
        }
        // An inline array's elements are one field to reflection, so only the first would be fixed.
        if (fields.Count > 0 && t.IsDefined(typeof(InlineArrayAttribute)))
            throw new NotSupportedException($"{t}: an inline array of values that hold references can't be copied");
        return [.. fields];
    });

    private static Plan PlanOf(Type type) => Plans.GetOrAdd(type, t =>
    {
        if (typeof(WeakReference).IsAssignableFrom(t) || typeof(SafeHandle).IsAssignableFrom(t)
            || t.IsGenericType && t.GetGenericTypeDefinition() is var g
                && (g == typeof(WeakReference<>) || g == typeof(ConditionalWeakTable<,>) || g == typeof(ConcurrentDictionary<,>)))
        {
            throw new NotSupportedException($"{t} can't be copied");
        }
        return new Plan(CompileFix(t), LookupOf(t));
    });

    /// <summary>
    /// For a <see cref="Dictionary{TKey,TValue}"/> or <see cref="HashSet{T}"/> (or a subclass) whose keys may hash differently once
    /// copied, a check that a key is still found: the copy keeps the original's buckets. Other keyed collections with such keys throw.
    /// </summary>
    private static Func<object, object, bool>? LookupOf(Type t)
    {
        for (var tt = t; tt is not null; tt = tt.BaseType)
        {
            if (!tt.IsGenericType) continue;
            var g = tt.GetGenericTypeDefinition();
            if (g != typeof(Dictionary<,>) && g != typeof(HashSet<>)) continue;
            var key = tt.GetGenericArguments()[0];
            if (!KeyMayRehash(key)) return null;
            var contains = tt.GetMethod(g == typeof(HashSet<>) ? "Contains" : "ContainsKey", [key])!;
            return (collection, k) => (bool)contains.Invoke(collection, [k])!;
        }
        Type[] keyed = [typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>), typeof(ISet<>), typeof(IReadOnlySet<>), typeof(ILookup<,>)];
        var keys = t.GetInterfaces().Where(i => i.IsGenericType && keyed.Contains(i.GetGenericTypeDefinition())).Select(i => i.GetGenericArguments()[0]).ToList();
        if (keys.Count == 0 && typeof(IDictionary).IsAssignableFrom(t))
            throw new NotSupportedException($"{t}: a non-generic keyed collection can't be copied");
        if (keys.Any(KeyMayRehash))
            throw new NotSupportedException($"{t}: a keyed collection whose keys may hash or order differently once copied can't be copied");
        return null;
    }

    /// <summary>Whether a key's hash or order may change when what it refers to is copied: it holds a reference other than a string.</summary>
    private static bool KeyMayRehash(Type key) => key != typeof(string) && (!key.IsValueType || NeedsVisit(key));

    /// <summary>Each key of a copied hashed collection, for <see cref="Plan.Lookup"/>.</summary>
    private static IEnumerable Keys(object collection) => collection is IDictionary d ? d.Keys : (IEnumerable)collection;

    /// <summary>
    /// A compiled method that points every field of a copy of <paramref name="type"/> (boxed for a struct) that may hold a
    /// reference at the copy of what it holds, through struct fields too; null when no field may.
    /// </summary>
    private static Action<object, Copier>? CompileFix(Type t)
    {
        if (DeepFieldsOf(t).Length == 0) return null;
        // Skipping visibility checks lets the method set private and readonly fields, as a clone's constructor would.
        var method = new DynamicMethod($"Fix_{t.Name}", null, [typeof(object), typeof(Copier)], typeof(StateCopy).Module, skipVisibility: true);
        var il = method.GetILGenerator();
        var self = il.DeclareLocal(t.IsValueType ? t.MakeByRefType() : t);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(t.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, t);
        il.Emit(OpCodes.Stloc, self);
        EmitFix(il, t, [], self);
        il.Emit(OpCodes.Ret);
        return (Action<object, Copier>)method.CreateDelegate(typeof(Action<object, Copier>));
    }

    private static readonly MethodInfo CopyMethod = typeof(Copier).GetMethod(nameof(Copier.Copy))!;

    /// <summary>Emits the fixes of the struct or object at <paramref name="self"/> then through <paramref name="path"/>'s struct fields.</summary>
    private static void EmitFix(ILGenerator il, Type type, List<FieldInfo> path, LocalBuilder self)
    {
        foreach (var f in DeepFieldsOf(type))
        {
            if (f.FieldType.IsValueType)
            {
                EmitFix(il, f.FieldType, [.. path, f], self);
                continue;
            }
            void Load()
            {
                il.Emit(OpCodes.Ldloc, self);
                foreach (var p in path) il.Emit(OpCodes.Ldflda, p);
            }
            Load();
            il.Emit(OpCodes.Ldarg_1);
            Load();
            il.Emit(OpCodes.Ldfld, f);
            il.Emit(OpCodes.Call, CopyMethod);
            il.Emit(OpCodes.Castclass, f.FieldType);
            il.Emit(OpCodes.Stfld, f);
        }
    }

    /// <summary>One copy of a graph. <see cref="Copy"/> only clones; the clones' fields are fixed from a queue, so depth needs no stack.</summary>
    private sealed class Copier(StateCopy owner)
    {
        private readonly Dictionary<object, object> _copies = new(ReferenceEqualityComparer.Instance);
        private readonly Queue<object> _toFix = new();
        private List<(object Copy, Func<object, object, bool> Lookup)>? _hashed;

        public object CopyGraph(object root)
        {
            var copy = Copy(root)!;
            while (_toFix.TryDequeue(out var next)) Fix(next);
            if (_hashed is not null)
            {
                foreach (var (collection, lookup) in _hashed)
                {
                    foreach (var key in Keys(collection))
                    {
                        if (!lookup(collection, key))
                            throw new NotSupportedException($"{collection.GetType()}: a key hashes differently once copied, so the copy can't find it");
                    }
                }
            }
            return copy;
        }

        public object? Copy(object? o)
        {
            if (o is null || Kept(o) || owner.Shared.Contains(o)) return o;
            if (_copies.TryGetValue(o, out var done)) return done;
            if (o is Delegate d) return CopyDelegate(d);

            if (o is Array { Rank: > 1 } grid && NeedsVisit(grid.GetType().GetElementType()!))
                throw new NotSupportedException($"{o.GetType()}: a multi-dimensional array of values that hold references can't be copied");
            var copy = Shallow(o);
            _copies[o] = copy;
            _toFix.Enqueue(copy);
            return copy;
        }

        private void Fix(object copy)
        {
            if (copy is Array array)
            {
                var element = array.GetType().GetElementType()!;
                if (!NeedsVisit(element)) return;
                if (!element.IsValueType)
                {
                    var items = (object?[])array;
                    for (var i = 0; i < items.Length; i++) items[i] = Copy(items[i]);
                    return;
                }
                for (var i = 0; i < array.Length; i++)
                {
                    if (array.GetValue(i) is not { } boxed) continue;
                    PlanOf(boxed.GetType()).Fix?.Invoke(boxed, this);
                    array.SetValue(boxed, i);
                }
                return;
            }
            var plan = PlanOf(copy.GetType());
            plan.Fix?.Invoke(copy, this);
            if (plan.Lookup is { } lookup) (_hashed ??= []).Add((copy, lookup));
        }

        private Delegate CopyDelegate(Delegate d)
        {
            if (d.GetInvocationList().Length != 1) throw new NotSupportedException($"multicast delegate {d.GetType()}");
            var target = Copy(d.Target);
            var copy = ReferenceEquals(target, d.Target) ? d : Delegate.CreateDelegate(d.GetType(), target, d.Method);
            _copies[d] = copy;
            return copy;
        }
    }
}
