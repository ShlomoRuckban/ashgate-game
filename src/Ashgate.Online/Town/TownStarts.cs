using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Town;

/// <summary>
/// The town's dungeon starts (plan assumption 6), between the archway and the handoff. Walking into the archway (an entry, never
/// every tick inside) opens the <see cref="PartyRegistry"/>'s ready check for the leader or a player in no party. From the check
/// until the start ends every member's <see cref="ServerPlayer"/> is frozen for <see cref="FreezeReason.DungeonStart"/>, so item
/// and skill requests are refused and open trades end (M8.7a's <c>TradeEnd.ReadyCheck</c>). When everyone is ready the countdown
/// (<see cref="PartyLimits.StartCountdownTicks"/>) runs; at its end the launch begins (<see cref="PartyRegistry.BeginLaunch"/>),
/// each member's character is saved, and once every save settled <see cref="Launch"/> decides what follows. A member whose writes
/// stopped cancels the start at once, and saves not settled within <see cref="PartyLimits.StartSettleTicks"/> cancel it; every
/// cancel (also a leave, disconnect or removal, which the registry applies after it) thaws the members it froze. Nothing is
/// released here: the leases stay in town. Driven from the server's main thread through <see cref="TownParties"/>, which drains
/// the registry's events after each call. Cost: one set lookup per pose report; per running start one pass over its members
/// (at most 8) per tick, and none without a start (estimate, unmeasured).
/// </summary>
public sealed class TownStarts
{
    private sealed class Start(long id, long partyId, long[] frozen)
    {
        public long Id { get; } = id;
        public long PartyId { get; } = partyId;
        /// <summary>The players frozen at the check's opening, thawed when it ends whoever is still a member.</summary>
        public long[] Frozen { get; } = frozen;
        public long? CountdownEnd { get; set; }
        public long? SettleDeadline { get; set; }
        public Guid[] Saving { get; set; } = [];
        /// <summary><see cref="Launch"/> took it: what follows (the handoff or a cancel) is whoever took it's, until <see cref="HandOffDeadline"/>.</summary>
        public bool HandedOn { get; set; }
        public long HandOffDeadline { get; set; }
    }

    private readonly TownJoins _joins;
    private readonly PartyRegistry _registry;
    private readonly Action<long, IMessage> _send;
    private readonly HashSet<long> _inArchway = [];
    private readonly Dictionary<long, Start> _starts = [];

