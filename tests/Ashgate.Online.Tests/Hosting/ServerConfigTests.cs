using Ashgate.Online.Hosting;
using Ashgate.Online.Sessions;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Hosting;

public class ServerConfigTests
{
    private const string Source = "town.json";

    private static ServerConfigResult Parse(string? json) => ServerConfigReader.Parse(json, Source);

    [Fact]
    public void No_file_gives_the_defaults_with_a_note()
    {
        var result = Parse(null);
        Assert.Null(result.Error);
        Assert.Equal(new ServerConfig(), result.Config);
        Assert.Equal(OnlinePorts.DefaultTownPort, result.Config!.Port);
        Assert.Equal("127.0.0.1", result.Config.BindAddress);
        Assert.Equal(StoreKind.Memory, result.Config.Store);
        Assert.Single(result.Notes);
    }

    [Fact]
    public void A_release_build_on_the_memory_store_gets_a_warning_naming_the_backend_settings()
    {
        var config = Parse("""{ "port": 25000 }""").Config!;
        Assert.Equal(StoreKind.Memory, config.Store);
        var warning = config.StoreWarning(debugBuild: false);
        Assert.NotNull(warning);
        Assert.Contains("backend_url", warning);
        Assert.Contains("key_file", warning);
        Assert.Contains("every join is refused", warning);
    }

    [Fact]
    public void A_debug_build_on_the_memory_store_or_any_build_on_the_backend_gets_no_store_warning()
    {
        Assert.Null(Parse("""{ "store": "memory" }""").Config!.StoreWarning(debugBuild: true));
        var backend = ServerConfigReader.Parse("""{ "backend_url": "http://127.0.0.1:5290", "key_file": "town.key" }""", Source).Config!;
        Assert.Equal(StoreKind.Backend, backend.Store);
        Assert.Null(backend.StoreWarning(debugBuild: false));
        Assert.Null(backend.StoreWarning(debugBuild: true));
    }

    [Fact]
    public void Every_missing_value_takes_its_fallback_with_a_note()
    {
        var result = Parse("{}");
        Assert.Null(result.Error);
        Assert.Equal(new ServerConfig(), result.Config);
        foreach (var name in new[] { "port", "bind_address", "backend_url", "key_file", "store", "max_peers", "handshake_timeout_ticks", "leaving_timeout_ticks",
                     "spare_connections", "max_peers_per_address", "max_packets_per_window", "packet_window_ticks", "join_deadline_ticks",
                     "connection_log_lines_per_second", "stop_flush_ticks", "close_wait_ms", "save_first_resend_delay_ticks", "save_max_resend_delay_ticks",
                     "save_alert_after_tries", "save_shutdown_timeout_ticks", "id_start_retry_ticks", "save_change_interval_ticks",
                     "max_pending_joins", "joins_per_address", "join_window_ticks", "max_requests_per_second", "console_lines_per_second", "chat_max_chars", "chat_lines_per_window",
                     "chat_window_ticks", "chat_nearby_range", "trade_range", "trade_keep_range", "trade_max_offer_items", "trade_request_timeout_ticks",
                     "trade_decline_cooldown_ticks", "trade_prompt_cooldown_ticks", "trade_actions_per_second", "party_max_members",
                     "party_invite_expiry_ticks", "party_ready_check_cooldown_ticks", "party_start_countdown_ticks", "party_start_settle_ticks",
                     "party_start_handoff_ticks", "dungeons", "link_port", "dungeon_first_port", "dungeon_last_port", "max_dungeons",
                     "dungeon_start_timeout_ticks", "dungeon_token_expiry_ticks", "dungeon_route_wait_ticks", "dungeon_exit_timeout_ticks", "dungeon_end_timeout_ticks",
                     "dungeon_idle_return_ticks", "dungeon_address", "dungeon_id_range_size", "dungeon_id_refill_percent", "id_range_file",
                     "dungeon_relink_ticks", "dungeon_relink_retry_ticks", "dungeon_reconnect_window_ticks", "dead_connection_timeout_ms", "dungeon_floor_check_m",
                     "dungeon_link_ping_ticks", "dungeon_link_silence_ticks",
                     "mute_max_minutes", "server_log_file", "server_log_max_bytes" })
            Assert.Contains(result.Notes, n => n.Contains($"no {name}"));
        // The defaults' save timeout is longer than their close wait; that is only told when the file set one of them.
        Assert.DoesNotContain(result.Notes, n => n.Contains("is longer than close_wait_ms"));
    }

    [Theory]
    [InlineData("""{ "close_wait_ms": 1000 }""")]
    [InlineData("""{ "save_shutdown_timeout_ticks": 600 }""")]
    public void A_save_timeout_longer_than_the_close_wait_is_told_when_the_file_set_either(string json)
    {
        var result = Parse(json);
        Assert.Null(result.Error);
        Assert.Single(result.Notes, n => n.Contains("save_shutdown_timeout_ticks") && n.Contains("is longer than close_wait_ms"));
    }

    // Absolute on the OS running the test (a drive path is relative on Linux).
    private static readonly string AbsoluteKey = Path.Combine(Path.GetTempPath(), "keys", "town.key").Replace('\\', '/');

