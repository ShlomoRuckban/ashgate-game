using System.Collections;
using System.Collections.Concurrent;

namespace Ashgate.Combat.Tests;

public class StateCopyTests
{
    private sealed class Node
    {
        public int Value;
        public Node? Next;
        public List<Node> Children = [];
        public Dictionary<string, int> ByName = new(StringComparer.Ordinal);
        public Func<int>? Read;
        public object? Anything;
    }

    private sealed record Key(Node Node);

    private sealed class NodeMap : Dictionary<Node, int>;

    private sealed class NameMap : Dictionary<string, int>;

    private sealed record Name(string Text);

    private sealed class NamedMap : Dictionary<Name, int>;

    private sealed class Data
    {
        public Node? Cache;
    }

    private static readonly StateCopy Copier = new(new HashSet<object>(ReferenceEqualityComparer.Instance));

    [Fact]
    public void A_copy_shares_no_state_with_the_original()
    {
        var shared = new Node { Value = 7 };
        var root = new Node { Value = 1, Anything = shared };
        root.Next = root;
        root.Children.Add(new Node { Value = 2 });
        root.ByName["a"] = 1;
        root.Read = () => root.Value;
        var copier = new StateCopy(new HashSet<object>([shared], ReferenceEqualityComparer.Instance));

        var copy = copier.Copy(root);
        copy.Value = 10;
        copy.Children[0].Value = 20;
        copy.Children.Add(new Node());
        copy.ByName["a"] = 2;

        Assert.Same(copy, copy.Next);
        Assert.Same(shared, copy.Anything);
        Assert.Equal((1, 2, 1, 1), (root.Value, root.Children[0].Value, root.Children.Count, root.ByName["a"]));
        Assert.Equal(1, root.Read!());
        Assert.Equal(10, copy.Read!());
    }

    [Fact]
    public void A_hashed_collection_whose_keys_hash_by_identity_throws_instead_of_losing_its_keys()
    {
        var node = new Node();
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new HashSet<object>([node], ReferenceEqualityComparer.Instance)));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new Dictionary<Node, int> { [node] = 1 }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new HashSet<Key> { new(node) }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new Dictionary<(Node, int), int> { [(node, 1)] = 1 }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new NodeMap { [node] = 1 }));
        // Keys that hash by value copy fine.
        var byValue = Copier.Copy(new Dictionary<(int, string), int> { [(1, "a")] = 1 });
        Assert.Equal(1, byValue[(1, "a")]);
        Assert.Equal(1, Copier.Copy(new NameMap { ["a"] = 1 })["a"]);
        Assert.Equal(1, Copier.Copy(new NamedMap { [new Name("a")] = 1 })[new Name("a")]);
    }

    [Fact]
    public void Other_keyed_collections_whose_keys_hold_references_throw()
    {
        var node = new Node();
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new Hashtable { [node] = 1 }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new OrderedDictionary<Node, int> { [node] = 1 }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new[] { node }.ToLookup(n => n)));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new SortedSet<Node>(Comparer<Node>.Create((a, b) => a.GetHashCode().CompareTo(b.GetHashCode()))) { node }));
        // The same collections keyed by strings copy fine.
        Assert.Equal(1, Copier.Copy(new OrderedDictionary<string, int> { ["a"] = 1 })["a"]);
        Assert.Equal(["a"], Copier.Copy(new SortedSet<string>(StringComparer.Ordinal) { "a" }));
    }

    [Fact]
    public void Runtime_types_random_and_lazy_copy_safely()
    {
        var withType = new Node { Anything = typeof(Node) };
        Assert.True(StateCopy.Reach(withType).Count < 10, "Reach should stop at a Type, not walk into the runtime's own data");
        Assert.Same(typeof(Node), Copier.Copy(withType).Anything);
        var withMethod = new Node { Anything = typeof(Node).GetMethods()[0] };
        Assert.True(StateCopy.Reach(withMethod).Count < 10, "Reach should stop at a method, not walk into the runtime's type cache");
        Assert.Same(withMethod.Anything, Copier.Copy(withMethod).Anything);

        // A copied generator goes on from the same point, and drawing from it leaves the original's sequence alone.
        var random = new Random(42);
        var expected = new Random(42);
        random.Next();
        expected.Next();
        var other = (Random)Copier.Copy(new Node { Anything = random }).Anything!;
        var second = expected.Next();
        Assert.Equal(second, other.Next());
        Assert.Equal(second, random.Next());

        var inner = new Node { Value = 5 };
        var holder = new Node { Next = inner };
        holder.Anything = new Lazy<Node>(() => holder.Next!);
        var lazyCopy = Copier.Copy(holder);
        Assert.Same(lazyCopy.Next, ((Lazy<Node>)lazyCopy.Anything!).Value);
        Assert.False(((Lazy<Node>)holder.Anything).IsValueCreated);
    }

    [Fact]
    public void A_cache_made_in_shared_data_before_the_shared_set_is_taken_stays_shared()
    {
        // Each graph holds the cache it got from the shared data, which makes it on first use.
        var data = new Data();
        Node Build() => new() { Anything = data };
        void Use(Node n) => n.Next = data.Cache ??= new Node();
        var first = Build();
        var second = Build();
        Use(first);
        Use(second);
        var copier = StateCopy.SharedBetween(first, second);
        Assert.Same(data.Cache, copier.Copy(first).Next);
    }

    [Fact]
    public void What_it_cant_copy_safely_throws()
    {
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new Node { Anything = new WeakReference(new Node()) }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new Node { Anything = new WeakReference<Node>(new Node()) }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new Node { Anything = new object[1, 1] }));
        Assert.Throws<NotSupportedException>(() => Copier.Copy(new Node { Anything = new ConcurrentDictionary<string, int>() }));
        // A grid of plain values is copied whole.
        var grid = Copier.Copy(new Node { Anything = new int[2, 2] });
        Assert.IsType<int[,]>(grid.Anything);
    }

    [Fact]
    public void A_long_chain_copies_without_deep_recursion()
    {
        var head = new Node();
        var tail = head;
        for (var i = 1; i < 200_000; i++) tail = tail.Next = new Node { Value = i };
        var copy = Copier.Copy(head);
        var n = 0;
        for (var c = copy; c is not null; c = c.Next) n++;
        Assert.Equal(200_000, n);
    }

    [Fact]
    public void Watch_names_each_watched_object_written_since_and_no_other()
    {
        var other = new Node();
        var (value, pointer, list, array, untouched) = (new Node { Value = 1 }, new Node { Next = other }, new List<int> { 1 }, new[] { 1, 2 }, new Node());
        var changes = StateCopy.Watch([value, pointer, list, array, untouched]);
        Assert.Empty(changes());

        value.Value = 2;
        pointer.Next = new Node();
        list[0] = 1;
        array[1] = 3;
        // Writing a list's element back unchanged still counts: the list's own fields record the write.
        var found = changes();
        Assert.Single(found, f => f.StartsWith($"{typeof(List<int>)}.", StringComparison.Ordinal));
        Assert.Equal([$"{typeof(Node)}.{nameof(Node.Value)}", $"{typeof(Node)}.{nameof(Node.Next)}", $"{typeof(int[])}.[1]"],
            found.Where(f => !f.StartsWith($"{typeof(List<int>)}.", StringComparison.Ordinal)));
    }
}
