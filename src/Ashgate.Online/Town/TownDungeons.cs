using Ashgate.Online.Diagnostics;
using Ashgate.Online.Instances;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Town;

/// <summary>Starts and stops dungeon processes for the town (the glue's side: the command line, the process itself).</summary>
public interface IDungeonLauncher
{
    /// <summary>Starts the process for <paramref name="instance"/> (its port, id and secret; never log the secret). False with <paramref name="error"/> when it couldn't start.</summary>
    bool Start(DungeonInstance instance, out string? error);

    /// <summary>Stops the instance's process if it still runs; <see cref="TownDungeons.ProcessExited"/> follows once it is gone.</summary>
    void Stop(long instanceId);

    /// <summary>The process started for the instance, for the range file (a restarted town watches it); null when unknown.</summary>
    ProcessIdentity? IdentityOf(long instanceId) => null;

    /// <summary>
    /// Watches an adopted instance's process, which another town started: <see cref="TownDungeons.ProcessExited"/> follows once it is
    /// gone (at once when it already is), and <see cref="Stop"/> stops it.
    /// </summary>
    void Watch(long instanceId, ProcessIdentity process)
    {
    }
}

/// <summary>
/// The town's dungeons (M8.5b2a): the <see cref="InstanceManager"/>, one <see cref="InstanceLink"/> per control link, and the way a
/// start goes from its settled saves to the handoff. <see cref="Launch"/> (<see cref="TownStarts.Launch"/>) takes an instance and
/// starts its process; the process links with its secret, gets the roster and reports ready with a token per member. Only then is
/// each member's lease moved (<see cref="TownJoins.MoveOut"/>: frozen, saved, let go, #258's order), and once every member's
/// release came back saved, each connection is sent the dungeon's address and its token, the instance runs and the start is
/// handed off. A release that wasn't saved, a failure before the handoff (no ready report in time, the link lost, the process
/// gone) or the start's cancel (a leave, the hand-off deadline) cancels the start, stops the process, and sends every member
/// whose lease already moved back to Enter world (<see cref="DisconnectReason.DungeonFailed"/>); nothing was loaded in the
/// dungeon then, so the store holds the town's save. A character the dungeon reports saved is the town's again; its party keeps
/// it as in the dungeon until its town join comes back under the same player id (<see cref="TownJoins.ReturningPlayerId"/>), or
/// as disconnected once <see cref="InstanceLimits.TokenExpiryTicks"/> passed without one arriving, or once it joined under another
/// id (<see cref="TownParties.ReturnLapsed"/>). The instance's
/// process is confirmed gone only once its link closed or <see cref="DrainTicks"/> passed after it exited, so a clean exit ends
/// <see cref="InstanceState.Exited"/>. While a run lasts, party lines cross its link both ways (<see cref="RelayPartyLine"/>, a
/// dungeon's <see cref="PartyChatLine"/>) and reach only its roster members still in the party, and each roster member that leaves
/// the party is reported to the dungeon once (<see cref="PartyMemberLeft"/>) and stays out of that run's party lines on both sides
/// until the run ends, even if invited back. A roster player's <c>/leave</c> or <c>/remove</c> typed in its dungeon comes over the
/// link (<see cref="DungeonPartyCommand"/>), is run against the party and answered (<see cref="DungeonSystemLine"/>); a member
/// who left the party or was removed while its dungeon holds it is dropped there as a Leave run (<see cref="DropPlayer"/>,
/// <see cref="DropReason.PartyLeft"/>), a removed one told so first (<see cref="DungeonSystemLine"/>). A member whose dungeon
/// connection ended is marked dropped in its party until the dungeon reports it back (<see cref="PlayerConnection"/>), and leaves
/// its party once the dungeon reports its reconnect window ended (<see cref="PlayerLeft"/>, <see cref="LeaveReason.WindowEnded"/>). Each instance gets its item
/// id range right after its roster and another whenever it asks (<see cref="IdRangeRequest"/>), each taken from the town's own
/// counter and recorded in <see cref="Ranges"/> before it is sent; the instance's entry there follows the characters it holds and
/// goes once its process is gone. A town join for a character a handed-off run's dungeon holds is routed back to that dungeon with
/// a fresh token (<see cref="RouteJoin"/>, the one place such joins are routed), and a join for another character of the same
/// account makes the town ask that dungeon to save and let the first go (<see cref="Drop"/>, <see cref="DropReason.SameAccountJoin"/>)
/// before the second is read. A restarted town adopts the live instances its range file kept (<see cref="AdoptInherited"/>): their
/// characters stay held and their joins are routed to them, also while they relink; they relink with <see cref="LinkRelink"/>, are
/// never told their roster left the party (this town has no party of theirs; their party lines stay in the dungeon), and are stopped
/// and waited for when no relink comes. Each linked dungeon past its start is pinged over its link, and one that sends nothing for
/// <see cref="InstanceLimits.LinkSilenceTicks"/> fails as not answering. A failed instance's process is stopped, again every
/// <see cref="StopRetryTicks"/> until it is confirmed gone, and only then are its characters the town's again: a join for one of them,
/// or for one of a dungeon that announced its shutdown, waits for that (<see cref="TownJoins.DungeonLettingGo"/>), and a character a
/// failed dungeon gave back unsaved after its handoff is told why on its next town join (<see cref="FailedNotice"/>). Instances are keyed by id. Every handler catches and logs, so one fault can't leave a
/// character held. Driven from the town's main thread; the glue sends what <see cref="TakeLinkSends"/>, <see cref="TakeSends"/> and
/// <see cref="TakeKicks"/> return. Cost: one pass over the live instances per tick (at most <see cref="InstanceLimits.MaxInstances"/>);
/// a start's steps scan its roster (at most 8) (estimate, unmeasured).
/// </summary>
public sealed class TownDungeons
{
    /// <summary>1 s: how long an exited process's link may stay open before the town counts the process gone anyway.</summary>
    public const int DrainTicks = 60;

    /// <summary>A solo start's instance party id: the start id above this, so it never meets a real party's id.</summary>
    public const long SoloPartyBase = 1L << 48;

    /// <summary>5 s (estimate): how long a failed instance's process may stay unconfirmed gone after a stop before it is stopped again.</summary>
    public const int StopRetryTicks = 5 * 60;

    /// <summary>The line a player gets on its town join after its dungeon failed while holding it (placeholder text, PROVENANCE.md).</summary>
    public const string FailedNotice = "The dungeon closed unexpectedly. You are back in town with your last saved progress.";

