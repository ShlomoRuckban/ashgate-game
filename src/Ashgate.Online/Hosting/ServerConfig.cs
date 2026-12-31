using System.Net;
using System.Text.Json;
using Ashgate.Online.Sessions;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Hosting;

/// <summary>Where a server reads and writes characters.</summary>
public enum StoreKind
{
    /// <summary>Through the backend, with the game-server key.</summary>
    Backend,
    /// <summary>In memory, gone when the process stops (scenarios and CI, which have no backend).</summary>
    Memory,
}

/// <summary>The ports both sides fall back to (estimate: unused by common local services).</summary>
public static class OnlinePorts
{
    public const int DefaultTownPort = 24650;

    /// <summary>The town's control link for its dungeon processes (localhost only), next to the game port and outside the dungeon range.</summary>
    public const int DefaultLinkPort = 24649;
}

/// <summary>
/// A server's configuration, from the file named by <c>--config</c>. The key itself is not here: only the path of
/// the file holding it (<see cref="ServerKey"/> reads it).
/// </summary>
public sealed record ServerConfig
{
    /// <summary>Listens on this address only: localhost unless the file opens it to other PCs (<c>"*"</c> or an IP).</summary>
    public const string DefaultBindAddress = "127.0.0.1";

    /// <summary>Where the town keeps its live instances' id ranges with the backend store, when the file names no other place.</summary>
    public const string DefaultIdRangeFile = "user://dungeon_id_ranges.json";

    /// <summary>Where the town writes its log of chat and commands with the backend store, when the file names no other place.</summary>
    public const string DefaultServerLogFile = "user://logs/town.log";

    /// <summary>1 s at 60 ticks per second: time the stop gives the goodbyes to go out before it closes anyway.</summary>
    public const int DefaultStopFlushTicks = 60;
    public const int MaxStopFlushTicks = 600;

    /// <summary>
    /// How long a Windows console close or shutdown holds the process for the clean stop. Windows ends the process
    /// about 5 s after the close event (its console handler documentation), so the cap stays under that.
    /// </summary>
    public const int DefaultCloseWaitMs = 4000;
    public const int MaxCloseWaitMs = 4500;
    /// <summary>How long before the close wait ends the console forces a stop still waiting for saves (at most half the wait).</summary>
    public const int CloseForceLeadMs = 500;

    /// <summary>A connection that acknowledges nothing for this long is dropped by the transport (plan assumption 5: 10 s, estimate).</summary>
    public const int DefaultDeadConnectionTimeoutMs = 10_000;
    public const int MinDeadConnectionTimeoutMs = 1000;
    public const int MaxDeadConnectionTimeoutMs = 60_000;

    public int Port { get; init; } = OnlinePorts.DefaultTownPort;
    public string BindAddress { get; init; } = DefaultBindAddress;
    public Uri? BackendUrl { get; init; }

    /// <summary>The key file's path; a relative one in the file is resolved against the configuration file's folder.</summary>
    public string? KeyFile { get; init; }

    public StoreKind Store { get; init; } = StoreKind.Memory;
    public OnlineLimits Limits { get; init; } = new();
    public int StopFlushTicks { get; init; } = DefaultStopFlushTicks;

    /// <summary>ENet's own peer timeout on every player connection of the town and its dungeons, in milliseconds.</summary>
    public int DeadConnectionTimeoutMs { get; init; } = DefaultDeadConnectionTimeoutMs;
    public int CloseWaitMs { get; init; } = DefaultCloseWaitMs;

    /// <summary>The save queue's timing and the town's item id start retry, sanitized.</summary>
    public SaveTuning Save { get; init; } = new();

    /// <summary>The town's caps on joins being checked and on joins per address, sanitized.</summary>
    public Town.JoinLimits Joins { get; init; } = new();

    /// <summary>The item and skill request limits, sanitized.</summary>
    public Requests.RequestLimits Requests { get; init; } = new();

    /// <summary>The console's per-player line budget, sanitized.</summary>
    public Town.ConsoleLimits Console { get; init; } = new();

    /// <summary>The Moderator tools' limits (the longest timed mute), sanitized.</summary>
    public Town.ModerationLimits Moderation { get; init; } = new();

    /// <summary>
    /// The town's log file of chat and commands (a path, <c>user://</c> or relative to the config file); null: the lines are kept in
    /// memory only (the memory store's fallback).
    /// </summary>
    public string? ServerLogFile { get; init; }

    /// <summary>The size the log file is moved aside at, in bytes, sanitized.</summary>
    public long ServerLogMaxBytes { get; init; } = Diagnostics.ServerLogFile.DefaultMaxBytes;

    /// <summary>The chat limits (length, rate, nearby range), sanitized.</summary>
    public Chat.ChatLimits Chat { get; init; } = new();

    /// <summary>The trade limits (ranges, request timeout, cooldowns, offer size, action rate), sanitized.</summary>
    public Trading.TradeLimits Trade { get; init; } = new();

    /// <summary>The party limits (size, invite expiry), sanitized.</summary>
    public Parties.PartyLimits Parties { get; init; } = new();

    /// <summary>
    /// Whether the town starts dungeon processes (on by default since the game follows a handoff, M8.5b2b1); off, a settled
    /// launch ends with "no dungeon could be started".
    /// </summary>
    public bool Dungeons { get; init; } = true;

    /// <summary>The control link's port; it listens on localhost only, since dungeon processes run on the town's PC.</summary>
    public int LinkPort { get; init; } = OnlinePorts.DefaultLinkPort;

    /// <summary>The dungeon instances' ports, count and timeouts, sanitized.</summary>
    public global::Ashgate.Online.Instances.InstanceLimits Instances { get; init; } = new();

    /// <summary>The address players are told to reach a dungeon at; empty: the address they reached the town at.</summary>
    public string DungeonAddress { get; init; } = "";

