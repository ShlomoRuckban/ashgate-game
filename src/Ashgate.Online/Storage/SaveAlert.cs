namespace Ashgate.Online.Storage;

public enum SaveAlertKind
{
    /// <summary>A 409 the queue's own resends can't explain: another writer, which one holder per character rules out. Writing stopped.</summary>
    UnexplainedConflict,

    /// <summary>The character is gone (deleted while online). Writing stopped; the server removes the player with a notice.</summary>
    NotFound,

    /// <summary>The store answered a write or its settling read in a way that says nothing about it (a bad answer, a fault, a refused read). Writing stopped.</summary>
    Refused,

    /// <summary>
    /// The backend refused the write's data (400, 413, 422, or too big to send): the same data is refused on every try and
    /// after a restart, so the character can't be saved until its data changes. Writing stopped.
    /// </summary>
    Rejected,

    /// <summary>A write (or the read settling it) is still unsettled after <see cref="SaveTuning.AlertAfterTries"/> tries (a refused server key, 401 or 403, among them); the queue keeps trying.</summary>
    StillUnsettled,

    /// <summary>The other side of a trade stopped writing before its first-phase write settled, so this character's later writes wait for good.</summary>
    TradeBlocked,

    /// <summary>A stopping server gave up waiting: the character's last changes may not be stored.</summary>
    UnsettledAtShutdown,
}

/// <summary>An alert about one character's saves, for the server's log (and, later, its operators).</summary>
public sealed record SaveAlert(Guid CharacterId, long PlayerId, SaveAlertKind Kind, string Text);

/// <summary>
/// A released character: <see cref="Saved"/> when its last write settled and it was let go (the server may hand it on);
/// otherwise <see cref="Problem"/> says why it couldn't be saved, and the server keeps holding it in memory (a deleted
/// character apart).
/// </summary>
public sealed record CharacterRelease(Guid CharacterId, long PlayerId, bool Saved, string? Problem);
