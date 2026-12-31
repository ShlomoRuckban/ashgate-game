using System.Globalization;
using Ashgate.BackendClient;
using Ashgate.Combat.Commands;
using Ashgate.Online.Chat;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Town;

/// <summary>A handed-off run's member its dungeon holds (<see cref="TownDungeons.FindHeld"/>): its character, account, town player id, name and role.</summary>
public sealed record HeldMember(Guid CharacterId, Guid AccountId, long PlayerId, string Name, AccountRole Role);

/// <summary>The Moderator tools' limits (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record ModerationLimits
{
    /// <summary>A week (estimate): a timed mute longer than that is better as a ban (M8.8c).</summary>
    public const int DefaultMaxMuteMinutes = 7 * 24 * 60;
    public const int MaxMaxMuteMinutes = 365 * 24 * 60;

    /// <summary>The longest timed mute, in minutes; a mute with no time lasts until the server restarts.</summary>
    public int MaxMuteMinutes { get; init; } = DefaultMaxMuteMinutes;

    public ModerationLimits Sanitized() => new()
    {
        MaxMuteMinutes = MaxMuteMinutes < 1 ? DefaultMaxMuteMinutes : Math.Min(MaxMuteMinutes, MaxMaxMuteMinutes),
    };
}

/// <summary>
/// The town's Moderator tools (design.md, Roles: kick, mute, logs; bans are M8.8c): run from the console's <c>kick</c>, <c>mute</c>,
/// <c>unmute</c> and <c>logs</c> (<see cref="TownCommands"/>), for a player online in town or held by one of the town's dungeons,
/// found by character name (any case). A caller acts only on a role below its own, never on itself, and changes or ends no mute
/// a higher role than its own set.
/// <list type="bullet">
/// <item>A kick ends the player's connection with <see cref="DisconnectReason.Kicked"/>: in town the connection is told and closed
/// after its goodbye and the character saved as on any leave; in a dungeon the town asks it to save and let the character go
/// (<see cref="DropReason.Kicked"/>). It bans nothing: the player may join again.</item>
/// <item>A mute is held by account id (a relog, another character or a dungeon handoff keeps it) until the server restarts or for
/// a number of minutes (at most <see cref="ModerationLimits.MaxMuteMinutes"/>), counted in server ticks. It is the one mute lookup
/// of the town's chat and parties (<see cref="IMuteLookup"/>). Each dungeon holding a character of the account is told of every
/// change, the end of a timed mute too (<see cref="Update"/>), since a dungeon keeps the flag it was told.</item>
/// <item>Every action and its outcome goes to the server's log (<see cref="Log"/>), with the chat and the console lines; the
/// actions (kicks, mutes, unmutes, a mute running out) are also kept apart, so newer lines can't push them out of <c>logs</c>.</item>
/// </list>
/// Driven from the server's main thread. Cost: a name lookup passes over the leases and the runs (estimate: microseconds at 40
/// players, unmeasured); a chat line's mute check passes over the leases only while someone is muted.
/// </summary>
public sealed class TownModeration : IMuteLookup
{
    private readonly TownJoins _joins;
    private readonly Action<string>? _print;
    private readonly Dictionary<Guid, MuteEntry> _mutes = [];

    private sealed record MuteEntry(string Name, AccountRole Role, long? Until, string By, CommandRole ByRole);