    [Fact]
    public void A_full_file_is_read()
    {
        var result = Parse($$"""
            { "port": 25000, "bind_address": "*", "backend_url": "http://127.0.0.1:5290", "key_file": "{{AbsoluteKey}}",
              "store": "backend", "max_peers": 8, "handshake_timeout_ticks": 120, "leaving_timeout_ticks": 60,
              "spare_connections": 2, "max_peers_per_address": 3, "max_packets_per_window": 500, "packet_window_ticks": 30,
              "join_deadline_ticks": 600, "connection_log_lines_per_second": 12, "stop_flush_ticks": 30, "close_wait_ms": 1000, "save_first_resend_delay_ticks": 30,
              "save_max_resend_delay_ticks": 600, "save_alert_after_tries": 3, "save_shutdown_timeout_ticks": 60, "id_start_retry_ticks": 120,
              "save_change_interval_ticks": 90, "max_pending_joins": 4, "joins_per_address": 6, "join_window_ticks": 300,
              "max_requests_per_second": 12, "console_lines_per_second": 3, "chat_max_chars": 150, "chat_lines_per_window": 4, "chat_window_ticks": 300,
              "chat_nearby_range": 25, "trade_range": 4, "trade_keep_range": 6, "trade_max_offer_items": 9, "trade_request_timeout_ticks": 900,
              "trade_decline_cooldown_ticks": 300, "trade_prompt_cooldown_ticks": 120, "trade_actions_per_second": 8,
              "party_max_members": 6, "party_invite_expiry_ticks": 900, "party_ready_check_cooldown_ticks": 120,
              "party_start_countdown_ticks": 90, "party_start_settle_ticks": 450, "party_start_handoff_ticks": 1200, "dungeons": true, "link_port": 25100,
              "dungeon_first_port": 25101, "dungeon_last_port": 25104, "max_dungeons": 2, "dungeon_start_timeout_ticks": 600,
              "dungeon_token_expiry_ticks": 700, "dungeon_route_wait_ticks": 450, "dungeon_exit_timeout_ticks": 800, "dungeon_end_timeout_ticks": 900,
              "dungeon_idle_return_ticks": 460, "dungeon_address": "d.example.org", "dungeon_id_range_size": 5000, "dungeon_id_refill_percent": 20,
              "id_range_file": "user://ranges.json", "dungeon_relink_ticks": 470, "dungeon_relink_retry_ticks": 30,
              "dungeon_reconnect_window_ticks": 480, "dead_connection_timeout_ms": 4000, "dungeon_floor_check_m": 7,
              "mute_max_minutes": 90, "server_log_file": "user://chat.log", "server_log_max_bytes": 20000, "dungeon_link_ping_ticks": 40, "dungeon_link_silence_ticks": 490 }
            """);
        Assert.Null(result.Error);
        var c = result.Config!;
        Assert.Equal(480, c.DungeonReconnectWindowTicks);
        Assert.Equal(7, c.DungeonFloorCheckM);
        Assert.Equal(4000, c.DeadConnectionTimeoutMs);
        Assert.Equal(25000, c.Port);
        Assert.Equal("*", c.BindAddress);
        Assert.Equal(new Uri("http://127.0.0.1:5290"), c.BackendUrl);
        Assert.Equal(AbsoluteKey, c.KeyFile);
        Assert.Equal(StoreKind.Backend, c.Store);
        Assert.Equal(new OnlineLimits
        {
            MaxPeers = 8, HandshakeTimeoutTicks = 120, LeavingTimeoutTicks = 60, SpareConnections = 2, MaxPeersPerAddress = 3,
            MaxPacketsPerWindow = 500, PacketWindowTicks = 30, JoinDeadlineTicks = 600, ConnectionLogLines = 12,
        }, c.Limits);
        Assert.Equal(30, c.StopFlushTicks);
        Assert.Equal(1000, c.CloseWaitMs);
        Assert.Equal(new SaveTuning
        {
            FirstResendDelayTicks = 30, MaxResendDelayTicks = 600, AlertAfterTries = 3, ShutdownTimeoutTicks = 60, IdStartRetryTicks = 120,
            ChangeSaveIntervalTicks = 90,
        }, c.Save);
        Assert.Equal(new Ashgate.Online.Requests.RequestLimits { MaxPerSecond = 12 }, c.Requests);
        Assert.Equal(new Ashgate.Online.Town.ConsoleLimits { MaxPerSecond = 3 }, c.Console);
        Assert.Equal(new Ashgate.Online.Town.JoinLimits { MaxPendingJoins = 4, JoinsPerAddress = 6, JoinWindowTicks = 300 }, c.Joins);
        Assert.Equal(new Ashgate.Online.Chat.ChatLimits { MaxMessageChars = 150, MaxPerWindow = 4, RateWindowTicks = 300, NearbyRange = 25 }, c.Chat);
        Assert.Equal(new Ashgate.Online.Trading.TradeLimits
        {
            Range = 4, KeepRange = 6, MaxOfferItems = 9, RequestTimeoutTicks = 900, DeclineCooldownTicks = 300, PromptCooldownTicks = 120,
            MaxActionsPerSecond = 8,
        }, c.Trade);
        Assert.Equal(new Ashgate.Online.Parties.PartyLimits
        {
            MaxMembers = 6, InviteExpiryTicks = 900, ReadyCheckCooldownTicks = 120, StartCountdownTicks = 90, StartSettleTicks = 450, StartHandOffTicks = 1200,
        }, c.Parties);
        Assert.Equal((true, 25100, "d.example.org", 900, 460), (c.Dungeons, c.LinkPort, c.DungeonAddress, c.DungeonEndTimeoutTicks, c.DungeonIdleReturnTicks));
        Assert.Equal(new Ashgate.Online.Instances.InstanceLimits
        {
            FirstPort = 25101, LastPort = 25104, MaxInstances = 2, StartTimeoutTicks = 600, TokenExpiryTicks = 700, RouteWaitTicks = 450, ExitTimeoutTicks = 800,
            IdRangeSize = 5000, IdRefillPercent = 20, RelinkTicks = 470, RelinkRetryTicks = 30, LinkPingTicks = 40, LinkSilenceTicks = 490,
        }, c.Instances);
        Assert.Equal("user://ranges.json", c.IdRangeFile);
        Assert.Equal(new Ashgate.Online.Town.ModerationLimits { MaxMuteMinutes = 90 }, c.Moderation);
        Assert.Equal(("user://chat.log", 20000L), (c.ServerLogFile, c.ServerLogMaxBytes));
        Assert.Empty(result.Notes);
    }

