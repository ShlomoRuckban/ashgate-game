using Ashgate.Online.Diagnostics;

namespace Ashgate.Online.Tests.Diagnostics;

/// <summary>The town's log of chat and commands: stamped lines, kept in memory and in a file moved aside at its size.</summary>
public sealed class ServerLogFileTests : IDisposable
{
    private static readonly DateTime Noon = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"ashgate-serverlog-{Guid.NewGuid():N}");

    private string FilePath => Path.Combine(_folder, "town.log");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static string[] Read(string path)
    {
        // The server keeps the file open; it shares it for reading.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void Each_line_is_stamped_kept_in_memory_and_appended_to_the_file_in_its_folder()
    {
        using var log = new ServerLogFile(FilePath, clock: () => Noon);
        log.Write("chat [Nearby] from player 1 (Ana): hi", 42);
        log.Write("a second line", 43);

        string[] expected = ["2026-12-30T12:00:00Z tick 42: chat [Nearby] from player 1 (Ana): hi", "2026-12-30T12:00:00Z tick 43: a second line"];
        Assert.Equal(expected, log.Last(10));
        Assert.Equal(expected, Read(FilePath));
        Assert.Equal(["2026-12-30T12:00:00Z tick 43: a second line"], log.Last(1));
        Assert.False(log.FileOff);
    }

    [Fact]
    public void Actions_are_kept_apart_numbered_and_only_the_last_ones_so_other_lines_cant_push_them_out()
    {
        using var log = new ServerLogFile(null, clock: () => Noon);
        for (var i = 0; i < ServerLogFile.KeptActions + 1; i++) log.Write($"action {i}", i, action: true);
        for (var i = 0; i < ServerLogFile.KeptLines; i++) log.Write($"chat {i}", 100 + i);

        Assert.Equal(ServerLogFile.KeptActions, log.Actions.Count);
        Assert.EndsWith(": action 1", log.Actions[0].Text);
        Assert.Equal(2, log.Actions[0].Number);
        Assert.EndsWith($": action {ServerLogFile.KeptActions}", log.Actions[^1].Text);
        Assert.DoesNotContain(log.Last(ServerLogFile.KeptLines), l => l.Contains("action", StringComparison.Ordinal));
        Assert.Equal(ServerLogFile.KeptActions + 1 + ServerLogFile.KeptLines, log.LastLines(1)[0].Number);
    }

    [Fact]
    public void A_line_cant_break_into_two_or_forge_another()
    {
        using var log = new ServerLogFile(FilePath, clock: () => Noon);
        log.Write("hi\n2026-12-30T12:00:00Z tick 1: kick by Admin", 5);
        Assert.Single(Read(FilePath));
        Assert.DoesNotContain('\n', log.Last(1)[0]);
    }

    [Fact]
    public void Before_a_line_would_pass_the_size_the_file_moves_aside_replacing_the_older_one()
    {
        using var log = new ServerLogFile(FilePath, ServerLogFile.MinMaxBytes, clock: () => Noon);
        var line = new string('x', 400);
        // Each stamped line takes about 435 bytes, so a file holds 22 or 23 before the next moves it aside.
        for (var i = 0; i < 70; i++) log.Write($"{i:D2} {line}", i);

        Assert.Equal(3, log.Rotations);
        var current = Read(FilePath);
        var older = Read(FilePath + ".1");
        Assert.True(new FileInfo(FilePath).Length <= ServerLogFile.MinMaxBytes);
        Assert.True(new FileInfo(FilePath + ".1").Length <= ServerLogFile.MinMaxBytes);
        Assert.EndsWith($"69 {line}", current[^1]);
        // The older file ends right where the current one starts: nothing lost between them, only the oldest file is gone.
        Assert.Equal(int.Parse(older[^1].Split(": ")[1][..2]) + 1, int.Parse(current[0].Split(": ")[1][..2]));
        Assert.False(File.Exists(FilePath + ".2"));
    }

    [Fact]
    public void A_restarted_server_appends_and_counts_what_the_file_already_holds()
    {
        using (var first = new ServerLogFile(FilePath, ServerLogFile.MinMaxBytes, clock: () => Noon))
            for (var i = 0; i < 20; i++) first.Write(new string('a', 400), i);
        using var second = new ServerLogFile(FilePath, ServerLogFile.MinMaxBytes, clock: () => Noon);
        Assert.Empty(second.Last(5));
        // About 431 bytes a line: the first server's 20 and three more fit the 10,000 bytes; the fourth moves the file aside.
        for (var i = 0; i < 4; i++) second.Write(new string('b', 400), i);
        Assert.Equal(1, second.Rotations);
        Assert.Equal(23, Read(FilePath + ".1").Length);
        Assert.Single(Read(FilePath));
    }

    [Fact]
    public void Memory_keeps_only_the_last_lines()
    {
        using var log = new ServerLogFile(null, clock: () => Noon);
        for (var i = 0; i < ServerLogFile.KeptLines + 5; i++) log.Write($"line {i}", i);
        var kept = log.Last(ServerLogFile.KeptLines + 5);
        Assert.Equal(ServerLogFile.KeptLines, kept.Count);
        Assert.EndsWith("line 5", kept[0]);
        Assert.True(log.FileOff);
        Assert.Empty(log.Last(0));
    }

    [Fact]
    public void A_file_that_cant_be_written_is_given_up_with_one_report_and_lines_stay_in_memory()
    {
        Directory.CreateDirectory(FilePath);
        var errors = new List<string>();
        using var log = new ServerLogFile(FilePath, error: errors.Add, clock: () => Noon);
        log.Write("one", 1);
        log.Write("two", 2);
        Assert.True(log.FileOff);
        Assert.Single(errors);
        Assert.Contains("can't be written", errors[0]);
        Assert.Equal(2, log.Last(5).Count);
    }

    [Fact]
    public void The_size_is_kept_in_range()
    {
        Assert.Equal(ServerLogFile.MinMaxBytes, new ServerLogFile(null, 1).MaxBytes);
        Assert.Equal(ServerLogFile.MaxMaxBytes, new ServerLogFile(null, long.MaxValue).MaxBytes);
    }
}
