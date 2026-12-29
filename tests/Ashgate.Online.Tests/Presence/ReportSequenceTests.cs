using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Tests.Protocol;

namespace Ashgate.Online.Tests.Presence;

public class ReportSequenceTests
{
    private static readonly PresencePose Spawn = new(0, 0, 22, 0, PoseState.Idle, PoseFlags.None);

    private static PoseReportMessage Report(uint seq, float z) => new(seq, new PresencePose(0, 0, z, 0, PoseState.Moving, PoseFlags.None), PresenceSamples.Input(seq));

    [Fact]
    public void The_numbers_go_on_within_one_join_and_start_again_at_1_on_the_next()
    {
        var reports = new ReportSequence();
        Assert.Equal([1u, 2u, 3u], new[] { reports.Next(1, 1), reports.Next(1, 1), reports.Next(1, 1) });
        // The dungeon's join: its scene's reports start again.
        Assert.Equal(1u, reports.Next(2, 2));
        Assert.Equal(2u, reports.Next(2, 2));
        // Back in town: a third join, again from 1.
        Assert.Equal(1u, reports.Next(3, 3));
    }

    [Fact]
    public void A_scene_left_behind_on_an_earlier_join_gets_no_number_and_takes_none_from_the_new_join()
    {
        var reports = new ReportSequence();
        reports.Next(1, 1);
        reports.Next(1, 1);
        // The dungeon answered the join while the town's scene is still up: the town's reports stop.
        Assert.Null(reports.Next(2, 1));
        Assert.Null(reports.Next(2, 1));
        Assert.Equal(1u, reports.Next(2, 2));
        Assert.Equal(1u, reports.Last);
    }

    [Fact]
    public void A_scene_reloaded_on_the_same_join_goes_on_counting_so_the_server_takes_its_reports()
    {
        var reports = new ReportSequence();
        var town = new TownPresence(new PresenceTuning(), Spawn, _ => { });
        town.Join(1, 11, "Ann", 0);
        for (var i = 0; i < 5; i++) Assert.Equal(ReportOutcome.Taken, town.Report(1, Report(reports.Next(1, 1)!.Value, 22 - 0.1f * i), i + 1));
        // The same scene type entered again on the same join (no new join): the count goes on, nothing is stale.
        Assert.Equal(ReportOutcome.Taken, town.Report(1, Report(reports.Next(1, 1)!.Value, 21.5f), 6));
        Assert.Equal(0, town.StaleReports);
    }

    [Fact]
    public void A_new_server_takes_every_report_from_the_first_and_none_is_stale()
    {
        var reports = new ReportSequence();
        var townServer = new TownPresence(new PresenceTuning(), Spawn, _ => { });
        townServer.Join(7, 11, "Ann", 0);
        for (var i = 0; i < 300; i++) townServer.Report(7, Report(reports.Next(1, 1)!.Value, 22), i + 1);
        Assert.Equal(300u, townServer.LastSequenceOf(7));

        // The dungeon process: a new server, the player under its own id, judged from its own spawn.
        var dungeon = new TownPresence(new PresenceTuning(), Spawn, _ => { });
        dungeon.Join(1, 5, "Ann", 0);
        for (var i = 0; i < 20; i++) Assert.Equal(ReportOutcome.Taken, dungeon.Report(1, Report(reports.Next(2, 2)!.Value, 22 - 0.05f * i), i + 1));
        Assert.Equal(20u, dungeon.LastSequenceOf(1));
        Assert.Equal(0, dungeon.StaleReports);
        Assert.Equal(0, dungeon.Clamps);
    }

    [Fact]
    public void The_towns_numbers_reaching_the_dungeon_first_would_make_its_own_reports_stale()
    {
        // Why the numbering starts again and the town's scene stops at the dungeon's join: one late town report is enough.
        var dungeon = new TownPresence(new PresenceTuning(), Spawn, _ => { });
        dungeon.Join(1, 5, "Ann", 0);
        dungeon.Report(1, Report(300, 22), 1);
        Assert.Equal(ReportOutcome.Stale, dungeon.Report(1, Report(1, 22), 2));
    }
}
