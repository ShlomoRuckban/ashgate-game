using System.Globalization;
using System.Runtime.CompilerServices;
using Ashgate.BackendClient;
using Ashgate.Combat.Commands;
using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Rarity = Ashgate.Combat.Items.Rarity;

namespace Ashgate.Online.Town;

/// <summary>
/// What the town sends for one console line: the new item and skill state when the command changed the player (sent first,
/// so the answer comes after the state it describes), then the answer. <see cref="PlayerId"/> is the caller's, 0 for a
/// connection that plays no character here. <see cref="Result"/> is null for a refused line the log only counted.
/// </summary>
public sealed record TownCommandAnswer(ConsoleResultMessage? Result, ItemStateMessage? Items, SkillStateMessage? Skills, long PlayerId);

/// <summary>
/// The town's role-gated console (plan assumption 12): every line a player sends runs here, never on the client, through one
/// <see cref="CommandRegistry"/> whose gate checks the role the join check took (<see cref="TownLease.Account"/>; a role changed
/// on the backend applies from the next join). Each command names the lowest role allowed: Dev for the character edits
/// (<c>give</c>, <c>level</c>, <c>exp</c>, <c>branch</c>, <c>learn</c>, <c>forget</c>, <c>enhance</c>), Admin for server control
/// (<c>stop</c>), Moderator for the Moderator tools (<c>kick</c>, <c>mute</c>, <c>unmute</c>, <c>logs</c>; <see cref="TownModeration"/>)
/// and <c>help</c>, so a Player has no command and its console doesn't open. A role this build
/// doesn't know is refused. Each player may send <see cref="ConsoleLimits.MaxPerSecond"/> lines a second; every line within
/// that is logged with the caller, the line and the outcome, except a line the role gate refuses: it is still answered, but
/// logged as below. Lines past it, and lines from a connection with no character here, are refused without running: at most one
/// is logged and answered per window, the rest are counted and named by the next line or by <see cref="Flush"/>. A changed character is sent its new state and saved through
/// <see cref="TownRequests.Changed"/>. Driven from the server's main thread.
/// </summary>
public sealed class TownCommands
{
    private readonly TownJoins _joins;
    private readonly TownRequests _requests;
    private readonly Action<string>? _log;
    // Each player's line ticks in the last window; held with the player, so a left player's entry goes with it.
    private readonly ConditionalWeakTable<ServerPlayer, Queue<long>> _lineTicks = new();
    private TownLease? _calling;
    private long _callingTick;
    private bool _refusedByGate;
    private (int, int, int, int, int, long, SkillStateMessage)? _before;
    private long? _throttledLineTick;
    private long _throttledSkipped;

    /// <param name="stop">Starts the server's clean stop with a reason (the Admin's <c>stop</c>); null: the command answers that it can't.</param>
    /// <param name="limits">The per-player line budget; null: the defaults.</param>
    /// <param name="moderation">The Moderator tools the Moderator commands run; null: they answer that this server has none.</param>
    public TownCommands(TownJoins joins, TownRequests requests, Action<string>? log = null, Action<string>? stop = null, ConsoleLimits? limits = null,
        TownModeration? moderation = null)
    {
        _joins = joins ?? throw new ArgumentNullException(nameof(joins));
        _requests = requests ?? throw new ArgumentNullException(nameof(requests));
        _log = log;
        Limits = (limits ?? new ConsoleLimits()).Sanitized();
        Registry = CreateRegistry(() => _calling, stop, moderation, () => _callingTick);
        Registry.Gate = (caller, command, args) =>
        {
            var refusal = CommandRegistry.RoleGate(caller, command, args);
            _refusedByGate = refusal is not null;
            // The change check's snapshot builds the whole skill state, so only a line the gate lets through pays for it.
            if (refusal is null && _calling is { } lease) _before = Stamp(lease.Player);
            return refusal;
        };
    }

    public CommandRegistry Registry { get; }

    public ConsoleLimits Limits { get; }

    /// <summary>How many change-check snapshots the lines took (two per line that ran a command).</summary>
    public long StampsTaken { get; private set; }

