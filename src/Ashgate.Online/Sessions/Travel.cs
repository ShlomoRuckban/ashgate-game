using Ashgate.Online.Protocol;

namespace Ashgate.Online.Sessions;

/// <summary>Which way a <see cref="Travel"/> goes.</summary>
public enum TravelLeg
{
    /// <summary>From the town to the dungeon the town handed the player to, with its one-use token.</summary>
    ToDungeon,

    /// <summary>From a dungeon that sent the player back (or couldn't load it) to the town, joining it again with the login's session.</summary>
    ToTown,
}

/// <summary>Where the connection a <see cref="Travel"/> drives is, as the game's connection shows it.</summary>
public enum TravelLink
{
    Connecting,

    /// <summary>Welcomed by the server.</summary>
    Connected,

    /// <summary>Not up any more: refused, failed, lost or closed (<see cref="TravelView.End"/> says how).</summary>
    Ended,
}

/// <summary>What a <see cref="Travel"/> sees of its connection on one frame.</summary>
/// <param name="Join">The server's answer to the join, or null before it came.</param>
/// <param name="StateIn">Both the player's item and skill state came.</param>
/// <param name="Text">The connection's own text for how it ended (placeholder text), for <see cref="TravelLink.Ended"/>.</param>
/// <param name="Handoff">The town's answer to the join when it routed the character to the dungeon holding it, or null.</param>
public readonly record struct TravelView(TravelLink Link, JoinResultMessage? Join = null, bool StateIn = false, JoinEnd End = JoinEnd.Lost,
    DisconnectReason Goodbye = DisconnectReason.Unknown, string Text = "", DungeonHandoffMessage? Handoff = null);

public enum TravelActionKind
{
    /// <summary>Nothing to do this frame.</summary>
    Wait,

    /// <summary>Connect to the leg's server (leaving the one the connection is on, with a goodbye).</summary>
    Connect,

    /// <summary>Send the leg's join: the dungeon token, or the session token to the town.</summary>
    SendJoin,

    /// <summary>The attempt failed and is tried again after a wait: close the connection and show <see cref="TravelAction.Text"/>; a <see cref="Connect"/> follows.</summary>
    Retry,

    /// <summary>The join and the player's state are in: load the leg's scene. The travel is over.</summary>
    Enter,

    /// <summary>
    /// The dungeon gave the character back to the town, or was lost or went silent after the join went out: start a
    /// <see cref="TravelLeg.ToTown"/> travel. This one is over.
    /// </summary>
    BackToTown,

    /// <summary>
    /// The town answered the join with the dungeon still holding the character (<see cref="TravelAction.Handoff"/>): start a
    /// <see cref="TravelLeg.ToDungeon"/> travel with it. This one is over.
    /// </summary>
    ToDungeon,

    /// <summary>The travel failed for good: leave for the login screen with <see cref="TravelAction.Text"/>. The travel is over.</summary>
    Fail,
}

public readonly record struct TravelAction(TravelActionKind Kind, string Text = "", DungeonHandoffMessage? Handoff = null);

/// <summary>
/// One hop of the online world between the town and a dungeon (M8.5b2b1), engine-free; the game's glue does what each
/// <see cref="Step"/> answers. It connects, sends the join once welcomed, and enters once the join and the player's state are in.
/// To the town it tries again by <see cref="JoinRetry"/>'s rules (a dungeon that just let the character go makes the town refuse
/// <see cref="JoinRefusal.InDungeon"/> for a moment); a town that answers with the dungeon still holding the character (the
/// connection to it dropped but the run goes on) turns it into a travel to that dungeon. To a dungeon it tries again only while the token is unused: before the join
/// went out (the dungeon unreachable, full or slow to welcome) or when the dungeon wasn't ready for joins
/// (<see cref="JoinRefusal.ServerStarting"/> reads no token); a dungeon that gives the character back
/// (<see cref="JoinRefusal.BackToTown"/> or a <see cref="DisconnectReason.ReturnedToTown"/> goodbye) turns it into a travel to the
/// town, and so does a dungeon lost after the join went out with no goodbye, or one that never answered the join (it crashed or hung
/// mid-hop): the town then routes the player back to a dungeon still holding it, or reads it in town once that dungeon is gone.
/// Every hop has <see cref="JoinBudget"/>'s time; past it, it fails with the last reason (a dungeon's unanswered join goes back
/// to town instead). Counted from frame deltas.
/// </summary>
public sealed class Travel
{
    private readonly JoinBudget _budget;
    private bool _started;
    private double _retryIn;
    private string? _lastFailure;
    private readonly string _address;
    private readonly int _port;

    /// <param name="budgetMs">The hop's time budget, its retries included (the client's Enter world budget).</param>
    /// <param name="address">The server the leg connects to, named in the player's text when a dungeon can't be reached.</param>
    public Travel(TravelLeg leg, int budgetMs, string address = "", int port = 0)
    {
        Leg = leg;
        _budget = new JoinBudget(budgetMs);
        _address = address;
        _port = port;
    }

