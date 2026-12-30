using Ashgate.Online.Diagnostics;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Instances;

public class InstanceLinkTests
{
    private readonly InstanceManager _manager = InstanceWorld.Manager();
    private readonly RefusedPacketLog _log = new(_ => { });

    private static byte[] Packet(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var p, out var r, ControlLink.Catalog), $"encode refused: {r}");
        return p;
    }

    private (InstanceLink Link, DungeonInstance Instance) Linked(int size = 2)
    {
        var i = _manager.Start(1, size);
        var link = new InstanceLink(_manager, _log, 7);
        var outcome = link.Receive(Packet(new LinkHello(i.Id, i.Secret)), 0);
        Assert.Equal(LinkState.Linked, link.State);
        Assert.Equal(new RosterMessage(i.Id, i.PartyId, i.Roster), outcome.Reply);
        return (link, i);
    }

    private static InstanceReady ReadyFor(DungeonInstance i) => new([.. i.Roster.Select(m => new JoinTokenEntry(m.CharacterId, new string('b', Secrets.TextLength)))]);

    [Fact]
    public void A_hello_with_the_instance_secret_links_and_is_answered_with_the_roster()
    {
        var (link, i) = Linked();
        Assert.Same(i, link.Instance);
        Assert.True(i.Linked);
    }

    [Fact]
    public void A_forged_secret_another_instance_id_or_a_second_link_is_refused_and_closed()
    {
        var i = _manager.Start(1);
        var forged = new string('0', Secrets.TextLength);
        foreach (var hello in new[] { new LinkHello(i.Id, forged), new LinkHello(i.Id + 1, i.Secret) })
        {
            var link = new InstanceLink(_manager, _log, 7);
            var outcome = link.Receive(Packet(hello), 0);
            Assert.Equal(RefusalReason.BadLinkHello, outcome.Refusal);
            Assert.True(outcome.Close);
            Assert.Equal(LinkState.Closed, link.State);
            Assert.False(i.Linked);
        }

        var first = new InstanceLink(_manager, _log, 8);
        first.Receive(Packet(new LinkHello(i.Id, i.Secret)), 0);
        var second = new InstanceLink(_manager, _log, 9);
        Assert.Equal(RefusalReason.BadLinkHello, second.Receive(Packet(new LinkHello(i.Id, i.Secret)), 0).Refusal);
        Assert.Equal(3, _log.Count(RefusalReason.BadLinkHello));
    }

    [Fact]
    public void Anything_before_the_hello_is_refused_and_closes_the_link()
    {
        var i = _manager.Start(1);
        foreach (var packet in new[] { Packet(new PlayerSaved(i.Roster[0].CharacterId)), Packet(new Ping(1, 0)), [0xFF], Packet(new TokenRequest(Guid.Empty)) })
        {
            var link = new InstanceLink(_manager, _log, 7);
            var outcome = link.Receive(packet, 0);
            Assert.True(outcome.Close);
            Assert.NotNull(outcome.Refusal);
        }
        Assert.Same(i, _manager.HolderOf(i.Roster[0].CharacterId));
    }

    [Fact]
    public void A_hello_for_a_failed_instance_is_refused()
    {
        var i = _manager.Start(1);
        _manager.Fail(i.Id, InstanceFailure.StartTimeout);
        var link = new InstanceLink(_manager, _log, 7);
        Assert.Equal(RefusalReason.BadLinkHello, link.Receive(Packet(new LinkHello(i.Id, i.Secret)), 0).Refusal);
    }

    [Fact]
    public void Ready_with_a_token_per_roster_character_marks_the_instance_ready_and_is_handed_on()
    {
        var (link, i) = Linked();
        var ready = ReadyFor(i);
        var outcome = link.Receive(Packet(ready), 5);
        Assert.Equal(ready, outcome.Message);
        Assert.Equal(InstanceState.Ready, i.State);
        // A second ready changes nothing.
        Assert.Equal(RefusalReason.UnexpectedMessage, link.Receive(Packet(ready), 6).Refusal);
    }

    [Fact]
    public void Ready_that_misses_or_adds_a_character_is_refused()
    {
        var (link, i) = Linked();
        var partial = new InstanceReady([ReadyFor(i).Tokens[0]]);
        var stranger = new InstanceReady([ReadyFor(i).Tokens[0], new JoinTokenEntry(Guid.NewGuid(), new string('c', Secrets.TextLength))]);
        var outcome = link.Receive(Packet(partial), 1);
        Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
        Assert.False(outcome.Close);
        Assert.Equal(RefusalReason.UnexpectedMessage, link.Receive(Packet(stranger), 1).Refusal);
        Assert.Equal(InstanceState.Starting, i.State);
    }

    [Fact]
    public void Player_saved_releases_the_character_and_a_save_for_one_it_does_not_hold_is_refused()
    {
        var (link, i) = Linked();
        link.Receive(Packet(ReadyFor(i)), 1);
        var a = i.Roster[0].CharacterId;
        Assert.Null(link.Receive(Packet(new PlayerSaved(a)), 2).Refusal);
        Assert.Null(_manager.HolderOf(a));

        Assert.Equal(RefusalReason.UnexpectedMessage, link.Receive(Packet(new PlayerSaved(a)), 3).Refusal);
        var other = _manager.Start(2);
        Assert.Equal(RefusalReason.UnexpectedMessage, link.Receive(Packet(new PlayerSaved(other.Roster[0].CharacterId)), 3).Refusal);
        Assert.Same(other, _manager.HolderOf(other.Roster[0].CharacterId));
    }

    [Fact]
    public void After_its_save_a_character_gets_no_token_leave_chat_line_or_party_command_through_the_link()
    {
        var (link, i) = Linked();
        link.Receive(Packet(ReadyFor(i)), 1);
        var a = i.Roster[0].CharacterId;
        link.Receive(Packet(new PlayerSaved(a)), 2);
        foreach (var m in new IMessage[] { new TokenIssued(a, new string('d', Secrets.TextLength)), new PlayerLeft(a, LeaveReason.Returned), new PartyChatLine(a, "Rook", "hi"),
            new DungeonPartyCommand(a, PartyCommand.Leave, ""), new PlayerConnection(a, false) })
        {
            var outcome = link.Receive(Packet(m), 3);
            Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
            Assert.Null(outcome.Message);
        }
        // The other member is still held, so its reports pass.
        Assert.NotNull(link.Receive(Packet(new TokenIssued(i.Roster[1].CharacterId, new string('d', Secrets.TextLength))), 3).Message);
    }

    [Fact]
    public void A_failed_instance_is_answered_only_to_pings_and_goodbyes()
    {
        var (link, i) = Linked();
        link.Receive(Packet(ReadyFor(i)), 1);
        _manager.Fail(i.Id, InstanceFailure.NotAnswering);
        var a = i.Roster[0].CharacterId;
        IMessage[] refused =
        [
            new TokenIssued(a, new string('d', Secrets.TextLength)),
            new PlayerSaved(a),
            new PlayerLeft(a, LeaveReason.LeftRun),
            new PartyChatLine(a, "Rook", "hi"),
            new RunEnded(RunOutcome.Cleared),
            new ShuttingDown(ShutdownReason.RunOver),
        ];
        foreach (var m in refused)
        {
            var outcome = link.Receive(Packet(m), 2);
            Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
            Assert.Null(outcome.Message);
        }
        Assert.Same(i, _manager.HolderOf(a));
        Assert.Equal(new Pong(1, 2, 3), link.Receive(Packet(new Ping(1, 2)), 3).Reply);
        Assert.True(link.Receive(Packet(new Disconnect(DisconnectReason.ServerShutdown, "")), 4).Close);
    }

    [Fact]
    public void A_shutdown_before_ready_is_refused()
    {
        var (link, i) = Linked();
        Assert.Equal(RefusalReason.UnexpectedMessage, link.Receive(Packet(new ShuttingDown(ShutdownReason.RunOver)), 1).Refusal);
        Assert.False(i.ShutdownAnnounced);
        link.Closed();
        Assert.Equal(InstanceFailure.LinkLost, i.Failure);
    }

    [Fact]
    public void A_save_before_ready_is_refused()
    {
        var (link, i) = Linked();
        Assert.Equal(RefusalReason.UnexpectedMessage, link.Receive(Packet(new PlayerSaved(i.Roster[0].CharacterId)), 1).Refusal);
        Assert.Same(i, _manager.HolderOf(i.Roster[0].CharacterId));
    }

    [Fact]
    public void Town_only_kinds_and_reports_about_strangers_are_refused_without_closing()
    {
        var (link, i) = Linked();
        var stranger = Guid.NewGuid();
        IMessage[] refused =
        [
            new TokenRequest(i.Roster[0].CharacterId),
            new DropPlayer(i.Roster[0].CharacterId, DropReason.Kicked),
            new DungeonSystemLine(i.Roster[0].CharacterId, "a line"),
            new IdRange(1, 10),
            new LinkHello(i.Id, i.Secret),
            new TokenIssued(stranger, null),
            new PlayerLeft(stranger, LeaveReason.Returned),
            new PlayerConnection(stranger, true),
            new PartyChatLine(stranger, "x", "y"),
            new DungeonPartyCommand(stranger, PartyCommand.Remove, "Rook"),
        ];
        foreach (var m in refused)
        {
            var outcome = link.Receive(Packet(m), 1);
            Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
            Assert.False(outcome.Close);
        }
        Assert.Equal(LinkState.Linked, link.State);
    }

    [Fact]
    public void Reports_about_roster_characters_are_handed_on_and_a_ping_is_answered()
    {
        var (link, i) = Linked();
        link.Receive(Packet(ReadyFor(i)), 1);
        var a = i.Roster[0].CharacterId;
        IMessage[] passed = [new TokenIssued(a, new string('d', Secrets.TextLength)), new PlayerLeft(a, LeaveReason.LeftRun), new PartyChatLine(a, "Rook", "hi"),
            new DungeonPartyCommand(a, PartyCommand.Leave, ""), new IdRangeRequest(3), new PlayerConnection(a, false), new PlayerConnection(a, true)];
        foreach (var m in passed) Assert.Equal(m, link.Receive(Packet(m), 1).Message);
        Assert.Equal(new Pong(4, 9, 12), link.Receive(Packet(new Ping(4, 9)), 12).Reply);
    }

    [Fact]
    public void A_dungeon_asking_the_store_for_the_next_item_id_is_refused()
    {
        var (link, i) = Linked();
        link.Receive(Packet(ReadyFor(i)), 1);
        var outcome = link.Receive(Packet(new StoreCallMessage(1, 0, 1, StoreCall.NextItemId, i.Roster[0].CharacterId, "")), 2);
        Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
        Assert.Null(outcome.Message);
    }

    [Fact]
    public void Before_ready_no_token_leave_chat_line_party_command_or_range_ask_is_handed_on()
    {
        var (link, i) = Linked();
        var a = i.Roster[0].CharacterId;
        foreach (var m in new IMessage[] { new TokenIssued(a, new string('d', Secrets.TextLength)), new PlayerLeft(a, LeaveReason.LeftRun), new PartyChatLine(a, "Rook", "hi"),
            new DungeonPartyCommand(a, PartyCommand.Leave, ""), new IdRangeRequest(0), new PlayerConnection(a, false) })
        {
            var outcome = link.Receive(Packet(m), 1);
            Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
            Assert.Null(outcome.Message);
        }
        Assert.Equal(InstanceState.Starting, i.State);
    }

    [Fact]
    public void A_token_answer_of_none_for_a_held_character_is_refused()
    {
        var (link, i) = Linked();
        link.Receive(Packet(ReadyFor(i)), 1);
        var outcome = link.Receive(Packet(new TokenIssued(i.Roster[0].CharacterId, null)), 2);
        Assert.Equal(RefusalReason.UnexpectedMessage, outcome.Refusal);
        Assert.Null(outcome.Message);
    }

    [Fact]
    public void Run_ended_then_shutdown_and_close_is_a_clean_exit()
    {
        var (link, i) = Linked(size: 1);
        link.Receive(Packet(ReadyFor(i)), 1);
        _manager.MarkRunning(i.Id);
        link.Receive(Packet(new RunEnded(RunOutcome.Cleared)), 2);
        Assert.Equal(InstanceState.Ended, i.State);
        link.Receive(Packet(new PlayerSaved(i.Roster[0].CharacterId)), 3);
        link.Receive(Packet(new ShuttingDown(ShutdownReason.RunOver)), 4);
        link.Closed();
        Assert.Equal(InstanceState.Ended, i.State);
        _manager.ProcessGone(i.Id);
        Assert.Equal(InstanceState.Exited, i.State);
    }

    [Fact]
    public void A_link_lost_without_a_shutdown_fails_the_instance_but_keeps_its_characters_until_the_process_is_gone()
    {
        var (link, i) = Linked();
        link.Receive(Packet(ReadyFor(i)), 1);
        var outcome = link.Receive(Packet(new Disconnect(DisconnectReason.ServerShutdown, "")), 2);
        Assert.True(outcome.Close);
        Assert.Equal(InstanceState.Failed, i.State);
        Assert.Equal(InstanceFailure.LinkLost, i.Failure);
        Assert.Same(i, _manager.HolderOf(i.Roster[0].CharacterId));
        Assert.Equal(LinkOutcome.None, link.Receive(Packet(new PlayerSaved(i.Roster[0].CharacterId)), 3));
        _manager.ProcessGone(i.Id);
        Assert.Null(_manager.HolderOf(i.Roster[0].CharacterId));
    }
}