    /// <summary>Ticks from a run's end until a dungeon saves everyone still in and closes (plan assumption 8: 10 minutes, estimate).</summary>
    public int DungeonEndTimeoutTicks { get; init; } = Dungeon.DungeonPlayers.DefaultEndTimeoutTicks;

    /// <summary>Ticks without input after a clear before a dungeon returns a player to town (plan assumption 6: 2 minutes, estimate).</summary>
    public int DungeonIdleReturnTicks { get; init; } = Dungeon.DungeonPlayers.DefaultIdleReturnTicks;

    /// <summary>Ticks a dungeon holds a dropped player for a reconnect, in all per run (plan assumption 5: 60 s, estimate).</summary>
    public int DungeonReconnectWindowTicks { get; init; } = Dungeon.DungeonPlayers.DefaultReconnectWindowTicks;

    /// <summary>
    /// Whole metres below a living returning player's held pose a dungeon looks for floor; with none that far down it comes back at
    /// the dungeon's entry, while a dead or out one stays at its pose (plan assumption 5; estimate: well past a jump's height).
    /// </summary>
    public int DungeonFloorCheckM { get; init; } = DefaultDungeonFloorCheckM;

    public const int DefaultDungeonFloorCheckM = 10;
    public const int MaxDungeonFloorCheckM = 100;

    /// <summary>
    /// The town's file of live dungeon instances and their item id ranges (a path, <c>user://</c> or relative to the config file);
    /// null: none is kept (the memory store's fallback).
    /// </summary>
    public string? IdRangeFile { get; init; }

    /// <summary>
    /// The boot warning for a build that can't add sessions to the in-memory store (only debug builds can), so every
    /// join would be refused; null when there is nothing to warn about.
    /// </summary>
    public string? StoreWarning(bool debugBuild) => !debugBuild && Store == StoreKind.Memory
        ? "the in-memory store in a release build has no sessions, so every join is refused and nothing is saved. "
          + $"For players, set {ServerConfigReader.BackendUrl} and {ServerConfigReader.KeyFile} (store \"backend\")."
        : null;
}

/// <summary>
/// What <see cref="ServerConfigReader.Parse"/> found: a config (with a line for every fallback taken), or the error
/// that stops the start, naming the setting.
/// </summary>
public sealed record ServerConfigResult(ServerConfig? Config, string? Error, IReadOnlyList<string> Notes);

/// <summary>
/// Reads a server configuration file (JSON). Each missing value takes its fallback with a note; a value of the wrong
/// type or outside what it can be is an error naming the setting (the limits are sanitized instead, like every
/// tunable, with a note). No message ever holds a value read from the key file.
/// </summary>
public static class ServerConfigReader
{
    public const string Port = "port";
    public const string BindAddress = "bind_address";
    public const string BackendUrl = "backend_url";
    public const string KeyFile = "key_file";
    public const string Store = "store";
    public const string MaxPeers = "max_peers";
    public const string HandshakeTimeoutTicks = "handshake_timeout_ticks";
    public const string LeavingTimeoutTicks = "leaving_timeout_ticks";
    public const string SpareConnections = "spare_connections";
    public const string MaxPeersPerAddress = "max_peers_per_address";
    public const string MaxPacketsPerWindow = "max_packets_per_window";
    public const string PacketWindowTicks = "packet_window_ticks";
    public const string JoinDeadlineTicks = "join_deadline_ticks";
    public const string ConnectionLogLinesPerSecond = "connection_log_lines_per_second";
    public const string StopFlushTicks = "stop_flush_ticks";
    public const string CloseWaitMs = "close_wait_ms";
    public const string SaveFirstResendDelayTicks = "save_first_resend_delay_ticks";
    public const string SaveMaxResendDelayTicks = "save_max_resend_delay_ticks";
    public const string SaveAlertAfterTries = "save_alert_after_tries";
    public const string SaveShutdownTimeoutTicks = "save_shutdown_timeout_ticks";
    public const string IdStartRetryTicks = "id_start_retry_ticks";
    public const string SaveChangeIntervalTicks = "save_change_interval_ticks";
    public const string MaxPendingJoins = "max_pending_joins";
    public const string JoinsPerAddress = "joins_per_address";
    public const string JoinWindowTicks = "join_window_ticks";
    public const string MaxRequestsPerSecond = "max_requests_per_second";
    public const string ConsoleLinesPerSecond = "console_lines_per_second";
    public const string ChatMaxChars = "chat_max_chars";
    public const string ChatLinesPerWindow = "chat_lines_per_window";
    public const string ChatWindowTicks = "chat_window_ticks";
    public const string ChatNearbyRange = "chat_nearby_range";
    public const string TradeRange = "trade_range";
    public const string TradeKeepRange = "trade_keep_range";
    public const string TradeMaxOfferItems = "trade_max_offer_items";
    public const string TradeRequestTimeoutTicks = "trade_request_timeout_ticks";
    public const string TradeDeclineCooldownTicks = "trade_decline_cooldown_ticks";
    public const string TradePromptCooldownTicks = "trade_prompt_cooldown_ticks";
    public const string TradeActionsPerSecond = "trade_actions_per_second";
    public const string PartyMaxMembers = "party_max_members";
    public const string PartyInviteExpiryTicks = "party_invite_expiry_ticks";
    public const string PartyReadyCheckCooldownTicks = "party_ready_check_cooldown_ticks";
    public const string PartyStartCountdownTicks = "party_start_countdown_ticks";
    public const string PartyStartSettleTicks = "party_start_settle_ticks";
    public const string PartyStartHandOffTicks = "party_start_handoff_ticks";
    public const string Dungeons = "dungeons";
    public const string LinkPort = "link_port";
    public const string DungeonFirstPort = "dungeon_first_port";
    public const string DungeonLastPort = "dungeon_last_port";
    public const string MaxDungeons = "max_dungeons";
    public const string DungeonStartTimeoutTicks = "dungeon_start_timeout_ticks";
    public const string DungeonTokenExpiryTicks = "dungeon_token_expiry_ticks";
    public const string DungeonRouteWaitTicks = "dungeon_route_wait_ticks";
    public const string DungeonExitTimeoutTicks = "dungeon_exit_timeout_ticks";
    public const string DungeonRelinkTicks = "dungeon_relink_ticks";
    public const string DungeonRelinkRetryTicks = "dungeon_relink_retry_ticks";
    public const string DungeonLinkPingTicks = "dungeon_link_ping_ticks";
    public const string DungeonLinkSilenceTicks = "dungeon_link_silence_ticks";
    public const string DungeonEndTimeoutTicks = "dungeon_end_timeout_ticks";
    public const string DungeonIdleReturnTicks = "dungeon_idle_return_ticks";
    public const string DungeonReconnectWindowTicks = "dungeon_reconnect_window_ticks";
    public const string DungeonFloorCheckM = "dungeon_floor_check_m";
    public const string DeadConnectionTimeoutMs = "dead_connection_timeout_ms";
    public const string DungeonAddress = "dungeon_address";
    public const string DungeonIdRangeSize = "dungeon_id_range_size";
    public const string DungeonIdRefillPercent = "dungeon_id_refill_percent";
    public const string IdRangeFile = "id_range_file";
    public const string MuteMaxMinutes = "mute_max_minutes";
    public const string ServerLogFile = "server_log_file";
    public const string ServerLogMaxBytes = "server_log_max_bytes";

