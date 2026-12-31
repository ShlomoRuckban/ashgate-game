using Ashgate.Online.Instances;

namespace Ashgate.Online.Tests.Instances;

public class InstanceManagerTests
{
    private static readonly InstanceLimits Small = new() { FirstPort = 30000, LastPort = 30003, MaxInstances = 4, StartTimeoutTicks = 100 };

    [Fact]
    public void Live_instances_never_share_a_port_and_a_port_comes_back_only_once_its_process_is_gone()
    {
        var m = InstanceWorld.Manager(Small);
        var a = m.Start(1);
        var b = m.Start(2);
        var c = m.Start(3);
        var d = m.Start(4);
        Assert.Equal([30000, 30001, 30002, 30003], new[] { a.Port, b.Port, c.Port, d.Port });

        Assert.True(m.Fail(b.Id, InstanceFailure.LinkLost));
        Assert.Equal(StartRefusal.AtMaximum, m.TryStart(5, InstanceWorld.Roster(1), 0).Refusal);

        Assert.True(m.ProcessGone(b.Id));
        var e = m.Start(5);
        Assert.Equal(30001, e.Port);
        Assert.Equal(4, m.Live.Select(i => i.Port).Distinct().Count());
    }

    [Fact]
    public void The_maximum_refuses_the_next_start_and_a_full_port_range_refuses_it_too()
    {
        var m = InstanceWorld.Manager(Small with { MaxInstances = 2 });
        m.Start(1);
        m.Start(2);
        Assert.Equal(StartRefusal.AtMaximum, m.TryStart(3, InstanceWorld.Roster(1), 0).Refusal);

        // A maximum above the port count is clamped to it, so the range never runs out first.
        var narrow = InstanceWorld.Manager(Small with { LastPort = 30000 });
        Assert.Equal(1, narrow.Limits.MaxInstances);
        narrow.Start(1);
        Assert.Equal(StartRefusal.AtMaximum, narrow.TryStart(2, InstanceWorld.Roster(1), 0).Refusal);
    }

    [Fact]
    public void Random_starts_failures_and_exits_never_give_one_port_to_two_live_instances()
    {
        var rng = new Random(8501);
        var m = InstanceWorld.Manager(Small with { MaxInstances = 4 });
        long party = 0;
        var starts = 0;
        for (var step = 0; step < 5000; step++)
        {
            var live = m.Live.ToList();
            switch (rng.Next(4))
            {
                case 0 or 1:
                    if (m.TryStart(++party, InstanceWorld.Roster(rng.Next(1, 5)), step).Ok) starts++;
                    break;
                case 2 when live.Count > 0:
                    m.Fail(live[rng.Next(live.Count)].Id, InstanceFailure.NotAnswering);
                    break;
                case 3 when live.Count > 0:
                    m.ProcessGone(live[rng.Next(live.Count)].Id);
                    break;
            }
            var ports = m.Live.Select(i => i.Port).ToList();
            Assert.Equal(ports.Count, ports.Distinct().Count());
            Assert.True(ports.Count <= 4);
        }
        Assert.True(starts > 500, $"only {starts} starts: the walk proves nothing");
    }

    [Fact]
    public void A_start_that_misses_the_timeout_fails_and_frees_its_port_and_characters_only_once_its_process_is_gone()
    {
        var m = InstanceWorld.Manager(Small with { LastPort = 30001 });
        var released = new List<CharacterRelease>();
        m.Released += released.Add;
        var i = m.Start(1, size: 2, tick: 10);
        Assert.Equal(30000, i.Port);

        m.Update(109);
        Assert.Equal(InstanceState.Starting, i.State);
        m.Update(110);
        Assert.Equal(InstanceState.Failed, i.State);
        Assert.Equal(InstanceFailure.StartTimeout, i.Failure);
        Assert.True(i.NeedsStop);

        // Still failed but not gone: the port and both characters stay held.
        var other = m.Start(2, tick: 200);
        Assert.Equal(30001, other.Port);
        Assert.Equal(StartRefusal.AtMaximum, m.TryStart(3, InstanceWorld.Roster(1), 200).Refusal);
        Assert.All(i.Roster, r => Assert.Same(i, m.HolderOf(r.CharacterId)));
        Assert.False(m.PlayerSaved(i.Id, i.Roster[0].CharacterId, 0));
        Assert.Empty(released);
        Assert.False(m.MarkReady(i.Id));

        Assert.True(m.ProcessGone(i.Id));
        Assert.Equal(InstanceState.Failed, i.State);
        Assert.Equal(i.Roster.Select(r => new CharacterRelease(i.Id, r.CharacterId, false)), released);
        Assert.All(i.Roster, r => Assert.Null(m.HolderOf(r.CharacterId)));
        Assert.Equal(30000, m.Start(3).Port);
    }

