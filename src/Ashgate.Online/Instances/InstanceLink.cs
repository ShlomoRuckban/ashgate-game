using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Instances;

public enum LinkState
{
    /// <summary>Connected; the first message must be a <see cref="LinkHello"/> with the instance's secret.</summary>
    AwaitingHello,
    Linked,
    Closed,
}

/// <summary>
/// What the glue does with a packet from a dungeon: hand <see cref="Message"/> to the town, send <see cref="Reply"/>
/// back, then close the link when <see cref="Close"/> is set. <see cref="Refusal"/> says why the packet was refused
/// (already counted and logged).
/// </summary>
public readonly record struct LinkOutcome(IMessage? Message, IMessage? Reply, bool Close, RefusalReason? Refusal)
{
    public static readonly LinkOutcome None = new(null, null, false, null);
}

/// <summary>
/// The town's end of one control link. Until a valid hello (or an adopted instance's <see cref="LinkRelink"/>, answered with
/// <see cref="LinkRelinked"/> instead of the roster) it accepts nothing and closes on anything else; after it,
/// the dungeon's reports move its instance through <see cref="InstanceManager"/>, and a report that doesn't fit the
/// instance (a save for a character it doesn't hold, a ready from a failed one) is refused and changes nothing.
/// </summary>
public sealed class InstanceLink(InstanceManager manager, RefusedPacketLog log, int linkId)
{
    private DungeonInstance? _instance;

    public LinkState State { get; private set; } = LinkState.AwaitingHello;

    /// <summary>The instance this link proved to be, once linked.</summary>
    public DungeonInstance? Instance => _instance;

    /// <summary>The tick of the last packet the dungeon sent since the link proved itself (its hello or relink included).</summary>
    public long LastHeardTick { get; private set; }

    /// <summary>The tick the town last pinged the dungeon over this link (<see cref="NextPing"/>).</summary>
    public long LastPingTick { get; private set; }

    private uint _pingSequence;

    /// <summary>The town's next ping over this link, sent at <paramref name="tick"/>.</summary>
    public Ping NextPing(long tick)
    {
        LastPingTick = tick;
        return new Ping(++_pingSequence, Math.Max(tick, 0));
    }

