using Ashgate.Online.Protocol;

namespace Ashgate.Online.Parties;

/// <summary>Where the dungeon start this client is in stands, as it sees it.</summary>
public enum StartView : byte
{
    None = 0,
    /// <summary>The ready check waits for answers.</summary>
    ReadyCheck = 1,
    /// <summary>Everyone is ready; <see cref="PartyView.CountdownTicks"/> runs down.</summary>
    Countdown = 2,
    /// <summary>The countdown ended (or its length isn't known): the server is launching.</summary>
    Launching = 3,
}

/// <summary>
/// A client's picture of its party, built only from what the server sends: the last <see cref="PartyStateMessage"/>, the invites
/// waiting for an answer (each until the server says it was answered, ran out or was cancelled), the dungeon start it is in (a
/// party's or its own solo start: the ready check, who answered ready, the countdown) and the chat lines the party messages make.
/// Engine-free, so the party frame and the scenarios' second connections read the same thing.
/// </summary>
public sealed class PartyView
{
    private static readonly PartyStateMessage NoParty = new(0, 0, PartyPhase.Open, 0, []);
    private readonly List<PartyInviteMessage> _invites = [];
    private readonly HashSet<long> _ready = [];

    /// <summary>The ready check or start this client is in, or 0.</summary>
    public long StartId { get; private set; }

    public StartView Start { get; private set; }

    /// <summary>Ticks left in the countdown while <see cref="Start"/> is <see cref="StartView.Countdown"/>.</summary>
    public int CountdownTicks { get; private set; }

    /// <summary>Ready checks seen opening since the last <see cref="Clear"/> (scenarios count them).</summary>
    public int ReadyChecksOpened { get; private set; }

    /// <summary>Whether <paramref name="player"/> answered Ready to the running check.</summary>
    public bool IsReady(long player) =>
        StartId != 0 && (_ready.Contains(player) || (State.StartId == StartId && State.Members.Any(m => m.Player == player && m.Ready)));

    /// <summary>One client tick: the countdown runs down, and at 0 the server is launching.</summary>
    public void Step()
    {
        if (Start != StartView.Countdown) return;
        if (--CountdownTicks <= 0)
        {
            CountdownTicks = 0;
            Start = StartView.Launching;
        }
    }

    private void EndStart()
    {
        StartId = 0;
        Start = StartView.None;
        CountdownTicks = 0;
        _ready.Clear();
    }

    private void BeginStart(long startId, StartView phase)
    {
        EndStart();
        StartId = startId;
        Start = phase;
    }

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
        EndStart();
        ReadyChecksOpened = 0;
        Applied = 0;
    }

    /// <summary>
    /// The player moved between the town and a dungeon: the invites, the answers awaited and the start belonged to the server left,
    /// so they go. Into a dungeon the party's last state stays; into town it goes too, since the town sends it again on the join
    /// only while the player is still in a party (and under a new player id).
    /// </summary>
    public void Hopped(Sessions.TravelLeg leg)
    {
        if (leg == Sessions.TravelLeg.ToTown) State = NoParty;
        _invites.Clear();
        _answering.Clear();
        EndStart();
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
                // A solo start has no party state (the empty one comes with its events), so only a party's state says where its start is.
                if (state.PartyId != 0)
                {
                    if (state.Phase == PartyPhase.Open) EndStart();
                    else if (state.StartId != StartId) BeginStart(state.StartId, state.Phase == PartyPhase.ReadyCheck ? StartView.ReadyCheck : StartView.Launching);
                }
                return null;
            case PartyCountdownMessage countdown:
                Applied++;
                if (countdown.StartId != StartId) BeginStart(countdown.StartId, StartView.Countdown);
                Start = StartView.Countdown;
                CountdownTicks = countdown.Ticks;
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
                ApplyStart(notice);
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

    private void ApplyStart(PartyNoticeMessage notice)
    {
        switch (notice.Event)
        {
            case PartyEventKind.ReadyCheckOpened:
                ReadyChecksOpened++;
                BeginStart(notice.StartId, StartView.ReadyCheck);
                break;
            case PartyEventKind.MemberReady when notice.StartId == StartId:
                _ready.Add(notice.Player);
                break;
            case PartyEventKind.StartCancelled or PartyEventKind.HandedOff when notice.StartId == StartId:
                EndStart();
                break;
        }
    }
}
