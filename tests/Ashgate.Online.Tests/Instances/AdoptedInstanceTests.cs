using Ashgate.Online.Diagnostics;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Instances;

/// <summary>A restarted town taking over the live instances its range file kept: what it holds, how the dungeon relinks, and when it gives up.</summary>
public class AdoptedInstanceTests
{
    private const string Secret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly InstanceLimits Limits = new() { FirstPort = 24651, LastPort = 24654, RelinkTicks = 100, ExitTimeoutTicks = 50 };

    private readonly List<string> _logLines = [];
    private readonly InstanceManager _manager;
    private readonly RefusedPacketLog _log = new(_ => { });

    public AdoptedInstanceTests()
    {
        _manager = InstanceWorld.Manager(Limits, _logLines);
    }

    private static LiveInstanceRanges Entry(long id, int port, params Guid[] held) =>
        new(id, 9, port, [new IdSpan(1000, 100)], held) { SecretHash = Secrets.Hash(Secret) };

    private static byte[] Packet(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var p, out var r, ControlLink.Catalog), $"encode refused: {r}");
        return p;
    }

    private DungeonInstance Adopt(LiveInstanceRanges entry, long tick = 0)
    {
        var instance = _manager.Adopt(entry, tick, out var problem);
        Assert.True(instance is not null, problem);
        return instance!;
    }

    [Fact]
    public void An_adopted_instance_keeps_its_id_port_and_characters_and_later_starts_go_above_and_beside_it()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var adopted = Adopt(Entry(5, 24652, a, b));

        Assert.Equal(5, adopted.Id);
        Assert.Equal(24652, adopted.Port);
        Assert.True(adopted.Adopted);
        Assert.Equal(InstanceState.Running, adopted.State);
        Assert.False(adopted.Linked);
        Assert.Equal(Limits.Sanitized().AdoptedRelinkWaitTicks, adopted.RelinkBy);
        Assert.Same(adopted, _manager.HolderOf(a));
        Assert.Same(adopted, _manager.HolderOf(b));

        var started = new[] { _manager.Start(1), _manager.Start(2), _manager.Start(3) };
        Assert.All(started, s => Assert.True(s.Id > 5));
        Assert.DoesNotContain(started, s => s.Port == 24652);
        // A roster with an adopted character can't start elsewhere.
        Assert.Equal(StartRefusal.CharacterHeld, _manager.TryStart(4, [new RosterMember(a, BackendClient.AccountRole.Player, false)], 0).Refusal);
    }

    [Fact]
    public void An_entry_without_a_secret_gets_a_new_id_and_can_never_relink()
    {
        _manager.Start(1);
        var a = Guid.NewGuid();
        var adopted = Adopt(Entry(1, 24653, a) with { SecretHash = null });
        Assert.NotEqual(1, adopted.Id);
        Assert.Null(adopted.SecretHash);

        var link = new InstanceLink(_manager, _log, 7);
        var outcome = link.Receive(Packet(new LinkRelink(adopted.Id, Secret, [a])), 1);
        Assert.Equal(RefusalReason.BadLinkHello, outcome.Refusal);
        Assert.False(adopted.Linked);
    }

    [Fact]
    public void A_relink_with_the_secret_links_the_adopted_instance_and_releases_as_saved_what_it_let_go_meanwhile()
    {
        var kept = Guid.NewGuid();
        var letGo = Guid.NewGuid();
        var adopted = Adopt(Entry(5, 24652, kept, letGo));
        var released = new List<CharacterRelease>();
        _manager.Released += released.Add;

        var link = new InstanceLink(_manager, _log, 7);
        var outcome = link.Receive(Packet(new LinkRelink(5, Secret, [kept])), 30);

        Assert.Equal(new LinkRelinked(5), outcome.Reply);
        Assert.False(outcome.Close);
        Assert.Equal(LinkState.Linked, link.State);
        Assert.Same(adopted, link.Instance);
        Assert.True(adopted.Linked);
        Assert.Null(adopted.RelinkBy);
        Assert.Equal(new CharacterRelease(5, letGo, true), Assert.Single(released));
        Assert.Same(adopted, _manager.HolderOf(kept));
        Assert.Null(_manager.HolderOf(letGo));

        // Linked, its relink deadline is gone, and it reports as any instance does.
        _manager.Update(Limits.Sanitized().AdoptedRelinkWaitTicks + 1);
        Assert.Equal(InstanceState.Running, adopted.State);
        Assert.Null(link.Receive(Packet(new PlayerSaved(kept)), 31).Refusal);
        Assert.Null(_manager.HolderOf(kept));
    }

    [Fact]
    public void A_wrong_secret_an_unknown_id_a_second_relink_a_started_instance_and_a_plain_hello_are_refused()
    {
        var a = Guid.NewGuid();
        var adopted = Adopt(Entry(5, 24652, a));
        var started = _manager.Start(1);
        IMessage[] refused =
        [
            new LinkRelink(5, new string('0', Secrets.TextLength), [a]),
            new LinkRelink(6, Secret, [a]),
            new LinkRelink(started.Id, started.Secret, [.. started.Held]),
            new LinkHello(5, Secret),
        ];
        foreach (var message in refused)
        {
            var link = new InstanceLink(_manager, _log, 7);
            var outcome = link.Receive(Packet(message), 1);
            Assert.Equal(RefusalReason.BadLinkHello, outcome.Refusal);
            Assert.True(outcome.Close);
        }
        Assert.False(adopted.Linked);
        Assert.False(started.Linked);

        var first = new InstanceLink(_manager, _log, 8);
        Assert.Equal(new LinkRelinked(5), first.Receive(Packet(new LinkRelink(5, Secret, [a])), 2).Reply);
        var second = new InstanceLink(_manager, _log, 9);
        Assert.Equal(RefusalReason.BadLinkHello, second.Receive(Packet(new LinkRelink(5, Secret, [a])), 3).Refusal);
        // Once linked, a relink on the same link is refused like a second hello.
        Assert.Equal(RefusalReason.UnexpectedMessage, first.Receive(Packet(new LinkRelink(5, Secret, [a])), 4).Refusal);
    }

    [Fact]
    public void An_adopted_instance_that_doesnt_relink_in_time_fails_and_its_characters_wait_for_its_process_to_be_gone()
    {
        var a = Guid.NewGuid();
        var adopted = Adopt(Entry(5, 24652, a), tick: 10);
        var wait = Limits.Sanitized().AdoptedRelinkWaitTicks;

        _manager.Update(10 + wait - 1);
        Assert.Equal(InstanceState.Running, adopted.State);
        _manager.Update(10 + wait);
        Assert.Equal(InstanceState.Failed, adopted.State);
        Assert.Equal(InstanceFailure.NotRelinked, adopted.Failure);
        Assert.True(adopted.NeedsStop);
        Assert.Same(adopted, _manager.HolderOf(a));
        // Failed, it can't relink any more.
        Assert.Equal(RefusalReason.BadLinkHello, new InstanceLink(_manager, _log, 7).Receive(Packet(new LinkRelink(5, Secret, [a])), 10 + wait).Refusal);

        var released = new List<CharacterRelease>();
        _manager.Released += released.Add;
        Assert.True(_manager.ProcessGone(5));
        Assert.Equal(new CharacterRelease(5, a, false), Assert.Single(released));
        Assert.Null(_manager.HolderOf(a));
        Assert.Null(_manager.Find(5));
    }

    [Fact]
    public void A_character_another_instance_holds_stays_with_it_and_a_port_not_reserved_isnt_given_back()
    {
        var shared = Guid.NewGuid();
        var own = Guid.NewGuid();
        var first = Adopt(Entry(5, 24652, shared));
        var second = Adopt(Entry(6, 24652, shared, own));

        Assert.Same(first, _manager.HolderOf(shared));
        Assert.Same(second, _manager.HolderOf(own));
        Assert.Equal(new[] { own }, second.Held);
        Assert.Contains(_logLines, l => l.Contains("1 of its characters stay with the instance already holding them", StringComparison.Ordinal));

        // The second entry's port was the first's: the second's end mustn't free it for a new start.
        _manager.ProcessGone(6);
        var starts = new[] { _manager.Start(1), _manager.Start(2), _manager.Start(3) };
        Assert.DoesNotContain(starts, s => s.Port == 24652);
    }

    [Fact]
    public void A_port_outside_this_towns_range_is_adopted_without_a_reservation()
    {
        var adopted = Adopt(Entry(5, 30000, Guid.NewGuid()));
        Assert.Equal(30000, adopted.Port);
        _manager.Start(1);
        _manager.Start(2);
        _manager.Start(3);
        // Every slot is used, but a port is still free: the adopted one took none of the range.
        Assert.Equal(StartRefusal.AtMaximum, _manager.TryStart(4, InstanceWorld.Roster(1), 0).Refusal);
        _manager.ProcessGone(5);
        Assert.Equal(24654, _manager.Start(4).Port);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_entry_naming_no_instance_or_no_roster_isnt_adopted(long id)
    {
        Assert.Null(_manager.Adopt(Entry(id, 24652, Guid.NewGuid()), 0, out var problem));
        Assert.NotNull(problem);
        Assert.Null(_manager.Adopt(Entry(5, 24652, Guid.Empty), 0, out _));
        var twice = Guid.NewGuid();
        Assert.Null(_manager.Adopt(Entry(5, 24652, twice, twice), 0, out _));
        Assert.Empty(_manager.Live);
    }

    [Fact]
    public void An_adopted_instance_holding_nobody_fails_after_the_exit_timeout_like_any_empty_instance()
    {
        var adopted = Adopt(Entry(5, 24652));
        Assert.Equal(0, adopted.EmptySinceTick);
        _manager.Update(Limits.Sanitized().ExitTimeoutTicks);
        Assert.Equal(InstanceFailure.EmptyTimeout, adopted.Failure);
    }

    [Fact]
    public void The_relink_window_and_the_towns_wait_are_sanitized_and_the_wait_outlasts_the_dungeons_window_and_its_saves()
    {
        var limits = new InstanceLimits { RelinkTicks = 0, RelinkRetryTicks = InstanceLimits.MaxTicks + 1 }.Sanitized();
        Assert.Equal(InstanceLimits.DefaultRelinkTicks, limits.RelinkTicks);
        Assert.Equal(InstanceLimits.MaxTicks, limits.RelinkRetryTicks);
        Assert.Equal(limits.RelinkTicks + limits.ExitTimeoutTicks, limits.AdoptedRelinkWaitTicks);
    }
}
