using Ashgate.Combat.Items;
using Ashgate.Online.Instances;
using Ashgate.Online.Tests.Town;

namespace Ashgate.Online.Tests.Instances;

/// <summary>The town's file of live instances' id ranges: what a restarted town reads from it, and what it refuses.</summary>
public sealed class IdRangeFileTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ashgate_ranges_{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        File.Delete(_path);
        File.Delete(_path + ".tmp");
    }

    private static LiveInstanceRanges Entry(long id, params IdSpan[] ranges) => new(id, 9, 24651, ranges, [Guid.NewGuid()]);

    [Fact]
    public void A_restarted_town_reads_every_live_range_and_starts_its_ids_above_them_all()
    {
        var before = new IdRangeFile(_path);
        Assert.True(before.TryLoad(out _));
        Assert.True(before.TryPut(Entry(1, new IdSpan(6000, 100), new IdSpan(9000, 100)), out _));
        Assert.True(before.TryPut(Entry(2, new IdSpan(7000, 100)), out _));

        var after = new IdRangeFile(_path);
        Assert.True(after.TryLoad(out var error), error);
        Assert.Equal(before.Live.OrderBy(e => e.InstanceId), after.Inherited);
        Assert.Equal(9100, after.Above);

        using var town = new TownWorld(idFloor: after.Above);
        Assert.Equal(9100, town.Session.Ids.Next);
        Assert.All(after.Inherited.SelectMany(e => e.Ranges), r => Assert.False(town.Session.Ids.IsUnissued(r.End - 1)));
        Assert.True(town.Session.Ids.Issue() >= 9100);
    }

    [Fact]
    public void A_town_whose_store_is_ahead_of_the_live_ranges_starts_at_the_stores_next_id()
    {
        using var town = new TownWorld(idFloor: 10);
        Assert.Equal(TownWorld.NextItemId, town.Session.Ids.Next);
    }

    [Fact]
    public void Inherited_entries_are_kept_through_this_towns_writes_and_only_its_own_go_once_gone()
    {
        var old = new IdRangeFile(_path);
        Assert.True(old.TryPut(Entry(1, new IdSpan(100, 10)), out _));

        var town = new IdRangeFile(_path);
        Assert.True(town.TryLoad(out _));
        Assert.True(town.TryPut(Entry(1, new IdSpan(500, 10)), out _));
        Assert.True(town.TryRemove(1, out _));

        var next = new IdRangeFile(_path);
        Assert.True(next.TryLoad(out _));
        Assert.Equal(new IdSpan(100, 10), Assert.Single(Assert.Single(next.Inherited).Ranges));
        Assert.Equal(110, next.Above);
    }

    [Fact]
    public void A_missing_file_holds_no_instance_and_no_path_keeps_nothing()
    {
        var missing = new IdRangeFile(_path);
        Assert.True(missing.TryLoad(out var error), error);
        Assert.Empty(missing.Inherited);
        Assert.Equal(1, missing.Above);

        var none = new IdRangeFile(null);
        Assert.True(none.TryPut(Entry(1, new IdSpan(100, 10)), out _));
        Assert.Equal(110, none.Above);
        Assert.False(File.Exists(_path));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "version": 2, "instances": [] }""")]
    [InlineData("""{ "version": 1, "instances": [ { "instance": 1, "party": 9, "port": 1, "ranges": [[0, 10]], "held": [] } ] }""")]
    [InlineData("""{ "version": 1, "instances": [ { "instance": 1, "party": 9, "port": 1, "ranges": [[9007199254740991, 2]], "held": [] } ] }""")]
    [InlineData("""{ "version": 1, "instances": [ { "instance": 1, "party": 9, "port": 1, "ranges": [[10, 10]], "held": ["nope"] } ] }""")]
    public void A_file_the_town_didnt_write_is_refused_so_the_town_doesnt_start(string text)
    {
        File.WriteAllText(_path, text);
        var file = new IdRangeFile(_path);
        Assert.False(file.TryLoad(out var error));
        Assert.Contains(_path, error);
    }

    [Fact]
    public void A_failed_write_changes_nothing()
    {
        Directory.CreateDirectory(_path);
        try
        {
            var file = new IdRangeFile(_path);
            Assert.False(file.TryPut(Entry(1, new IdSpan(100, 10)), out var error));
            Assert.NotNull(error);
            Assert.Empty(file.Live);
            Assert.Equal(1, file.Above);
        }
        finally
        {
            Directory.Delete(_path, recursive: true);
        }
    }

    [Fact]
    public void A_span_is_valid_only_inside_the_item_id_bounds()
    {
        Assert.True(new IdSpan(1, 1).Valid);
        Assert.True(new IdSpan(ItemIdAuthority.MaxItemId, 1).Valid);
        Assert.False(new IdSpan(ItemIdAuthority.MaxItemId, 2).Valid);
        Assert.False(new IdSpan(0, 1).Valid);
        Assert.False(new IdSpan(5, 0).Valid);
    }
}
