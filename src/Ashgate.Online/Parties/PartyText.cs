using Ashgate.Online.Protocol;

namespace Ashgate.Online.Parties;

/// <summary>
/// What players read about parties, as chat system lines: refusals (from the server's command answers and the client's prompt)
/// and notices. Placeholder text (PROVENANCE.md). Names are shown as sent; the chat adds every line as plain text.
/// </summary>
public static class PartyText
{
    public const string CommandFailed = "That command failed on the server. Try again.";

    public const string InviteUsage = "Type the name to invite: /invite name";

    public const string RemoveUsage = "Type the name to remove: /remove name";

    public const string NoInviteToAnswer = "You have no party invite to answer.";

    public static string NameWhich(string command) => $"You have more than one invite. Type the name: /{command} name";

    public static string NotInTown(string name) => $"No player named {name} is in town.";

    public static string Invited(string inviter) => $"{inviter} invites you to a party. Accept or decline in the prompt, or type /accept or /decline.";

    public static string Refusal(PartyRefusal reason) => reason switch
    {
        PartyRefusal.Self => "You can't do that to yourself.",
        PartyRefusal.TargetInParty => "That player is already in a party.",
        PartyRefusal.PartyFull => "The party is full.",
        PartyRefusal.AlreadyInvited => "You already invited that player.",
        PartyRefusal.TooManyInvites => "Too many invites are waiting. Try again later.",
        PartyRefusal.NoInvite => "That invite isn't there any more.",
        PartyRefusal.InviteExpired => "That invite ran out.",
        PartyRefusal.AlreadyInParty => "You are already in a party.",
        PartyRefusal.PartyStarting => "The party is starting a dungeon. Try again after.",
        PartyRefusal.NotInParty => "You are not in a party.",
        PartyRefusal.NotLeader => "Only the party leader can do that.",
        PartyRefusal.TargetNotInParty => "That player isn't in your party.",
        PartyRefusal.MembersAway => "A party member isn't in town.",
        PartyRefusal.ReadyCheckCooldown => "Wait a moment before the next ready check.",
        PartyRefusal.NoReadyCheck => "There is no ready check to answer.",
        PartyRefusal.AlreadyReady => "You are already ready.",
        PartyRefusal.NotInTown => "You need to be in town for that.",
        PartyRefusal.TargetAway => "That player isn't in town.",
        PartyRefusal.InviteCooldown => "Wait a little before inviting that player again.",
        PartyRefusal.RateLimited => "Too many party commands. Wait a moment.",
        PartyRefusal.StartLaunching => "The dungeon start is already under way.",
        PartyRefusal.Muted => "You are muted.",
        PartyRefusal.Failed => CommandFailed,
        var other => $"The party command was refused ({other}).",
    };

    /// <summary>The line for a notice as <paramref name="self"/> reads it, or null for one that shows no line.</summary>
    public static string? Notice(PartyNoticeMessage n, long self)
    {
        ArgumentNullException.ThrowIfNull(n);
        bool mine = n.Player == self, toMe = n.Other == self;
        return n.Event switch
        {
            PartyEventKind.InviteDelivered when toMe => $"You invited {n.PlayerName} to your party.",
            PartyEventKind.InviteHeld when toMe => $"Your invite to {n.PlayerName} waits until your party's dungeon start ends.",
            PartyEventKind.InviteDeclined => mine ? $"You declined {n.OtherName}'s invite." : $"{n.PlayerName} declined your invite.",
            PartyEventKind.InviteExpired => mine ? $"{n.OtherName}'s invite ran out." : $"Your invite to {n.PlayerName} ran out.",
            // Joining a party cancels the joiner's other invites: the join itself says enough.
            PartyEventKind.InviteCancelled when mine && n.Reason == PartyReason.JoinedParty => null,
            PartyEventKind.InviteCancelled => mine ? $"{n.OtherName}'s invite was cancelled." : $"Your invite to {n.PlayerName} was cancelled.",
            PartyEventKind.Joined => mine ? $"You joined {n.OtherName}'s party." : $"{n.PlayerName} joined the party.",
            PartyEventKind.Left => (mine, n.Reason) switch
            {
                (true, PartyReason.Removed) => "You were removed from the party.",
                (true, _) => "You left the party.",
                (false, PartyReason.Removed) => $"{n.PlayerName} was removed from the party.",
                (false, PartyReason.Disconnected) => $"{n.PlayerName} disconnected and left the party.",
                _ => $"{n.PlayerName} left the party.",
            },
            PartyEventKind.LeaderChanged => mine ? "You lead the party now." : $"{n.PlayerName} leads the party now.",
            PartyEventKind.Dissolved => "The party ended.",
            PartyEventKind.ReadyCheckOpened => mine ? "You opened the dungeon's ready check." : $"{n.PlayerName} opened the dungeon's ready check.",
            PartyEventKind.MemberReady => mine ? null : $"{n.PlayerName} is ready.",
            PartyEventKind.StartReady => "Everyone is ready. The dungeon starts after the countdown.",
            PartyEventKind.StartCancelled => StartCancelled(n.Reason, mine, n.PlayerName),
            _ => null,
        };
    }

    /// <summary>The line for a cancelled start, by its reason and who caused it.</summary>
    public static string StartCancelled(PartyReason reason, bool mine, string name) => reason switch
    {
        PartyReason.NotNow => mine ? "You said not now. The dungeon start is cancelled." : $"{name} said not now. The dungeon start is cancelled.",
        PartyReason.Left => $"The dungeon start is cancelled: {(mine ? "you" : name)} left the party.",
        PartyReason.Removed => $"The dungeon start is cancelled: {(mine ? "you were" : name + " was")} removed from the party.",
        PartyReason.Disconnected => $"The dungeon start is cancelled: {name} disconnected.",
        PartyReason.SavesNotSettled => "The dungeon start is cancelled: the characters couldn't be saved in time. Try again.",
        PartyReason.DungeonUnavailable => "The dungeon start is cancelled: no dungeon could be started. Try again later.",
        PartyReason.DungeonsFull => "The dungeon start is cancelled: every dungeon is in use. Try again in a few minutes.",
        _ => "The dungeon start is cancelled.",
    };

    /// <summary>The ready check panel's lines (placeholder text).</summary>
    public const string ReadyCheckTitle = "Dungeon ready check";

    public static string Countdown(int seconds) => $"Starting in {seconds} s";

    public const string Launching = "Starting the dungeon...";

    public static string MemberAnswer(string name, bool ready) => $"{name}: {(ready ? "ready" : "waiting")}";
}