    /// <param name="log">The server's log of chat and commands; null keeps none.</param>
    /// <param name="print">The server's own output, for each action.</param>
    public TownModeration(TownJoins joins, ModerationLimits? limits = null, ServerLogFile? log = null, Action<string>? print = null)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        Limits = (limits ?? new ModerationLimits()).Sanitized();
        Log = log;
        _print = print;
    }

    public ModerationLimits Limits { get; }

    public ServerLogFile? Log { get; }

    /// <summary>The town's dungeons, once they exist (null with dungeons off): their players can be kicked and muted too.</summary>
    public TownDungeons? Dungeons { get; set; }

    /// <summary>Accounts muted now (a timed mute that ran out goes at the next <see cref="Update"/>).</summary>
    public int Muted => _mutes.Count;

    /// <summary>One line in the server's log (and its output).</summary>
    public void Write(string line, long tick)
    {
        Log?.Write(line, tick);
        _print?.Invoke(line);
    }

    /// <summary>A line for the log only (the chat's lines, which the output doesn't print).</summary>
    public void WriteQuietly(string line, long tick) => Log?.Write(line, tick);

    private void WriteAction(string line, long tick)
    {
        Log?.Write(line, tick, action: true);
        _print?.Invoke(line);
    }

    public bool IsAccountMuted(Guid accountId, long tick) =>
        _mutes.TryGetValue(accountId, out var mute) && (mute.Until is not { } until || tick < until);

    /// <summary>Whether the player online in town under <paramref name="playerId"/> is muted at <paramref name="tick"/>.</summary>
    public bool IsMuted(long playerId, long tick)
    {
        if (_mutes.Count == 0) return false;
        foreach (var lease in _joins.Leases)
            if (lease.PlayerId == playerId && lease.State == LeaseState.Online) return IsAccountMuted(lease.Account.AccountId, tick);
        return false;
    }

    /// <summary>Ends each timed mute whose time is over, telling the dungeons that hold its account's characters.</summary>
    public void Update(long tick)
    {
        if (_mutes.Count == 0) return;
        foreach (var (account, mute) in _mutes.Where(m => m.Value.Until is { } until && tick >= until).ToList())
        {
            _mutes.Remove(account);
            var told = Dungeons?.MuteChanged(account, false) ?? 0;
            WriteAction($"mute of {Clean(mute.Name)} (account {account}) ran out{Told(told)}", tick);
        }
    }

    /// <summary>Kicks the player named <paramref name="name"/>, with an optional note for the log.</summary>
    public CommandResult Kick(CommandCaller caller, Guid callerAccount, string name, string note, long tick)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (Find(name) is not { } target) return CommandResult.Error(NotFound(name));
        if (Refusal(caller, callerAccount, target, "kick") is { } refused) return refused;
        var noted = note.Length > 0 ? $"; note: {Clean(note, 200)}" : "";
        if (target.Lease is { } lease)
        {
            if (!_joins.KickOnline(lease.CharacterId, DisconnectReason.Kicked)) return CommandResult.Error($"{target.Name} is leaving already.");
            WriteAction($"kick by {Clean(caller.Name)}: {Clean(target.Name)} (account {target.Account}) in town is disconnected{noted}", tick);
            return CommandResult.Success($"Kicked {target.Name}: disconnected from the town.");
        }
        if (Dungeons?.Drop(target.Character, DropReason.Kicked) != true)
            return CommandResult.Error($"{target.Name}'s dungeon can't be reached now; try again in a moment.");
        WriteAction($"kick by {Clean(caller.Name)}: {Clean(target.Name)} (account {target.Account}) in a dungeon is saved and disconnected there{noted}", tick);
        return CommandResult.Success($"Kicked {target.Name}: its dungeon saves it and disconnects it.");
    }

    /// <summary>Mutes the account of the player named <paramref name="name"/>: until the server restarts, or for <paramref name="minutes"/>.</summary>
    public CommandResult Mute(CommandCaller caller, Guid callerAccount, string name, int? minutes, long tick)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (minutes is { } m && (m < 1 || m > Limits.MaxMuteMinutes))
            throw new CommandArgException($"Minutes must be from 1 to {Limits.MaxMuteMinutes}; leave them out to mute until the server restarts.");
        if (Find(name) is not { } target) return CommandResult.Error(NotFound(name));
        if ((Refusal(caller, callerAccount, target, "mute") ?? SetAbove(caller, target.Account)) is { } refused) return refused;
        long? until = minutes is { } length ? tick + (long)length * 60 * OnlineLimits.TicksPerSecond : null;
        _mutes[target.Account] = new MuteEntry(target.Name, target.Role, until, caller.Name, caller.Role!.Value);
        var told = Dungeons?.MuteChanged(target.Account, true) ?? 0;
        var how = minutes is { } shown ? $"for {shown} minute{(shown == 1 ? "" : "s")}" : "until the server restarts";
        WriteAction($"mute by {Clean(caller.Name)}: {Clean(target.Name)} (account {target.Account}) {how}{(until is { } end ? $" (to tick {end})" : "")}{Told(told)}", tick);
        return CommandResult.Success($"Muted {target.Name} {how}.");
    }

    /// <summary>Ends the mute of the account named <paramref name="name"/>: a muted player's name, online or not.</summary>
    public CommandResult Unmute(CommandCaller caller, Guid callerAccount, string name, long tick)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var account = _mutes.FirstOrDefault(m => string.Equals(m.Value.Name, name, StringComparison.OrdinalIgnoreCase)).Key;
        if (account == Guid.Empty && Find(name) is { } target && _mutes.ContainsKey(target.Account)) account = target.Account;
        if (account == Guid.Empty || !_mutes.TryGetValue(account, out var mute)) return CommandResult.Error($"{name} isn't muted.");
        // The role the account had when it was muted: an offline player's name finds no other.
        var muted = new Target(Guid.Empty, account, mute.Name, mute.Role, null);
        if ((Refusal(caller, callerAccount, muted, "unmute") ?? SetAbove(caller, account)) is { } refused) return refused;
        _mutes.Remove(account);
        var told = Dungeons?.MuteChanged(account, false) ?? 0;
        WriteAction($"unmute by {Clean(caller.Name)}: {Clean(mute.Name)} (account {account}){Told(told)}", tick);
        return CommandResult.Success($"Unmuted {mute.Name}.");
    }

    private sealed record Target(Guid Character, Guid Account, string Name, AccountRole Role, TownLease? Lease);

    // In town first: a character the town holds online isn't in a dungeon.
    private Target? Find(string name)
    {
        if (_joins.Leases.FirstOrDefault(l => l is { State: LeaseState.Online, PeerId: not null } && string.Equals(l.Record.Name, name, StringComparison.OrdinalIgnoreCase))
            is { } lease)
            return new Target(lease.CharacterId, lease.Account.AccountId, lease.Record.Name, lease.Account.Role, lease);
        return Dungeons?.FindHeld(name) is { } held ? new Target(held.CharacterId, held.AccountId, held.Name, held.Role, null) : null;
    }

    // Only a role below the caller's, and never the caller's own account.
    private static CommandResult? Refusal(CommandCaller caller, Guid callerAccount, Target target, string what)
    {
        if (target.Account == callerAccount) return CommandResult.Error($"You can't {what} yourself.");
        var role = TownCommands.RoleOf(target.Role);
        if (caller.Role is not { } own || role is not { } theirs || theirs >= own)
            return CommandResult.Error($"You can't {what} {target.Name}: only a role below yours ({caller.Role?.ToString() ?? "unknown"}).");
        return null;
    }

    // A mute set by a role above the caller's is that role's to change or end.
    private CommandResult? SetAbove(CommandCaller caller, Guid account) =>
        _mutes.TryGetValue(account, out var mute) && (caller.Role is not { } own || mute.ByRole > own)
            ? CommandResult.Error($"You can't change {mute.Name}'s mute: {(mute.ByRole == CommandRole.Admin ? "an" : "a")} {mute.ByRole} set it.")
            : null;

    private static string NotFound(string name) => $"No player named {name} is in town or in a dungeon.";

    private static string Told(int dungeons) => dungeons == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"; {dungeons} dungeon{(dungeons == 1 ? "" : "s")} told");

    private static string Clean(string text, int max = 32) => LogText.Clean(text, max);
}