    [Fact]
    public void Ports_go_round_robin_so_a_port_given_back_is_not_handed_out_again_at_once()
    {
        var m = InstanceWorld.Manager(Small);
        var a = m.Start(1);
        Assert.Equal(30000, a.Port);
        m.Fail(a.Id, InstanceFailure.StartTimeout);
        m.ProcessGone(a.Id);
        Assert.Equal(30001, m.Start(2).Port);
        Assert.Equal(30002, m.Start(3).Port);
        Assert.Equal(30003, m.Start(4).Port);
        // Wrapped: the first free port after the last one handed out.
        Assert.Equal(30000, m.Start(5).Port);
    }

    [Fact]
    public void An_announced_shutdown_whose_process_never_goes_fails_after_the_exit_timeout_and_keeps_its_characters()
    {
        var m = InstanceWorld.Manager(Small with { ExitTimeoutTicks = 50 });
        var released = new List<CharacterRelease>();
        m.Released += released.Add;
        var i = m.Start(1, size: 2);
        m.MarkReady(i.Id);
        m.MarkRunning(i.Id);
        m.PlayerSaved(i.Id, i.Roster[0].CharacterId, 0);
        Assert.True(m.MarkShutdownAnnounced(i.Id, 1000));
        Assert.False(m.MarkShutdownAnnounced(i.Id, 1010));

        m.Update(1049);
        Assert.Equal(InstanceState.Running, i.State);
        m.Update(1050);
        Assert.Equal(InstanceState.Failed, i.State);
        Assert.Equal(InstanceFailure.ExitTimeout, i.Failure);
        Assert.True(i.NeedsStop);
        Assert.Same(i, m.HolderOf(i.Roster[1].CharacterId));
        Assert.Single(released);

        m.ProcessGone(i.Id);
        Assert.Equal(new CharacterRelease(i.Id, i.Roster[1].CharacterId, false), released[^1]);
    }

    [Fact]
    public void An_instance_that_holds_nobody_and_never_announces_its_shutdown_fails_after_the_exit_timeout()
    {
        var m = InstanceWorld.Manager(Small with { ExitTimeoutTicks = 50 });
        var released = new List<CharacterRelease>();
        var i = m.Start(1, size: 2, tick: 100);
        m.MarkReady(i.Id);
        m.PlayerSaved(i.Id, i.Roster[0].CharacterId, 110);
        // Someone is still held: no idle clock yet.
        m.Update(115);
        Assert.Equal(InstanceState.Ready, i.State);
        m.PlayerSaved(i.Id, i.Roster[1].CharacterId, 120);
        m.Released += released.Add;

        m.Update(169);
        Assert.Equal(InstanceState.Ready, i.State);
        m.Update(170);
        Assert.Equal(InstanceFailure.EmptyTimeout, i.Failure);
        Assert.True(i.NeedsStop);
        m.ProcessGone(i.Id);
        Assert.Empty(released);
        Assert.Empty(m.Live);
    }

    [Fact]
    public void The_default_exit_timeout_outlasts_the_dungeons_worst_save_chain()
    {
        // A thrower flush plus the thrower's save, each up to the 15 s save-settle limit (plan working assumption 17).
        const int saveSettleTicks = 15 * 60;
        Assert.True(InstanceLimits.DefaultExitTimeoutTicks > 2 * saveSettleTicks);
        Assert.Equal(InstanceLimits.DefaultExitTimeoutTicks, new InstanceLimits().Sanitized().ExitTimeoutTicks);
    }

    [Fact]
    public void A_throwing_state_handler_leaves_no_character_held_when_the_process_is_gone()
    {
        var m = InstanceWorld.Manager(Small);
        var released = new List<CharacterRelease>();
        m.Released += released.Add;
        var i = m.Start(1, size: 2);
        m.StateChanged += _ => throw new InvalidOperationException("handler bug");

        Assert.Throws<InvalidOperationException>(() => m.ProcessGone(i.Id));
        Assert.Equal(2, released.Count);
        Assert.All(i.Roster, r => Assert.Null(m.HolderOf(r.CharacterId)));
        Assert.Empty(m.Live);
    }