    public LinkOutcome Receive(ReadOnlyMemory<byte> packet, long tick)
    {
        if (State == LinkState.Closed) return LinkOutcome.None;
        // Any packet from a proved dungeon shows its process still runs its loop; a refused one too.
        if (State == LinkState.Linked) LastHeardTick = tick;
        if (packet.Length > 0 && ControlLink.Catalog.Find(packet.Span[0]) is { ClientMaySend: false })
            return Refuse(RefusalReason.UnexpectedMessage, tick);
        var decoded = MessageCodec.Decode(packet, ControlLink.Catalog);
        if (decoded.Message is not { } message) return Refuse(decoded.Refusal ?? RefusalReason.OutOfRange, tick);

        if (State == LinkState.AwaitingHello)
        {
            if (message is LinkRelink relink)
            {
                // Only an adopted instance waiting for its process relinks; the same refusal as a bad hello otherwise.
                if (manager.Find(relink.InstanceId) is not { Adopted: true, RelinkBy: not null, Linked: false, SecretHash: { } hash } adopted
                    || !Secrets.Match(hash, Secrets.Hash(relink.Secret)) || !manager.Relinked(adopted.Id, [.. relink.Held], tick))
                    return Refuse(RefusalReason.BadLinkHello, tick);
                adopted.Linked = true;
                _instance = adopted;
                State = LinkState.Linked;
                LastHeardTick = LastPingTick = tick;
                return new LinkOutcome(null, new LinkRelinked(adopted.Id), false, null);
            }
            if (message is not LinkHello hello) return Refuse(RefusalReason.UnexpectedMessage, tick);
            // Every refusal of a hello looks the same to the sender, so a guess learns nothing about which part was wrong.
            if (manager.Find(hello.InstanceId) is not { State: InstanceState.Starting, Linked: false } i || !Secrets.Match(i.Secret, hello.Secret))
                return Refuse(RefusalReason.BadLinkHello, tick);
            i.Linked = true;
            _instance = i;
            State = LinkState.Linked;
            LastHeardTick = LastPingTick = tick;
            return new LinkOutcome(null, new RosterMessage(i.Id, i.PartyId, i.Roster), false, null);
        }

        var instance = _instance!;
        switch (message)
        {
            case Ping ping:
                return new LinkOutcome(null, new Pong(ping.Sequence, ping.SentTick, Math.Max(tick, 0)), false, null);
            // The answer to the town's ping: hearing it is all it is for (LastHeardTick).
            case Pong:
                return LinkOutcome.None;
            case Disconnect:
                Closed();
                return new LinkOutcome(message, null, true, null);
            // A failed instance's word counts for nothing: its characters wait for its process to be gone.
            case not null when instance.State == InstanceState.Failed:
                return Refuse(RefusalReason.UnexpectedMessage, tick);
            case InstanceReady ready:
                if (!CoversRoster(instance, ready) || !manager.MarkReady(instance.Id)) return Refuse(RefusalReason.UnexpectedMessage, tick);
                break;
            case PlayerSaved saved:
                if (!manager.PlayerSaved(instance.Id, saved.CharacterId, tick)) return Refuse(RefusalReason.UnexpectedMessage, tick);
                break;
            case RunEnded:
                if (!manager.MarkRunEnded(instance.Id)) return Refuse(RefusalReason.UnexpectedMessage, tick);
                break;
            case ShuttingDown:
                if (!manager.MarkShutdownAnnounced(instance.Id, tick)) return Refuse(RefusalReason.UnexpectedMessage, tick);
                break;
            // A character already reported saved is the town's again: no token, leave, drop, chat line or party command for it may come back.
            case TokenIssued issued when !instance.Holds(issued.CharacterId):
            case PlayerLeft left when !instance.Holds(left.CharacterId):
            case PlayerConnection connection when !instance.Holds(connection.CharacterId):
            case PartyChatLine line when !instance.Holds(line.SenderCharacterId):
            case DungeonPartyCommand command when !instance.Holds(command.CharacterId):
            // One holder per character: a dungeon reads and writes only the characters it holds. Its item ids come only from its ranges.
            case StoreCallMessage call when call.Call == StoreCall.NextItemId || !instance.Holds(call.CharacterId):
            // A dungeon can always issue a token for a character it holds, so "none" for one is a fault.
            case TokenIssued { Token: null }:
            // Before ready no player is in the dungeon, so no token, leave, drop, line, command or id use (for a refill) can come from it yet.
            case TokenIssued or PlayerLeft or PlayerConnection or PartyChatLine or DungeonPartyCommand or IdRangeRequest when instance.State == InstanceState.Starting:
            case LinkHello or LinkRelink:
                return Refuse(RefusalReason.UnexpectedMessage, tick);
        }
        return new LinkOutcome(message, null, false, null);
    }

    /// <summary>
    /// The link closed (the transport dropped it, or the dungeon said goodbye). Unless the dungeon announced its
    /// shutdown first, its instance has failed: the town stops the process and waits for it to be gone.
    /// </summary>
    public void Closed()
    {
        if (State == LinkState.Closed) return;
        State = LinkState.Closed;
        if (_instance is { ShutdownAnnounced: false, ProcessGone: false } i) manager.Fail(i.Id, InstanceFailure.LinkLost);
    }

    private static bool CoversRoster(DungeonInstance instance, InstanceReady ready) =>
        ready.Tokens.Count == instance.Roster.Count
        && ready.Tokens.Select(t => t.CharacterId).ToHashSet().SetEquals(instance.Roster.Select(m => m.CharacterId));

    private LinkOutcome Refuse(RefusalReason reason, long tick)
    {
        log.Report(reason, linkId, tick);
        // Before the hello nothing is trusted, so anything refused ends the link.
        if (State != LinkState.AwaitingHello) return new LinkOutcome(null, null, false, reason);
        State = LinkState.Closed;
        return new LinkOutcome(null, null, true, reason);
    }
}
