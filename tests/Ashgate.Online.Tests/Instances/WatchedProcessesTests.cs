using Ashgate.Online.Instances;

namespace Ashgate.Online.Tests.Instances;

/// <summary>An adopted dungeon's process: reported exited only once the OS no longer runs it, also after a stop.</summary>
public class WatchedProcessesTests
{
    private static readonly ProcessIdentity Process = new(4242, 1_766_000_000_000);

    private sealed class Os
    {
        public bool Running { get; set; } = true;

        public bool KillWorks { get; set; }

        public List<int> Kills { get; } = [];

        public void Kill(int pid)
        {
            Kills.Add(pid);
            if (KillWorks) Running = false;
        }
    }

    [Fact]
    public void A_stopped_process_that_still_runs_is_not_reported_exited_and_is_killed_again_when_asked_again()
    {
        var os = new Os();
        var lines = new List<string>();
        var watched = new WatchedProcesses(_ => os.Running, os.Kill, lines.Add);
        watched.Watch(3, Process);
        var exited = new List<long>();

        Assert.True(watched.Stop(3, 1000, exited));
        watched.Pump(2000, exited);
        Assert.Empty(exited);
        Assert.True(watched.Contains(3));

        os.KillWorks = true;
        watched.Stop(3, 6000, exited);

        Assert.Equal([4242, 4242], os.Kills);
        Assert.Equal([3L], exited);
        Assert.False(watched.Contains(3));
        var stopped = lines.FindIndex(l => l.Contains("stopping dungeon process 4242 (instance 3, from the last town) again", StringComparison.Ordinal));
        var gone = lines.FindIndex(l => l.Contains("(instance 3, from the last town) was stopped and is gone", StringComparison.Ordinal));
        Assert.True(stopped >= 0 && gone > stopped, string.Join(" | ", lines));
    }

    [Fact]
    public void A_watched_process_that_exits_by_itself_is_reported_once_and_checks_wait_for_the_interval()
    {
        var running = true;
        var checks = 0;
        var watched = new WatchedProcesses(_ => { checks++; return running; }, _ => { });
        watched.Watch(3, Process);
        var exited = new List<long>();

        watched.Pump(1000, exited);
        watched.Pump(1200, exited);
        Assert.Equal(1, checks);
        running = false;
        watched.Pump(1400, exited);
        Assert.Empty(exited);
        watched.Pump(1500, exited);
        watched.Pump(2500, exited);

        Assert.Equal([3L], exited);
        Assert.False(watched.Stop(3, 2600, exited));
    }
}