    private readonly TownJoins _joins;
    private readonly TownParties _parties;
    private readonly IDungeonLauncher _launcher;
    private readonly StoreLinkServer? _store;
    private readonly RefusedPacketLog _refused;
    private readonly Action<string>? _log;
    private readonly Action<string>? _error;
    private readonly Dictionary<int, InstanceLink> _links = [];
    private readonly Dictionary<long, Run> _runs = [];
    private readonly Dictionary<long, long> _exitedAt = [];
    private readonly List<(int Link, IMessage Message)> _linkSends = [];
    private readonly List<int> _linkCloses = [];
    private readonly List<TownChatSend> _sends = [];
    private readonly List<(int Peer, DisconnectReason Reason)> _kicks = [];
    // Handed-off connections still in town, with the tick they are closed at if they haven't left for the dungeon by then.
    private readonly Dictionary<Guid, (int Peer, long At)> _staying = [];
    // Characters a dungeon let go after their handoff: the town player id they come back under, and the tick their window ends.
    private readonly Dictionary<Guid, (long Player, long Until)> _returning = [];
    // Players whose connection left for a dungeon before their start was cancelled: they leave the town's parties next update.
    private readonly List<long> _departLater = [];
    // Token requests sent per character and not answered yet: only the answer to the last one carries the token that works.
    private readonly Dictionary<Guid, int> _tokenAsks = [];
    // Adopted instances (no run of this town's): their characters' accounts, and the characters whose joins wait for their relink.
    private readonly Dictionary<long, IReadOnlyList<HeldAccount>> _adoptedAccounts = [];
    private readonly Dictionary<long, HashSet<Guid>> _routesAfterRelink = [];
    // Characters a failed dungeon gave back unsaved after their handoff, with the tick their notice stops waiting for their town join.
    private readonly Dictionary<Guid, long> _failedNotices = [];
    // Failed instances whose process the town stopped, with the tick of the last stop: one not confirmed gone is stopped again.
    private readonly Dictionary<long, long> _stopsAt = [];
    private long _tick;
    private long? _stoppingAt;
    private bool _stopGaveUp;

    private sealed class Run(long startId, long partyId, DungeonInstance instance, (long Player, Guid Character)[] members)
    {
        public long StartId { get; } = startId;
        public long PartyId { get; } = partyId;
        public DungeonInstance Instance { get; } = instance;
        public (long Player, Guid Character)[] Members { get; } = members;
        /// <summary>Each member's account, as its lease had it at the launch: a dungeon-held character's account for same-account joins.</summary>
        public Dictionary<Guid, Guid> Accounts { get; } = [];
        /// <summary>Each member's character name at the launch, for the Moderator commands.</summary>
        public Dictionary<Guid, string> Names { get; } = [];
        public Dictionary<Guid, string> Tokens { get; } = [];
        /// <summary>Members whose lease moved, with the connection to hand the dungeon to (null: it closed meanwhile).</summary>
        public Dictionary<Guid, int?> Moved { get; } = [];
        /// <summary>Members whose connection left for the dungeon before the handoff; after a cancel nothing else tells the party.</summary>
        public HashSet<long> Departed { get; } = [];
        /// <summary>Members reported to the dungeon as out of the party.</summary>
        public HashSet<Guid> LeftParty { get; } = [];
        public bool MovingOut { get; set; }
        public bool HandedOff { get; set; }
        public bool Cancelled { get; set; }
    }

