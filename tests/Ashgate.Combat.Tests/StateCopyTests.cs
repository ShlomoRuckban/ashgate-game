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
        // Keys that hash by value copy fine.
        var byValue = Copier.Copy(new Dictionary<(int, string), int> { [(1, "a")] = 1 });
        Assert.Equal(1, byValue[(1, "a")]);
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
}