    [Fact]
    public void Live_is_a_copy_that_can_be_walked_while_instances_come_and_go()
    {
        var m = InstanceWorld.Manager(Small);
        m.Start(1);
        m.Start(2);
        long party = 10;
        // Starting one mid-walk adds to the instances; a live view of them would throw here.
        foreach (var i in m.Live)
        {
            m.ProcessGone(i.Id);
            Assert.True(m.TryStart(++party, InstanceWorld.Roster(1), 0).Ok);
        }
        Assert.Equal(2, m.Live.Count);
    }

    [Fact]
    public void A_start_with_a_bad_roster_or_party_id_is_refused_and_takes_nothing()
    {
        var m = InstanceWorld.Manager(Small);
        var good = InstanceWorld.Member();
        Assert.Equal(StartRefusal.InvalidMember, m.TryStart(1, [good, new RosterMember(Guid.NewGuid(), (Ashgate.BackendClient.AccountRole)9, false)], 0).Refusal);
        Assert.Equal(StartRefusal.InvalidMember, m.TryStart(1, [new RosterMember(Guid.Empty, Ashgate.BackendClient.AccountRole.Player, false)], 0).Refusal);
        Assert.Equal(StartRefusal.InvalidMember, m.TryStart(1, [good, null!], 0).Refusal);
        Assert.Equal(StartRefusal.DuplicateCharacter, m.TryStart(1, [good, good with { Muted = true }], 0).Refusal);
        Assert.Equal(StartRefusal.InvalidParty, m.TryStart(0, [good], 0).Refusal);
        Assert.Equal(StartRefusal.InvalidParty, m.TryStart(-3, [good], 0).Refusal);
        Assert.Empty(m.Live);
        Assert.Null(m.HolderOf(good.CharacterId));
        Assert.True(m.TryStart(1, [good], 0).Ok);
    }

    [Fact]
    public void A_shutdown_announced_before_ready_or_after_a_failure_is_refused()
    {
        var m = InstanceWorld.Manager(Small);
        var i = m.Start(1);
        Assert.False(m.MarkShutdownAnnounced(i.Id, 0));
        m.Fail(i.Id, InstanceFailure.NotAnswering);
        Assert.False(m.MarkShutdownAnnounced(i.Id, 0));
        Assert.Null(i.ShutdownAnnouncedTick);
    }

    [Fact]
    public void A_ready_report_before_the_timeout_keeps_the_instance_alive()
    {
        var m = InstanceWorld.Manager(Small);
        var i = m.Start(1);
        Assert.True(m.MarkReady(i.Id));
        m.Update(10_000);
        Assert.Equal(InstanceState.Ready, i.State);
    }

    [Fact]
    public void The_lifecycle_runs_starting_ready_running_ended_exited_and_releases_each_character_on_its_save()
    {
        var m = InstanceWorld.Manager(Small);
        var states = new List<InstanceState>();
        var released = new List<CharacterRelease>();
        m.StateChanged += i => states.Add(i.State);
        m.Released += released.Add;
        var i = m.Start(1, size: 2);
        var (a, b) = (i.Roster[0].CharacterId, i.Roster[1].CharacterId);

        Assert.False(m.MarkRunning(i.Id));
        Assert.True(m.MarkReady(i.Id));
        Assert.True(m.MarkRunning(i.Id));
        Assert.True(m.PlayerSaved(i.Id, a, 0));
        Assert.Null(m.HolderOf(a));
        Assert.Same(i, m.HolderOf(b));
        Assert.False(m.PlayerSaved(i.Id, a, 0));
        Assert.True(m.MarkRunEnded(i.Id));
        Assert.True(m.PlayerSaved(i.Id, b, 0));
        Assert.True(m.ProcessGone(i.Id));

        Assert.Equal([InstanceState.Ready, InstanceState.Running, InstanceState.Ended, InstanceState.Exited], states);
        Assert.Equal([new CharacterRelease(i.Id, a, true), new CharacterRelease(i.Id, b, true)], released);
        Assert.Empty(m.Live);
    }

    [Fact]
    public void A_process_gone_while_holding_unsaved_characters_counts_as_failed_and_releases_them_unsaved()
    {
        var m = InstanceWorld.Manager(Small);
        var released = new List<CharacterRelease>();
        m.Released += released.Add;
        var i = m.Start(1, size: 2);
        m.MarkReady(i.Id);
        m.MarkRunning(i.Id);
        m.PlayerSaved(i.Id, i.Roster[0].CharacterId, 0);

        m.ProcessGone(i.Id);
        Assert.Equal(InstanceState.Failed, i.State);
        Assert.Equal(InstanceFailure.ProcessGone, i.Failure);
        Assert.Equal(new CharacterRelease(i.Id, i.Roster[1].CharacterId, false), released[^1]);
        Assert.False(m.ProcessGone(i.Id));
    }