    private static readonly string[] Known =
    [
        Port, BindAddress, BackendUrl, KeyFile, Store, MaxPeers, HandshakeTimeoutTicks, LeavingTimeoutTicks,
        SpareConnections, MaxPeersPerAddress, MaxPacketsPerWindow, PacketWindowTicks, JoinDeadlineTicks, ConnectionLogLinesPerSecond,
        StopFlushTicks, CloseWaitMs, SaveFirstResendDelayTicks, SaveMaxResendDelayTicks, SaveAlertAfterTries,
        SaveShutdownTimeoutTicks, IdStartRetryTicks, SaveChangeIntervalTicks, MaxPendingJoins, JoinsPerAddress, JoinWindowTicks,
        MaxRequestsPerSecond, ConsoleLinesPerSecond, ChatMaxChars, ChatLinesPerWindow, ChatWindowTicks, ChatNearbyRange, TradeRange, TradeKeepRange,
        TradeMaxOfferItems, TradeRequestTimeoutTicks, TradeDeclineCooldownTicks, TradePromptCooldownTicks, TradeActionsPerSecond,
        PartyMaxMembers, PartyInviteExpiryTicks, PartyReadyCheckCooldownTicks, PartyStartCountdownTicks, PartyStartSettleTicks,
        PartyStartHandOffTicks, Dungeons, LinkPort, DungeonFirstPort, DungeonLastPort, MaxDungeons, DungeonStartTimeoutTicks,
        DungeonTokenExpiryTicks, DungeonRouteWaitTicks, DungeonExitTimeoutTicks, DungeonEndTimeoutTicks, DungeonIdleReturnTicks, DungeonAddress,
        DungeonIdRangeSize, DungeonIdRefillPercent, IdRangeFile, DungeonRelinkTicks, DungeonRelinkRetryTicks,
        DungeonReconnectWindowTicks, DungeonFloorCheckM, DeadConnectionTimeoutMs, MuteMaxMinutes, ServerLogFile, ServerLogMaxBytes,
        DungeonLinkPingTicks, DungeonLinkSilenceTicks,
    ];

