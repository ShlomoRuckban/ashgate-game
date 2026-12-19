using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;

namespace Ashgate.Combat.Tests;

/// <summary>
/// Deep copies of an object graph, field by field, so no field can be left out: each object is cloned whole, then every field
/// that may hold a reference is pointed at the copy of what it held. Objects in <see cref="Shared"/> (data the graph was built
/// from, which it only reads) and strings are kept, not copied; a delegate whose target is copied is bound to the copy.
/// </summary>
internal sealed class StateCopy(IReadOnlySet<object> shared)
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly Func<object, object> Shallow = (Func<object, object>)Delegate.CreateDelegate(typeof(Func<object, object>),
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!);

    private static readonly ConcurrentDictionary<Type, FieldInfo[]> DeepFields = new();
    private static readonly ConcurrentDictionary<Type, bool> HoldsReferences = new();
    private static readonly ConcurrentDictionary<Type, Action<object, Copier>?> Fixers = new();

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
            if (o is string || !seen.Add(o)) continue;
            foreach (var child in Children(o)) stack.Push(child);
        }
        return seen;
    }

    public T Copy<T>(T root) where T : class => (T)new Copier(this).Copy(root)!;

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
                if (ft == typeof(string) || ft.IsPrimitive || ft.IsEnum || ft.IsPointer) continue;
                if (ft.IsValueType && !NeedsVisit(ft)) continue;
                fields.Add(f);
            }
        }
        return [.. fields];
    });

    /// <summary>
    /// A compiled method that points every field of a copy of <paramref name="type"/> (boxed for a struct) that may hold a
    /// reference at the copy of what it holds, through struct fields too; null when no field may.
    /// </summary>
    private static Action<object, Copier>? FixerOf(Type type) => Fixers.GetOrAdd(type, t =>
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
    });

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

    private sealed class Copier(StateCopy owner)
    {
        private readonly Dictionary<object, object> _copies = new(ReferenceEqualityComparer.Instance);

        public object? Copy(object? o)
        {
            if (o is null || Kept(o) || owner.Shared.Contains(o)) return o;
            if (_copies.TryGetValue(o, out var done)) return done;
            if (o is Delegate d) return CopyDelegate(d);

            var copy = Shallow(o);
            _copies[o] = copy;
            if (copy is Array array)
            {
                var element = array.GetType().GetElementType()!;
                if (!NeedsVisit(element)) return copy;
                if (!element.IsValueType)
                {
                    var items = (object?[])array;
                    for (var i = 0; i < items.Length; i++) items[i] = Copy(items[i]);
                    return copy;
                }
                for (var i = 0; i < array.Length; i++)
                {
                    if (array.GetValue(i) is not { } boxed) continue;
                    FixerOf(boxed.GetType())?.Invoke(boxed, this);
                    array.SetValue(boxed, i);
                }
                return copy;
            }
            FixerOf(copy.GetType())?.Invoke(copy, this);
            return copy;
        }

        private Delegate CopyDelegate(Delegate d)
        {
            if (d.GetInvocationList().Length != 1) throw new NotSupportedException($"multicast delegate {d.GetType()}");
            var target = Copy(d.Target);
            // Copying the target may have copied this delegate already, through a field of the target.
            if (_copies.TryGetValue(d, out var done)) return (Delegate)done;
            var copy = ReferenceEquals(target, d.Target) ? d : Delegate.CreateDelegate(d.GetType(), target, d.Method);
            _copies[d] = copy;
            return copy;
        }
    }
}
