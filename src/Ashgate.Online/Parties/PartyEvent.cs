namespace Ashgate.Online.Parties;

/// <summary>Why a party action was refused. Sent to clients; values never change meaning.</summary>
public enum PartyRefusal : byte
{
    None = 0,
    /// <summary>An invite to oneself, or the leader removing themself (that is a leave).</summary>
    Self = 1,
    /// <summary>The invited player is already in a party.</summary>
    TargetInParty = 2,
    /// <summary>The party already holds its member limit.</summary>
    PartyFull = 3,
    /// <summary>This invite is already pending.</summary>
    AlreadyInvited = 4,
    /// <summary>The inviter or the invited player already has the most pending invites allowed.</summary>
    TooManyInvites = 5,
    /// <summary>No pending invite from that player.</summary>
    NoInvite = 6,
    /// <summary>The invite ran out before it was accepted.</summary>
    InviteExpired = 7,
    /// <summary>The accepting player joined a party in the meantime.</summary>
    AlreadyInParty = 8,
    /// <summary>The party is in a ready check or starting a dungeon; try again after.</summary>
    PartyStarting = 9,
    /// <summary>The player is in no party.</summary>
    NotInParty = 10,
    /// <summary>Only the leader may do this.</summary>
    NotLeader = 11,
    /// <summary>The named player isn't in the caller's party.</summary>
    TargetNotInParty = 12,
    /// <summary>A member isn't in town.</summary>
    MembersAway = 13,
    /// <summary>The party opened a ready check too recently.</summary>
    ReadyCheckCooldown = 14,
    /// <summary>The party has no ready check open.</summary>
    NoReadyCheck = 15,
    /// <summary>The member already answered Ready.</summary>
    AlreadyReady = 16,
    /// <summary>The caller isn't in town.</summary>
    NotInTown = 17,
    /// <summary>The other player (invited or inviting) isn't in town.</summary>
    TargetAway = 18,
    /// <summary>
    /// This pair's last invite was declined, ran out or was cancelled by the inviter (left, removed, disconnected, window ended,
    /// joined a party) too recently, or the invited player was removed from the inviter's party too recently.
    /// </summary>
    InviteCooldown = 19,
    /// <summary>The player sent more party commands than the budget allows; try again shortly.</summary>
    RateLimited = 20,
    /// <summary>The start's launch began: answers no longer change it.</summary>
    StartLaunching = 21,
    /// <summary>The sender is muted (an invite; leaving, removing and answering stay allowed).</summary>
    Muted = 22,
    /// <summary>The command failed on the server (logged there); the player may try again.</summary>
    Failed = 23,
}

/// <summary>What happened in the party registry. Sent to clients in notices; values never change meaning.</summary>
public enum PartyEventKind : byte
{
    /// <summary><c>Player</c> (invited) got <c>Other</c>'s invite, which runs out at <c>ExpiresTick</c>.</summary>
    InviteDelivered = 1,
    /// <summary><c>Other</c>'s invite to <c>Player</c> waits until <c>Other</c>'s party ends its start.</summary>
    InviteHeld = 2,
    InviteDeclined = 3,
    InviteExpired = 4,
    /// <summary>
    /// The invite is gone for <c>Reason</c>: a side disconnected; the inviter left or was removed; the invited player joined a
    /// party or the inviter joined another; or a side entered a dungeon.
    /// </summary>
    InviteCancelled = 5,
    /// <summary>A new party with <c>Player</c> leading (the inviter); <c>Other</c> joins it next. Never sent for a solo start.</summary>
    Formed = 6,
    Joined = 7,
    /// <summary><c>Player</c> is out of the party for <c>Reason</c>.</summary>
    Left = 8,
    /// <summary><c>Player</c> now leads.</summary>
    LeaderChanged = 9,
    /// <summary>The party ended; <c>Player</c> is its last member, now in no party.</summary>
    Dissolved = 10,
    /// <summary><c>Player</c> (the leader) opened a ready check: from here the members are frozen until the start ends.</summary>
    ReadyCheckOpened = 11,
    MemberReady = 12,
    /// <summary>Every member is ready: the dungeon start goes ahead with <see cref="PartyRegistry.StartRoster"/>.</summary>
    StartReady = 13,
    /// <summary>The ready check or the start ended without a handoff, caused by <c>Player</c> for <c>Reason</c>; the members thaw.</summary>
    StartCancelled = 14,
    /// <summary>The members are in the dungeon and thaw.</summary>
    HandedOff = 15,
    /// <summary><c>Player</c> dropped from the dungeon and stays a member while its reconnect window runs.</summary>
    Dropped = 16,
    Reconnected = 17,
    /// <summary><c>Player</c>, a member, is back in town from the dungeon.</summary>
    ReturnedToTown = 18,
}

/// <summary>Why a member left, an invite went or a start was cancelled. Sent to clients; values never change meaning.</summary>
public enum PartyReason : byte
{
    None = 0,
    Left = 1,
    Removed = 2,
    Disconnected = 3,
    /// <summary>A dropped member's reconnect window ended.</summary>
    ReconnectWindowEnded = 4,
    /// <summary>A member answered "not now" to the ready check.</summary>
    NotNow = 5,
    /// <summary>The server cancelled the start (for example, saves didn't settle in time).</summary>
    StartFailed = 6,
    /// <summary>The invited player joined a party, or the inviter joined another party.</summary>
    JoinedParty = 7,
    /// <summary>The inviting or invited player went into a dungeon.</summary>
    EnteredDungeon = 8,
    /// <summary>The server cancelled the start: a member's save didn't settle in time, or its writes stopped.</summary>
    SavesNotSettled = 9,
    /// <summary>The server cancelled the start: no dungeon could be started for it.</summary>
    DungeonUnavailable = 10,
    /// <summary>The server cancelled the start: every dungeon slot is in use.</summary>
    DungeonsFull = 11,
}

/// <summary>
/// One thing that happened. <paramref name="PartyId"/> is 0 for an invite between players in no party and for a solo start;
/// <paramref name="StartId"/> names the ready check or start for its events (opened, ready, start ready, cancelled, handed off).
/// <paramref name="Other"/>, <paramref name="ExpiresTick"/> and <paramref name="StartId"/> are 0 when the kind doesn't use them.
/// </summary>
public readonly record struct PartyEvent(
    PartyEventKind Kind, long PartyId, long Player, long Other = 0, PartyReason Reason = PartyReason.None, long ExpiresTick = 0, long StartId = 0);

/// <summary>Where a member is.</summary>
public enum MemberPlace : byte
{
    Town = 0,
    Dungeon = 1,
}

/// <summary>A party's start state. A player in no party starts through a solo start: a one-member party that exists only from its ready check to its handoff or cancel.</summary>
public enum PartyPhase : byte
{
    /// <summary>No start running.</summary>
    Open = 0,
    /// <summary>A ready check is waiting for answers; the members are frozen.</summary>
    ReadyCheck = 1,
    /// <summary>Every member is ready and the start runs until the handoff or a cancel; the members stay frozen.</summary>
    Starting = 2,
}