    /// <summary>
    /// <paramref name="json"/> null means no file was named: every value takes its fallback. <paramref name="source"/>
    /// names the file in the messages and is the folder a relative <c>key_file</c> is resolved against.
    /// </summary>
    public static ServerConfigResult Parse(string? json, string source)
    {
        var notes = new List<string>();
        if (json is null)
        {
            notes.Add($"no configuration file given; using the defaults (port {OnlinePorts.DefaultTownPort}, bind {ServerConfig.DefaultBindAddress}, store memory)");
            return new ServerConfigResult(new ServerConfig(), null, notes);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            // Only the position: the message can quote the file's text, and a key pasted in by mistake must not be printed.
            return Fail($"{source} is not valid JSON (line {(e.LineNumber ?? 0) + 1}, position {(e.BytePositionInLine ?? 0) + 1})");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Fail($"{source} must hold one JSON object");
            var root = doc.RootElement;
            foreach (var p in root.EnumerateObject())
                if (!Known.Contains(p.Name, StringComparer.Ordinal)) notes.Add($"{source}: unknown setting '{p.Name}' ignored");

            if (!ReadInt(root, Port, source, notes, out var port, OnlinePorts.DefaultTownPort, out var error)) return Fail(error);
            if (port is < 1 or > 65535) return Fail($"{source}: {Port} {port} is not a port (1 to 65535)");

            if (!ReadText(root, BindAddress, source, notes, out var bind, ServerConfig.DefaultBindAddress, out error)) return Fail(error);
            if (!IsBindAddress(bind!))
                return Fail($"{source}: {BindAddress} '{bind}' is not \"*\", an IPv6 address or four dotted numbers 0 to 255");

            if (!ReadText(root, BackendUrl, source, notes, out var urlText, null, out error)) return Fail(error);
            Uri? url = null;
            if (urlText is not null
                && (!Uri.TryCreate(urlText, UriKind.Absolute, out url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)))
                return Fail($"{source}: {BackendUrl} '{urlText}' is not an http or https address");

            if (!ReadText(root, KeyFile, source, notes, out var keyFile, null, out error)) return Fail(error);
            if (keyFile is not null && !Path.IsPathRooted(keyFile))
            {
                var folder = Path.GetDirectoryName(Path.GetFullPath(source));
                if (folder is not null) keyFile = Path.Combine(folder, keyFile);
            }

            // With a backend address the fallback is the backend, so a forgotten store setting can't silently drop saves.
            var storeFallback = url is null ? "memory" : "backend";
            if (!ReadText(root, Store, source, notes, out var storeText, storeFallback, out error)) return Fail(error);
            StoreKind store;
            switch (storeText)
            {
                case "memory": store = StoreKind.Memory; break;
                case "backend": store = StoreKind.Backend; break;
                default: return Fail($"{source}: {Store} '{storeText}' is not \"backend\" or \"memory\"");
            }
            if (store == StoreKind.Backend && url is null) return Fail($"{source}: {Store} \"backend\" needs {BackendUrl}");
            if (store == StoreKind.Backend && keyFile is null) return Fail($"{source}: {Store} \"backend\" needs {KeyFile} (the path of the file holding the game-server key)");

            var raw = new OnlineLimits();
            if (!ReadInt(root, MaxPeers, source, notes, out var maxPeers, raw.MaxPeers, out error)) return Fail(error);
            if (!ReadInt(root, HandshakeTimeoutTicks, source, notes, out var handshake, raw.HandshakeTimeoutTicks, out error)) return Fail(error);
            if (!ReadInt(root, LeavingTimeoutTicks, source, notes, out var leaving, raw.LeavingTimeoutTicks, out error)) return Fail(error);
            if (!ReadInt(root, SpareConnections, source, notes, out var spare, raw.SpareConnections, out error)) return Fail(error);
            if (!ReadInt(root, MaxPeersPerAddress, source, notes, out var perAddressPeers, raw.MaxPeersPerAddress, out error)) return Fail(error);
            if (!ReadInt(root, MaxPacketsPerWindow, source, notes, out var packets, raw.MaxPacketsPerWindow, out error)) return Fail(error);
            if (!ReadInt(root, PacketWindowTicks, source, notes, out var packetWindow, raw.PacketWindowTicks, out error)) return Fail(error);
            if (!ReadInt(root, JoinDeadlineTicks, source, notes, out var joinDeadline, raw.JoinDeadlineTicks, out error)) return Fail(error);
            if (!ReadInt(root, ConnectionLogLinesPerSecond, source, notes, out var logLines, raw.ConnectionLogLines, out error)) return Fail(error);
            raw = new OnlineLimits
            {
                MaxPeers = maxPeers, HandshakeTimeoutTicks = handshake, LeavingTimeoutTicks = leaving, SpareConnections = spare,
                MaxPeersPerAddress = perAddressPeers, MaxPacketsPerWindow = packets, PacketWindowTicks = packetWindow,
                JoinDeadlineTicks = joinDeadline, ConnectionLogLines = logLines,
            };
            var limits = raw.Sanitized();
            Note(SpareConnections, raw.SpareConnections, limits.SpareConnections);
            Note(MaxPeers, raw.MaxPeers, limits.MaxPeers);
            Note(HandshakeTimeoutTicks, raw.HandshakeTimeoutTicks, limits.HandshakeTimeoutTicks);
            Note(LeavingTimeoutTicks, raw.LeavingTimeoutTicks, limits.LeavingTimeoutTicks);
            Note(MaxPeersPerAddress, raw.MaxPeersPerAddress, limits.MaxPeersPerAddress);
            Note(MaxPacketsPerWindow, raw.MaxPacketsPerWindow, limits.MaxPacketsPerWindow);
            Note(PacketWindowTicks, raw.PacketWindowTicks, limits.PacketWindowTicks);
            Note(JoinDeadlineTicks, raw.JoinDeadlineTicks, limits.JoinDeadlineTicks);
            Note(ConnectionLogLinesPerSecond, raw.ConnectionLogLines, limits.ConnectionLogLines);

            if (!ReadInt(root, StopFlushTicks, source, notes, out var flushRaw, ServerConfig.DefaultStopFlushTicks, out error)) return Fail(error);
            var flush = Clamp(flushRaw, ServerConfig.DefaultStopFlushTicks, 1, ServerConfig.MaxStopFlushTicks);
            Note(StopFlushTicks, flushRaw, flush);
            if (!ReadInt(root, CloseWaitMs, source, notes, out var closeRaw, ServerConfig.DefaultCloseWaitMs, out error)) return Fail(error);
            var close = Clamp(closeRaw, ServerConfig.DefaultCloseWaitMs, 0, ServerConfig.MaxCloseWaitMs);
            Note(CloseWaitMs, closeRaw, close);
            if (!ReadInt(root, DeadConnectionTimeoutMs, source, notes, out var deadRaw, ServerConfig.DefaultDeadConnectionTimeoutMs, out error)) return Fail(error);
            var dead = Clamp(deadRaw, ServerConfig.DefaultDeadConnectionTimeoutMs, ServerConfig.MinDeadConnectionTimeoutMs, ServerConfig.MaxDeadConnectionTimeoutMs);
            Note(DeadConnectionTimeoutMs, deadRaw, dead);
            var flushMs = flush * 1000 / OnlineLimits.TicksPerSecond;
            if (flushMs > close)
                notes.Add($"{source}: {StopFlushTicks} {flush} ({flushMs} ms) is longer than {CloseWaitMs} {close}; a console close or shutdown can end the stop before the goodbyes are flushed");

            var rawSave = new SaveTuning();
            if (!ReadInt(root, SaveFirstResendDelayTicks, source, notes, out var firstResend, rawSave.FirstResendDelayTicks, out error)) return Fail(error);
            if (!ReadInt(root, SaveMaxResendDelayTicks, source, notes, out var maxResend, rawSave.MaxResendDelayTicks, out error)) return Fail(error);
            if (!ReadInt(root, SaveAlertAfterTries, source, notes, out var alertTries, rawSave.AlertAfterTries, out error)) return Fail(error);
            if (!ReadInt(root, SaveShutdownTimeoutTicks, source, notes, out var shutdown, rawSave.ShutdownTimeoutTicks, out error)) return Fail(error);
            if (!ReadInt(root, IdStartRetryTicks, source, notes, out var idRetry, rawSave.IdStartRetryTicks, out error)) return Fail(error);
            if (!ReadInt(root, SaveChangeIntervalTicks, source, notes, out var changeSave, rawSave.ChangeSaveIntervalTicks, out error)) return Fail(error);
            rawSave = new SaveTuning
            {
                FirstResendDelayTicks = firstResend, MaxResendDelayTicks = maxResend, AlertAfterTries = alertTries,
                ShutdownTimeoutTicks = shutdown, IdStartRetryTicks = idRetry, ChangeSaveIntervalTicks = changeSave,
            };
            var save = rawSave.Sanitized();
            Note(SaveFirstResendDelayTicks, rawSave.FirstResendDelayTicks, save.FirstResendDelayTicks);
            Note(SaveMaxResendDelayTicks, rawSave.MaxResendDelayTicks, save.MaxResendDelayTicks);
            Note(SaveAlertAfterTries, rawSave.AlertAfterTries, save.AlertAfterTries);
            Note(SaveShutdownTimeoutTicks, rawSave.ShutdownTimeoutTicks, save.ShutdownTimeoutTicks);
            Note(IdStartRetryTicks, rawSave.IdStartRetryTicks, save.IdStartRetryTicks);
            Note(SaveChangeIntervalTicks, rawSave.ChangeSaveIntervalTicks, save.ChangeSaveIntervalTicks);
            var saveMs = (long)save.ShutdownTimeoutTicks * 1000 / OnlineLimits.TicksPerSecond;
            // Only for values the file set: with both defaults it would print on every start.
            if (saveMs > close && (Has(root, SaveShutdownTimeoutTicks) || Has(root, CloseWaitMs)))
                notes.Add($"{source}: {SaveShutdownTimeoutTicks} {save.ShutdownTimeoutTicks} ({saveMs} ms) is longer than {CloseWaitMs} {close}; a console close or shutdown forces the stop shortly before its wait ends, naming the characters still unsaved");

            var rawJoins = new Town.JoinLimits();
            if (!ReadInt(root, MaxPendingJoins, source, notes, out var pendingJoins, rawJoins.MaxPendingJoins, out error)) return Fail(error);
            if (!ReadInt(root, JoinsPerAddress, source, notes, out var perAddress, rawJoins.JoinsPerAddress, out error)) return Fail(error);
            if (!ReadInt(root, JoinWindowTicks, source, notes, out var joinWindow, rawJoins.JoinWindowTicks, out error)) return Fail(error);
            rawJoins = new Town.JoinLimits { MaxPendingJoins = pendingJoins, JoinsPerAddress = perAddress, JoinWindowTicks = joinWindow };
            var joins = rawJoins.Sanitized();
            Note(MaxPendingJoins, rawJoins.MaxPendingJoins, joins.MaxPendingJoins);
            Note(JoinsPerAddress, rawJoins.JoinsPerAddress, joins.JoinsPerAddress);
            Note(JoinWindowTicks, rawJoins.JoinWindowTicks, joins.JoinWindowTicks);

            var rawRequests = new Requests.RequestLimits();
            if (!ReadInt(root, MaxRequestsPerSecond, source, notes, out var perSecond, rawRequests.MaxPerSecond, out error)) return Fail(error);
            rawRequests = new Requests.RequestLimits { MaxPerSecond = perSecond };
            var requests = rawRequests.Sanitized();
            Note(MaxRequestsPerSecond, rawRequests.MaxPerSecond, requests.MaxPerSecond);

            var rawConsole = new Town.ConsoleLimits();
            if (!ReadInt(root, ConsoleLinesPerSecond, source, notes, out var consoleLines, rawConsole.MaxPerSecond, out error)) return Fail(error);
            rawConsole = new Town.ConsoleLimits { MaxPerSecond = consoleLines };
            var console = rawConsole.Sanitized();
            Note(ConsoleLinesPerSecond, rawConsole.MaxPerSecond, console.MaxPerSecond);

            var rawModeration = new Town.ModerationLimits();
            if (!ReadInt(root, MuteMaxMinutes, source, notes, out var muteMinutes, rawModeration.MaxMuteMinutes, out error)) return Fail(error);
            rawModeration = new Town.ModerationLimits { MaxMuteMinutes = muteMinutes };
            var moderation = rawModeration.Sanitized();
            Note(MuteMaxMinutes, rawModeration.MaxMuteMinutes, moderation.MaxMuteMinutes);
            var logDefault = (int)Diagnostics.ServerLogFile.DefaultMaxBytes;
            if (!ReadInt(root, ServerLogMaxBytes, source, notes, out var logBytesRaw, logDefault, out error)) return Fail(error);
            var logBytes = Clamp(logBytesRaw, logDefault, (int)Diagnostics.ServerLogFile.MinMaxBytes, (int)Diagnostics.ServerLogFile.MaxMaxBytes);
            Note(ServerLogMaxBytes, logBytesRaw, logBytes);
            // As the id range file: the memory store is for tests and local play, so it writes no file unless one is named.
            if (!ReadText(root, ServerLogFile, source, notes, out var logFile, store == StoreKind.Backend ? ServerConfig.DefaultServerLogFile : null, out error)) return Fail(error);
            logFile = Resolve(logFile, source);

            var rawChat = new Chat.ChatLimits();
            if (!ReadInt(root, ChatMaxChars, source, notes, out var chatChars, rawChat.MaxMessageChars, out error)) return Fail(error);
            if (!ReadInt(root, ChatLinesPerWindow, source, notes, out var chatLines, rawChat.MaxPerWindow, out error)) return Fail(error);
            if (!ReadInt(root, ChatWindowTicks, source, notes, out var chatWindow, rawChat.RateWindowTicks, out error)) return Fail(error);
            if (!ReadInt(root, ChatNearbyRange, source, notes, out var chatRange, (int)rawChat.NearbyRange, out error)) return Fail(error);
            rawChat = rawChat with { MaxMessageChars = chatChars, MaxPerWindow = chatLines, RateWindowTicks = chatWindow, NearbyRange = chatRange };
            var chat = rawChat.Sanitized();
            Note(ChatMaxChars, rawChat.MaxMessageChars, chat.MaxMessageChars);
            Note(ChatLinesPerWindow, rawChat.MaxPerWindow, chat.MaxPerWindow);
            Note(ChatWindowTicks, rawChat.RateWindowTicks, chat.RateWindowTicks);
            Note(ChatNearbyRange, chatRange, (int)chat.NearbyRange);

            // The ranges are whole metres, as the chat's.
            var rawTrade = new Trading.TradeLimits();
            if (!ReadInt(root, TradeRange, source, notes, out var tradeRange, (int)rawTrade.Range, out error)) return Fail(error);
            if (!ReadInt(root, TradeKeepRange, source, notes, out var keepRange, (int)rawTrade.KeepRange, out error)) return Fail(error);
            if (!ReadInt(root, TradeMaxOfferItems, source, notes, out var offerItems, rawTrade.MaxOfferItems, out error)) return Fail(error);
            if (!ReadInt(root, TradeRequestTimeoutTicks, source, notes, out var requestTimeout, rawTrade.RequestTimeoutTicks, out error)) return Fail(error);
            if (!ReadInt(root, TradeDeclineCooldownTicks, source, notes, out var declineCooldown, rawTrade.DeclineCooldownTicks, out error)) return Fail(error);
            if (!ReadInt(root, TradePromptCooldownTicks, source, notes, out var promptCooldown, rawTrade.PromptCooldownTicks, out error)) return Fail(error);
            if (!ReadInt(root, TradeActionsPerSecond, source, notes, out var tradeActions, rawTrade.MaxActionsPerSecond, out error)) return Fail(error);
            rawTrade = new Trading.TradeLimits
            {
                Range = tradeRange, KeepRange = keepRange, MaxOfferItems = offerItems, RequestTimeoutTicks = requestTimeout,
                DeclineCooldownTicks = declineCooldown, PromptCooldownTicks = promptCooldown, MaxActionsPerSecond = tradeActions,
            };
            var trade = rawTrade.Sanitized();
            Note(TradeRange, tradeRange, (int)trade.Range);
            Note(TradeKeepRange, keepRange, (int)trade.KeepRange);
            Note(TradeMaxOfferItems, rawTrade.MaxOfferItems, trade.MaxOfferItems);
            Note(TradeRequestTimeoutTicks, rawTrade.RequestTimeoutTicks, trade.RequestTimeoutTicks);
            Note(TradeDeclineCooldownTicks, rawTrade.DeclineCooldownTicks, trade.DeclineCooldownTicks);
            Note(TradePromptCooldownTicks, rawTrade.PromptCooldownTicks, trade.PromptCooldownTicks);
            Note(TradeActionsPerSecond, rawTrade.MaxActionsPerSecond, trade.MaxActionsPerSecond);

            var rawParties = new Parties.PartyLimits();
            if (!ReadInt(root, PartyMaxMembers, source, notes, out var partySize, rawParties.MaxMembers, out error)) return Fail(error);
            if (!ReadInt(root, PartyInviteExpiryTicks, source, notes, out var inviteExpiry, rawParties.InviteExpiryTicks, out error)) return Fail(error);
            if (!ReadInt(root, PartyReadyCheckCooldownTicks, source, notes, out var checkCooldown, rawParties.ReadyCheckCooldownTicks, out error)) return Fail(error);
            if (!ReadInt(root, PartyStartCountdownTicks, source, notes, out var countdown, rawParties.StartCountdownTicks, out error)) return Fail(error);
            if (!ReadInt(root, PartyStartSettleTicks, source, notes, out var settle, rawParties.StartSettleTicks, out error)) return Fail(error);
            if (!ReadInt(root, PartyStartHandOffTicks, source, notes, out var handOff, rawParties.StartHandOffTicks, out error)) return Fail(error);
            rawParties = rawParties with
            {
                MaxMembers = partySize, InviteExpiryTicks = inviteExpiry, ReadyCheckCooldownTicks = checkCooldown, StartCountdownTicks = countdown,
                StartSettleTicks = settle, StartHandOffTicks = handOff,
            };
            var parties = rawParties.Sanitized();
            Note(PartyMaxMembers, rawParties.MaxMembers, parties.MaxMembers);
            Note(PartyInviteExpiryTicks, rawParties.InviteExpiryTicks, parties.InviteExpiryTicks);
            Note(PartyReadyCheckCooldownTicks, rawParties.ReadyCheckCooldownTicks, parties.ReadyCheckCooldownTicks);
            Note(PartyStartCountdownTicks, rawParties.StartCountdownTicks, parties.StartCountdownTicks);
            Note(PartyStartSettleTicks, rawParties.StartSettleTicks, parties.StartSettleTicks);
            Note(PartyStartHandOffTicks, rawParties.StartHandOffTicks, parties.StartHandOffTicks);

            if (!ReadBool(root, Dungeons, source, notes, out var dungeons, true, out error)) return Fail(error);
            if (!ReadInt(root, LinkPort, source, notes, out var linkPort, OnlinePorts.DefaultLinkPort, out error)) return Fail(error);
            if (linkPort is < 1 or > 65535) return Fail($"{source}: {LinkPort} {linkPort} is not a port (1 to 65535)");
            var rawInstances = new Instances.InstanceLimits();
            if (!ReadInt(root, DungeonFirstPort, source, notes, out var firstPort, rawInstances.FirstPort, out error)) return Fail(error);
            if (!ReadInt(root, DungeonLastPort, source, notes, out var lastPort, rawInstances.LastPort, out error)) return Fail(error);
            if (!ReadInt(root, MaxDungeons, source, notes, out var maxDungeons, rawInstances.MaxInstances, out error)) return Fail(error);
            if (!ReadInt(root, DungeonStartTimeoutTicks, source, notes, out var startTimeout, rawInstances.StartTimeoutTicks, out error)) return Fail(error);
            if (!ReadInt(root, DungeonTokenExpiryTicks, source, notes, out var tokenExpiry, rawInstances.TokenExpiryTicks, out error)) return Fail(error);
            if (!ReadInt(root, DungeonRouteWaitTicks, source, notes, out var routeWait, rawInstances.RouteWaitTicks, out error)) return Fail(error);
            if (!ReadInt(root, DungeonExitTimeoutTicks, source, notes, out var exitTimeout, rawInstances.ExitTimeoutTicks, out error)) return Fail(error);
            if (!ReadInt(root, DungeonIdRangeSize, source, notes, out var idRange, rawInstances.IdRangeSize, out error)) return Fail(error);
            if (!ReadInt(root, DungeonIdRefillPercent, source, notes, out var idRefill, rawInstances.IdRefillPercent, out error)) return Fail(error);
            if (!ReadInt(root, DungeonRelinkTicks, source, notes, out var relink, rawInstances.RelinkTicks, out error)) return Fail(error);
            if (!ReadInt(root, DungeonRelinkRetryTicks, source, notes, out var relinkRetry, rawInstances.RelinkRetryTicks, out error)) return Fail(error);
            if (!ReadInt(root, DungeonLinkPingTicks, source, notes, out var linkPing, rawInstances.LinkPingTicks, out error)) return Fail(error);
            if (!ReadInt(root, DungeonLinkSilenceTicks, source, notes, out var linkSilence, rawInstances.LinkSilenceTicks, out error)) return Fail(error);
            rawInstances = new Instances.InstanceLimits
            {
                FirstPort = firstPort, LastPort = lastPort, MaxInstances = maxDungeons, StartTimeoutTicks = startTimeout,
                TokenExpiryTicks = tokenExpiry, RouteWaitTicks = routeWait, ExitTimeoutTicks = exitTimeout, IdRangeSize = idRange, IdRefillPercent = idRefill,
                RelinkTicks = relink, RelinkRetryTicks = relinkRetry, LinkPingTicks = linkPing, LinkSilenceTicks = linkSilence,
            };
            var instances = rawInstances.Sanitized();
            Note(DungeonFirstPort, rawInstances.FirstPort, instances.FirstPort);
            Note(DungeonLastPort, rawInstances.LastPort, instances.LastPort);
            Note(MaxDungeons, rawInstances.MaxInstances, instances.MaxInstances);
            Note(DungeonStartTimeoutTicks, rawInstances.StartTimeoutTicks, instances.StartTimeoutTicks);
            Note(DungeonTokenExpiryTicks, rawInstances.TokenExpiryTicks, instances.TokenExpiryTicks);
            Note(DungeonRouteWaitTicks, rawInstances.RouteWaitTicks, instances.RouteWaitTicks);
            Note(DungeonExitTimeoutTicks, rawInstances.ExitTimeoutTicks, instances.ExitTimeoutTicks);
            Note(DungeonIdRangeSize, rawInstances.IdRangeSize, instances.IdRangeSize);
            Note(DungeonIdRefillPercent, rawInstances.IdRefillPercent, instances.IdRefillPercent);
            Note(DungeonRelinkTicks, rawInstances.RelinkTicks, instances.RelinkTicks);
            Note(DungeonRelinkRetryTicks, rawInstances.RelinkRetryTicks, instances.RelinkRetryTicks);
            Note(DungeonLinkPingTicks, rawInstances.LinkPingTicks, instances.LinkPingTicks);
            if (rawInstances.LinkSilenceTicks is >= 1 and <= Instances.InstanceLimits.MaxTicks && rawInstances.LinkSilenceTicks != instances.LinkSilenceTicks)
                notes.Add($"{source}: {DungeonLinkSilenceTicks} {rawInstances.LinkSilenceTicks} is under {Instances.InstanceLimits.MinSilencePings} x {DungeonLinkPingTicks}; using {instances.LinkSilenceTicks}");
            else Note(DungeonLinkSilenceTicks, rawInstances.LinkSilenceTicks, instances.LinkSilenceTicks);
            // Checked whether or not dungeons are on, so turning them on later can't meet a clash the file always had.
            if (linkPort == port) return Fail($"{source}: {LinkPort} {linkPort} is the game port; give the control link its own port");
            if (port >= instances.FirstPort && port <= instances.LastPort)
                return Fail($"{source}: the game port {port} is inside the dungeon ports {instances.FirstPort} to {instances.LastPort}");
            if (linkPort >= instances.FirstPort && linkPort <= instances.LastPort)
                return Fail($"{source}: {LinkPort} {linkPort} is inside the dungeon ports {instances.FirstPort} to {instances.LastPort}");
            if (!ReadInt(root, DungeonEndTimeoutTicks, source, notes, out var endRaw, Dungeon.DungeonPlayers.DefaultEndTimeoutTicks, out error)) return Fail(error);
            var endTimeout = Clamp(endRaw, Dungeon.DungeonPlayers.DefaultEndTimeoutTicks, 1, Instances.InstanceLimits.MaxTicks);
            Note(DungeonEndTimeoutTicks, endRaw, endTimeout);
            if (!ReadInt(root, DungeonIdleReturnTicks, source, notes, out var idleRaw, Dungeon.DungeonPlayers.DefaultIdleReturnTicks, out error)) return Fail(error);
            var idleReturn = Clamp(idleRaw, Dungeon.DungeonPlayers.DefaultIdleReturnTicks, 1, Instances.InstanceLimits.MaxTicks);
            Note(DungeonIdleReturnTicks, idleRaw, idleReturn);
            if (!ReadInt(root, DungeonReconnectWindowTicks, source, notes, out var windowRaw, Dungeon.DungeonPlayers.DefaultReconnectWindowTicks, out error)) return Fail(error);
            var window = Clamp(windowRaw, Dungeon.DungeonPlayers.DefaultReconnectWindowTicks, 1, Instances.InstanceLimits.MaxTicks);
            Note(DungeonReconnectWindowTicks, windowRaw, window);
            if (!ReadInt(root, DungeonFloorCheckM, source, notes, out var floorRaw, ServerConfig.DefaultDungeonFloorCheckM, out error)) return Fail(error);
            var floorCheck = Clamp(floorRaw, ServerConfig.DefaultDungeonFloorCheckM, 1, ServerConfig.MaxDungeonFloorCheckM);
            Note(DungeonFloorCheckM, floorRaw, floorCheck);
            if (!ReadText(root, DungeonAddress, source, notes, out var dungeonAddress, "", out error)) return Fail(error);
            if (System.Text.Encoding.UTF8.GetByteCount(dungeonAddress ?? "") > Protocol.DungeonHandoffMessage.MaxAddressBytes)
                return Fail($"{source}: {DungeonAddress} is longer than {Protocol.DungeonHandoffMessage.MaxAddressBytes} bytes");
            // The memory store ends with the town, and with it every id a dungeon could have saved, so it needs no file.
            if (!ReadText(root, IdRangeFile, source, notes, out var rangeFile, store == StoreKind.Backend ? ServerConfig.DefaultIdRangeFile : null, out error)) return Fail(error);
            rangeFile = Resolve(rangeFile, source);

            return new ServerConfigResult(new ServerConfig
            {
                IdRangeFile = rangeFile,
                Joins = joins,
                Requests = requests,
                Console = console,
                Moderation = moderation,
                ServerLogFile = logFile,
                ServerLogMaxBytes = logBytes,
                Chat = chat,
                Trade = trade,
                Parties = parties,
                Dungeons = dungeons,
                LinkPort = linkPort,
                Instances = instances,
                DungeonAddress = dungeonAddress ?? "",
                DungeonEndTimeoutTicks = endTimeout,
                DungeonIdleReturnTicks = idleReturn,
                DungeonReconnectWindowTicks = window,
                DungeonFloorCheckM = floorCheck,
                DeadConnectionTimeoutMs = dead,
                Port = port,
                BindAddress = bind!,
                BackendUrl = url,
                KeyFile = keyFile,
                Store = store,
                Limits = limits,
                StopFlushTicks = flush,
                CloseWaitMs = close,
                Save = save,
            }, null, notes);
        }

        ServerConfigResult Fail(string message) => new(null, message, notes);

        void Note(string name, int raw, int used)
        {
            if (raw != used) notes.Add($"{source}: {name} {raw} is out of range; using {used}");
        }
    }