    /// <summary>Lines refused without running (over a player's budget, from a connection with no character here, or by the role gate).</summary>
    public long Throttled { get; private set; }

    /// <summary>The command names a town registers, sorted (what a release build ships; the check on its command list reads them).</summary>
    public static IReadOnlyList<string> CommandNames() => CreateRegistry(() => null, null, null, () => 0).Commands.Select(c => c.Name).ToList();

    /// <summary>The log lines <c>logs</c> shows when no count is given.</summary>
    public const int DefaultLogLines = 20;

    /// <summary>The console role of a backend role; null for a value this build doesn't know, which every command refuses.</summary>
    public static CommandRole? RoleOf(AccountRole role) => role switch
    {
        AccountRole.Player => CommandRole.Player,
        AccountRole.Moderator => CommandRole.Moderator,
        AccountRole.Dev => CommandRole.Dev,
        AccountRole.Admin => CommandRole.Admin,
        _ => null,
    };

    /// <summary>Who <paramref name="lease"/> runs as: its character's name and its account's role at join.</summary>
    public static CommandCaller CallerOf(TownLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        return new CommandCaller(lease.Record.Name, RoleOf(lease.Account.Role));
    }

    /// <summary>The commands <paramref name="lease"/>'s role may run, for its client's console (empty: it doesn't open).</summary>
    public ConsoleSetupMessage SetupFor(TownLease lease) =>
        new(new ValueList<string>(Registry.AllowedFor(CallerOf(lease)).Select(c => c.Name).Take(ConsoleWire.MaxCommands)));