    /// <param name="send">Sends a message to a player who has an online lease here.</param>
    public TownStarts(TownJoins joins, PartyRegistry registry, Action<long, IMessage> send)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _send = send ?? throw new ArgumentNullException(nameof(send));
    }

    /// <summary>Where a cancelled start's cause is written (an ordinary event, not an error).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>
    /// Every member's save settled after the launch: the start goes on to the dungeon (the handoff), called once with the party id
    /// (0 for solo), the start id and the roster. Returns null when the start was handed on (its handoff or cancel then comes from
    /// whoever took it), or the reason to cancel it for. Unset, every launch is cancelled with <see cref="PartyReason.DungeonUnavailable"/>.
    /// </summary>
    public Func<long, long, IReadOnlyList<long>, PartyReason?>? Launch { get; set; }

    /// <summary>
    /// A start <see cref="Launch"/> took was cancelled (by its taker, a leave or disconnect, or the hand-off deadline), with the
    /// start id: whoever took it stops what it began.
    /// </summary>
    public Action<long>? HandedOnCancelled { get; set; }

    /// <summary>Starts running (a ready check, a countdown or a launch).</summary>
    public int Running => _starts.Count;

    /// <summary>Players standing in the archway now, as their last report put them.</summary>
    public int InArchway => _inArchway.Count;

    /// <summary>Whether start <paramref name="startId"/> is launching (its countdown ended and its saves are out).</summary>
    public bool IsLaunching(long startId) => _starts.TryGetValue(startId, out var s) && s.SettleDeadline is not null;

    /// <summary>
    /// <paramref name="player"/>'s pose is in the archway's trigger (<paramref name="inside"/>) or not. Only walking in opens a ready
    /// check; the refusal for a player who may not open one (not the leader, a member away, the cooldown) is returned for the
    /// player to read, and <see cref="PartyRefusal.None"/> otherwise (also when nothing was asked).
    /// </summary>
    public PartyRefusal Archway(long player, bool inside, long tick)
    {
        if (!inside)
        {
            _inArchway.Remove(player);
            return PartyRefusal.None;
        }
        if (!_inArchway.Add(player)) return PartyRefusal.None;
        // Standing in the archway during the party's own start asks for nothing more.
        if (_registry.IsFrozen(player)) return PartyRefusal.None;
        return _registry.OpenReadyCheck(player, tick);
    }

    /// <summary>The player left the town: it isn't in the archway any more.</summary>
    public void Departed(long player) => _inArchway.Remove(player);

    /// <summary>The players start <paramref name="startId"/> froze at its opening; empty for a start not running here.</summary>
    public IReadOnlyList<long> FrozenOf(long startId) => _starts.TryGetValue(startId, out var s) ? s.Frozen : [];

    /// <summary>One registry event, as <see cref="TownParties"/> drains it: the freeze, the countdown and the thaw.</summary>
    public void Observe(PartyEvent e, long tick)
    {
        switch (e.Kind)
        {
            case PartyEventKind.ReadyCheckOpened:
                var roster = _registry.StartRoster(e.StartId).ToArray();
                _starts[e.StartId] = new Start(e.StartId, e.PartyId, roster);
                foreach (var player in roster) LeaseOf(player)?.Player.Freeze(FreezeReason.DungeonStart);
                break;
            case PartyEventKind.StartReady when _starts.TryGetValue(e.StartId, out var start):
                var ticks = _registry.Limits.StartCountdownTicks;
                start.CountdownEnd = tick + ticks;
                foreach (var player in _registry.StartRoster(e.StartId)) _send(player, new PartyCountdownMessage(e.StartId, ticks));
                break;
            case PartyEventKind.StartCancelled or PartyEventKind.HandedOff when _starts.Remove(e.StartId, out var ended):
                foreach (var player in ended.Frozen) LeaseOf(player)?.Player.Thaw(FreezeReason.DungeonStart);
                if (e.Kind == PartyEventKind.StartCancelled && ended.HandedOn) HandedOnCancelled?.Invoke(e.StartId);
                break;
        }
    }

    /// <summary>Ends countdowns that ran out (the launch and its saves) and settles or cancels launches.</summary>
    public void Update(long tick)
    {
        if (_starts.Count == 0) return;
        foreach (var start in _starts.Values.ToArray())
        {
            if (start.SettleDeadline is null)
            {
                if (start.CountdownEnd is { } end && tick >= end) BeginLaunch(start, tick);
                continue;
            }
            Settle(start, tick);
        }
    }

    private void BeginLaunch(Start start, long tick)
    {
        if (!_registry.BeginLaunch(start.PartyId, start.Id))
        {
            Log?.Invoke($"start {start.Id}: its launch couldn't begin ({_registry.StartPhase(start.Id)})");
            _registry.CancelStart(start.PartyId, start.Id, tick);
            return;
        }
        start.SettleDeadline = tick + _registry.Limits.StartSettleTicks;
        var roster = _registry.StartRoster(start.Id);
        var saving = new List<Guid>(roster.Count);
        foreach (var player in roster)
        {
            // A member with no online lease or whose writes stopped can't be saved for the dungeon.
            if (LeaseOf(player) is not { State: LeaseState.Online } lease || !_joins.Saves.Save(lease.CharacterId))
            {
                Cancel(start, PartyReason.SavesNotSettled, tick, $"player {player} can't be saved");
                return;
            }
            saving.Add(lease.CharacterId);
        }
        start.Saving = [.. saving];
    }

    private void Settle(Start start, long tick)
    {
        if (start.HandedOn)
        {
            // Whoever took it never handed it off or cancelled it (a dungeon that never reported ready, a fault on the way).
            if (tick >= start.HandOffDeadline) Cancel(start, PartyReason.DungeonUnavailable, tick, "the dungeon didn't take it in time");
            return;
        }
        if (start.Saving.FirstOrDefault(id => _joins.Saves.StopReason(id) is not null) is var stopped && stopped != Guid.Empty)
        {
            Cancel(start, PartyReason.SavesNotSettled, tick, $"character {stopped} stopped writing ({_joins.Saves.StopReason(stopped)})");
            return;
        }
        if (start.Saving.All(_joins.Saves.IsSettled))
        {
            var roster = _registry.StartRoster(start.Id);
            var reason = Launch is { } launch ? launch(start.PartyId, start.Id, roster) : PartyReason.DungeonUnavailable;
            if (reason is { } why) Cancel(start, why, tick, "the launch was refused");
            else
            {
                start.HandedOn = true;
                start.HandOffDeadline = tick + _registry.Limits.StartHandOffTicks;
            }
            return;
        }
        if (tick >= start.SettleDeadline) Cancel(start, PartyReason.SavesNotSettled, tick, "its saves didn't settle in time");
    }

    private void Cancel(Start start, PartyReason reason, long tick, string why)
    {
        Log?.Invoke($"start {start.Id} cancelled ({reason}): {why}");
        _registry.CancelStart(start.PartyId, start.Id, tick, reason);
    }

    private TownLease? LeaseOf(long player) => _joins.Leases.FirstOrDefault(l => l.PlayerId == player);
}