    public TravelLeg Leg { get; }

    /// <summary>The attempt that is out (1 for the first), 0 before the first step.</summary>
    public int Attempt { get; private set; }

    /// <summary>The current attempt sent its join.</summary>
    public bool JoinSent { get; private set; }

    /// <summary>The travel answered <see cref="TravelActionKind.Enter"/>, <see cref="TravelActionKind.BackToTown"/> or <see cref="TravelActionKind.Fail"/>.</summary>
    public bool Over { get; private set; }

    /// <summary>A failed attempt waits to be tried again.</summary>
    public bool Waiting => _retryIn > 0;

    public TravelAction Step(double delta, TravelView view)
    {
        if (Over) return new(TravelActionKind.Wait);
        if (!_started)
        {
            _started = true;
            Attempt = 1;
            return new(TravelActionKind.Connect);
        }
        var complete = view is { Link: TravelLink.Connected, Join.Joined: true, StateIn: true };
        if (_budget.Advance(delta) && !complete)
        {
            var gaveUp = ConnectionText.GaveUp(view.Link == TravelLink.Connected && !JoinSent ? null : _lastFailure, _budget.TotalSeconds);
            return End(UnansweredDungeon(view) ? TravelActionKind.BackToTown : TravelActionKind.Fail, gaveUp);
        }
        if (_retryIn > 0)
        {
            _retryIn -= delta;
            if (_retryIn > 0) return new(TravelActionKind.Wait);
            _retryIn = 0;
            JoinSent = false;
            return new(TravelActionKind.Connect);
        }
        // The dungeon still holds the character (the connection dropped but the run goes on): back there with the fresh token.
        if (Leg == TravelLeg.ToTown && view is { Link: TravelLink.Connected, Handoff: { } handoff })
        {
            Over = true;
            return new(TravelActionKind.ToDungeon, "", handoff);
        }
        if (view.Join is { Joined: false } refused)
        {
            var text = ConnectionText.JoinRefused(refused.Refusal);
            if (Leg == TravelLeg.ToDungeon && refused.Refusal == JoinRefusal.BackToTown) return End(TravelActionKind.BackToTown, text);
            if (RetriesRefusal(refused.Refusal)) return Retry(text);
            return End(TravelActionKind.Fail, text);
        }
        switch (view.Link)
        {
            case TravelLink.Connecting:
                return new(TravelActionKind.Wait);
            case TravelLink.Connected:
                if (complete) return End(TravelActionKind.Enter, "");
                if (JoinSent) return new(TravelActionKind.Wait);
                JoinSent = true;
                _lastFailure = ConnectionText.JoinNoAnswer;
                return new(TravelActionKind.SendJoin);
            default:
                var why = Leg == TravelLeg.ToDungeon && view.End == JoinEnd.CouldNotConnect ? ConnectionText.CouldNotReachDungeon(_address, _port)
                    : view.Text.Length > 0 ? view.Text : ConnectionText.Lost;
                if (Leg == TravelLeg.ToDungeon && view is { End: JoinEnd.Goodbye, Goodbye: DisconnectReason.ReturnedToTown }) return End(TravelActionKind.BackToTown, why);
                if (Leg == TravelLeg.ToDungeon && JoinSent && view.End is JoinEnd.Lost or JoinEnd.JoinTimedOut) return End(TravelActionKind.BackToTown, why);
                if (RetriesEnd(view.End, view.Goodbye)) return Retry(why);
                return End(TravelActionKind.Fail, why);
        }
    }

    // The token went out and the dungeon never answered it: it may still hold the character, or may be gone, and the town knows which.
    private bool UnansweredDungeon(TravelView view) => Leg == TravelLeg.ToDungeon && JoinSent && view.Join is null;

    private bool RetriesRefusal(JoinRefusal refusal) => Leg == TravelLeg.ToTown
        ? JoinRetry.ShouldRetry(Attempt, JoinEnd.JoinRefused, refusal: refusal)
        : refusal == JoinRefusal.ServerStarting && Attempt < JoinRetry.MaxAttempts;

    // A dungeon's token works once: an attempt that sent it is never tried again.
    private bool RetriesEnd(JoinEnd end, DisconnectReason goodbye) =>
        (Leg == TravelLeg.ToTown || !JoinSent) && JoinRetry.ShouldRetry(Attempt, end, goodbye);

    private TravelAction Retry(string why)
    {
        _retryIn = JoinRetry.DelayAfter(Attempt);
        Attempt++;
        _lastFailure = why;
        return new(TravelActionKind.Retry, why);
    }

    private TravelAction End(TravelActionKind kind, string text)
    {
        Over = true;
        return new(kind, text);
    }
}