    [Fact]
    public void Connection_limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""
            { "max_peers_per_address": 0, "max_packets_per_window": 99999999, "packet_window_ticks": -5, "join_deadline_ticks": 999999999,
              "connection_log_lines_per_second": 0 }
            """);
        Assert.Null(result.Error);
        var limits = result.Config!.Limits;
        Assert.Equal(OnlineLimits.DefaultMaxPeersPerAddress, limits.MaxPeersPerAddress);
        Assert.Equal(OnlineLimits.MaxMaxPacketsPerWindow, limits.MaxPacketsPerWindow);
        Assert.Equal(OnlineLimits.DefaultPacketWindowTicks, limits.PacketWindowTicks);
        Assert.Equal(OnlineLimits.MaxJoinDeadlineTicks, limits.JoinDeadlineTicks);
        Assert.Equal(OnlineLimits.DefaultConnectionLogLines, limits.ConnectionLogLines);
        foreach (var name in new[] { "max_peers_per_address", "max_packets_per_window", "packet_window_ticks", "join_deadline_ticks", "connection_log_lines_per_second" })
            Assert.Contains(result.Notes, n => n.Contains($"{name} ") && n.Contains("is out of range"));
    }

    [Fact]
    public void Trade_limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""
            { "trade_range": 0, "trade_keep_range": 2, "trade_max_offer_items": 999, "trade_request_timeout_ticks": -1,
              "trade_decline_cooldown_ticks": 99999999, "trade_prompt_cooldown_ticks": 0, "trade_actions_per_second": 100000 }
            """);
        Assert.Null(result.Error);
        var trade = result.Config!.Trade;
        Assert.Equal(Ashgate.Online.Trading.TradeLimits.DefaultRange, trade.Range);
        Assert.Equal(Ashgate.Online.Trading.TradeLimits.DefaultRange, trade.KeepRange);
        Assert.Equal(Ashgate.Online.Trading.TradeLimits.MaxMaxOfferItems, trade.MaxOfferItems);
        Assert.Equal(Ashgate.Online.Trading.TradeLimits.DefaultRequestTimeoutTicks, trade.RequestTimeoutTicks);
        Assert.Equal(Ashgate.Online.Trading.TradeLimits.MaxDeclineCooldownTicks, trade.DeclineCooldownTicks);
        Assert.Equal(Ashgate.Online.Trading.TradeLimits.DefaultPromptCooldownTicks, trade.PromptCooldownTicks);
        Assert.Equal(Ashgate.Online.Trading.TradeLimits.MaxMaxActionsPerSecond, trade.MaxActionsPerSecond);
        foreach (var name in new[] { "trade_range", "trade_keep_range", "trade_max_offer_items", "trade_request_timeout_ticks", "trade_decline_cooldown_ticks",
                     "trade_prompt_cooldown_ticks", "trade_actions_per_second" })
            Assert.Contains(result.Notes, n => n.Contains($"{name} ") && n.Contains("is out of range"));
    }

    [Fact]
    public void Dungeons_are_on_by_default_and_their_settings_are_read()
    {
        var off = Parse("{}").Config!;
        Assert.True(off.Dungeons);
        Assert.False(Parse("""{ "dungeons": false }""").Config!.Dungeons);
        Assert.Equal(OnlinePorts.DefaultLinkPort, off.LinkPort);
        Assert.Equal(new Ashgate.Online.Instances.InstanceLimits(), off.Instances);
        Assert.Equal("", off.DungeonAddress);
        Assert.Equal(Ashgate.Online.Parties.PartyLimits.DefaultStartHandOffTicks, off.Parties.StartHandOffTicks);

        var result = Parse("""
            { "dungeons": true, "link_port": 26000, "dungeon_first_port": 26001, "dungeon_last_port": 26010, "max_dungeons": 3,
              "dungeon_start_timeout_ticks": 900, "dungeon_token_expiry_ticks": 1200, "dungeon_exit_timeout_ticks": 1500,
              "dungeon_end_timeout_ticks": 6000, "dungeon_address": "play.example.org", "party_start_handoff_ticks": 2400 }
            """);
        Assert.Null(result.Error);
        var on = result.Config!;
        Assert.True(on.Dungeons);
        Assert.Equal(26000, on.LinkPort);
        Assert.Equal(new Ashgate.Online.Instances.InstanceLimits
        {
            FirstPort = 26001, LastPort = 26010, MaxInstances = 3, StartTimeoutTicks = 900, TokenExpiryTicks = 1200, ExitTimeoutTicks = 1500,
        }, on.Instances);
        Assert.Equal(6000, on.DungeonEndTimeoutTicks);
        Assert.Equal("play.example.org", on.DungeonAddress);
        Assert.Equal(2400, on.Parties.StartHandOffTicks);
    }

    [Theory]
    [InlineData("""{ "dungeons": "yes" }""", "dungeons")]
    [InlineData("""{ "link_port": 70000 }""", "link_port")]
    [InlineData("""{ "port": 25000, "link_port": 25000 }""", "is the game port")]
    [InlineData("""{ "port": 24655 }""", "inside the dungeon ports")]
    [InlineData("""{ "link_port": 24660 }""", "inside the dungeon ports")]
    public void A_dungeon_setting_that_cant_work_stops_the_start_with_why(string json, string expected)
    {
        var result = Parse(json);
        Assert.Null(result.Config);
        Assert.Contains(expected, result.Error);
    }

    [Fact]
    public void A_dungeon_address_longer_than_a_host_name_stops_the_start()
    {
        var result = Parse($$"""{ "dungeon_address": "{{new string('h', 254)}}" }""");
        Assert.Null(result.Config);
        Assert.Contains("dungeon_address", result.Error);
    }

    [Fact]
    public void Dungeon_limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""
            { "max_dungeons": 0, "dungeon_start_timeout_ticks": -1, "dungeon_end_timeout_ticks": 99999999, "dungeon_idle_return_ticks": 0, "party_start_handoff_ticks": 0,
              "dungeon_route_wait_ticks": 0, "dungeon_relink_ticks": 0, "dungeon_relink_retry_ticks": 99999999,
              "dungeon_reconnect_window_ticks": 0, "dead_connection_timeout_ms": 999, "dungeon_floor_check_m": 0, "dungeon_link_ping_ticks": 0, "dungeon_link_silence_ticks": 99999999 }
            """);
        Assert.Null(result.Error);
        var config = result.Config!;
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.DefaultMaxInstances, config.Instances.MaxInstances);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.DefaultStartTimeoutTicks, config.Instances.StartTimeoutTicks);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.MaxTicks, config.DungeonEndTimeoutTicks);
        Assert.Equal(Ashgate.Online.Dungeon.DungeonPlayers.DefaultIdleReturnTicks, config.DungeonIdleReturnTicks);
        Assert.Equal(Ashgate.Online.Parties.PartyLimits.DefaultStartHandOffTicks, config.Parties.StartHandOffTicks);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.DefaultRouteWaitTicks, config.Instances.RouteWaitTicks);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.DefaultRelinkTicks, config.Instances.RelinkTicks);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.MaxTicks, config.Instances.RelinkRetryTicks);
        Assert.Equal(Ashgate.Online.Dungeon.DungeonPlayers.DefaultReconnectWindowTicks, config.DungeonReconnectWindowTicks);
        Assert.Equal(ServerConfig.DefaultDeadConnectionTimeoutMs, config.DeadConnectionTimeoutMs);
        Assert.Equal(ServerConfig.MaxDeadConnectionTimeoutMs, Parse("{ \"dead_connection_timeout_ms\": 999999 }").Config!.DeadConnectionTimeoutMs);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.DefaultLinkPingTicks, config.Instances.LinkPingTicks);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.MaxTicks, config.Instances.LinkSilenceTicks);
        Assert.Equal(ServerConfig.DefaultDungeonFloorCheckM, config.DungeonFloorCheckM);
        Assert.Equal(ServerConfig.MaxDungeonFloorCheckM, Parse("{ \"dungeon_floor_check_m\": 1000 }").Config!.DungeonFloorCheckM);
        foreach (var name in new[] { "max_dungeons", "dungeon_start_timeout_ticks", "dungeon_end_timeout_ticks", "dungeon_idle_return_ticks", "party_start_handoff_ticks",
                     "dungeon_route_wait_ticks", "dungeon_relink_ticks", "dungeon_relink_retry_ticks", "dungeon_reconnect_window_ticks", "dead_connection_timeout_ms",
                     "dungeon_floor_check_m", "dungeon_link_ping_ticks", "dungeon_link_silence_ticks" })
            Assert.Contains(result.Notes, n => n.Contains($"{name} ") && n.Contains("is out of range"));
    }

    [Fact]
    public void A_link_silence_limit_under_two_pings_is_raised_with_a_note()
    {
        var result = Parse("""{ "dungeon_link_ping_ticks": 600, "dungeon_link_silence_ticks": 60 }""");
        Assert.Null(result.Error);
        Assert.Equal(600, result.Config!.Instances.LinkPingTicks);
        Assert.Equal(1200, result.Config.Instances.LinkSilenceTicks);
        Assert.Contains(result.Notes, n => n.Contains("dungeon_link_silence_ticks 60 ") && n.Contains("using 1200"));
        Assert.DoesNotContain(result.Notes, n => n.Contains("dungeon_link_ping_ticks "));
        var fine = Parse("""{ "dungeon_link_ping_ticks": 600, "dungeon_link_silence_ticks": 1200 }""");
        Assert.Equal(1200, fine.Config!.Instances.LinkSilenceTicks);
        Assert.DoesNotContain(fine.Notes, n => n.Contains("dungeon_link_"));
    }

    [Fact]
    public void Party_limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""
            { "party_max_members": 1, "party_invite_expiry_ticks": 99999999, "party_ready_check_cooldown_ticks": 0,
              "party_start_countdown_ticks": 99999999, "party_start_settle_ticks": -3 }
            """);
        Assert.Null(result.Error);
        var parties = result.Config!.Parties;
        Assert.Equal(Ashgate.Online.Parties.PartyLimits.DefaultMaxMembers, parties.MaxMembers);
        Assert.Equal(Ashgate.Online.Parties.PartyLimits.MaxInviteExpiryTicks, parties.InviteExpiryTicks);
        Assert.Equal(Ashgate.Online.Parties.PartyLimits.DefaultReadyCheckCooldownTicks, parties.ReadyCheckCooldownTicks);
        Assert.Equal(Ashgate.Online.Parties.PartyLimits.MaxStartCountdownTicks, parties.StartCountdownTicks);
        Assert.Equal(Ashgate.Online.Parties.PartyLimits.DefaultStartSettleTicks, parties.StartSettleTicks);
        foreach (var name in new[] { "party_max_members", "party_invite_expiry_ticks", "party_ready_check_cooldown_ticks", "party_start_countdown_ticks", "party_start_settle_ticks" })
            Assert.Contains(result.Notes, n => n.Contains($"{name} ") && n.Contains("is out of range"));
    }

    [Fact]
    public void Join_limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""{ "max_pending_joins": 0, "joins_per_address": 999999, "join_window_ticks": -1 }""");
        Assert.Null(result.Error);
        var joins = result.Config!.Joins;
        Assert.Equal(Ashgate.Online.Town.JoinLimits.DefaultMaxPendingJoins, joins.MaxPendingJoins);
        Assert.Equal(Ashgate.Online.Town.JoinLimits.MaxJoinsPerAddress, joins.JoinsPerAddress);
        Assert.Equal(Ashgate.Online.Town.JoinLimits.DefaultJoinWindowTicks, joins.JoinWindowTicks);
        foreach (var name in new[] { "max_pending_joins", "joins_per_address", "join_window_ticks" })
            Assert.Contains(result.Notes, n => n.Contains($"{name} ") && n.Contains("is out of range"));
    }

    [Fact]
    public void Id_range_settings_are_read_and_out_of_range_ones_sanitized_with_a_note()
    {
        var read = Parse("""{ "dungeon_id_range_size": 500, "dungeon_id_refill_percent": 25 }""").Config!.Instances;
        Assert.Equal((500, 25), (read.IdRangeSize, read.IdRefillPercent));
        Assert.Equal(125, read.RefillAt(500));
        Assert.Equal(1, read.RefillAt(1));

        var result = Parse("""{ "dungeon_id_range_size": 0, "dungeon_id_refill_percent": 95 }""");
        Assert.Null(result.Error);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.DefaultIdRangeSize, result.Config!.Instances.IdRangeSize);
        Assert.Equal(Ashgate.Online.Instances.InstanceLimits.MaxIdRefillPercent, result.Config.Instances.IdRefillPercent);
        foreach (var name in new[] { "dungeon_id_range_size", "dungeon_id_refill_percent" })
            Assert.Contains(result.Notes, n => n.Contains($"{name} ") && n.Contains("is out of range"));
    }

    [Fact]
    public void The_id_range_file_falls_back_to_the_user_folder_with_the_backend_and_to_none_with_the_memory_store()
    {
        Assert.Null(Parse("{}").Config!.IdRangeFile);
        var backend = Parse("""{ "backend_url": "http://127.0.0.1:5290", "key_file": "k" }""").Config!;
        Assert.Equal(ServerConfig.DefaultIdRangeFile, backend.IdRangeFile);

        var folder = Path.Combine(Path.GetTempPath(), "ashgate-config");
        var relative = ServerConfigReader.Parse("""{ "id_range_file": "state/ranges.json" }""", Path.Combine(folder, "town.json")).Config!;
        Assert.Equal(Path.Combine(folder, "state/ranges.json"), relative.IdRangeFile);
        Assert.Equal("user://other.json", Parse("""{ "id_range_file": "user://other.json" }""").Config!.IdRangeFile);
        Assert.Contains("id_range_file", Parse("""{ "id_range_file": "" }""").Error);
    }

    [Fact]
    public void The_server_log_file_falls_back_to_the_user_folder_with_the_backend_and_to_none_with_the_memory_store()
    {
        Assert.Null(Parse("{}").Config!.ServerLogFile);
        var backend = Parse("""{ "backend_url": "http://127.0.0.1:5290", "key_file": "k" }""").Config!;
        Assert.Equal(ServerConfig.DefaultServerLogFile, backend.ServerLogFile);

        var folder = Path.Combine(Path.GetTempPath(), "ashgate-config");
        var relative = ServerConfigReader.Parse("""{ "server_log_file": "logs/town.log" }""", Path.Combine(folder, "town.json")).Config!;
        Assert.Equal(Path.Combine(folder, "logs/town.log"), relative.ServerLogFile);
        Assert.Contains("server_log_file", Parse("""{ "server_log_file": "" }""").Error);
    }

    [Theory]
    [InlineData(0, Ashgate.Online.Diagnostics.ServerLogFile.DefaultMaxBytes)]
    [InlineData(2_000_000_000, Ashgate.Online.Diagnostics.ServerLogFile.MaxMaxBytes)]
    [InlineData(50_000, 50_000L)]
    public void The_server_log_size_is_sanitized_with_a_note(int value, long expected)
    {
        var result = Parse($$"""{ "server_log_max_bytes": {{value}} }""");
        Assert.Null(result.Error);
        Assert.Equal(expected, result.Config!.ServerLogMaxBytes);
        if (value != expected) Assert.Contains(result.Notes, n => n.Contains($"server_log_max_bytes {value} is out of range; using {expected}"));
    }

    [Theory]
    [InlineData(0, Ashgate.Online.Town.ModerationLimits.DefaultMaxMuteMinutes)]
    [InlineData(10_000_000, Ashgate.Online.Town.ModerationLimits.MaxMaxMuteMinutes)]
    [InlineData(60, 60)]
    public void The_longest_timed_mute_is_read_and_sanitized(int value, int expected)
    {
        var result = Parse($$"""{ "mute_max_minutes": {{value}} }""");
        Assert.Null(result.Error);
        Assert.Equal(expected, result.Config!.Moderation.MaxMuteMinutes);
    }

    [Fact]
    public void A_relative_key_file_is_read_from_the_configuration_files_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ashgate-config");
        var source = Path.Combine(folder, "town.json");
        var result = ServerConfigReader.Parse("""{ "backend_url": "http://127.0.0.1:5290", "key_file": "secrets/town.key" }""", source);
        Assert.Null(result.Error);
        Assert.Equal(Path.Combine(folder, "secrets/town.key"), result.Config!.KeyFile);
    }

    [Fact]
    public void Bad_JSON_names_the_line_and_position_but_never_quotes_the_file()
    {
        const string pasted = "hunter2-secret";
        var result = Parse($$"""
            {
              "key_file": {{pasted}}
            }
            """);
        Assert.Null(result.Config);
        Assert.Contains("is not valid JSON (line 2, position", result.Error);
        Assert.DoesNotContain("hunter", result.Error);
        Assert.DoesNotContain("invalid", result.Error);
    }

    [Theory]
    [InlineData(4091, 4091)]
    [InlineData(4092, 4091)]
    [InlineData(4095, 4091)]
    [InlineData(4096, 4091)]
    public void Max_peers_leaves_room_for_the_spare_connections_under_ENets_4095(int peers, int expected)
    {
        var result = Parse($$"""{ "max_peers": {{peers}} }""");
        Assert.Null(result.Error);
        Assert.Equal(expected, result.Config!.Limits.MaxPeers);
        Assert.True(result.Config.Limits.TransportConnections <= OnlineLimits.EnetMaxClients);
        Assert.Equal(peers != expected, result.Notes.Any(n => n.Contains($"max_peers {peers} is out of range; using {expected}")));
    }

    [Fact]
    public void Server_tuning_out_of_range_is_sanitized_with_a_note()
    {
        var result = Parse("""{ "spare_connections": 500, "stop_flush_ticks": 0, "close_wait_ms": 9000 }""");
        Assert.Null(result.Error);
        var c = result.Config!;
        Assert.Equal(OnlineLimits.MaxSpareConnections, c.Limits.SpareConnections);
        Assert.Equal(ServerConfig.DefaultStopFlushTicks, c.StopFlushTicks);
        Assert.Equal(ServerConfig.MaxCloseWaitMs, c.CloseWaitMs);
        Assert.Contains(result.Notes, n => n.Contains($"spare_connections 500 is out of range; using {OnlineLimits.MaxSpareConnections}"));
        Assert.Contains(result.Notes, n => n.Contains($"stop_flush_ticks 0 is out of range; using {ServerConfig.DefaultStopFlushTicks}"));
        Assert.Contains(result.Notes, n => n.Contains($"close_wait_ms 9000 is out of range; using {ServerConfig.MaxCloseWaitMs}"));
    }

    [Fact]
    public void Chat_limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""{ "chat_max_chars": 9999, "chat_lines_per_window": 0, "chat_window_ticks": -3, "chat_nearby_range": 5000 }""");
        Assert.Null(result.Error);
        var chat = result.Config!.Chat;
        Assert.Equal(Ashgate.Online.Chat.ChatLimits.MaxMaxMessageChars, chat.MaxMessageChars);
        Assert.Equal(Ashgate.Online.Chat.ChatLimits.DefaultMaxPerWindow, chat.MaxPerWindow);
        Assert.Equal(Ashgate.Online.Chat.ChatLimits.DefaultRateWindowTicks, chat.RateWindowTicks);
        Assert.Equal(Ashgate.Online.Chat.ChatLimits.MaxNearbyRange, chat.NearbyRange);
        foreach (var name in new[] { "chat_max_chars", "chat_lines_per_window", "chat_window_ticks", "chat_nearby_range" })
            Assert.Contains(result.Notes, n => n.Contains($"{name} ") && n.Contains("is out of range"));
    }

    [Fact]
    public void A_change_save_interval_and_a_request_rate_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""{ "save_change_interval_ticks": -5, "max_requests_per_second": 100000 }""");
        Assert.Null(result.Error);
        Assert.Equal(SaveTuning.DefaultChangeSaveIntervalTicks, result.Config!.Save.ChangeSaveIntervalTicks);
        Assert.Equal(Ashgate.Online.Requests.RequestLimits.MaxMaxPerSecond, result.Config.Requests.MaxPerSecond);
        Assert.Contains(result.Notes, n => n.Contains($"save_change_interval_ticks -5 is out of range; using {SaveTuning.DefaultChangeSaveIntervalTicks}"));
        Assert.Contains(result.Notes, n => n.Contains($"max_requests_per_second 100000 is out of range; using {Ashgate.Online.Requests.RequestLimits.MaxMaxPerSecond}"));
    }

    [Theory]
    [InlineData(0, Ashgate.Online.Town.ConsoleLimits.DefaultMaxPerSecond)]
    [InlineData(100000, Ashgate.Online.Town.ConsoleLimits.MaxMaxPerSecond)]
    public void A_console_line_budget_out_of_range_is_sanitized_with_a_note(int value, int expected)
    {
        var result = Parse($$"""{ "console_lines_per_second": {{value}} }""");
        Assert.Null(result.Error);
        Assert.Equal(expected, result.Config!.Console.MaxPerSecond);
        Assert.Contains(result.Notes, n => n.Contains($"console_lines_per_second {value} is out of range; using {expected}"));
    }

    [Fact]
    public void Save_timings_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""{ "save_first_resend_delay_ticks": 0, "save_alert_after_tries": 5000, "save_shutdown_timeout_ticks": -1, "id_start_retry_ticks": 0 }""");
        Assert.Null(result.Error);
        var save = result.Config!.Save;
        Assert.Equal(SaveTuning.DefaultFirstResendDelayTicks, save.FirstResendDelayTicks);
        Assert.Equal(SaveTuning.MaxTries, save.AlertAfterTries);
        Assert.Equal(SaveTuning.DefaultShutdownTimeoutTicks, save.ShutdownTimeoutTicks);
        Assert.Equal(SaveTuning.DefaultIdStartRetryTicks, save.IdStartRetryTicks);
        Assert.Contains(result.Notes, n => n.Contains($"save_first_resend_delay_ticks 0 is out of range; using {SaveTuning.DefaultFirstResendDelayTicks}"));
        Assert.Contains(result.Notes, n => n.Contains($"save_alert_after_tries 5000 is out of range; using {SaveTuning.MaxTries}"));
        Assert.Contains(result.Notes, n => n.Contains($"save_shutdown_timeout_ticks -1 is out of range; using {SaveTuning.DefaultShutdownTimeoutTicks}"));
        Assert.Contains(result.Notes, n => n.Contains($"id_start_retry_ticks 0 is out of range; using {SaveTuning.DefaultIdStartRetryTicks}"));
    }

    [Theory]
    [InlineData(240, 4000, false)]
    [InlineData(241, 4000, true)]
    [InlineData(600, 4500, true)]
    [InlineData(60, 1000, false)]
    [InlineData(1, 0, true)]
    public void A_stop_flush_longer_than_the_close_wait_gets_one_line(int flushTicks, int closeMs, bool expected)
    {
        var result = Parse($$"""{ "stop_flush_ticks": {{flushTicks}}, "close_wait_ms": {{closeMs}} }""");
        Assert.Null(result.Error);
        var lines = result.Notes.Count(n => n.Contains("stop_flush_ticks") && n.Contains("is longer than close_wait_ms"));
        Assert.Equal(expected ? 1 : 0, lines);
        if (expected)
            Assert.Contains(result.Notes, n => n.Contains($"stop_flush_ticks {flushTicks} ({flushTicks * 1000 / 60} ms) is longer than close_wait_ms {closeMs}"));
    }

    [Theory]
    [InlineData(240, 4000, false)]
    [InlineData(241, 4000, true)]
    [InlineData(1800, 4500, true)]
    [InlineData(60, 1000, false)]
    [InlineData(1, 0, true)]
    public void A_save_shutdown_timeout_longer_than_the_close_wait_gets_one_line(int saveTicks, int closeMs, bool expected)
    {
        var result = Parse($$"""{ "save_shutdown_timeout_ticks": {{saveTicks}}, "close_wait_ms": {{closeMs}} }""");
        Assert.Null(result.Error);
        var lines = result.Notes.Where(n => n.Contains("save_shutdown_timeout_ticks") && n.Contains("is longer than close_wait_ms")).ToList();
        Assert.Equal(expected ? 1 : 0, lines.Count);
        if (expected)
            Assert.Contains($"save_shutdown_timeout_ticks {saveTicks} ({saveTicks * 1000 / 60} ms) is longer than close_wait_ms {closeMs}", lines[0]);
    }

    [Fact]
    public void No_backend_address_and_the_memory_store_starts()
    {
        var result = Parse("""{ "port": 25001, "store": "memory" }""");
        Assert.Null(result.Error);
        Assert.Equal(StoreKind.Memory, result.Config!.Store);
        Assert.Null(result.Config.BackendUrl);
    }

    [Theory]
    [InlineData("""{ "port": 0 }""", "port 0")]
    [InlineData("""{ "port": 70000 }""", "port 70000")]
    [InlineData("""{ "port": "24650" }""", "port must be a whole number")]
    [InlineData("""{ "port": 1.5 }""", "port must be a whole number")]
    [InlineData("""{ "bind_address": "localhost" }""", "bind_address 'localhost'")]
    [InlineData("""{ "bind_address": "" }""", "bind_address must be a non-empty text")]
    [InlineData("""{ "bind_address": "127.1" }""", "bind_address '127.1'")]
    [InlineData("""{ "bind_address": "1" }""", "bind_address '1'")]
    [InlineData("""{ "bind_address": "2130706433" }""", "bind_address '2130706433'")]
    [InlineData("""{ "bind_address": "0x7f.0.0.1" }""", "bind_address '0x7f.0.0.1'")]
    [InlineData("""{ "bind_address": "127.0.0.01" }""", "bind_address '127.0.0.01'")]
    [InlineData("""{ "bind_address": "127.0.0.256" }""", "bind_address '127.0.0.256'")]
    [InlineData("""{ "bind_address": "[::1]" }""", "bind_address '[::1]'")]
    [InlineData("""{ "backend_url": "ftp://x" }""", "backend_url 'ftp://x'")]
    [InlineData("""{ "backend_url": "not a url" }""", "backend_url 'not a url'")]
    [InlineData("""{ "store": "disk" }""", "store 'disk'")]
    [InlineData("""{ "store": "backend", "key_file": "k" }""", "store \"backend\" needs backend_url")]
    [InlineData("""{ "store": "backend", "backend_url": "http://127.0.0.1:5290" }""", "store \"backend\" needs key_file")]
    [InlineData("""{ "max_peers": "many" }""", "max_peers must be a whole number")]
    [InlineData("""[1, 2]""", "must hold one JSON object")]
    [InlineData("""{ "port": """, "not valid JSON")]
    public void A_bad_value_stops_the_start_with_a_message_naming_it(string json, string expected)
    {
        var result = Parse(json);
        Assert.Null(result.Config);
        Assert.NotNull(result.Error);
        Assert.Contains(expected, result.Error);
        Assert.StartsWith(Source, result.Error);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("192.168.255.10")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    public void A_full_address_or_star_is_a_bind_address(string bind)
    {
        var result = Parse($$"""{ "bind_address": "{{bind}}", "store": "memory" }""");
        Assert.Null(result.Error);
        Assert.Equal(bind, result.Config!.BindAddress);
    }

    [Fact]
    public void A_backend_address_without_a_store_setting_falls_back_to_the_backend()
    {
        var result = Parse("""{ "backend_url": "http://127.0.0.1:5290", "key_file": "k" }""");
        Assert.Null(result.Error);
        Assert.Equal(StoreKind.Backend, result.Config!.Store);
        Assert.Contains(result.Notes, n => n.Contains("no store; using \"backend\""));
    }

    [Fact]
    public void Limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""{ "max_peers": 0, "handshake_timeout_ticks": 999999, "leaving_timeout_ticks": -3 }""");
        Assert.Null(result.Error);
        Assert.Equal(new OnlineLimits().Sanitized() with { HandshakeTimeoutTicks = OnlineLimits.MaxHandshakeTimeoutTicks }, result.Config!.Limits);
        Assert.Contains(result.Notes, n => n.Contains("max_peers 0 is out of range; using 32"));
        Assert.Contains(result.Notes, n => n.Contains($"handshake_timeout_ticks 999999 is out of range; using {OnlineLimits.MaxHandshakeTimeoutTicks}"));
        Assert.Contains(result.Notes, n => n.Contains("leaving_timeout_ticks -3 is out of range; using 120"));
    }

    [Fact]
    public void An_unknown_setting_is_noted_and_ignored()
    {
        var result = Parse("""{ "prot": 1 }""");
        Assert.Null(result.Error);
        Assert.Contains(result.Notes, n => n.Contains("unknown setting 'prot'"));
    }
}

public class ServerKeyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ashgate-key-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string KeyFile(string content)
    {
        var path = Path.Combine(_dir, "server.key");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void The_key_is_read_trimmed_and_never_printed()
    {
        const string secret = "s3cr3t-key-value";
        var key = ServerKey.Read(KeyFile($"  {secret}\r\n"), out var error);
        Assert.Null(error);
        Assert.Equal(secret, key!.Value);
        Assert.DoesNotContain(secret, key.ToString());
        Assert.DoesNotContain(secret, $"{key}");
    }

    [Fact]
    public void A_missing_key_file_names_the_path()
    {
        var path = Path.Combine(_dir, "missing.key");
        Assert.Null(ServerKey.Read(path, out var error));
        Assert.Contains(path, error);
    }

    [Theory]
    [InlineData("", "is empty")]
    [InlineData("   \n", "is empty")]
    [InlineData("first-secret\nsecond-secret", "more than one line")]
    public void A_bad_key_file_is_refused_without_its_content(string content, string expected)
    {
        Assert.Null(ServerKey.Read(KeyFile(content), out var error));
        Assert.Contains(expected, error);
        Assert.DoesNotContain("secret", error);
    }

    [Fact]
    public void A_huge_key_file_is_refused()
    {
        Assert.Null(ServerKey.Read(KeyFile(new string('k', ServerKey.MaxFileBytes + 1)), out var error));
        Assert.Contains("larger than", error);
    }
}

public class ClientConfigTests
{
    private const string Source = "user://online.json";

    private const string Timeouts = """ "answer_timeout_ms": 3000, "join_timeout_ms": 45000, "enter_world_budget_ms": 20000, "travel_settle_ms": 30000, "backend_url": "https://backend.example:5277/" """;

    [Fact]
    public void No_file_lists_one_server_on_localhost_on_the_default_port()
    {
        var config = ClientConfigReader.Parse(null, Source, out var notes);
        Assert.Equal([new ServerEntry(ClientConfig.DefaultServerName, "127.0.0.1", OnlinePorts.DefaultTownPort)], config.Servers);
        Assert.Single(notes);
    }

    [Fact]
    public void A_file_is_read()
    {
        var config = ClientConfigReader.Parse(
            $$"""{ "servers": [ { "name": "Home", "address": "192.0.2.10", "port": 25000 }, { "name": "Away", "address": "town.example", "port": 25001 } ], {{Timeouts}} }""",
            Source, out var notes);
        Assert.Equal([new ServerEntry("Home", "192.0.2.10", 25000), new ServerEntry("Away", "town.example", 25001)], config.Servers);
        Assert.Equal((3000, 45000, 20000, 30000, new Uri("https://backend.example:5277/")),
            (config.AnswerTimeoutMs, config.JoinTimeoutMs, config.EnterWorldBudgetMs, config.TravelSettleMs, config.BackendUrl));
        Assert.Empty(notes);
    }

    [Fact]
    public void An_old_file_with_address_and_port_reads_as_a_one_server_list()
    {
        var config = ClientConfigReader.Parse($$"""{ "address": "192.0.2.10", "port": 25000, {{Timeouts}} }""", Source, out var notes);
        Assert.Equal([new ServerEntry(ClientConfig.DefaultServerName, "192.0.2.10", 25000)], config.Servers);
        Assert.Empty(notes);
    }

    [Fact]
    public void The_server_list_wins_over_old_keys_with_a_note()
    {
        var config = ClientConfigReader.Parse("""{ "address": "192.0.2.10", "port": 25000, "servers": [ { "name": "Home", "address": "192.0.2.20", "port": 25002 } ] }""",
            Source, out var notes);
        Assert.Equal([new ServerEntry("Home", "192.0.2.20", 25002)], config.Servers);
        Assert.Contains(notes, n => n.Contains("address and port are ignored, servers is set"));
    }

    [Theory]
    [InlineData("""{ "servers": [] }""", "servers has no usable entry")]
    [InlineData("""{ "servers": {} }""", "servers is not a list")]
    [InlineData("""{ "servers": "192.0.2.10" }""", "servers is not a list")]
    [InlineData("""{ "servers": [ 5, null, { "name": "No address" }, { "address": "two words" }, { "address": "192.0.2.10", "port": 0 }, { "address": "192.0.2.10", "port": "x" } ] }""", "servers has no usable entry")]
    public void An_empty_or_entirely_bad_list_falls_back_to_one_default_server_with_a_note(string json, string expected)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal([ClientConfig.DefaultServer], config.Servers);
        Assert.Contains(notes, n => n.Contains(expected));
    }

    [Fact]
    public void Bad_entries_are_left_out_with_a_note_each_and_the_good_ones_kept_in_order()
    {
        var config = ClientConfigReader.Parse(
            """{ "servers": [ { "name": "A", "address": "192.0.2.1", "port": 1 }, 7, { "name": "B", "address": "" }, { "name": "C", "address": "192.0.2.3", "port": 70000 }, { "name": "D", "address": "192.0.2.4" } ] }""",
            Source, out var notes);
        Assert.Equal([new ServerEntry("A", "192.0.2.1", 1), new ServerEntry("D", "192.0.2.4", OnlinePorts.DefaultTownPort)], config.Servers);
        Assert.Contains(notes, n => n.Contains("servers entry 2 is not an object; left out"));
        Assert.Contains(notes, n => n.Contains("servers entry 3: address is missing or not a host name or IP address; left out"));
        Assert.Contains(notes, n => n.Contains("servers entry 4: port is not a port (1 to 65535); left out"));
        Assert.Contains(notes, n => n.Contains($"servers entry 5: no port; using {OnlinePorts.DefaultTownPort}"));
    }

    [Fact]
    public void Servers_past_the_cap_are_left_out_with_a_note()
    {
        var entries = string.Join(", ", Enumerable.Range(1, ClientConfig.MaxServers + 2).Select(i => $$"""{ "name": "S{{i}}", "address": "192.0.2.{{i}}", "port": 25000 }"""));
        var config = ClientConfigReader.Parse($$"""{ "servers": [ {{entries}} ] }""", Source, out var notes);
        Assert.Equal(ClientConfig.MaxServers, config.Servers.Count);
        Assert.Equal($"S{ClientConfig.MaxServers}", config.Servers[^1].Name);
        Assert.Contains(notes, n => n.Contains($"more than {ClientConfig.MaxServers} entries"));
    }

    [Theory]
    [InlineData("""{ "servers": [ { "address": "192.0.2.1", "port": 1 } ] }""")]
    [InlineData("""{ "servers": [ { "name": "", "address": "192.0.2.1", "port": 1 } ] }""")]
    [InlineData("""{ "servers": [ { "name": " \n\t‏ ", "address": "192.0.2.1", "port": 1 } ] }""")]
    [InlineData("""{ "servers": [ { "name": 5, "address": "192.0.2.1", "port": 1 } ] }""")]
    public void A_server_without_a_usable_name_is_named_by_its_place_with_a_note(string json)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal("Server 1", Assert.Single(config.Servers).Name);
        Assert.Contains(notes, n => n.Contains("servers entry 1: no usable name; using Server 1"));
    }

    [Theory]
    [InlineData("Home\nworld", "Homeworld")]
    [InlineData("  Home  ", "Home")]
    [InlineData("‮Home\u0007", "Home")]
    [InlineData("A name far longer than thirty-two characters", "A name far longer than thirty-tw")]
    [InlineData("1234567890123456789012345678901\U0001F600", "1234567890123456789012345678901")]
    public void Server_names_lose_control_and_format_characters_and_are_capped(string name, string expected)
    {
        Assert.Equal(expected, ClientConfigReader.CleanName(name));
        Assert.True(ClientConfigReader.CleanName(name).Length <= ClientConfig.MaxServerNameLength);
    }

    [Theory]
    [InlineData("""{ }""", "no backend_url; using the game's setting")]
    [InlineData("""{ "backend_url": "ftp://backend.example/" }""", "backend_url is not an absolute http or https address")]
    [InlineData("""{ "backend_url": "https://user:secret@backend.example/" }""", "backend_url is not an absolute http or https address")]
    [InlineData("""{ "backend_url": "https://backend.example/?key=secret" }""", "backend_url is not an absolute http or https address")]
    [InlineData("""{ "backend_url": "relative/path" }""", "backend_url is not an absolute http or https address")]
    [InlineData("""{ "backend_url": 5 }""", "backend_url is not an absolute http or https address")]
    public void A_missing_or_bad_backend_address_leaves_the_games_setting_with_a_note_that_never_quotes_it(string json, string expected)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Null(config.BackendUrl);
        Assert.Contains(notes, n => n.Contains(expected));
        Assert.DoesNotContain(notes, n => n.Contains("secret"));
    }

    [Theory]
    [InlineData("""{ "join_timeout_ms": 999 }""", "join_timeout_ms is not 1000 to 120000 ms")]
    [InlineData("""{ "join_timeout_ms": 120001 }""", "join_timeout_ms is not 1000 to 120000 ms")]
    [InlineData("""{ "join_timeout_ms": "later" }""", "join_timeout_ms is not 1000 to 120000 ms")]
    [InlineData("""{ }""", "no join_timeout_ms; using 30000")]
    public void The_join_timeout_falls_back_with_a_note(string json, string expected)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal(ClientConfig.DefaultJoinTimeoutMs, config.JoinTimeoutMs);
        Assert.Contains(notes, n => n.Contains(expected));
    }

    [Theory]
    [InlineData("""{ }""", 35000, "no enter_world_budget_ms; using 35000")]
    [InlineData("""{ "enter_world_budget_ms": null }""", 35000, "no enter_world_budget_ms; using 35000")]
    [InlineData("""{ "enter_world_budget_ms": "soon" }""", 35000, "enter_world_budget_ms is not a number of ms; using 35000")]
    [InlineData("""{ "enter_world_budget_ms": 999 }""", 1000, "enter_world_budget_ms 999 is not a whole 1000 to 120000 ms; using 1000")]
    [InlineData("""{ "enter_world_budget_ms": -3 }""", 1000, "using 1000")]
    [InlineData("""{ "enter_world_budget_ms": 120001 }""", 120000, "using 120000")]
    [InlineData("""{ "enter_world_budget_ms": 1e12 }""", 120000, "using 120000")]
    [InlineData("""{ "enter_world_budget_ms": 2500.4 }""", 2500, "using 2500")]
    public void The_enter_world_budget_falls_back_or_is_clamped_with_a_note(string json, int expected, string note)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal(expected, config.EnterWorldBudgetMs);
        Assert.Contains(notes, n => n.Contains(note));
    }

    [Fact]
    public void An_enter_world_budget_in_range_is_taken_without_a_note()
    {
        var config = ClientConfigReader.Parse("""{ "enter_world_budget_ms": 1000 }""", Source, out var notes);
        Assert.Equal(1000, config.EnterWorldBudgetMs);
        Assert.DoesNotContain(notes, n => n.Contains("enter_world_budget_ms"));
    }

    [Theory]
    [InlineData("""{ }""", 60000, "no travel_settle_ms; using 60000")]
    [InlineData("""{ "travel_settle_ms": null }""", 60000, "no travel_settle_ms; using 60000")]
    [InlineData("""{ "travel_settle_ms": "soon" }""", 60000, "travel_settle_ms is not 1000 to 600000 ms; using 60000")]
    [InlineData("""{ "travel_settle_ms": 999 }""", 60000, "travel_settle_ms is not 1000 to 600000 ms; using 60000")]
    [InlineData("""{ "travel_settle_ms": 600001 }""", 60000, "travel_settle_ms is not 1000 to 600000 ms; using 60000")]
    public void The_travel_settle_time_falls_back_with_a_note(string json, int expected, string note)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal(expected, config.TravelSettleMs);
        Assert.Contains(notes, n => n.Contains(note));
    }

    [Fact]
    public void A_travel_settle_time_in_range_is_taken_without_a_note()
    {
        var config = ClientConfigReader.Parse("""{ "travel_settle_ms": 1000 }""", Source, out var notes);
        Assert.Equal(1000, config.TravelSettleMs);
        Assert.DoesNotContain(notes, n => n.Contains("travel_settle_ms"));
    }

    [Theory]
    [InlineData("""{ "answer_timeout_ms": 999 }""", "is not 1000 to 120000 ms")]
    [InlineData("""{ "answer_timeout_ms": 120001 }""", "is not 1000 to 120000 ms")]
    [InlineData("""{ "answer_timeout_ms": "soon" }""", "is not 1000 to 120000 ms")]
    [InlineData("""{ }""", "no answer_timeout_ms; using 10000")]
    public void The_answer_timeout_falls_back_with_a_note(string json, string expected)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal(ClientConfig.DefaultAnswerTimeoutMs, config.AnswerTimeoutMs);
        Assert.Contains(notes, n => n.Contains(expected));
    }

    [Theory]
    [InlineData("""{ "address": "", "port": 0 }""")]
    [InlineData("""{ "address": "two words", "port": "x" }""")]
    [InlineData("""{ "address": 5, "port": 65536 }""")]
    [InlineData("""not json""")]
    [InlineData("""[]""")]
    public void Bad_values_fall_back_with_a_note(string json)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal([ClientConfig.DefaultServer], config.Servers);
        Assert.Equal(new ClientConfig() with { Servers = config.Servers }, config);
        Assert.NotEmpty(notes);
    }
}