    /// <summary>
    /// <paramref name="peerId"/>'s console line at server tick <paramref name="tick"/>, run against the character the connection
    /// plays online here with the role the town holds for it, whatever the client claims; a connection with no online character
    /// is refused. A line within the player's budget is answered and logged, but a line the role gate refuses goes to the
    /// throttled log (a forged client's flood can't fill the log); a line refused over the budget the throttled log only counts
    /// gets no answer.
    /// </summary>
    public TownCommandAnswer Handle(int peerId, ConsoleSendMessage message, long tick)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_joins.LeaseOf(peerId) is not { State: LeaseState.Online } lease || lease.PeerId != peerId)
        {
            var told = Throttle($"command from peer {peerId} (no character in town): {LogText.Clean(message.Line, 200)} -> refused: not in town", tick);
            return new TownCommandAnswer(told ? new ConsoleResultMessage(message.Sequence, false, "Join the town first.") : null, null, null, 0);
        }
        var caller = CallerOf(lease);
        var who = $"player {lease.PlayerId} ({LogText.Clean(lease.Record.Name, 32)}, account {lease.Account.AccountId}, {lease.Account.Role})";
        if (!TakeLine(lease.Player, tick))
        {
            var told = Throttle($"command from {who}: {LogText.Clean(message.Line, 200)} -> refused: over {Limits.MaxPerSecond} lines a second", tick);
            return new TownCommandAnswer(told ? new ConsoleResultMessage(message.Sequence, false, "Too many lines; wait a moment.") : null,
                null, null, lease.PlayerId);
        }
        if (message.Line.Length > ConsoleWire.MaxLineChars)
        {
            Log($"command from {who}: {LogText.Clean(message.Line, 200)} -> refused: line too long");
            return new TownCommandAnswer(new ConsoleResultMessage(message.Sequence, false, $"A line takes at most {ConsoleWire.MaxLineChars} characters."),
                null, null, lease.PlayerId);
        }

        var player = lease.Player;
        var revision = player.Revision;
        CommandResult result;
        _refusedByGate = false;
        _before = null;
        _calling = lease;
        _callingTick = tick;
        try
        {
            result = Registry.Execute(message.Line, caller);
        }
        finally
        {
            _calling = null;
        }
        // No snapshot: the gate refused it, or no command ran (an unknown name), so nothing changed.
        if (_before is { } before && !Stamp(player).Equals(before) && player.Revision == revision) player.Changed();
        _before = null;
        var outcome = _refusedByGate ? "refused" : result.Ok ? "done" : "failed";
        var line = $"command from {who}: {LogText.Clean(message.Line, 200)} -> {outcome}: {LogText.Clean(result.Message, 200)}";
        if (_refusedByGate) Throttle(line, tick);
        else Log(line);

        var answer = new ConsoleResultMessage(message.Sequence, result.Ok, ConsoleWire.Fit(result.Message));
        if (player.Revision == revision) return new TownCommandAnswer(answer, null, null, lease.PlayerId);
        _requests.Changed(lease.CharacterId, tick);
        return new TownCommandAnswer(answer, PlayerStateMessages.Items(player), PlayerStateMessages.Skills(player), lease.PlayerId);
    }

    /// <summary>Logs the lines refused without running that no later line named, once their window is over.</summary>
    public void Flush(long tick)
    {
        if (_throttledSkipped == 0 || !ThrottleWindowOver(tick)) return;
        var skipped = _throttledSkipped;
        _throttledSkipped = 0;
        _throttledLineTick = tick;
        Log($"{skipped} more console lines refused without running and not logged since the last line, at tick {tick} ({Throttled} in all)");
    }

    private void Log(string line) => _log?.Invoke(line);

    private bool TakeLine(ServerPlayer player, long tick)
    {
        var ticks = _lineTicks.GetValue(player, _ => new Queue<long>());
        while (ticks.Count > 0 && (ticks.Count > Limits.MaxPerSecond || ticks.Peek() <= tick - ConsoleLimits.WindowTicks)) ticks.Dequeue();
        if (ticks.Count >= Limits.MaxPerSecond) return false;
        ticks.Enqueue(tick);
        return true;
    }

    /// <summary>Counts a line refused without running and logs it when the last such line's window is over; true when logged.</summary>
    private bool Throttle(string line, long tick)
    {
        Throttled++;
        if (!ThrottleWindowOver(tick))
        {
            _throttledSkipped++;
            return false;
        }
        var skipped = _throttledSkipped;
        _throttledSkipped = 0;
        _throttledLineTick = tick;
        Log($"{line} ({skipped} more refused without running and not logged since the last line, {Throttled} in all)");
        return true;
    }

    private bool ThrottleWindowOver(long tick) => _throttledLineTick is not { } last || tick - last >= ConsoleLimits.WindowTicks;

    /// <summary>What a command can change: the item holders' revisions, the level and the skill state as the client is sent it.</summary>
    private (int, int, int, int, int, long, SkillStateMessage) Stamp(ServerPlayer player)
    {
        StampsTaken++;
        var items = player.Items;
        return (items.Inventory.Revision, items.Equipment.Revision, items.RuneBoard.Revision, items.PendingChests.Revision,
            player.Level.Level, player.Level.Exp, PlayerStateMessages.Skills(player) with { Revision = 0 });
    }

    private const string NoPlayer = "No character in town.";
    private const string NoModeration = "This server has no Moderator tools.";

    private const string ActionsHeader = "Earlier moderation actions:";

    /// <summary>
    /// The newest of <paramref name="lines"/> that fit one answer, oldest first (<see cref="ConsoleWire.Fit"/> would cut the newest),
    /// after the <paramref name="actions"/> older than every shown line: up to half the answer is kept for those.
    /// </summary>
    private static string LogsText(IReadOnlyList<LogLine> lines, IReadOnlyList<LogLine> actions)
    {
        if (lines.Count == 0) return "The log is empty.";
        var budget = ConsoleWire.MaxTextBytes - 200;
        var shown = Newest(lines, budget, out var used);
        var oldest = shown.Count > 0 ? shown[0].Number : long.MaxValue;
        // Some actions are older than every line that fits: make room for them.
        if (actions.Any(a => a.Number < oldest))
        {
            shown = Newest(lines, budget - Math.Min(actions.Sum(Bytes), budget / 2), out used);
            oldest = shown.Count > 0 ? shown[0].Number : long.MaxValue;
        }
        var earlier = Newest([.. actions.Where(a => a.Number < oldest)], budget - used, out _);
        var header = shown.Count == lines.Count ? $"The log's last {shown.Count} lines:" : $"The log's last {shown.Count} lines (the {lines.Count - shown.Count} before them don't fit):";
        IEnumerable<string> text = earlier.Count == 0 ? [] : earlier.Select(a => a.Text).Prepend(ActionsHeader);
        return string.Join('\n', text.Append(header).Concat(shown.Select(l => l.Text)));

        static int Bytes(LogLine line) => System.Text.Encoding.UTF8.GetByteCount(line.Text) + 1;

        static List<LogLine> Newest(IReadOnlyList<LogLine> from, int budget, out int used)
        {
            var picked = new List<LogLine>();
            used = 0;
            for (var i = from.Count - 1; i >= 0; i--)
            {
                var bytes = Bytes(from[i]);
                if (used + bytes > budget) break;
                used += bytes;
                picked.Add(from[i]);
            }
            picked.Reverse();
            return picked;
        }
    }

    private static CommandRegistry CreateRegistry(Func<TownLease?> calling, Action<string>? stop, TownModeration? moderation, Func<long> tick)
    {
        var registry = new CommandRegistry();
        ServerPlayer? Player() => calling()?.Player;

        registry.Register(new ConsoleCommand("give", "<item> [rarity] [count]",
            $"Puts a new item in your bag ({RarityNames}; default common; count for materials).", args =>
        {
            args.ExpectCount(1, 2, 3);
            if (Player() is not { } player) return CommandResult.Error(NoPlayer);
            if (Frozen(player) is { } frozen) return frozen;
            var inventory = player.Items.Inventory;
            var catalog = inventory.Catalog;
            if (!catalog.TryGet(args[0], out var definition))
                return CommandResult.Error($"Unknown item '{args[0]}'. Items: {string.Join(", ", catalog.Items.Select(i => i.Id).Order(StringComparer.Ordinal))}.");
            var rarity = args.Count >= 2 ? RarityNamed(args[1]) : Rarity.Common;
            // A material always has its definition's rarity.
            if (definition.Kind == ItemKind.Material) rarity = definition.Rarity;
            var count = args.Count == 3 ? WholeNumber(args, 2) : 1;
            var most = definition.Kind == ItemKind.Material ? definition.MaxStack ?? ItemData.DefaultMaxStack : 1;
            if (count < 1 || count > most) throw new CommandArgException($"Count must be from 1 to {most} for {definition.Id}.");
            // A material merges into a stack of its kind, which a trade may have frozen.
            if (definition.Kind == ItemKind.Material && inventory.Slots.Any(i => i?.DefinitionId == definition.Id && player.ItemFreeze(i.Id) != FreezeReason.None))
                return CommandResult.Error($"A {definition.Id} stack in your bag is frozen (offered in a trade, or held for a dungeon start).");
            if (!inventory.HasRoomFor([(definition.Id, rarity, count)])) return CommandResult.Error("The bag is full.");
            var item = inventory.Ids.Issue(definition, rarity, count);
            var added = inventory.TryAdd(item);
            return added.Done ? CommandResult.Success($"Gave {Describe(item)}.") : CommandResult.Error($"Cannot give {definition.Id}: {added.Refusal}.");
        }));

        registry.Register(new ConsoleCommand("level", "[level]",
            $"Sets your level (1 to {LevelTuning.LevelCap}) with no EXP toward the next. A lower level also resets the skills (every point back) "
            + "and below the advanced level clears the branch. No argument shows level and EXP.", args =>
        {
            args.ExpectAtMost(1);
            if (Player() is not { } player) return CommandResult.Error(NoPlayer);
            if (args.Count == 0) return CommandResult.Success(LevelReport(player.Level));
            if (Frozen(player) is { } frozen) return frozen;
            var level = WholeNumber(args, 0);
            if (level < 1 || level > LevelTuning.LevelCap) throw new CommandArgException($"Level must be from 1 to {LevelTuning.LevelCap}.");
            var reset = "";
            // Only a lower level costs the tree: the stored branch must not outlive the level that allows it (the backend refuses that save).
            if (level < player.Level.Level)
            {
                if (player.Tree.Reset(runActive: false, out var unlearned) != SkillTreeResult.Done)
                    return CommandResult.Error("Can't lower the level now: the skills can't be reset.");
                reset = unlearned.Count == 0
                    ? " Skills reset: every point is back."
                    : $" Skills reset: every point is back; unlearned {string.Join(", ", unlearned)} (and taken off the skillbar).";
                if (player.Tree.KeepBranchFor(level))
                    reset += $" Advanced branch cleared (kept only from level {player.Tree.Data.AdvancedLevel}).";
            }
            // Also learns the kept rows the new level allows.
            if (!player.SetLevel(level, 0)) return CommandResult.Error("Your character is leaving; nothing changes now.");
            return CommandResult.Success(LevelReport(player.Level) + reset);
        }));

        registry.Register(new ConsoleCommand("exp", "<amount>", "Gives you EXP, levelling up as it covers (nothing past the level cap).", args =>
        {
            args.ExpectCount(1);
            if (Player() is not { } player) return CommandResult.Error(NoPlayer);
            if (Frozen(player) is { } frozen) return frozen;
            var amount = WholeNumber(args, 0);
            if (amount < 1) throw new CommandArgException("Amount must be 1 or more.");
            if (player.AddExp(amount) is not { } gained) return CommandResult.Error("Your character is leaving; nothing changes now.");
            var up = gained switch { 0 => "", 1 => " 1 level up.", _ => $" {gained} levels up." };
            return CommandResult.Success($"+{amount} EXP.{up} {LevelReport(player.Level)}");
        }));

        registry.Register(new ConsoleCommand("branch", "[a|b|none]",
            "Sets the advanced branch for testing (from the tree's advanced level), forgetting the old branch's skills with their points back. "
            + "In the game the choice is final. No argument shows the branch.", args =>
        {
            args.ExpectAtMost(1);
            if (Player() is not { } player) return CommandResult.Error(NoPlayer);
            var tree = player.Tree;
            if (args.Count == 0) return CommandResult.Success(BranchReport(tree));
            if (Frozen(player) is { } frozen) return frozen;
            SkillSection? branch = args[0].ToLowerInvariant() switch
            {
                "a" => SkillSection.BranchA,
                "b" => SkillSection.BranchB,
                "none" => null,
                _ => throw new CommandArgException("Branch must be a, b or none."),
            };
            var result = tree.ChangeBranch(branch, player.Level.Level, runActive: false, out var forgotten);
            if (result == SkillTreeResult.LevelTooLow)
                return CommandResult.Error($"The branch opens at level {tree.Data.AdvancedLevel}; you are level {player.Level.Level}.");
            if (result != SkillTreeResult.Done) return CommandResult.Error($"Can't set the branch: {result}.");
            player.RestoreKeptSkills();
            var dropped = forgotten.Count == 0 ? "" : $" Forgot {string.Join(", ", forgotten)} (points back, taken off the skillbar).";
            return CommandResult.Success(BranchReport(tree) + dropped);
        }));

        registry.Register(new ConsoleCommand("learn", "<skill> [rank]",
            "Learns a skill or raises it to a rank, ignoring points (points are still spent); the skill's level is needed. No rank: one rank up.", args =>
        {
            args.ExpectCount(1, 2);
            if (Player() is not { } player) return CommandResult.Error(NoPlayer);
            if (Frozen(player) is { } frozen) return frozen;
            var tree = player.Tree;
            var id = args[0];
            if (tree.SkillOf(id) is not { } skill)
                return CommandResult.Error($"Unknown skill '{id}'. Skills: {string.Join(", ", tree.Data.Entries.Select(e => e.SkillId))}.");
            var current = tree.Find(id)?.Rank ?? 0;
            var rank = args.Count == 2 ? WholeNumber(args, 1) : current + 1;
            if (rank < 1 || rank > skill.MaxRank) throw new CommandArgException($"Rank must be from 1 to {skill.MaxRank}.");
            if (rank < current) return CommandResult.Error($"{id} is already rank {current}. Forget it first to go lower.");
            // The client and the next join's restore both refuse a skill above the level, so the server must not learn one.
            var needed = tree.Data.Entries.FirstOrDefault(e => e.SkillId == id)?.RequiredLevel ?? 1;
            if (player.Level.Level < needed) return CommandResult.Error($"{id} needs level {needed}; use 'level {needed}' first.");
            var refused = Learn(tree, id, rank, player.Level.Level);
            player.RestoreKeptSkills();
            var now = tree.Find(id)?.Rank ?? 0;
            return refused is null ? CommandResult.Success($"{id} is rank {now}.") : CommandResult.Error($"{id} stopped at rank {now}: {refused}.");
        }));

        registry.Register(new ConsoleCommand("forget", "<skill>", "Unlearns a skill and refunds its points (basic-set skills go back to rank 1).", args =>
        {
            args.ExpectCount(1);
            if (Player() is not { } player) return CommandResult.Error(NoPlayer);
            if (Frozen(player) is { } frozen) return frozen;
            var result = player.Tree.Forget(args[0]);
            if (result != SkillTreeResult.Done) return CommandResult.Error($"Cannot forget {args[0]}: {result}.");
            player.RestoreKeptSkills();
            return CommandResult.Success(player.Tree.Find(args[0]) is { } kept ? $"{args[0]} is back to rank {kept.Rank}." : $"Forgot {args[0]}.");
        }));

        registry.Register(new ConsoleCommand("enhance", "<slot> [level]",
            "Sets the enhancement level of the item worn in an equipment slot (kept to 0 to the max; no materials, no roll). No level shows it.", args =>
        {
            args.ExpectCount(1, 2);
            if (Player() is not { } player) return CommandResult.Error(NoPlayer);
            var equipment = player.Items.Equipment;
            var max = player.Items.Inventory.Catalog.Enhancement.MaxLevel;
            if (!equipment.SlotIds.Contains(args[0])) return CommandResult.Error($"Unknown slot '{args[0]}'. Slots: {string.Join(", ", equipment.SlotIds)}.");
            if (equipment.In(args[0]) is not { } worn) return CommandResult.Error($"Nothing is worn in {args[0]}.");
            if (args.Count == 1) return CommandResult.Success($"{Describe(worn)} is at +{worn.Level} of +{max}.");
            if (Frozen(player) is { } frozen) return frozen;
            if (player.ItemFreeze(worn.Id) is var reason and not FreezeReason.None) return CommandResult.Error($"{Describe(worn)} is frozen ({reason}).");
            var asked = WholeNumber(args, 1);
            var refusal = equipment.TrySetWornLevel(args[0], asked, out var item);
            if (refusal != ItemRefusal.None) return CommandResult.Error($"Cannot enhance {args[0]}: {refusal}.");
            var kept = item!.Level != asked ? $" (kept to 0 to +{max})" : "";
            return CommandResult.Success($"Set {Describe(item)} to +{item.Level}{kept}.");
        }));

        Guid CallerAccount() => calling()?.Account.AccountId ?? Guid.Empty;

        registry.Register(new ConsoleCommand("kick", "<name> [note]",
            "Disconnects a player in town or in a dungeon (saved first); the note goes to the server's log. They may join again.", args =>
        {
            if (args.Count < 1) throw new CommandArgException("Name the player.");
            if (moderation is null) return CommandResult.Error(NoModeration);
            return moderation.Kick(args.Caller, CallerAccount(), args[0], string.Join(' ', args.Values.Skip(1)), tick());
        }, CommandRole.Moderator));

        registry.Register(new ConsoleCommand("mute", "<name> [minutes]",
            "Stops a player's chat lines and party invites, in town and in its dungeon: for that many minutes, or until the server restarts.", args =>
        {
            args.ExpectCount(1, 2);
            if (moderation is null) return CommandResult.Error(NoModeration);
            int? minutes = args.Count == 2 ? WholeNumber(args, 1) : null;
            return moderation.Mute(args.Caller, CallerAccount(), args[0], minutes, tick());
        }, CommandRole.Moderator));

        registry.Register(new ConsoleCommand("unmute", "<name>", "Ends a player's mute.", args =>
        {
            args.ExpectCount(1);
            if (moderation is null) return CommandResult.Error(NoModeration);
            return moderation.Unmute(args.Caller, CallerAccount(), args[0], tick());
        }, CommandRole.Moderator));

        registry.Register(new ConsoleCommand("logs", "[count]",
            $"Shows the server log's last lines (chat and commands), newest last, after the earlier moderation actions; default {DefaultLogLines}, at most {ServerLogFile.KeptLines}.", args =>
        {
            args.ExpectAtMost(1);
            if (moderation?.Log is not { } log) return CommandResult.Error(NoModeration);
            var count = args.Count == 1 ? WholeNumber(args, 0) : DefaultLogLines;
            if (count < 1 || count > ServerLogFile.KeptLines) throw new CommandArgException($"Count must be from 1 to {ServerLogFile.KeptLines}.");
            return CommandResult.Success(LogsText(log.LastLines(count), log.Actions));
        }, CommandRole.Moderator));

        registry.Register(new ConsoleCommand("stop", "", "Stops the server cleanly: every character is saved first, as its quit command does.", args =>
        {
            args.ExpectCount(0);
            if (stop is null) return CommandResult.Error("This server can't be stopped from the console.");
            stop($"stop command from {args.Caller.Name}");
            return CommandResult.Success("The server is stopping: every character is saved first.");
        }, CommandRole.Admin));

        return registry;
    }

    /// <summary>A refusal when the player is frozen (leaving, or held for a dungeon start), else null.</summary>
    private static CommandResult? Frozen(ServerPlayer player) =>
        player.PlayerFreeze is var reason and not FreezeReason.None ? CommandResult.Error($"Your character is frozen ({reason}); nothing changes now.") : null;

    /// <summary>
    /// Unlocks <paramref name="skillId"/> if needed and ranks it up to <paramref name="rank"/> at <paramref name="level"/>, with
    /// points out of the way (points are still spent). Returns why the tree refused a step, or null.
    /// </summary>
    private static SkillTreeResult? Learn(SkillTree tree, string skillId, int rank, int level)
    {
        while ((tree.Find(skillId)?.Rank ?? 0) < rank)
        {
            var points = tree.PointsSpent + tree.ReservedPoints + tree.Data.PointsPerRank;
            var result = tree.IsLearned(skillId) ? tree.RankUp(skillId, level, points) : tree.Unlock(skillId, level, points);
            if (result != SkillTreeResult.Done) return result;
        }
        return null;
    }

    private static readonly string RarityNames = string.Join(", ", Rarities.All.Select(r => r.ToString().ToLowerInvariant()));

    /// <summary>One of the five rarity names, any case; names only: Enum.TryParse would also take numbers and comma lists.</summary>
    private static Rarity RarityNamed(string text)
    {
        var named = Rarities.All.Where(r => string.Equals(r.ToString(), text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count != 1) throw new CommandArgException($"Rarity must be one of {RarityNames}.");
        return named[0];
    }

    private static int WholeNumber(CommandArgs args, int index)
    {
        var value = args.Float(index);
        if (value != MathF.Floor(value)) throw new CommandArgException($"'{args[index]}' is not a whole number.");
        return (int)Math.Clamp(value, int.MinValue, int.MaxValue);
    }

    private static string Describe(ItemInstance item) =>
        $"{item.DefinitionId} ({item.Rarity.ToString().ToLowerInvariant()}{(item.Level > 0 ? $" +{item.Level}" : "")}{(item.Count > 1 ? $" x{item.Count}" : "")}, id {item.Id.ToString(CultureInfo.InvariantCulture)})";

    private static string LevelReport(LevelProgress level) =>
        $"Level {level.Level}, {(level.AtCap ? "EXP max" : $"EXP {level.Exp} / {level.ExpToNext}")}, {level.SkillPointsEarned} skill points earned.";

    private static string BranchReport(SkillTree tree) =>
        tree.Branch is { } branch ? $"Branch {(branch == SkillSection.BranchA ? "a" : "b")}: {tree.Data.BranchInfo(branch).Name}." : "No advanced branch.";
}