    [Fact]
    public void One_instance_per_party_and_one_holder_per_character()
    {
        var m = InstanceWorld.Manager(Small);
        var i = m.Start(1);
        Assert.Equal(StartRefusal.PartyHasInstance, m.TryStart(1, InstanceWorld.Roster(1), 0).Refusal);
        Assert.Equal(StartRefusal.CharacterHeld, m.TryStart(2, [i.Roster[0]], 0).Refusal);

        var twice = InstanceWorld.Member();
        Assert.Equal(StartRefusal.DuplicateCharacter, m.TryStart(3, [twice, twice], 0).Refusal);
        Assert.Equal(StartRefusal.EmptyRoster, m.TryStart(4, [], 0).Refusal);
        Assert.Equal(StartRefusal.RosterTooLarge, m.TryStart(5, InstanceWorld.Roster(InstanceLimits.MaxRoster + 1), 0).Refusal);
        // Refusals take nothing.
        Assert.Single(m.Live);
    }

    [Fact]
    public void Each_instance_gets_its_own_secret()
    {
        var m = new InstanceManager(Small, CryptoSecretSource.Instance);
        var a = m.Start(1);
        var b = m.Start(2);
        Assert.Equal(Secrets.TextLength, a.Secret.Length);
        Assert.NotEqual(a.Secret, b.Secret);
        Assert.Matches("^[0-9a-f]{64}$", a.Secret);
    }

    [Fact]
    public void Limits_out_of_range_fall_back_to_their_defaults()
    {
        var bad = new InstanceLimits { FirstPort = 30010, LastPort = 30000, MaxInstances = 0, StartTimeoutTicks = -1, TokenExpiryTicks = 0, ExitTimeoutTicks = -5 }.Sanitized();
        Assert.Equal(new InstanceLimits(), bad);
        var high = new InstanceLimits { FirstPort = 0, LastPort = 70000, MaxInstances = 1000, StartTimeoutTicks = int.MaxValue }.Sanitized();
        Assert.Equal(InstanceLimits.DefaultFirstPort, high.FirstPort);
        Assert.Equal(InstanceLimits.DefaultLastPort, high.LastPort);
        // 1,000 is clamped to the cap, then to the 20 ports of the default range.
        Assert.Equal(InstanceLimits.DefaultLastPort - InstanceLimits.DefaultFirstPort + 1, high.MaxInstances);
        Assert.Equal(InstanceLimits.MaxMaxInstances, new InstanceLimits { FirstPort = 1, LastPort = 1000, MaxInstances = 1000 }.Sanitized().MaxInstances);
        Assert.Equal(InstanceLimits.MaxTicks, high.StartTimeoutTicks);
        var one = new InstanceLimits { FirstPort = 5, LastPort = 5 }.Sanitized();
        Assert.Equal(new InstanceLimits { FirstPort = 5, LastPort = 5, MaxInstances = 1 }, one);
        Assert.Equal(one, one.Sanitized());
    }

    [Fact]
    public void The_link_silence_limit_spans_at_least_two_pings()
    {
        var defaults = new InstanceLimits().Sanitized();
        Assert.Equal(InstanceLimits.DefaultLinkPingTicks, defaults.LinkPingTicks);
        Assert.Equal(InstanceLimits.DefaultLinkSilenceTicks, defaults.LinkSilenceTicks);
        var shortSilence = new InstanceLimits { LinkPingTicks = 600, LinkSilenceTicks = 60 }.Sanitized();
        Assert.Equal(600, shortSilence.LinkPingTicks);
        Assert.Equal(1200, shortSilence.LinkSilenceTicks);
        Assert.Equal(1200, new InstanceLimits { LinkPingTicks = 600, LinkSilenceTicks = 600 }.Sanitized().LinkSilenceTicks);
        Assert.Equal(1300, new InstanceLimits { LinkPingTicks = 600, LinkSilenceTicks = 1300 }.Sanitized().LinkSilenceTicks);
        var longPing = new InstanceLimits { LinkPingTicks = int.MaxValue, LinkSilenceTicks = 60 }.Sanitized();
        Assert.Equal(InstanceLimits.MaxTicks / 2, longPing.LinkPingTicks);
        Assert.Equal(InstanceLimits.MaxTicks, longPing.LinkSilenceTicks);
        Assert.Equal(shortSilence, shortSilence.Sanitized());
    }
}
