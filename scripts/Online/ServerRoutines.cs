#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Sessions;
using Ashgate.Online.Storage;
using Ashgate.Online.Town;
using Godot;
using BackendRarity = Ashgate.BackendClient.Rarity;

namespace Ashgate.Online;

/// <summary>
/// Debug builds only (compiled out of release exports): the hook a scenario uses to ask its server to run a named
/// test routine, by writing <c>routine &lt;name&gt; [args]</c> to the server's standard input. The server answers with
/// one line, <c>[server] routine &lt;name&gt; ok &lt;result&gt;</c> or <c>... failed &lt;why&gt;</c>. Tasks that need a
/// routine add it to <see cref="All"/>.
/// </summary>
public static class ServerRoutines
{
    public const string Command = "routine";
    public const string ReplyPrefix = "[server] routine";

    /// <summary>A routine gets the server and its arguments and returns its result, or throws to fail.</summary>
    public static readonly IReadOnlyDictionary<string, Func<TownServer, string[], string>> All =
        new Dictionary<string, Func<TownServer, string[], string>>(StringComparer.Ordinal)
        {
            // "<held> <joined>": every peer the registry holds, and those that finished the handshake.
            ["peer_count"] = (server, _) =>
            {
                var reg = server.Registry ?? throw new InvalidOperationException("the server has no registry");
                var joined = reg.PeerIds.Count(id => reg.StateOf(id) == PeerState.Joined);
                return $"{reg.Count} {joined}";
            },
            // "<refused> <wrong channel> <timeouts>": packets and connections refused so far, logged or not; of those,
            // known kinds that arrived on another channel or delivery, and the handshake and leaving timeouts.
            ["refused"] = (server, _) => $"{server.RefusedTotal} {server.RefusedCount(RefusalReason.WrongChannel)} "
                + $"{server.RefusedCount(RefusalReason.HandshakeTimeout) + server.RefusedCount(RefusalReason.LeavingTimeout)}",
            // "<files checked>": every data file the town loaded (and the cache holds) stays loaded through a full collection; fails naming any lost.
            ["gc_check"] = (_, _) => DataFileCheck.Routine(TownPresenceData.Path, global::Ashgate.Characters.PlayerLifeData.Path),
            // Logs one engine error, for the harness self-test that a server's engine error fails its scenario.
            ["engine_error"] = (_, _) =>
            {
                GD.PushError("[server] engine error logged on request (scenario self-test)");
                return "logged";
            },
            // Sets the data refusal warning window to <ticks> (at least 1); answers the window now in force.
            ["data_warn_window"] = (server, args) =>
            {
                if (args.Length != 1 || !long.TryParse(args[0], out var ticks) || ticks < 1)
                    throw new ArgumentException("expected one whole number of ticks, at least 1");
                server.DataWarnWindowOverride = ticks;
                return $"{ticks}";
            },
            // "<held> <connected> <closing>": the registry's peers, ENet's connections and those being closed; "0 0 0" once all are gone.
            ["leftovers"] = (server, _) =>
            {
                var (connected, closing) = server.TransportCounts;
                return $"{server.Registry?.Count ?? 0} {connected} {closing}";
            },
            // "goodbye_force_close <peer> <reason>": forgets the peer, sends it that goodbye and force-closes it in the same tick; answers "sent".
            ["goodbye_force_close"] = (server, args) =>
            {
                if (args.Length != 2 || !int.TryParse(args[0], out var peer) || !Enum.TryParse<DisconnectReason>(args[1], ignoreCase: false, out var reason)
                    || !Enum.IsDefined(reason))
                    throw new ArgumentException("expected <peer id> <disconnect reason>");
                return server.GoodbyeAndForceCloseForTest(peer, reason) ? "sent" : throw new ArgumentException($"peer {peer} isn't held");
            },
            // "goodbye_clock <peer>": when the peer's goodbye was read, in microseconds of the PC's shared clock, or "none".
            ["goodbye_clock"] = (server, args) =>
            {
                if (args.Length != 1 || !int.TryParse(args[0], out var peer)) throw new ArgumentException("expected <peer id>");
                return server.GoodbyeHeardUs.TryGetValue(peer, out var us) ? us.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
            },
            // "seed <account> <token> <name> <level> <items> [<skills> [<bar> [<extra> [<chests>]]]]": stores a Warrior at <level>
            // holding the first <items> gear items of the loaded data, owned by a new account whose session is <token>; answers
            // "<account id> <character id>". <skills> is "id:rank,..." stored as given (a row the load keeps as stored included),
            // <bar> "slot:id,...", <extra> "definition:count,..." more bag stacks after the gear, <chests> "definition:count,..."
            // one pending chest per entry, an entry "definition:count+definition:count" holding several stacks.
            ["seed"] = (server, args) =>
            {
                if (args.Length is < 5 or > 9 || !int.TryParse(args[3], out var level) || !int.TryParse(args[4], out var count) || count < 0)
                    throw new ArgumentException("expected <account> <token> <name> <level> <items> [<skills> [<bar> [<extra> [<chests>]]]]");
                var skills = Pairs(args.Length > 5 ? args[5] : "", (id, rank) => new LearnedSkillState(id, int.Parse(rank), []));
                var bar = Pairs(args.Length > 6 ? args[6] : "", (slot, id) => new SkillbarSlot(int.Parse(slot), id));
                var extra = Pairs(args.Length > 7 ? args[7] : "", (id, n) => (Id: id, Count: int.Parse(n)));
                var chests = args.Length > 8 && args[8] is not ("" or "-")
                    ? args[8].Split(',').Select(c => Pairs(c.Replace('+', ','), (id, n) => (Id: id, Count: int.Parse(n)))).ToList()
                    : [];
                var account = new JoinedAccount(Guid.NewGuid(), args[0], AccountRole.Player);
                return $"{account.AccountId} {SeedCharacter(server, args[1], account, args[2], level, count, skills, bar, extra, chests)}";
            },
            // "seed_alt <token> <name> <level> <items>": as seed, for another character of the account the session <token> already has.
            ["seed_alt"] = (server, args) =>
            {
                if (args.Length != 4 || !int.TryParse(args[2], out var level) || !int.TryParse(args[3], out var count) || count < 0)
                    throw new ArgumentException("expected <token> <name> <level> <items>");
                var account = Memory(server).Check.AccountOf(args[0]) ?? throw new ArgumentException("no account has that session");
                return $"{account.AccountId} {SeedCharacter(server, args[0], account, args[1], level, count, [], [])}";
            },
            // "set_role <token> <role>": the account of the session <token> has <role> (Player, Moderator, Dev, Admin) from its next join check.
            ["set_role"] = (server, args) =>
            {
                if (args.Length != 2 || !Enum.TryParse<AccountRole>(args[1], ignoreCase: false, out var role) || !Enum.IsDefined(role))
                    throw new ArgumentException("expected <token> <Player|Moderator|Dev|Admin>");
                var check = Memory(server).Check;
                var account = check.AccountOf(args[0]) ?? throw new ArgumentException("no account has that session");
                check.Add(args[0], account with { Role = role }, []);
                return role.ToString();
            },
            // "fail_checks <count>": the next <count> join checks answer as an unreachable backend.
            ["fail_checks"] = (server, args) =>
            {
                if (args.Length != 1 || !int.TryParse(args[0], out var count) || count < 1) throw new ArgumentException("expected a count, at least 1");
                Memory(server).Check.FailNext(count);
                return $"failing {count}";
            },
            // "store <character id>": "<version> <level> <xp> <inventory stacks>" as the store holds it, or "missing".
            ["store"] = (server, args) =>
            {
                var (store, _) = Memory(server);
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected a character id");
                return store.Stored(id) is { } s ? $"{s.Character.Version} {s.Character.Level} {s.Character.Xp} {s.Items.Inventory.Count}" : "missing";
            },
            // "stored_state <character id>": the stored items and skills as "<bag> | <worn> | <runes> | <chests> | <skills> | <bar>",
            // each a comma list ("slot:definition:count:+level", "slot:definition:+level", "slot:definition", a count,
            // "id:rank", "slot:id"), or "missing".
            ["stored_state"] = (server, args) =>
            {
                var (store, _) = Memory(server);
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected a character id");
                return store.Stored(id) is { } s
                    ? Digest(s.Items.Inventory, s.Items.Equipment, s.Items.RuneBoard, s.Items.PendingChests.Count, s.Skills.Skills, s.Skills.Skillbar)
                    : "missing";
            },
            // "server_state <character id>": the online character as the town holds it now, in stored_state's shape, or "missing".
            ["server_state"] = (server, args) =>
            {
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected a character id");
                var lease = server.Joins?.Leases.FirstOrDefault(l => l.CharacterId == id);
                if (lease is null) return "missing";
                var items = lease.Record.ItemWrite(0);
                var skills = lease.Record.SkillWrite(0);
                return Digest(items.Inventory, items.Equipment, items.RuneBoard, items.PendingChests.Count, skills.Skills, skills.Skillbar);
            },
            // "item_ids <character id> <store|server>": every item of the character, bag, worn and board, as "id:definition:count"
            // sorted by id, as the store holds it or as the town holds the online character now; "missing" when there is none.
            ["item_ids"] = (server, args) =>
            {
                if (args.Length != 2 || !Guid.TryParse(args[0], out var id) || args[1] is not ("store" or "server"))
                    throw new ArgumentException("expected <character id> <store|server>");
                IEnumerable<ItemState>? all = null;
                if (args[1] == "store" && Memory(server).Store.Stored(id) is { } s)
                    all = s.Items.Inventory.Select(i => i.Item).Concat(s.Items.Equipment.Select(e => e.Item)).Concat(s.Items.RuneBoard.Select(r => r.Item));
                else if (args[1] == "server" && server.Joins?.Leases.FirstOrDefault(l => l.CharacterId == id) is { } lease)
                {
                    var w = lease.Record.ItemWrite(0);
                    all = w.Inventory.Select(i => i.Item).Concat(w.Equipment.Select(e => e.Item)).Concat(w.RuneBoard.Select(r => r.Item));
                }
                if (all is null) return "missing";
                return string.Join(",", all.OrderBy(i => i.Id).Select(i => $"{i.Id}:{i.DefinitionId}:{i.Count}"));
            },
            // "fail_item_writes <character id> <versions>": the character's next item writes of <versions> different versions each
            // fail once as unreachable, and land on their resend.
            ["fail_item_writes"] = (server, args) =>
            {
                if (args.Length != 2 || !Guid.TryParse(args[0], out var id) || !int.TryParse(args[1], out var versions) || versions < 1)
                    throw new ArgumentException("expected <character id> <versions>, at least 1");
                Memory(server).Store.FailNewVersionsOnce(id, StoreCall.SetItems, versions);
                return $"failing {versions}";
            },
            // "item_writes <character id>": "<failed> <stored>", the character's item writes the store failed and stored so far.
            ["item_writes"] = (server, args) =>
            {
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected a character id");
                var writes = Memory(server).Store.Log.Where(e => e.Id == id && e.Call == StoreCall.SetItems).ToList();
                return $"{writes.Count(e => !e.Stored)} {writes.Count(e => e.Stored)}";
            },
            // "change_saves_waiting": characters changed by requests whose save waits for the save interval.
            ["change_saves_waiting"] = (server, _) => $"{server.Requests?.Waiting ?? 0}",
            // "reads <character id>": how many character reads the store answered for it.
            ["reads"] = (server, args) =>
            {
                var (store, _) = Memory(server);
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected a character id");
                return $"{store.Log.Count(e => e.Id == id && e.Call is StoreCall.GetCharacter or StoreCall.GetSkills or StoreCall.GetItems)}";
            },
            // "<online> <leaving> <held> <pending joins> <closing peers>": the town's leases by state, joins still being checked
            // or read, and ended or refused connections the town still waits to hear closed.
            ["leases"] = (server, _) =>
            {
                var joins = server.Joins ?? throw new InvalidOperationException("the server has no joins");
                return $"{joins.Leases.Count(l => l.State == LeaseState.Online)} {joins.Leases.Count(l => l.State == LeaseState.Leaving)} "
                    + $"{joins.Leases.Count(l => l.State == LeaseState.Held)} {joins.PendingJoins} {joins.ClosingPeers}";
            },
            // "settled <character id>": "yes" once the character is held with no write out or waiting, else "no".
            ["settled"] = (server, args) =>
            {
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected a character id");
                var joins = server.Joins ?? throw new InvalidOperationException("the server has no joins");
                return joins.Saves.IsSettled(id) ? "yes" : "no";
            },
            // "<count> [<player id>:<character id> ...]": the town's player nodes, by player id.
            ["players"] = (server, _) =>
            {
                var nodes = server.Players.GetChildren().OfType<TownPlayer>().Where(p => !p.IsQueuedForDeletion()).OrderBy(p => p.PlayerId).ToList();
                return string.Join(' ', nodes.Select(p => $"{p.PlayerId}:{p.CharacterId}").Prepend($"{nodes.Count}"));
            },
            // "stop_ticks": server ticks since the stop began, or "none" before it.
            ["stop_ticks"] = (server, _) => server.TicksSinceStop is { } ticks ? $"{ticks}" : "none",
            // "yes" once the town takes joins (its item ids started), else "no".
            ["joins_ready"] = (server, _) => server.Joins?.Ready == true ? "yes" : "no",
            // "add_exp <character id> <amount>": EXP for the online player (a change the next save must write); answers "<level> <exp>".
            ["add_exp"] = (server, args) =>
            {
                if (args.Length != 2 || !Guid.TryParse(args[0], out var id) || !long.TryParse(args[1], out var amount))
                    throw new ArgumentException("expected <character id> <amount>");
                var lease = server.Joins?.Leases.FirstOrDefault(l => l.CharacterId == id) ?? throw new InvalidOperationException("no lease for that character");
                if (lease.Player.AddExp(amount) is null) throw new InvalidOperationException("refused: the player is leaving");
                return $"{lease.Player.Level.Level} {lease.Player.Level.Exp}";
            },
            // "freeze <player id>": why the player is frozen now (a FreezeReason name, "None" when not), or "none" without a lease.
            ["freeze"] = (server, args) =>
            {
                if (args.Length != 1 || !long.TryParse(args[0], out var id)) throw new ArgumentException("expected a player id");
                return server.Joins?.Leases.FirstOrDefault(l => l.PlayerId == id) is { } lease ? $"{lease.Player.PlayerFreeze}" : "none";
            },
            // "freeze_item <character id> <definition>" and "thaw_item ...": freeze or thaw, for a trade, the online player's bag
            // items of that definition, sending nothing; answers how many.
            ["freeze_item"] = (server, args) => FreezeBagItems(server, args, freeze: true),
            ["thaw_item"] = (server, args) => FreezeBagItems(server, args, freeze: false),
            // Every later character write waits until "release_writes".
            ["hold_writes"] = (server, _) =>
            {
                Memory(server).Store.HoldWrites();
                return "holding";
            },
            ["release_writes"] = (server, _) =>
            {
                Memory(server).Store.ReleaseHeld();
                return "released";
            },
            // Every later character read (the town's and its dungeons') waits until "release_reads"; "held_calls" counts what waits.
            ["hold_reads"] = (server, _) =>
            {
                Memory(server).Store.HoldReads();
                return "holding";
            },
            ["release_reads"] = (server, _) =>
            {
                Memory(server).Store.ReleaseHeld();
                return "released";
            },
            ["held_calls"] = (server, _) => $"{Memory(server).Store.HeldCount}",
            // The next join answer is sent without the player's item state.
            ["drop_item_state"] = (server, _) =>
            {
                server.DropNextItemState = true;
                return "dropping";
            },
            // Every later join check waits until "release_checks".
            ["hold_checks"] = (server, _) =>
            {
                Memory(server).Check.HoldChecks();
                return "holding";
            },
            ["release_checks"] = (server, _) =>
            {
                Memory(server).Check.ReleaseHeld();
                return "released";
            },
            // "<players> <clamps> <stale reports> <snapshots sent> <reports not in town> <snapshot ticks> <presence microseconds> <server tick>".
            ["presence"] = (server, _) =>
            {
                var presence = server.Presence ?? throw new InvalidOperationException("the server has no town presence");
                var (ticks, micros) = server.PresenceCost;
                return $"{presence.Count} {presence.Clamps} {presence.StaleReports} {presence.SnapshotsSent} {server.ReportsNotInTown} {ticks} {micros:F0} {server.Tick}";
            },
            // "peer_stats <player id>": ENet's view of the player's connection from the server, "<packet loss> <throttle> <throttle limit>
            // <round trip ms>"; loss is out of 65536, the throttle out of 32 (below 32, ENet drops that share of unreliable packets).
            ["peer_stats"] = (server, args) =>
            {
                if (args.Length != 1 || !long.TryParse(args[0], out var id)) throw new ArgumentException("expected a player id");
                var lease = server.Joins?.Leases.FirstOrDefault(l => l.PlayerId == id) ?? throw new InvalidOperationException("no lease for that player");
                var peer = (lease.PeerId is { } peerId ? server.EnetPeerForTest(peerId) : null) ?? throw new InvalidOperationException("no ENet peer for that player");
                double Stat(ENetPacketPeer.PeerStatistic which) => peer.GetStatistic(which);
                return FormattableString.Invariant(
                    $"{Stat(ENetPacketPeer.PeerStatistic.PacketLoss):F0} {Stat(ENetPacketPeer.PeerStatistic.PacketThrottle):F0} {Stat(ENetPacketPeer.PeerStatistic.PacketThrottleLimit):F0} {Stat(ENetPacketPeer.PeerStatistic.RoundTripTime):F0}");
            },
            // "pose <player id>": "<x> <y> <z> <state> <flags> <clamps>" as the server holds the player, or "none".
            ["pose"] = (server, args) =>
            {
                var presence = server.Presence ?? throw new InvalidOperationException("the server has no town presence");
                if (args.Length != 1 || !long.TryParse(args[0], out var id)) throw new ArgumentException("expected a player id");
                if (presence.PoseOf(id) is not { } p) return "none";
                return FormattableString.Invariant($"{p.X:F3} {p.Y:F3} {p.Z:F3} {p.State} {(byte)p.Flags} {presence.ClampsOf(id)}");
            },
            // "place <player id> <x> <y> <z>": puts the player there at once, standing, as the town decides (a connection that sends no
            // reports stays there); answers "placed".
            // "party_of <player id>": "<party id> [<player>:<place>:<dropped 0|1> ...]", the town's party of that player (0 and nothing for none).
            ["party_of"] = (server, args) =>
            {
                var registry = server.Parties?.Registry ?? throw new InvalidOperationException("the server has no parties yet");
                if (args.Length != 1 || !long.TryParse(args[0], out var player)) throw new ArgumentException("expected one player id");
                var party = registry.PartyIdOf(player);
                return string.Join(' ', registry.Members(party).Select(m => $"{m.Player}:{m.Place}:{(m.Dropped ? 1 : 0)}").Prepend($"{party}"));
            },
            // "<count> [<id>:<state>:<failure>:<port> ...]": the town's live dungeon instances.
            ["instances"] = (server, _) =>
            {
                var dungeons = server.Dungeons ?? throw new InvalidOperationException("dungeons are off");
                var live = dungeons.Manager.Live.OrderBy(i => i.Id).ToList();
                return string.Join(' ', live.Select(i => $"{i.Id}:{i.State}:{i.Failure}:{i.Port}").Prepend($"{live.Count}"));
            },
            // "<town next id> <entries> [<instance id>:<first>+<count>[,<first>+<count>...]:<held> ...]": the town's next item id and its
            // live instances' id ranges and held characters, as its range file holds them.
            ["id_ranges"] = (server, _) =>
            {
                var dungeons = server.Dungeons ?? throw new InvalidOperationException("dungeons are off");
                var live = dungeons.Ranges.Live.OrderBy(e => e.InstanceId).ToList();
                return string.Join(' ', live.Select(e => $"{e.InstanceId}:{string.Join(',', e.Ranges.Select(r => $"{r.First}+{r.Count}"))}:{e.Held.Count}")
                    .Prepend($"{live.Count}").Prepend($"{server.Joins!.Ids.Next}"));
            },
            // "dungeon_routine <instance id> <routine> [args]": writes the routine to that instance's process; its answer appears in
            // the town's output as "[dungeon <id>] [dungeon] routine ...". Answers "sent".
            ["dungeon_routine"] = (server, args) =>
            {
                var processes = server.DungeonProcesses ?? throw new InvalidOperationException("dungeons are off");
                if (args.Length < 2 || !long.TryParse(args[0], out var id)) throw new ArgumentException("expected <instance id> <routine> [args]");
                return processes.Send(id, $"{Command} {string.Join(' ', args[1..])}") ? "sent" : throw new InvalidOperationException($"instance {id} has no process");
            },
            // "store_log <character id>": the store's calls for the character in order, as "<call>:<stored>" (s stored, - not).
            // "store_log <id> <other id>": both characters' calls in their one order, each as "<call>:<stored>:<1 or 2>".
            ["store_log"] = (server, args) =>
            {
                if (args.Length is not (1 or 2) || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected one or two character ids");
                if (args.Length == 1) return string.Join(",", Memory(server).Store.Log.Where(e => e.Id == id).Select(e => $"{e.Call}:{(e.Stored ? "s" : "-")}"));
                if (!Guid.TryParse(args[1], out var other)) throw new ArgumentException("expected one or two character ids");
                return string.Join(",", Memory(server).Store.Log.Where(e => e.Id == id || e.Id == other)
                    .Select(e => $"{e.Call}:{(e.Stored ? "s" : "-")}:{(e.Id == id ? 1 : 2)}"));
            },
            ["place"] = (server, args) =>
            {
                var presence = server.Presence ?? throw new InvalidOperationException("the server has no town presence");
                var at = args.Skip(1).Select(a => float.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
                    ? v : float.NaN).ToArray();
                if (args.Length != 4 || !long.TryParse(args[0], out var id) || at.Any(v => !float.IsFinite(v)))
                    throw new ArgumentException("expected <player id> <x> <y> <z>");
                if (!presence.Place(id, new PresencePose(at[0], at[1], at[2], 0, PoseState.Idle, PoseFlags.None)))
                    throw new InvalidOperationException("that player isn't in town");
                return "placed";
            },
        };

    // Ids above the other seeded characters' items, as the item ids a store hands out start above every stored one.
    private static long SeedItemIds = 1000;

    // "a:b,c:d" as one entry per pair; "" or "-" is none.
    private static List<T> Pairs<T>(string text, Func<string, string, T> make) =>
        text is "" or "-"
            ? []
            : [.. text.Split(',').Select(p => p.Split(':') is [var a, var b] ? make(a, b) : throw new ArgumentException($"'{p}' isn't a:b"))];

    private static string FreezeBagItems(TownServer server, string[] args, bool freeze)
    {
        if (args.Length != 2 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected <character id> <definition>");
        var lease = server.Joins?.Leases.FirstOrDefault(l => l.CharacterId == id && l.State == LeaseState.Online)
            ?? throw new InvalidOperationException("no online lease for that character");
        var ids = lease.Player.Items.Inventory.Slots.Where(i => i?.DefinitionId == args[1]).Select(i => i!.Id).ToList();
        foreach (var item in ids)
            if (freeze) lease.Player.FreezeItem(item, FreezeReason.Trade);
            else lease.Player.ThawItem(item, FreezeReason.Trade);
        return $"{ids.Count}";
    }

    // A Warrior at <level> holding the first <count> gear items of the loaded data, then <extra>'s stacks, with <skills>, <bar>
    // and one pending chest per <chests> entry as given, owned by <account> under <token>; answers its id.
    private static Guid SeedCharacter(TownServer server, string token, JoinedAccount account, string name, int level, int count,
        List<LearnedSkillState> skills, List<SkillbarSlot> bar, List<(string Id, int Count)>? extra = null, List<List<(string Id, int Count)>>? chests = null)
    {
        var (store, check) = Memory(server);
        var catalog = Items.ItemLibrary.Current.Catalog;
        var gear = catalog.Items.Where(i => i.Kind == ItemKind.Gear).OrderBy(i => i.Id, StringComparer.Ordinal).Take(count).ToList();
        if (gear.Count < count) throw new ArgumentException($"the data has only {gear.Count} gear items");
        var stacks = gear.Select(g => (Definition: g, Count: 1)).ToList();
        foreach (var (defId, n) in extra ?? [])
            stacks.Add((catalog.TryGet(defId, out var d) ? d : throw new ArgumentException($"the data has no item {defId}"), n));
        if (SeedItemIds + stacks.Count >= TownServer.MemoryFirstItemId) throw new InvalidOperationException("no seed item ids left");
        var id = Guid.NewGuid();
        var inventory = stacks.Select((g, i) => new InventorySlotState(i, new ItemState(SeedItemIds + i, g.Definition.Id, Rarity(g.Definition.Rarity), 0, g.Count))).ToList();
        var pending = (chests ?? []).Select(c => new ChestState([.. c.Select(e => new ChestItemState(e.Id,
            Rarity(catalog.TryGet(e.Id, out var d) ? d.Rarity : throw new ArgumentException($"the data has no item {e.Id}")), e.Count))])).ToList();
        store.Add(new CharacterResponse(id, name, CharacterClass.Warrior, null, level, 0, 0, DateTimeOffset.UnixEpoch, 1),
            new SkillStateResponse(null, skills, bar, 1), new ItemStateResponse(inventory, [], [], pending, null, 1));
        // The account's earlier characters stay its own: the check reads ownership from the store.
        check.Add(token, account, [id]);
        SeedItemIds += stacks.Count;
        return id;
    }

    private static BackendRarity Rarity(Combat.Items.Rarity rarity) => Enum.Parse<BackendRarity>(rarity.ToString());

    // One line for an item and skill state, the same for the store's and the town's, so a scenario can compare the two.
    private static string Digest(IEnumerable<InventorySlotState> bag, IEnumerable<EquipmentSlotState> worn, IEnumerable<RuneBoardSlotState> runes,
        int chests, IEnumerable<LearnedSkillState> skills, IEnumerable<SkillbarSlot> bar) => string.Join(" | ",
        string.Join(",", bag.OrderBy(b => b.Slot).Select(b => $"{b.Slot}:{b.Item.DefinitionId}:{b.Item.Count}:+{b.Item.Level}")),
        string.Join(",", worn.OrderBy(w => w.Slot, StringComparer.Ordinal).Select(w => $"{w.Slot}:{w.Item.DefinitionId}:+{w.Item.Level}")),
        string.Join(",", runes.OrderBy(r => r.Slot).Select(r => $"{r.Slot}:{r.Item.DefinitionId}")),
        $"{chests}",
        string.Join(",", skills.OrderBy(k => k.SkillId, StringComparer.Ordinal).Select(k => $"{k.SkillId}:{k.Rank}")),
        string.Join(",", bar.OrderBy(b => b.Slot).Select(b => $"{b.Slot}:{b.SkillId}")));

    private static (MemoryCharacterStore Store, MemoryJoinCheck Check) Memory(TownServer server) =>
        server.MemoryStore is { } store && server.MemoryCheck is { } check
            ? (store, check)
            : throw new InvalidOperationException("the server doesn't use the in-memory store");

    public static void Run(TownServer server, string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = parts.Length > 0 ? parts[0] : "";
        if (!All.TryGetValue(name, out var routine))
        {
            GD.Print($"{ReplyPrefix} {LogText.Clean(name)} failed unknown routine (known: {string.Join(", ", All.Keys)})");
            return;
        }
        try
        {
            GD.Print($"{ReplyPrefix} {name} ok {routine(server, parts[1..])}");
        }
        catch (Exception e)
        {
            GD.Print($"{ReplyPrefix} {name} failed {e.GetType().Name}: {LogText.Clean(e.Message)}");
        }
    }
}
#endif
