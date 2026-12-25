using Ashgate.Online.Data;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Data;

public class DataVersionBuilderTests
{
    private static string Build(params (string Path, string Content)[] files)
    {
        var b = new DataVersionBuilder();
        foreach (var (path, content) in files) b.Add(path, content);
        return b.Build();
    }

    [Fact]
    public void The_version_is_64_lowercase_hex_characters_and_fits_the_hello()
    {
        var version = Build(("res://config/a.tres", "x"));
        Assert.Matches("^[0-9a-f]{64}$", version);
        Assert.True(version.Length <= OnlineProtocol.MaxDataVersionBytes);
    }

    [Fact]
    public void The_order_files_are_added_in_does_not_matter()
    {
        Assert.Equal(
            Build(("res://config/a.tres", "1"), ("res://config/b.tres", "2")),
            Build(("res://config/b.tres", "2"), ("res://config/a.tres", "1")));
    }

    [Fact]
    public void Any_change_of_content_or_path_changes_the_version()
    {
        var baseline = Build(("res://config/a.tres", "damage=10"), ("res://config/b.tres", "id=3"));
        Assert.NotEqual(baseline, Build(("res://config/a.tres", "damage=11"), ("res://config/b.tres", "id=3")));
        Assert.NotEqual(baseline, Build(("res://config/a2.tres", "damage=10"), ("res://config/b.tres", "id=3")));
        Assert.NotEqual(baseline, Build(("res://config/a.tres", "damage=10")));
    }

    [Fact]
    public void Content_cannot_run_into_the_next_path()
    {
        // Without the length prefixes both would hash "ab" + "c".
        Assert.NotEqual(Build(("a", "bc")), Build(("ab", "c")));
    }

    [Fact]
    public void A_path_added_twice_is_a_setup_error()
    {
        var b = new DataVersionBuilder();
        b.Add("res://config/a.tres", "1");
        Assert.Throws<ArgumentException>(() => b.Add("res://config/a.tres", "2"));
    }

    [Fact]
    public void File_digests_are_listed_in_path_order_and_differ_only_where_the_content_differs()
    {
        var a = new DataVersionBuilder();
        a.Add("res://config/b.tres", "id=3");
        a.Add("res://config/a.tres", "damage=10");
        var b = new DataVersionBuilder();
        b.Add("res://config/a.tres", "damage=11");
        b.Add("res://config/b.tres", "id=3");

        var left = a.FileDigests();
        var right = b.FileDigests();
        Assert.Equal(["res://config/a.tres", "res://config/b.tres"], left.Select(f => f.Path));
        Assert.All(left, f => Assert.Matches("^[0-9a-f]{8}$", f.Digest));
        Assert.NotEqual(left[0].Digest, right[0].Digest);
        Assert.Equal(left[1].Digest, right[1].Digest);
    }

    [Fact]
    public void The_version_of_known_content_is_pinned()
    {
        // Pinned so a change to the hashing itself (which would refuse every older client) is a visible test change.
        // Checked by hand: sha256 of the bytes 01 00 00 00 00 00 00 00 'p' 01 00 00 00 00 00 00 00 'c'.
        Assert.Equal("c806289e62c1995f7ed1755fb13c75ab3b10fe0585196df9a9baf311572d78ab", Build(("p", "c")));
    }
}