    /// <param name="store">The town's store served to dungeons over the link (the memory store), or null when dungeons use the backend themselves.</param>
    /// <param name="ranges">The file of live instances' id ranges, already read (<see cref="IdRangeFile.TryLoad"/>); null keeps none.</param>
    public TownDungeons(TownJoins joins, TownParties parties, IDungeonLauncher launcher, InstanceLimits? limits = null, StoreLinkServer? store = null,
        string address = "", Action<string>? log = null, ISecretSource? secrets = null, Action<string>? error = null, IdRangeFile? ranges = null)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        Ranges = ranges ?? new IdRangeFile(null);
        _parties = parties ?? throw new ArgumentNullException(nameof(parties));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _store = store;
        _log = log;
        _error = error ?? log;
        Address = address ?? "";
        _refused = new RefusedPacketLog(line => _log?.Invoke($"control link: {line}"));
        Manager = new InstanceManager(limits, secrets, log);
        Manager.StateChanged += i => Guarded("an instance's state change", () => OnStateChanged(i));
        Manager.Released += r => Guarded("a character's release", () => OnReleased(r));
        // A released character whose dungeon's store calls haven't ended yet stays the dungeon's until they did.
        _joins.HeldByDungeon = id => Manager.HolderOf(id) is not null || StoreCallsLeft(id);
        _joins.DungeonLettingGo = id => Manager.HolderOf(id) is { } holder && GoingAway(holder)
            || (Manager.HolderOf(id) is null && StoreCallsLeft(id));
        _joins.ReturningPlayerId = id => _returning.TryGetValue(id, out var r) ? r.Player : null;
        _joins.RouteToDungeon = id => Guarded("a join routed to its dungeon", () => RouteJoin(id), false);
        _joins.DungeonCharacterOf = (account, except) => Guarded("an account's dungeon character", () => DungeonCharacterOf(account, except), null);
        _joins.DropFromDungeon = id => Guarded("a same-account drop", () => Drop(id, DropReason.SameAccountJoin));
        _joins.RouteWaitTicks = Manager.Limits.RouteWaitTicks;
        _joins.RoutedStayTicks = Manager.Limits.TokenExpiryTicks;
        _parties.Starts.Launch = (party, start, roster) => Guarded("a launch", () => Launch(party, start, roster), PartyReason.DungeonUnavailable);
        _parties.Starts.HandedOnCancelled = start => Guarded("a cancelled start", () => OnStartCancelled(start));
        _parties.MemberLeft = (player, reason) => Guarded("a party leave", () => OnMemberLeft(player, reason));
    }

    public InstanceManager Manager { get; }

    /// <summary>The live instances' item id ranges, as the town's file holds them.</summary>
    public IdRangeFile Ranges { get; }

    /// <summary>The address players are told to reach a dungeon at; empty: the town's own address.</summary>
    public string Address { get; }

    /// <summary>Control links open now, linked or not.</summary>
    public int Links => _links.Count;

    /// <summary>Starts between their launch and their handoff or cancel.</summary>
    public int Starting => _runs.Values.Count(r => !r.HandedOff);

    /// <summary>Characters a dungeon let go whose town join hasn't arrived yet and whose window hasn't ended.</summary>
    public int Returning => _returning.Count;

    /// <summary>The instance a character's start or run is with, if any.</summary>
    public DungeonInstance? InstanceOf(Guid characterId) => Manager.HolderOf(characterId);

    private bool StoreCallsLeft(Guid characterId) => _store?.InFlight(characterId) > 0;

    /// <summary>Whether an account is muted at a tick (the Moderator's mute): a launch's roster carries it, and a dungeon that links is told of any change since.</summary>
    public Func<Guid, long, bool>? AccountMuted { get; set; }

    /// <summary>Each party line a dungeon reports (every line its players say), as one line for the town's chat log.</summary>
    public Action<string>? ChatHeard { get; set; }

    /// <summary>
    /// The member of a handed-off run its dungeon still holds whose character is named <paramref name="name"/> (any case), for the
    /// Moderator commands; null when none is. A character of an adopted instance (a dungeon from before this town's start) has no
    /// name here, so it isn't found.
    /// </summary>
    public HeldMember? FindHeld(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var run in _runs.Values)
        {
            if (run is not { HandedOff: true, Cancelled: false } || run.Instance.ProcessGone) continue;
            foreach (var (player, character) in run.Members)
            {
                if (!run.Instance.Holds(character) || !run.Names.TryGetValue(character, out var named)
                    || !string.Equals(named, name, StringComparison.OrdinalIgnoreCase)) continue;
                var role = run.Instance.Roster.FirstOrDefault(m => m.CharacterId == character)?.Role ?? BackendClient.AccountRole.Player;
                return new HeldMember(character, run.Accounts.GetValueOrDefault(character), player, named, role);
            }
        }
        return null;
    }

    /// <summary>
    /// Tells each linked dungeon that holds a character of <paramref name="accountId"/> that its mute changed (<see cref="Instances.MuteChanged"/>);
    /// returns how many were told. A dungeon still starting is told once it links, right after its roster.
    /// </summary>
    public int MuteChanged(Guid accountId, bool muted) => Guarded("a mute change", () =>
    {
        var told = 0;
        foreach (var (instance, character) in HeldOfAccount(accountId))
        {
            if (LinkOf(instance) is not { } link) continue;
            _linkSends.Add((link, new MuteChanged(character, muted)));
            told++;
            Log($"{instance} is told character {character} is {(muted ? "muted" : "unmuted")}");
        }
        return told;
    }, 0);

    /// <summary>
    /// A restarted town's first step, before any join is taken: each live instance the range file kept from the town before is
    /// adopted (<see cref="InstanceManager.Adopt"/>), so its characters stay the dungeon's and their joins are routed to it, and its
    /// process is watched when the file names it. The dungeon relinks with <see cref="LinkRelink"/>; one that doesn't is stopped once
    /// <see cref="InstanceLimits.AdoptedRelinkWaitTicks"/> passed, and its characters are the town's again once its process is gone
    /// (the store then holds their last saves). Returns how many were adopted.
    /// </summary>
    public int AdoptInherited(long tick)
    {
        _tick = tick;
        var adopted = 0;
        foreach (var inherited in Ranges.Inherited.ToList())
        {
            Guarded("an adopted instance", () =>
            {
                if (Manager.Adopt(inherited, tick, out var problem) is not { } instance)
                {
                    _error?.Invoke($"range file entry {inherited.InstanceId} can't be adopted ({problem}); its ids stay reserved and nobody relinks to it");
                    return;
                }
                adopted++;
                var accounts = ValueList<HeldAccount>.Of([.. inherited.Accounts.Where(a => instance.Holds(a.Character))]);
                _adoptedAccounts[instance.Id] = accounts;
                var entry = inherited with { InstanceId = instance.Id, Held = [.. instance.Held], Accounts = accounts, SecretHash = instance.SecretHash };
                if (!Ranges.TryAdopt(inherited, entry, out var error)) _error?.Invoke($"{instance}: {error}");
                if (inherited.Process is { Valid: true } process) _launcher.Watch(instance.Id, process);
            });
        }
        return adopted;
    }

    /// <summary>The messages for control links (roster answers, store answers, the town's shutdown), with their link.</summary>
    public IReadOnlyList<(int Link, IMessage Message)> TakeLinkSends()
    {
        if (_store is not null)
            foreach (var (link, answer) in _store.TakeAnswers())
                if (_links.ContainsKey(link)) _linkSends.Add((link, answer));
        return Take(_linkSends);
    }

    /// <summary>Control links to close (after their queued messages).</summary>
    public IReadOnlyList<int> TakeLinkCloses() => Take(_linkCloses);

    /// <summary>Messages for players' connections (the dungeon handoff).</summary>
    public IReadOnlyList<TownChatSend> TakeSends() => Take(_sends);

    /// <summary>Players' connections to end with a goodbye (a start that failed after their lease moved).</summary>
    public IReadOnlyList<(int Peer, DisconnectReason Reason)> TakeKicks() => Take(_kicks);

    public void LinkConnected(int link)
    {
        if (_links.Remove(link, out var old)) old.Closed();
        _links[link] = new InstanceLink(Manager, _refused, link);
    }

    public void LinkClosed(int link)
    {
        if (!_links.Remove(link, out var l)) return;
        Guarded("a closed link", () =>
        {
            _store?.Closed(link);
            var instance = l.Instance;
            l.Closed();
            if (instance is not null && _exitedAt.Remove(instance.Id)) Manager.ProcessGone(instance.Id);
        });
    }

    public void LinkPacket(int link, ReadOnlyMemory<byte> packet, long tick)
    {
        _tick = tick;
        if (!_links.TryGetValue(link, out var l)) return;
        Guarded("a control link packet", () =>
        {
            var outcome = l.Receive(packet, tick);
            if (outcome.Reply is { } reply) _linkSends.Add((link, reply));
            // The first range follows the roster, so the dungeon holds ids before it loads anyone.
            if (outcome.Reply is RosterMessage && l.Instance is { } linked)
            {
                HandRange(link, linked, null);
                SendMutesChangedSince(link, linked);
            }
            if (outcome.Reply is LinkRelinked && l.Instance is { } relinked) OnRelinked(link, relinked);
            if (outcome.Message is { } message && l.Instance is { } instance) OnLinkMessage(link, instance, message);
            if (outcome.Close) _linkCloses.Add(link);
        });
    }

    /// <summary>The instance's process is gone (it exited, or was stopped). Its link gets <see cref="DrainTicks"/> to close first.</summary>
    public void ProcessExited(long instanceId, long tick)
    {
        _tick = tick;
        if (Manager.Find(instanceId) is not { } instance) return;
        Guarded("an exited process", () =>
        {
            var linkOpen = _links.Values.Any(l => l.State != LinkState.Closed && ReferenceEquals(l.Instance, instance));
            if (linkOpen) _exitedAt[instanceId] = tick;
            else Manager.ProcessGone(instanceId);
        });
    }

    /// <summary>
    /// The town stops: a start not handed off yet is cancelled (its process stopped), and every linked dungeon is told, saves its
    /// players and exits. <see cref="ShutdownDone"/> says when every process is gone.
    /// </summary>
    public void BeginShutdown(long tick)
    {
        if (_stoppingAt is not null) return;
        _stoppingAt = _tick = tick;
        foreach (var run in _runs.Values.Where(r => !r.HandedOff && !r.Cancelled).ToList())
            Guarded("a start at shutdown", () => Cancel(run, PartyReason.DungeonUnavailable, "the town is stopping"));
        foreach (var (link, l) in _links)
            if (l is { State: LinkState.Linked, Instance: { ProcessGone: false } }) _linkSends.Add((link, new ShuttingDown(ShutdownReason.TownStopping)));
    }

    /// <summary>
    /// After <see cref="BeginShutdown"/>: every instance's process is confirmed gone (so its saves landed before the town exits), or
    /// <see cref="InstanceLimits.ExitTimeoutTicks"/> plus <see cref="DrainTicks"/> passed.
    /// </summary>
    public bool ShutdownDone(long tick) => _stoppingAt is not null && (Manager.Live.All(i => i.ProcessGone || Unrelinked(i)) || StopTimedOut(tick));

    // An adopted dungeon that never relinked isn't this town's to stop: it keeps its file entry for the next town, or ends on its own.
    private static bool Unrelinked(DungeonInstance instance) => instance is { Adopted: true, RelinkBy: not null };

    private bool StopTimedOut(long tick) => _stoppingAt is { } at && tick - at >= Manager.Limits.ExitTimeoutTicks + DrainTicks;

    /// <summary>The town's join events: moved leases go on to the handoff; a moving lease not saved cancels its start.</summary>
    public void Observe(TownEvent e)
    {
        Guarded("a join event", () =>
        {
            switch (e)
            {
                case LeaseMoved moved:
                    // No dungeon holds it any more (its start failed and its process is gone) or its start was cancelled: back to Enter world.
                    if (RunOf(moved.Lease.CharacterId) is not { Cancelled: false } run)
                    {
                        if (moved.Lease.PeerId is { } peer) _kicks.Add((peer, DisconnectReason.DungeonFailed));
                        return;
                    }
                    run.Moved[moved.Lease.CharacterId] = moved.Lease.PeerId;
                    if (run.Moved.Count == run.Members.Length) HandOff(run);
                    break;
                case LeaseEnded { Saved: false } ended when RunOf(ended.Lease.CharacterId) is { HandedOff: false } unsaved:
                    Cancel(unsaved, PartyReason.SavesNotSettled, $"character {ended.Lease.CharacterId}'s last town save didn't go through ({ended.Problem})");
                    break;
                case PlayerDeparted { ToDungeon: true } departed:
                    // Only a live run's dungeon tells the party the player left (its release); a cancelled start never will.
                    if (LiveRunOf(departed.Lease.CharacterId) is not { } live) _parties.Departed(departed.Lease.PlayerId, _tick);
                    else if (!live.HandedOff) live.Departed.Add(departed.Lease.PlayerId);
                    break;
                case PlayerJoined joined:
                    if (_failedNotices.Remove(joined.Lease.CharacterId))
                        _sends.Add(new TownChatSend(joined.PeerId, new ChatLineMessage(Chat.ChatChannel.System, "", FailedNotice)));
                    // Back in town under its old id: TownParties.Joined puts it in town in its party. Under another id (the old one
                    // was refused) nothing would ever bring the old id back, so it leaves its party as if its window had passed.
                    if (_returning.Remove(joined.Lease.CharacterId, out var back) && back.Player != joined.Lease.PlayerId)
                    {
                        Log($"character {joined.Lease.CharacterId} joined the town under player {joined.Lease.PlayerId}, not {back.Player}, after the dungeon; the old one leaves its party");
                        _parties.ReturnLapsed(back.Player, _tick);
                    }
                    break;
            }
        });
    }

    /// <summary>Once per tick: instance timeouts, and exited processes whose link didn't close within <see cref="DrainTicks"/>.</summary>
    public void Update(long tick)
    {
        _tick = tick;
        Guarded("the instance update", () =>
        {
            Manager.Update(tick);
            CheckLinks(tick);
            RetryStops(tick);
            if (_failedNotices.Count > 0)
                foreach (var character in _failedNotices.Where(n => tick >= n.Value && !_joins.IsJoining(n.Key)).Select(n => n.Key).ToList()) _failedNotices.Remove(character);
            foreach (var (id, at) in _exitedAt.Where(e => tick - e.Value >= DrainTicks).ToList())
            {
                _exitedAt.Remove(id);
                Manager.ProcessGone(id);
            }
            foreach (var player in _departLater) _parties.Departed(player, tick);
            _departLater.Clear();
            ReportPartyLeavers();
            // A player its dungeon let go whose town join didn't arrive within its window is treated as disconnected; a join that
            // arrived in time keeps the window open while it is checked and read (one arriving later finds the window gone).
            foreach (var (character, (player, _)) in _returning.Where(r => tick >= r.Value.Until && !_joins.IsJoining(r.Key)).ToList())
            {
                _returning.Remove(character);
                Log($"character {character} (player {player}) didn't join the town within its window after the dungeon; it leaves its party");
                _parties.ReturnLapsed(player, tick);
            }
            // By the token's expiry the player is in the dungeon or never will be: a connection still in town only holds a frozen avatar.
            foreach (var (character, (peer, at)) in _staying.Where(s => tick >= s.Value.At).ToList())
            {
                _staying.Remove(character);
                KickIfStaying(character, peer);
            }
            // The stop gives up on a dungeon that never exited: it is stopped, so it can't hold its port or write after the next town loads.
            if (!_stopGaveUp && StopTimedOut(tick))
            {
                _stopGaveUp = true;
                foreach (var instance in Manager.Live.Where(i => !i.ProcessGone && !Unrelinked(i)))
                {
                    Log($"{instance} didn't exit within the stop's wait; stopping its process");
                    _launcher.Stop(instance.Id);
                }
            }
        });
        _refused.Flush(tick);
    }

    // Each linked dungeon past its start is pinged; one that sent nothing for the silence limit no longer runs its loop (hung, or
    // gone without its link noticing): it fails, and OnStateChanged stops its process.
    private void CheckLinks(long tick)
    {
        List<DungeonInstance>? silent = null;
        foreach (var (link, l) in _links)
        {
            if (l is not { State: LinkState.Linked, Instance: { State: not (InstanceState.Starting or InstanceState.Failed), ProcessGone: false } instance }) continue;
            if (tick - l.LastHeardTick >= Manager.Limits.LinkSilenceTicks)
            {
                Log($"{instance} sent nothing on its link for {tick - l.LastHeardTick} ticks; it isn't answering");
                (silent ??= []).Add(instance);
            }
            else if (tick - l.LastPingTick >= Manager.Limits.LinkPingTicks) _linkSends.Add((link, l.NextPing(tick)));
        }
        if (silent is null) return;
        foreach (var instance in silent) Manager.Fail(instance.Id, InstanceFailure.NotAnswering);
    }

    // A stopped process not confirmed gone keeps its port and characters: it is stopped again, with a line, until it is.
    private void RetryStops(long tick)
    {
        if (_stopsAt.Count == 0) return;
        foreach (var (id, at) in _stopsAt.ToList())
        {
            if (Manager.Find(id) is not { NeedsStop: true } instance)
            {
                _stopsAt.Remove(id);
                continue;
            }
            // An exited process whose link still drains is gone already; stopping it again would restart the drain.
            if (tick - at < StopRetryTicks || _exitedAt.ContainsKey(id)) continue;
            _stopsAt[id] = tick;
            _error?.Invoke($"{instance}'s process isn't confirmed gone {StopRetryTicks} ticks after it was stopped; stopping it again (its characters stay held until it is gone)");
            _launcher.Stop(id);
        }
    }

    private PartyReason? Launch(long partyId, long startId, IReadOnlyList<long> roster)
    {
        var members = new List<(long Player, Guid Character)>(roster.Count);
        var accounts = new Dictionary<Guid, Guid>(roster.Count);
        var names = new Dictionary<Guid, string>(roster.Count);
        var rosterMembers = new List<RosterMember>(roster.Count);
        foreach (var player in roster)
        {
            if (_joins.Leases.FirstOrDefault(l => l.PlayerId == player) is not { State: LeaseState.Online } lease)
            {
                Log($"start {startId}: player {player} has no online lease; no dungeon is started");
                return PartyReason.DungeonUnavailable;
            }
            members.Add((player, lease.CharacterId));
            accounts[lease.CharacterId] = lease.Account.AccountId;
            names[lease.CharacterId] = lease.Record.Name;
            rosterMembers.Add(new RosterMember(lease.CharacterId, lease.Account.Role, AccountMuted?.Invoke(lease.Account.AccountId, _tick) == true));
        }
        var instanceParty = partyId > 0 ? partyId : SoloPartyBase + startId;
        var started = Manager.TryStart(instanceParty, rosterMembers, _tick);
        if (started.Instance is not { } instance)
        {
            Log($"start {startId}: no instance ({started.Refusal})");
            return started.Refusal is StartRefusal.AtMaximum or StartRefusal.NoFreePort ? PartyReason.DungeonsFull : PartyReason.DungeonUnavailable;
        }
        var run = new Run(startId, partyId, instance, [.. members]);
        foreach (var (character, account) in accounts) run.Accounts[character] = account;
        foreach (var (character, name) in names) run.Names[character] = name;
        _runs[instance.Id] = run;
        if (!_launcher.Start(instance, out var error))
        {
            Log($"start {startId}: the process for {instance} couldn't start ({error})");
            _runs.Remove(instance.Id);
            Manager.Fail(instance.Id, InstanceFailure.ProcessFailed);
            Manager.ProcessGone(instance.Id);
            return PartyReason.DungeonUnavailable;
        }
        Log($"start {startId}: {instance} is starting for {members.Count} player(s)");
        return null;
    }

    private void OnLinkMessage(int link, DungeonInstance instance, IMessage message)
    {
        switch (message)
        {
            case InstanceReady ready when _runs.TryGetValue(instance.Id, out var run) && !run.Cancelled:
                foreach (var t in ready.Tokens) run.Tokens[t.CharacterId] = t.Token;
                Log($"{instance} is ready; moving its {run.Members.Length} character(s) out of the town");
                run.MovingOut = true;
                foreach (var (player, character) in run.Members)
                {
                    if (_joins.MoveOut(character)) continue;
                    Cancel(run, PartyReason.DungeonUnavailable, $"player {player}'s lease isn't online any more");
                    return;
                }
                break;
            case PlayerSaved saved:
                Log($"{instance} saved and let go of character {saved.CharacterId}");
                break;
            case TokenIssued issued:
                OnTokenIssued(instance, issued);
                break;
            case StoreCallMessage call:
                if (_store is null)
                {
                    _refused.Report(RefusalReason.UnexpectedMessage, link, _tick);
                    break;
                }
                _store.Receive(link, call);
                break;
            case ShuttingDown down:
                Log($"{instance} is shutting down ({down.Reason})");
                break;
            case PartyChatLine line:
                ChatHeard?.Invoke($"chat [Party] in {instance} from character {line.SenderCharacterId} ({LogText.Clean(line.SenderName, 32)}): {LogText.Clean(line.Text, 400)}");
                FromDungeon(instance, line);
                break;
            case DungeonPartyCommand command:
                PartyCommandFromDungeon(link, instance, command);
                break;
            case IdRangeRequest request:
                HandRange(link, instance, request.Remaining);
                break;
            case PlayerConnection connection:
                OnPlayerConnection(instance, connection);
                break;
            case PlayerLeft { Reason: LeaveReason.WindowEnded } left:
                if (MemberOf(instance, left.CharacterId) is { } gone)
                {
                    Log($"{instance}: character {left.CharacterId}'s reconnect window ended; it leaves its party");
                    _parties.WindowEnded(gone, _tick);
                }
                break;
            case RunEnded ended:
                Log($"{instance}'s run ended ({ended.Outcome})");
                break;
            case Disconnect:
                break;
            default:
                // Run ends and leaves aren't handled yet; the link already checked them.
                Log($"{instance}: {message.Kind} not handled yet");
                break;
        }
    }

    /// <summary>
    /// The one place a town join for a character a dungeon holds is routed (<see cref="TownJoins.RouteToDungeon"/>): its instance must
    /// run a handed-off start, be linked, and not be failing or closing; it is then asked for a fresh token (<see cref="TokenRequest"/>),
    /// which <see cref="OnTokenIssued"/> hands to the waiting join. False otherwise, so the join is refused as in a dungeon for now.
    /// </summary>
    private bool RouteJoin(Guid characterId)
    {
        if (Manager.HolderOf(characterId) is not { State: InstanceState.Running or InstanceState.Ended, ShutdownAnnounced: false } instance) return false;
        // An adopted instance (a dungeon from before this town's start) has no run here; one still waiting for its relink is asked once it relinked.
        if (instance.Adopted)
        {
            if (LinkOf(instance) is { } adoptedLink) AskToken(adoptedLink, instance, characterId);
            else if (instance.RelinkBy is not null)
            {
                if (!_routesAfterRelink.TryGetValue(instance.Id, out var waiting)) _routesAfterRelink[instance.Id] = waiting = [];
                waiting.Add(characterId);
                Log($"{instance} hasn't relinked yet; character {characterId}'s join waits for it");
            }
            else return false;
            return true;
        }
        if (!_runs.TryGetValue(instance.Id, out var run) || run is not { HandedOff: true, Cancelled: false } || LinkOf(instance) is not { } link)
            return false;
        AskToken(link, instance, characterId);
        return true;
    }

    private void AskToken(int link, DungeonInstance instance, Guid characterId)
    {
        _tokenAsks[characterId] = _tokenAsks.GetValueOrDefault(characterId) + 1;
        _linkSends.Add((link, new TokenRequest(characterId)));
        Log($"{instance} is asked for a fresh token for character {characterId} (a join routed back to it)");
    }

    // An adopted instance relinked: each character whose joins waited for it gets one token asked for now, however many joins waited.
    private void OnRelinked(int link, DungeonInstance instance)
    {
        Log($"{instance} relinked; it holds {instance.Held.Count} character(s)");
        RecordHeld(instance);
        if (!_routesAfterRelink.Remove(instance.Id, out var waiting)) return;
        foreach (var character in waiting)
            if (instance.Holds(character)) AskToken(link, instance, character);
    }

    // Only the last request's answer is handed on: the older tokens stopped working when the newer ones were issued.
    private void OnTokenIssued(DungeonInstance instance, TokenIssued issued)
    {
        var character = issued.CharacterId;
        var left = _tokenAsks.GetValueOrDefault(character) - 1;
        if (left > 0)
        {
            _tokenAsks[character] = left;
            return;
        }
        _tokenAsks.Remove(character);
        if (!_joins.TokenIssued(character, new DungeonHandoffMessage(Address, instance.Port, issued.Token!)))
            Log($"{instance} issued a token for character {character}; no join waits for it any more");
    }

    // The dungeon dropped a member (its connection ended, held for its reconnect window) or a fresh join took it back: its party marks it.
    private void OnPlayerConnection(DungeonInstance instance, PlayerConnection connection)
    {
        if (MemberOf(instance, connection.CharacterId) is not { } player) return;
        Log($"{instance}: character {connection.CharacterId} {(connection.Connected ? "is back within its reconnect window" : "dropped; its dungeon holds it for its reconnect window")}");
        if (connection.Connected) _parties.Registry.Reconnected(player);
        else _parties.Registry.Disconnected(player, _tick);
        _parties.Flush(_tick);
    }

    // The town player id a handed-off run's member plays under, or null.
    private long? MemberOf(DungeonInstance instance, Guid characterId) =>
        _runs.TryGetValue(instance.Id, out var run) && run.HandedOff && run.Members.FirstOrDefault(m => m.Character == characterId) is { Player: not 0 } m ? m.Player : null;

    // A handed-off run's member of the account still held by its dungeon (a start not handed off has loaded nobody there).
    private Guid? DungeonCharacterOf(Guid accountId, Guid except)
    {
        foreach (var run in _runs.Values)
        {
            if (run is not { HandedOff: true, Cancelled: false } || run.Instance.ProcessGone) continue;
            foreach (var (character, account) in run.Accounts)
                if (account == accountId && character != except && run.Instance.Holds(character)) return character;
        }
        foreach (var (id, accounts) in _adoptedAccounts)
        {
            if (Manager.Find(id) is not { ProcessGone: false } instance) continue;
            foreach (var (character, account) in accounts)
                if (account == accountId && character != except && instance.Holds(character)) return character;
        }
        return null;
    }

    /// <summary>
    /// Asks the dungeon holding <paramref name="characterId"/> to save and let it go (<see cref="DropPlayer"/>): a same-account join
    /// here, a Moderator kick from M8.8b. Nothing is sent to a dungeon without a link, or to one going away (<see cref="GoingAway"/>), which lets the character go on its own.
    /// </summary>
    public bool Drop(Guid characterId, DropReason reason)
    {
        if (Manager.HolderOf(characterId) is not { } instance || GoingAway(instance) || LinkOf(instance) is not { } link)
        {
            Log($"character {characterId} can't be dropped ({reason}): no linked dungeon that stays up holds it");
            return false;
        }
        Log($"{instance} is asked to save and let go of character {characterId} ({reason})");
        _linkSends.Add((link, new DropPlayer(characterId, reason)));
        return true;
    }

    // Failed (its process is being stopped) or shut down on its own: it lets its characters go without being asked.
    private static bool GoingAway(DungeonInstance instance) => instance is { State: InstanceState.Failed } or { ShutdownAnnounced: true };

    // Each live instance's character of the account, leaving out instances going away: a run's members and an adopted instance's held characters.
    private List<(DungeonInstance Instance, Guid Character)> HeldOfAccount(Guid accountId)
    {
        var held = new List<(DungeonInstance, Guid)>();
        foreach (var run in _runs.Values)
        {
            if (run.Cancelled || run.Instance.ProcessGone || GoingAway(run.Instance)) continue;
            foreach (var (character, account) in run.Accounts)
                if (account == accountId && run.Instance.Holds(character)) held.Add((run.Instance, character));
        }
        foreach (var (id, accounts) in _adoptedAccounts)
        {
            if (Manager.Find(id) is not { ProcessGone: false } instance || GoingAway(instance)) continue;
            foreach (var (character, account) in accounts)
                if (account == accountId && instance.Holds(character)) held.Add((instance, character));
        }
        return held;
    }

    // The roster is built at the launch; a mute changed while the process started reaches the dungeon right after its roster.
    private void SendMutesChangedSince(int link, DungeonInstance instance)
    {
        if (AccountMuted is null || !_runs.TryGetValue(instance.Id, out var run)) return;
        foreach (var member in instance.Roster)
        {
            if (!run.Accounts.TryGetValue(member.CharacterId, out var account)) continue;
            var muted = AccountMuted(account, _tick);
            if (muted != member.Muted) _linkSends.Add((link, new MuteChanged(member.CharacterId, muted)));
        }
    }

    /// <summary>
    /// Hands the instance its next item id range: taken from the town's own counter (so the town never issues inside it), recorded
    /// in the range file, and only then sent. A range that can't be recorded isn't sent; its ids stay unused. <paramref name="remaining"/>
    /// is what the dungeon said it has left (null: its first range).
    /// </summary>
    private void HandRange(int link, DungeonInstance instance, long? remaining)
    {
        var size = Manager.Limits.IdRangeSize;
        if (!_joins.Ids.Started || !_joins.Ids.TryReserve(size, out var first))
        {
            _error?.Invoke($"{instance}: no item id range handed out: the town's ids {(_joins.Ids.Started ? "are too few" : "aren't started")}");
            return;
        }
        var span = new IdSpan(first, size);
        var entry = Entry(instance, [.. Ranges.Find(instance.Id)?.Ranges ?? [], span]);
        if (!Ranges.TryPut(entry, out var error))
        {
            _error?.Invoke($"{instance}: no item id range handed out: {error}");
            return;
        }
        _linkSends.Add((link, new IdRange(span.First, span.Count)));
        Log($"{instance} is handed item ids {span.First} to {span.End - 1}{(remaining is { } left ? $" ({left} left in its last range)" : "")}");
    }

    // The file keeps what each instance holds, for a restarted town to know which characters its dungeons still hold.
    private void RecordHeld(DungeonInstance instance)
    {
        if (Ranges.Find(instance.Id) is not { } entry) return;
        if (!Ranges.TryPut(Entry(instance, entry.Ranges), out var error)) _error?.Invoke($"{instance}: {error}");
    }

    // What a restarted town needs to adopt the instance: what it holds and whose they are, its secret's hash and its process.
    private LiveInstanceRanges Entry(DungeonInstance instance, IReadOnlyList<IdSpan> ranges)
    {
        IEnumerable<HeldAccount> accounts = _runs.TryGetValue(instance.Id, out var run)
            ? run.Accounts.Select(a => new HeldAccount(a.Key, a.Value))
            : _adoptedAccounts.GetValueOrDefault(instance.Id) ?? ValueList<HeldAccount>.Empty;
        return new LiveInstanceRanges(instance.Id, instance.PartyId, instance.Port, ranges, [.. instance.Held])
        {
            SecretHash = instance.SecretHash,
            Process = Ranges.Find(instance.Id)?.Process ?? _launcher.IdentityOf(instance.Id),
            Accounts = ValueList<HeldAccount>.Of([.. accounts.Where(a => instance.Holds(a.Character)).OrderBy(a => a.Character)]),
        };
    }

    /// <summary>
    /// A party line a player in town sent (<see cref="TownChat.PartyLineSent"/>): it goes over the link to each running dungeon of the
    /// sender's party whose roster has the sender and that still holds another roster member in the party. A sender who joined the
    /// party after the run started is on no roster, so its lines stay in town.
    /// </summary>
    public void RelayPartyLine(long playerId, Guid characterId, ChatLineMessage line)
    {
        ArgumentNullException.ThrowIfNull(line);
        Guarded("a party line for the dungeons", () =>
        {
            var party = _parties.Registry.PartyIdOf(playerId);
            if (party == 0) return;
            // A removal made before this line reaches the dungeon before it.
            ReportPartyLeavers();
            foreach (var run in _runs.Values)
            {
                if (run is not { HandedOff: true, Cancelled: false } || run.PartyId != party || run.Instance.ProcessGone) continue;
                if (!run.Members.Any(m => m.Player == playerId && m.Character == characterId) || run.LeftParty.Contains(characterId)) continue;
                if (!run.Members.Any(m => m.Player != playerId && run.Instance.Holds(m.Character) && InRunParty(run, m.Player, m.Character))) continue;
                if (LinkOf(run.Instance) is { } link) _linkSends.Add((link, new PartyChatLine(characterId, line.SenderName, line.Text)));
            }
        });
    }

    // A dungeon player's party line: to the run's roster members back in town (an online lease here) and still in the run's party.
    private void FromDungeon(DungeonInstance instance, PartyChatLine line)
    {
        if (!_runs.TryGetValue(instance.Id, out var run) || run is not { HandedOff: true } || run.PartyId == 0) return;
        ReportPartyLeavers();
        if (run.Members.FirstOrDefault(m => m.Character == line.SenderCharacterId) is not { Player: not 0 } sender || !InRunParty(run, sender.Player, sender.Character)) return;
        if (System.Text.Encoding.UTF8.GetByteCount(line.SenderName) > ChatWire.MaxNameBytes) return;
        var message = new ChatLineMessage(Chat.ChatChannel.Party, line.SenderName, line.Text);
        foreach (var (player, character) in run.Members)
        {
            if (character == sender.Character || !InRunParty(run, player, character)) continue;
            if (_joins.Leases.FirstOrDefault(l => l.PlayerId == player) is { State: LeaseState.Online, PeerId: { } peer } lease && lease.CharacterId == character)
                _sends.Add(new TownChatSend(peer, message));
        }
    }

    // The answer goes ahead of a DropPlayer the command caused, so the player reads it before its goodbye.
    private void PartyCommandFromDungeon(int link, DungeonInstance instance, DungeonPartyCommand command)
    {
        // This town never had the party of a run from before its start.
        if (instance.Adopted)
        {
            _linkSends.Add((link, new DungeonSystemLine(command.CharacterId, PartyText.Refusal(PartyRefusal.NotInParty))));
            return;
        }
        if (!_runs.TryGetValue(instance.Id, out var run) || run is not { HandedOff: true }) return;
        if (run.Members.FirstOrDefault(m => m.Character == command.CharacterId) is not { Player: not 0 } member) return;
        var at = _linkSends.Count;
        var answer = _parties.CommandFromDungeon(member.Player, command.Command, command.TargetName, _tick);
        _linkSends.Insert(at, (link, new DungeonSystemLine(command.CharacterId, answer)));
    }

    // A member who left the party or was removed while its dungeon holds it goes back to town as a Leave run (plan assumption 6).
    private void OnMemberLeft(long player, PartyReason reason)
    {
        if (reason is not (PartyReason.Left or PartyReason.Removed)) return;
        foreach (var run in _runs.Values)
        {
            if (run is not { HandedOff: true, Cancelled: false } || run.Instance.ProcessGone) continue;
            if (run.Members.FirstOrDefault(m => m.Player == player) is not { Player: not 0 } member || !run.Instance.Holds(member.Character)) continue;
            if (LinkOf(run.Instance) is not { } link) continue;
            Log($"player {player} {(reason == PartyReason.Left ? "left" : "was removed from")} the party during its run in {run.Instance}; it goes back to town");
            // A removed member is told why ahead of its goodbye; a leaver's own command already answered it.
            if (reason == PartyReason.Removed && RemovedText(player) is { } text) _linkSends.Add((link, new DungeonSystemLine(member.Character, text)));
            _linkSends.Add((link, new DropPlayer(member.Character, DropReason.PartyLeft)));
        }
    }

    // The party's own line for the removed player, as in town.
    private static string? RemovedText(long player) =>
        PartyText.Notice(new PartyNoticeMessage(PartyEventKind.Left, PartyReason.Removed, player, "", 0, ""), player);

    // Each running dungeon hears once of every roster member no longer in its run's party, so its own routing leaves it out too.
    private void ReportPartyLeavers()
    {
        foreach (var run in _runs.Values)
        {
            if (run is not { HandedOff: true, Cancelled: false } || run.PartyId == 0 || run.Instance.ProcessGone) continue;
            if (LinkOf(run.Instance) is not { } link) continue;
            foreach (var (player, character) in run.Members)
                if (!InParty(run, player) && run.LeftParty.Add(character)) _linkSends.Add((link, new PartyMemberLeft(character)));
        }
    }

    private bool InParty(Run run, long player) => _parties.Registry.PartyIdOf(player) == run.PartyId;

    // The dungeon keeps a reported leaver out for the rest of the run, so the town does too, even if it was invited back: heard both ways or neither.
    private bool InRunParty(Run run, long player, Guid character) => !run.LeftParty.Contains(character) && InParty(run, player);

    private int? LinkOf(DungeonInstance instance)
    {
        foreach (var (link, l) in _links)
            if (l.State == LinkState.Linked && ReferenceEquals(l.Instance, instance)) return link;
        return null;
    }

    private void HandOff(Run run)
    {
        if (!_parties.Registry.HandOff(run.PartyId, run.StartId))
        {
            Cancel(run, PartyReason.DungeonUnavailable, "the start was no longer launching");
            return;
        }
        run.HandedOff = true;
        Manager.MarkRunning(run.Instance.Id);
        foreach (var (character, peer) in run.Moved)
        {
            if (peer is not { } p) continue;
            if (!run.Tokens.TryGetValue(character, out var token)) continue;
            _sends.Add(new TownChatSend(p, new DungeonHandoffMessage(Address, run.Instance.Port, token)));
            _staying[character] = (p, _tick + Manager.Limits.TokenExpiryTicks);
        }
        Log($"start {run.StartId} handed off to {run.Instance}");
        _parties.Flush(_tick);
    }

    // The start ended before the handoff: the process stops, and moved members go back to Enter world.
    private void Cancel(Run run, PartyReason reason, string why)
    {
        if (run.Cancelled || run.HandedOff) return;
        run.Cancelled = true;
        Log($"start {run.StartId} with {run.Instance} cancelled: {why}");
        _parties.Registry.CancelStart(run.PartyId, run.StartId, _tick, reason);
        StopRun(run);
        _parties.Flush(_tick);
    }

    private void OnStartCancelled(long startId)
    {
        if (_runs.Values.FirstOrDefault(r => r.StartId == startId) is not { HandedOff: false, Cancelled: false } run) return;
        run.Cancelled = true;
        Log($"start {startId} was cancelled before its handoff; stopping {run.Instance}");
        StopRun(run);
    }

    private void StopRun(Run run)
    {
        // Also reached from inside the party's own event drain, so these departures wait for the next update.
        _departLater.AddRange(run.Departed);
        foreach (var (_, peer) in run.Moved)
            if (peer is { } p) _kicks.Add((p, DisconnectReason.DungeonFailed));
        if (run.Instance.State != InstanceState.Failed) Manager.Fail(run.Instance.Id, InstanceFailure.StartCancelled);
        else if (run.Instance.NeedsStop) _launcher.Stop(run.Instance.Id);
    }

    private void OnStateChanged(DungeonInstance instance)
    {
        if (instance.NeedsStop && _stopsAt.TryAdd(instance.Id, _tick)) _launcher.Stop(instance.Id);
        // Gone, it issues no more ids, and the store holds every one it saved: the town's next start covers them.
        if (instance.ProcessGone && !Ranges.TryRemove(instance.Id, out var error)) _error?.Invoke($"{instance}: {error}");
        if (instance.ProcessGone && instance.Adopted)
        {
            _adoptedAccounts.Remove(instance.Id);
            _routesAfterRelink.Remove(instance.Id);
            Log($"{instance} (adopted) ended{(instance.State == InstanceState.Exited ? ", every character saved" : $" ({instance.Failure}); the store holds its characters' last saves")}");
        }
        if (!_runs.TryGetValue(instance.Id, out var run)) return;
        // A clean exit before the handoff (the dungeon let everyone go) ends the start too, not only a failure.
        if ((instance.State == InstanceState.Failed || instance.ProcessGone) && !run.HandedOff && !run.Cancelled)
            Cancel(run, PartyReason.DungeonUnavailable, $"{instance} {(instance.State == InstanceState.Failed ? $"failed ({instance.Failure})" : "ended")} before the handoff");
        if (instance.ProcessGone)
        {
            _runs.Remove(instance.Id);
            Log($"{instance} ended{(instance.State == InstanceState.Exited ? ", every character saved" : $" ({instance.Failure})")}");
        }
    }

    private void OnReleased(Instances.CharacterRelease release)
    {
        var run = _runs.GetValueOrDefault(release.InstanceId);
        if (Manager.Find(release.InstanceId) is { } live) RecordHeld(live);
        var player = run?.Members.FirstOrDefault(m => m.Character == release.CharacterId).Player ?? 0;
        Log($"character {release.CharacterId} is the town's again ({(release.Saved ? "saved by the dungeon" : "not saved by the dungeon; the store holds its last save")})");
        // A connection that never left the town after its handoff would keep the moved lease, frozen, and refuse its own rejoins.
        _staying.Remove(release.CharacterId);
        // A token still asked for can't come any more; a join waiting for it reads in town instead (TownJoins).
        _tokenAsks.Remove(release.CharacterId);
        KickIfStaying(release.CharacterId, null);
        // The party keeps the player in the dungeon (out of ready checks) until its town join, under the same id, puts it in town,
        // or as disconnected once the window ends.
        if (run is { HandedOff: true } && player != 0 && _parties.Registry.PlaceOf(player) == MemberPlace.Dungeon)
            _returning[release.CharacterId] = (player, _tick + Manager.Limits.TokenExpiryTicks);
        // Released unsaved after the handoff: the dungeon failed while the player was in it, so its next town join is told why.
        if (!release.Saved && (run is { HandedOff: true } || _adoptedAccounts.ContainsKey(release.InstanceId)))
            _failedNotices[release.CharacterId] = _tick + Manager.Limits.TokenExpiryTicks;
    }

    // Only the moved lease's own connection (the one handed the dungeon, when given) is closed; a newer one is left alone.
    private void KickIfStaying(Guid characterId, int? peer)
    {
        if (_joins.Leases.FirstOrDefault(l => l.CharacterId == characterId) is { State: LeaseState.Moved, PeerId: { } stayed } && (peer is null || peer == stayed))
            _kicks.Add((stayed, DisconnectReason.HandoffNotFollowed));
    }

    // The character's run, unless its start was cancelled (a handed-off run stays live until its process is gone).
    private Run? LiveRunOf(Guid characterId) => _runs.Values.FirstOrDefault(r => !r.Cancelled && r.Members.Any(m => m.Character == characterId));

    private Run? RunOf(Guid characterId) => Manager.HolderOf(characterId) is { } i ? _runs.GetValueOrDefault(i.Id) : null;

    private void Guarded(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            _error?.Invoke($"handling {what} failed: {e.GetType().Name}: {e.Message}");
        }
    }

    private T Guarded<T>(string what, Func<T> action, T fallback)
    {
        try
        {
            return action();
        }
        catch (Exception e)
        {
            _error?.Invoke($"handling {what} failed: {e.GetType().Name}: {e.Message}");
            return fallback;
        }
    }

    private void Log(string line) => _log?.Invoke(line);

    private static T[] Take<T>(List<T> list)
    {
        if (list.Count == 0) return [];
        var taken = list.ToArray();
        list.Clear();
        return taken;
    }
}
