using Ashgate.Online.Protocol;

namespace Ashgate.Online.Parties;

/// <summary>
/// A client's picture of its party, built only from what the server sends: the last <see cref="PartyStateMessage"/>, the invites
/// waiting for an answer (each until the server says it was answered, ran out or was cancelled) and the chat lines the party
/// messages make. Engine-free, so the party frame and the scenarios' second connections read the same thing.
/// </summary>
public sealed class PartyView
{
    private static readonly PartyStateMessage NoParty = new(0, 0, PartyPhase.Open, 0, []);
    private readonly List<PartyInviteMessage> _invites = [];

    /// <summary>The player this client plays (the server's id); notices read from its side.</summary>
    public long Self { get; set; }

    public PartyStateMessage State { get; private set; } = NoParty;

    public bool InParty => State.PartyId != 0;

    public bool IsLeader => InParty && State.Leader == Self;

    /// <summary>The members other than this player, in join order.</summary>
    public IEnumerable<PartyMemberEntry> Others => State.Members.Where(m => m.Player != Self);

    /// <summary>Invites waiting for this player's answer, oldest first (one per inviter).</summary>
    public IReadOnlyList<PartyInviteMessage> Invites => _invites;

    /// <summary>Party messages applied since the last <see cref="Clear"/> (scenarios wait on it).</summary>
    public int Applied { get; private set; }

    /// <summary>Forgets everything (a new session, or leaving the world).</summary>
    public void Clear()
    {
        State = NoParty;
        _invites.Clear();
        _answering.Clear();
        Applied = 0;
    }

    /// <summary>The accept or decline of <paramref name="inviter"/>'s invite went out as command <paramref name="sequence"/>.</summary>
    public void Answering(uint sequence, long inviter)
    {
        // Answers the server never gave back (a lost connection) are dropped with Clear; this only bounds a long session.
        if (_answering.Count >= MaxAnswering) _answering.Clear();
        _answering[sequence] = inviter;
    }

    private const int MaxAnswering = 64;
    private readonly Dictionary<uint, long> _answering = [];

    /// <summary>Takes in one message from the server; returns the chat line it makes, or null (also for any other message).</summary>
    public string? Apply(IMessage message)
    {
        switch (message)
        {
            case PartyStateMessage state:
                Applied++;
                State = state;
                return null;
            case PartyInviteMessage invite:
                Applied++;
                _invites.RemoveAll(i => i.Inviter == invite.Inviter);
                _invites.Add(invite);
                return PartyText.Invited(invite.InviterName);
            case PartyNoticeMessage notice:
                Applied++;
                // The invited player is the notice's player for every invite event; a join ends the invite it answered.
                if (notice.Player == Self && notice.Event is PartyEventKind.InviteDeclined or PartyEventKind.InviteExpired
                        or PartyEventKind.InviteCancelled or PartyEventKind.Joined)
                    _invites.RemoveAll(i => i.Inviter == notice.Other);
                return PartyText.Notice(notice, Self);
            case PartyCommandResultMessage result:
                Applied++;
                // An answer to an invite the server no longer holds would otherwise leave its prompt up for good.
                if (_answering.Remove(result.Sequence, out var inviter) && result.Refusal is PartyRefusal.NoInvite or PartyRefusal.InviteExpired)
                    _invites.RemoveAll(i => i.Inviter == inviter);
                return result.Refusal == PartyRefusal.None ? null : PartyText.Refusal(result.Refusal);
            default:
                return null;
        }
    }
}