    /// <summary>A path the file names: <c>user://</c>, <c>res://</c> and rooted paths as they are, a relative one against the config file's folder.</summary>
    private static string? Resolve(string? path, string source)
    {
        if (path is null || path.StartsWith("user://", StringComparison.Ordinal) || path.StartsWith("res://", StringComparison.Ordinal) || Path.IsPathRooted(path))
            return path;
        return Path.GetDirectoryName(Path.GetFullPath(source)) is { } folder ? Path.Combine(folder, path) : path;
    }

    /// <summary>Below <paramref name="min"/> takes the fallback, above <paramref name="max"/> the cap (the limits' rule).</summary>
    private static int Clamp(int value, int fallback, int min, int max) => value < min ? fallback : Math.Min(value, max);

    /// <summary>
    /// "*", an IPv6 address, or exactly four dotted decimal parts 0 to 255 without leading zeros. Godot's bind only reads
    /// those; .NET also parses short and hex IPv4 forms ("127.1", "0x7f.0.0.1"), which Godot refuses and then binds every address.
    /// </summary>
    public static bool IsBindAddress(string text)
    {
        if (text == "*") return true;
        if (text.Contains(':'))
            return text.IndexOfAny(['[', ']', '%']) < 0 && IPAddress.TryParse(text, out var v6) && v6.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        var parts = text.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is >= 1 and <= 3 && p.All(char.IsAsciiDigit) && (p.Length == 1 || p[0] != '0') && int.Parse(p) <= 255);
    }

    private static bool Has(JsonElement root, string name) => root.TryGetProperty(name, out var e) && e.ValueKind != JsonValueKind.Null;

    private static bool ReadInt(JsonElement root, string name, string source, List<string> notes, out int value, int fallback, out string error)
    {
        error = "";
        value = fallback;
        if (!root.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null)
        {
            notes.Add($"{source}: no {name}; using {fallback}");
            return true;
        }
        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value)) return true;
        error = $"{source}: {name} must be a whole number";
        return false;
    }

    private static bool ReadBool(JsonElement root, string name, string source, List<string> notes, out bool value, bool fallback, out string error)
    {
        error = "";
        value = fallback;
        if (!root.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null)
        {
            notes.Add($"{source}: no {name}; using {(fallback ? "true" : "false")}");
            return true;
        }
        if (e.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = e.GetBoolean();
            return true;
        }
        error = $"{source}: {name} must be true or false";
        return false;
    }

    private static bool ReadText(JsonElement root, string name, string source, List<string> notes, out string? value, string? fallback, out string error)
    {
        error = "";
        value = fallback;
        if (!root.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null)
        {
            notes.Add(fallback is null ? $"{source}: no {name}" : $"{source}: no {name}; using \"{fallback}\"");
            return true;
        }
        if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } text)
        {
            value = text.Trim();
            if (value.Length > 0) return true;
        }
        error = $"{source}: {name} must be a non-empty text";
        return false;
    }
}
