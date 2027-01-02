using System;
using System.Collections.Generic;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Hosting;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Sessions;
#if DEBUG
using Ashgate.Online.Testing;
#endif
using Godot;

namespace Ashgate.Online;

public enum ConnectionStatus
{
    Idle,
    Connecting,
    /// <summary>Welcomed by the server.</summary>
    Connected,
    /// <summary>
    /// The server refused the hello (<see cref="ClientConnection.Refusal"/>), turned the connection away before the
    /// welcome (<see cref="ClientConnection.Goodbye"/>: server full, handshake timeout), or refused the join and closed the
    /// connection (<see cref="ClientConnection.JoinResult"/>). Not worth retrying as is.
    /// </summary>
    Refused,
    /// <summary>The server couldn't be reached, or didn't answer the hello in time.</summary>
    Failed,
    /// <summary>A joined connection dropped, or the server said goodbye after the welcome (<see cref="ClientConnection.Goodbye"/>).</summary>
    Lost,
    /// <summary>This client quit.</summary>
    Closed,
}

/// <summary>
/// The client's connection to a server. The <c>OnlineConnection</c> autoload is one, idle until asked to connect (the
/// login screen); scenarios add more. It connects to a server picked from <c>user://online.json</c> (or an address given), sends
/// the hello with this build's versions, and reports connected, refused (with the reason) or lost through
/// <see cref="StatusChanged"/>. It polls its own <see cref="ENetMultiplayerPeer"/> (no <c>SceneMultiplayer</c>), and
/// every packet goes through <see cref="ClientSession"/> with its channel and mode, which refuses anything a server may
/// not send.
/// </summary>
public partial class ClientConnection : Node
{
    public const string ConfigPath = "user://online.json";
    private const string Tag = "[online]";
    private const int ServerId = 1;

    private ENetMultiplayerPeer? _peer;
    private ClientSession? _session;
    private bool _transportUp;
    private bool _serverGone;
    private RefusedPacketLog? _log;

    // Capped like the server's, now that Enter world retries: one line per distinct server data version per window, the
    // window's first with the file digests. Shared by every connection of the process.
    private static readonly DataRefusalWarnings DataWarnings = new(DataWarnWindowTicks);

    /// <summary>How long the client's data refusal warnings stay deduplicated: 10 minutes, in 60 Hz ticks of real time.</summary>
    public const long DataWarnWindowTicks = 10 * 60 * OnlineLimits.TicksPerSecond;

    private void WarnDataRefusal(HelloRefused refused)
    {
        var now = (long)(Time.GetTicksMsec() * OnlineLimits.TicksPerSecond / 1000);
        if (!DataWarnings.ShouldWarn("server", refused.ServerDataVersion, now, out var withDigests)) return;
        // The version this hello carried, which a test override can make differ from the computed one.
        var sent = _helloDataVersion ?? DataVersion.Current;
        var data = withDigests ? DataVersion.Describe(LogText.Clean(sent)) : $"data version {LogText.Clean(sent)} ({DataVersion.FileCount} files)";
        GD.PushWarning($"{Tag} refused for its data; this client's {data}");
    }

    private string? _helloDataVersion;
    private ulong _helloSentMs;
    private long _tick;
    private readonly Dictionary<uint, ulong> _pingSentUs = [];

    public event Action<ConnectionStatus>? StatusChanged;

    /// <summary>Every message the session accepted from the server, in the order it was handed on, except pings it answers.</summary>
    public event Action<IMessage>? MessageReceived;

    /// <summary>A new session began (<see cref="ConnectTo"/>): what the last one sent (chat lines, the party) is over.</summary>
    public event Action? SessionStarted;

    /// <summary>
    /// The same session moved to another server (<see cref="Hop"/>, <see cref="HopTo"/>: between the town and a dungeon): what
    /// belonged to the server left (a trade, an invite, a ready check) is over; the chat log and the party frame stay.
    /// </summary>
    public event Action? Hopped;

    public ConnectionStatus Status { get; private set; } = ConnectionStatus.Idle;

    /// <summary>Why the connection is not up, for the player (placeholder text); empty while idle, connecting or connected.</summary>
    public string StatusText { get; private set; } = "";

    public Welcome? Welcome => _session?.Welcome;

    /// <summary>The local tick (<see cref="LocalTick"/>) the welcome arrived on.</summary>
    public long WelcomeLocalTick { get; private set; }

    /// <summary>This connection's physics ticks since it opened; pings carry it as their sent tick.</summary>
    public long LocalTick => _tick;
    public HelloRefused? Refusal => _session?.Refusal;
    public Disconnect? Goodbye => _session?.Goodbye;
    public long? RoundTripTicks => _session?.LastRoundTripTicks;

    /// <summary>The last matched ping's round trip in real time (scenarios run faster than real time, so ticks can't say it).</summary>
    /// <remarks>
    /// A bot stamps the pong in its test-only <c>Service</c> call (about 1 ms late); a client without Service stamps it at the
    /// tick's poll, so it reads up to a frame (about 16.7 ms) higher on the same link.
    /// </remarks>
    public double? RoundTripMs { get; private set; }

    public long RefusedPackets => _log?.Total ?? 0;

    /// <summary>
    /// The town's answer to this connection's join, or null before it came. A join answer after the join is ignored: the town
    /// keeps the connection for up to <c>TownJoins.MaxExtraJoins</c> extra joins and closes it on the next one. So is an
    /// <see cref="JoinRefusal.AlreadyJoining"/> refusal, which answers an extra join, never the first.
    /// </summary>
    public JoinResultMessage? JoinResult { get; private set; }

    /// <summary>Joins accepted so far on this object, across its sessions and hops: a scene entered on one sends pose reports only on it.</summary>
    public int Joins { get; private set; }

    /// <summary>The pose report numbers, counted again from 1 on each join (each server counts a player's reports from its join).</summary>
    public ReportSequence Reports { get; } = new();

    /// <summary>
    /// The dungeon this connection was last handed to, or null: the town's handoff at a start, or its answer to a join for a character
    /// a dungeon holds (a relogin routed back there), which comes instead of a join result.
    /// </summary>
    public DungeonHandoffMessage? Handoff { get; private set; }

    /// <summary>The player's own item state as the server last sent it, or null.</summary>
    public ItemStateMessage? OwnItems { get; private set; }

    /// <summary>The player's own level, EXP and skill state as the server last sent it, or null.</summary>
    public SkillStateMessage? OwnSkills { get; private set; }

    /// <summary>Where a dungeon put the player that joined it, with its life state; null before it came (a town sends none).</summary>
    public StartPoseMessage? StartPose { get; private set; }

    /// <summary>The longest chat line the town takes, from its chat setup; null before it came.</summary>
    public int? ChatMaxChars { get; private set; }

    /// <summary>
    /// The console commands the town says the player's role may run (its console setup), kept across the hops to a dungeon and
    /// back, since the role holds until the next join; empty before one came, or for a role with none (the console doesn't open).
    /// </summary>
    public IReadOnlyList<string> ConsoleCommands { get; private set; } = [];

    /// <summary>Console setups received on this connection's sessions.</summary>
    public int ConsoleSetups { get; private set; }

    /// <summary>Join answers ignored because this connection had joined already.</summary>
    public int IgnoredJoinAnswers { get; private set; }

    /// <summary>This connection asked its dungeon for Leave run (<see cref="SendLeaveRun"/>) and waits for the goodbye; cleared by the next connect or hop.</summary>
    public bool LeaveRunSent { get; private set; }

    private bool _joinSent;
    private ulong _joinSentMs;

    // A host name being looked up off the main thread before the connect (IP's resolver queue), or -1.
    private int _resolveId = -1;
    private int _resolvePort;

    /// <summary>How long the hello waits for its answer, in real time (<see cref="ClientConfig.AnswerTimeoutMs"/>).</summary>
    public int AnswerTimeoutMs { get; set; } = ClientConfig.DefaultAnswerTimeoutMs;

    /// <summary>How long a join waits for the town's answer, in real time (<see cref="ClientConfig.JoinTimeoutMs"/>).</summary>
    public int JoinTimeoutMs { get; set; } = ClientConfig.DefaultJoinTimeoutMs;

    /// <summary>How long one Enter world press may take, retries included (<see cref="ClientConfig.EnterWorldBudgetMs"/>); read by the login screen at the press.</summary>
    public int EnterWorldBudgetMs { get; set; } = ClientConfig.DefaultEnterWorldBudgetMs;

    /// <summary>How long the player stays in one scene before the travels count their legs afresh (<see cref="ClientConfig.TravelSettleMs"/>).</summary>
    public int TravelSettleMs { get; set; } = ClientConfig.DefaultTravelSettleMs;

#if DEBUG
    /// <summary>
    /// Test only: the server list <see cref="ReadServers"/> gives instead of the file's (a scenario's servers); while it is
    /// set, <see cref="Connect"/> doesn't read the file either, so the timeouts stay as set.
    /// </summary>
    public IReadOnlyList<ServerEntry>? ServersForTest { get; set; }

    /// <summary>Test only: send this protocol version instead of the build's (a refusal check).</summary>
    public ushort? ProtocolVersionOverride { get; set; }

    /// <summary>Test only: send this data version instead of the computed one (a refusal check).</summary>
    public string? DataVersionOverride { get; set; }

    /// <summary>
    /// Test only: delay, jitter and drop on this client's packets, both ways (set before connecting). Applied between
    /// the session and ENet, so ENet itself still sees a clean link.
    /// </summary>
    public NetworkConditions? Conditions { get; set; }

    private ConditionedLink<Held>? _outLink;
    private ConditionedLink<Held>? _inLink;
    private readonly List<Held> _due = [];

    // Read by Service between ticks, stamped with their arrival, and handed to the session on the next tick.
    private readonly List<(Held Packet, ulong ArrivedUs)> _arrived = [];
    private bool _servicing;

    private readonly record struct Held(int From, byte[] Packet, int Channel, PacketDelivery Delivery);

    /// <summary>Test only: unreliable packets that went through <see cref="Conditions"/>, and those it dropped, both ways.</summary>
    public (long Unreliable, long Dropped) ConditionedUnreliable =>
        ((_outLink?.SubmittedUnreliable ?? 0) + (_inLink?.SubmittedUnreliable ?? 0), (_outLink?.Dropped ?? 0) + (_inLink?.Dropped ?? 0));

    /// <summary>
    /// Test only: sends a pose report (unreliable ordered, its own channel) from a connection that hasn't joined the town, for
    /// traffic the drop can act on; the town takes no report from a peer with no player in town.
    /// </summary>
    public bool SendUnreliableProbe()
    {
        if (_session is not { State: ClientState.Joined }) return false;
        var report = new PoseReportMessage(++_probeSequence, new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None),
            new ReportedInput(_tick, 0, 0, 0, Combat.Input.HeldButtons.None, 0, ValueList<ReportedPress>.Empty));
        Send(report);
        return true;
    }

    private uint _probeSequence;

    /// <summary>
    /// Test only: the UDP payload bytes ENet received and sent since the last call (ENet's own headers and acknowledgements
    /// included), or zeros with no connection.
    /// </summary>
    public (double Received, double Sent) TakeTransportBytesForTest() => _peer?.Host is { } host
        ? (host.PopStatistic(ENetConnection.HostStatistic.ReceivedData), host.PopStatistic(ENetConnection.HostStatistic.SentData))
        : (0, 0);

    /// <summary>Test only: sends a pose report whatever the connection's state (a cheating client's report, a report before the join).</summary>
    public void SendPoseReportForTest(PoseReportMessage report) => Send(report);
#endif

    public override void _Ready() => SetPhysicsProcess(false);

    /// <summary>The servers in <see cref="ConfigPath"/> for the server select screen (never empty), with the file's notes on them logged.</summary>
    public IReadOnlyList<ServerEntry> ReadServers()
    {
#if DEBUG
        if (ServersForTest is { } test) return test;
#endif
        var config = ReadConfig(out var notes);
        foreach (var note in notes)
            if (!IsTimeoutNote(note) && !note.Contains(ClientConfigReader.BackendUrl, StringComparison.Ordinal)) GD.Print($"{Tag} {note}");
        return config.Servers;
    }

    /// <summary>Connects to <paramref name="server"/>, with the timeouts read from <see cref="ConfigPath"/> now (or the defaults).</summary>
    public void Connect(ServerEntry server)
    {
#if DEBUG
        if (ServersForTest is not null)
        {
            ConnectTo(server.Address, server.Port);
            return;
        }
#endif
        var config = ReadConfig(out var notes);
        foreach (var note in notes)
            if (IsTimeoutNote(note)) GD.Print($"{Tag} {note}");
        AnswerTimeoutMs = config.AnswerTimeoutMs;
        JoinTimeoutMs = config.JoinTimeoutMs;
        EnterWorldBudgetMs = config.EnterWorldBudgetMs;
        TravelSettleMs = config.TravelSettleMs;
        ConnectTo(server.Address, server.Port);
    }

    private static ClientConfig ReadConfig(out IReadOnlyList<string> notes)
    {
        string? json = null;
        if (FileAccess.FileExists(ConfigPath)) json = FileAccess.GetFileAsString(ConfigPath);
        return ClientConfigReader.Parse(json, ConfigPath, out notes);
    }

    private static bool IsTimeoutNote(string note) =>
        note.Contains(ClientConfigReader.AnswerTimeoutMs, StringComparison.Ordinal) || note.Contains(ClientConfigReader.JoinTimeoutMs, StringComparison.Ordinal)
        || note.Contains(ClientConfigReader.EnterWorldBudgetMs, StringComparison.Ordinal) || note.Contains(ClientConfigReader.TravelSettleMs, StringComparison.Ordinal);

    /// <summary>Connects to <paramref name="address"/>: an IP address at once, a host name once it is looked up off the main thread.</summary>
    public void ConnectTo(string address, int port) => Open(address, port, hop: false);

    /// <summary>As <see cref="ConnectTo"/>, for the same session on another server: raises <see cref="Hopped"/>, not <see cref="SessionStarted"/>.</summary>
    public void HopTo(string address, int port) => Open(address, port, hop: true);

    private void Open(string address, int port, bool hop)
    {
        SendHeldGoodbye();
        Close();
        _tick = 0;
        _log = new RefusedPacketLog(line => GD.Print($"{Tag} {line}"));
        var protocol = OnlineProtocol.Version;
        var data = DataVersion.Current;
#if DEBUG
        protocol = ProtocolVersionOverride ?? protocol;
        data = DataVersionOverride ?? data;
#endif
        _session = new ClientSession(protocol, data, _log);
        _helloDataVersion = data;
        _pingSentUs.Clear();
        RoundTripMs = null;
        JoinResult = null;
        Handoff = null;
        OwnItems = null;
        OwnSkills = null;
        StartPose = null;
        ChatMaxChars = null;
        IgnoredJoinAnswers = 0;
        LeaveRunSent = false;
        _joinSent = false;
        if (!hop) ConsoleCommands = [];
        if (hop) Hopped?.Invoke();
        else SessionStarted?.Invoke();
#if DEBUG
        _arrived.Clear();
        _holdSends = false;
        _heldSends.Clear();
        _outLink = Conditions is { IsNone: false } c ? new ConditionedLink<Held>(c, 1) : null;
        _inLink = Conditions is { IsNone: false } d ? new ConditionedLink<Held>(d, 2) : null;
        if (Conditions is { IsNone: false }) GD.Print($"{Tag} test link conditions: {Conditions}");
#endif
        _helloSentMs = Time.GetTicksMsec();
        if (address.IsValidIPAddress())
        {
            OpenPeer(address, port);
            return;
        }
        // CreateClient would look a name up on the main thread (a frozen screen during DNS).
        _resolveId = IP.ResolveHostnameQueueItem(address, IP.Type.Ipv4);
        _resolvePort = port;
        if (_resolveId < 0)
        {
            GD.Print($"{Tag} can't look up the server's address (the resolver is busy)");
            FailConnect();
            return;
        }
        SetPhysicsProcess(true);
        GD.Print($"{Tag} looking up the server's address");
        SetStatus(ConnectionStatus.Connecting, "");
    }

    private void OpenPeer(string address, int port)
    {
        _peer = new ENetMultiplayerPeer();
        var err = _peer.CreateClient(address, port, MessageCatalog.MaxChannel);
        if (err != Error.Ok)
        {
            GD.Print($"{Tag} can't connect to {address}:{port} ({err})");
            _peer = null;
            FailConnect();
            return;
        }
        _transportUp = false;
        _serverGone = false;
        _peer.PeerConnected += OnPeerConnected;
        _peer.PeerDisconnected += OnPeerDisconnected;
        SetPhysicsProcess(true);
        GD.Print($"{Tag} connecting to {address}:{port}");
        SetStatus(ConnectionStatus.Connecting, "");
    }

    private void FailConnect()
    {
        // Ended, so a later Quit has no goodbye to send and keeps this status.
        _session?.TransportClosed();
        Close();
        SetStatus(ConnectionStatus.Failed, ConnectionText.CouldNotConnect);
    }

    private void PollResolve()
    {
        switch (IP.GetResolveItemStatus(_resolveId))
        {
            case IP.ResolverStatus.Waiting:
                if (Time.GetTicksMsec() - _helloSentMs <= (ulong)AnswerTimeoutMs) return;
                GD.Print($"{Tag} the server's address wasn't found within {AnswerTimeoutMs / 1000} s");
                FailConnect();
                return;
            case IP.ResolverStatus.Done when IP.GetResolveItemAddress(_resolveId) is { Length: > 0 } resolved:
                IP.EraseResolveItem(_resolveId);
                _resolveId = -1;
                OpenPeer(resolved, _resolvePort);
                return;
            default:
                GD.Print($"{Tag} the server's address wasn't found");
                FailConnect();
                return;
        }
    }

    /// <summary>Sends a ping; its round trip shows in <see cref="RoundTripTicks"/> when the pong comes back. False unless connected.</summary>
    public bool SendPing()
    {
        if (_session?.NextPing(_tick) is not { } ping) return false;
        // As many as the session remembers, so a forgotten ping's time goes with it.
        if (_pingSentUs.Count >= ClientSession.MaxPendingPings) _pingSentUs.Remove(System.Linq.Enumerable.Min(_pingSentUs.Keys));
        _pingSentUs[ping.Sequence] = Time.GetTicksUsec();
        Send(ping);
        return true;
    }

    /// <summary>
    /// Asks the town to join as <paramref name="characterId"/>, with the login's session token for its check (never logged: the
    /// message's text hides it). Once per connection; false unless connected and not asked yet.
    /// </summary>
    public bool SendJoin(string sessionToken, Guid characterId)
    {
        if (Status != ConnectionStatus.Connected || _joinSent) return false;
        if (!BackendClient.PlayerTokenClient.IsUsableToken(sessionToken) || characterId == Guid.Empty)
        {
            GD.Print($"{Tag} join not sent: the session token or the character id can't be sent");
            return false;
        }
        _joinSent = true;
        _joinSentMs = Time.GetTicksMsec();
        Send(new JoinTownMessage(sessionToken, characterId));
        GD.Print($"{Tag} asked to join as character {characterId}");
        return true;
    }

    /// <summary>
    /// Asks a dungeon to join as <paramref name="characterId"/> with the token the town handed over (never logged: the message's
    /// text hides it). Once per connection, as <see cref="SendJoin"/>; false unless connected and not asked yet.
    /// </summary>
    public bool SendJoinDungeon(Guid characterId, string token)
    {
        if (Status != ConnectionStatus.Connected || _joinSent) return false;
        if (characterId == Guid.Empty || string.IsNullOrEmpty(token))
        {
            GD.Print($"{Tag} dungeon join not sent: the character id or the token can't be sent");
            return false;
        }
        _joinSent = true;
        _joinSentMs = Time.GetTicksMsec();
        Send(new JoinDungeonMessage(characterId, token));
        GD.Print($"{Tag} asked the dungeon to join as character {characterId}");
        return true;
    }

    /// <summary>
    /// Leaves this server for another (the dungeon's handoff): says goodbye, sends it out at once, and connects to
    /// <paramref name="address"/> with the timeouts as set, in the same session (<see cref="HopTo"/>).
    /// </summary>
    public void Hop(string address, int port)
    {
        Quit(drain: false);
        _peer?.Host?.Flush();
        HopTo(address, port);
    }

    /// <summary>
    /// Sends the player's pose report (unreliable, its own channel), numbered by <see cref="Reports"/>, for a scene entered on join
    /// <paramref name="sceneJoin"/> (<see cref="Joins"/> then); false unless connected and still on that join (a hop's scene left behind sends nothing).
    /// </summary>
    public bool SendPoseReport(int sceneJoin, PresencePose pose, ReportedInput input)
    {
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true } || Reports.Next(Joins, sceneJoin) is not { } sequence) return false;
        Send(new PoseReportMessage(sequence, pose, input));
        return true;
    }

    /// <summary>
    /// Sends the player's dungeon report (unreliable, the pose reports' channel) for a scene entered on join <paramref name="sceneJoin"/>;
    /// false unless connected and still on that join.
    /// </summary>
    public bool SendPlayerReport(int sceneJoin, PlayerReportMessage report)
    {
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true } || Joins != sceneJoin) return false;
        Send(report);
        return true;
    }

    /// <summary>Sends a dungeon report built by the caller (a scenario's bots); false unless connected and joined.</summary>
    public bool SendPlayerReport(PlayerReportMessage report)
    {
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return false;
        Send(report);
        return true;
    }

    /// <summary>Sends a pose report numbered by the caller (a scenario's bots); false unless connected and joined.</summary>
    public bool SendPoseReport(PoseReportMessage report)
    {
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return false;
        Send(report);
        return true;
    }

    private uint _requestSequence;

    /// <summary>
    /// Sends an item or skill request to the town this connection joined; its sequence (the result answers it), or null
    /// when not connected and joined.
    /// </summary>
    public uint? SendRequest(PlayerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return null;
        var sequence = ++_requestSequence;
        Send(new PlayerRequestMessage(sequence, request));
        return sequence;
    }

    private uint _consoleSequence;

    /// <summary>
    /// Sends a console line to the server this connection joined, which checks the role it holds and answers with a
    /// <see cref="ConsoleResultMessage"/> carrying the returned sequence; null unless connected and joined.
    /// </summary>
    public uint? SendConsole(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return null;
        var sequence = ++_consoleSequence;
        Send(new ConsoleSendMessage(sequence, line));
        return sequence;
    }

    /// <summary>Sends a chat line to the town this connection joined (its own reliable channel); false unless connected and joined.</summary>
    public bool SendChat(Chat.ChatChannel channel, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return false;
        Send(new ChatSendMessage(channel, text));
        return true;
    }

    /// <summary>Asks the dungeon this connection joined to send the player back to town (Leave run); false unless connected and joined.</summary>
    public bool SendLeaveRun()
    {
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return false;
        Send(new LeaveRunMessage());
        LeaveRunSent = true;
        GD.Print($"{Tag} asked the dungeon to leave the run");
        return true;
    }

    /// <summary>Asks <paramref name="name"/> to trade (the town runs it as <c>/trade name</c>); false unless connected and joined.</summary>
    public bool SendTradeRequest(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return false;
        Send(new TradeRequestMessage(name));
        return true;
    }

    /// <summary>Answers the trade request from <paramref name="fromName"/>; false unless connected and joined.</summary>
    public bool SendTradeAnswer(string fromName, bool accept)
    {
        ArgumentNullException.ThrowIfNull(fromName);
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return false;
        Send(new TradeAnswerMessage(fromName, accept));
        return true;
    }

    /// <summary>
    /// An action in the player's open trade (<paramref name="itemId"/> for an offer or a withdraw, else 0; <paramref name="revision"/>
    /// the offer revision of the view acted on); false unless connected and joined.
    /// </summary>
    public bool SendTradeAction(TradeAction action, long itemId = 0, int revision = 0)
    {
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return false;
        Send(new TradeActionMessage(action, itemId, revision));
        return true;
    }

    private uint _partySequence;

    /// <summary>
    /// Sends a party command (the invite prompt's accept or decline) to the town this connection joined; its sequence (the result
    /// answers it), or null when not connected and joined.
    /// </summary>
    public uint? SendPartyCommand(PartyCommand command, long target)
    {
        if (Status != ConnectionStatus.Connected || JoinResult is not { Joined: true }) return null;
        var sequence = ++_partySequence;
        Send(new PartyCommandMessage(sequence, command, target));
        return sequence;
    }

    /// <summary>
    /// Says goodbye and closes once it is out. Under test conditions the disconnect waits until the out-link sent everything it
    /// holds, so the goodbye arrives as late as the link delays it; the node keeps polling until then.
    /// </summary>
    public void Quit() => Quit(drain: true);

    /// <summary>As <see cref="Quit()"/>; with <paramref name="drain"/> false the test link lets everything go at once (a hop or an exit can't wait).</summary>
    private void Quit(bool drain)
    {
        if (_session?.Quit() is not { } bye) return;
        if (_transportUp)
        {
            Send(bye);
            if (drain) CloseAfterSent();
            else
            {
#if DEBUG
                ReleaseOut(all: true);
#endif
                DisconnectLater();
            }
        }
        // Before ENet connects there is no one to say goodbye to; closing now keeps a late connect from joining.
        else Close();
        SetStatus(ConnectionStatus.Closed, ConnectionText.Goodbye(bye));
    }

    // Set while a disconnect waits for the test link to send what it holds (see CloseAfterSent).
    private bool _disconnectWhenSent;

    /// <summary>Disconnects after the queued packets; under test conditions, once the out-link holds nothing more.</summary>
    private void CloseAfterSent()
    {
#if DEBUG
        if (_outLink is { Held: > 0 })
        {
            _disconnectWhenSent = true;
            return;
        }
#endif
        DisconnectLater();
    }

    /// <summary>A quit's goodbye the test link still holds goes out at once (the connection is about to close or be replaced).</summary>
    private void SendHeldGoodbye()
    {
        if (!_disconnectWhenSent) return;
        _disconnectWhenSent = false;
#if DEBUG
        ReleaseOut(all: true);
#endif
        DisconnectLater();
    }

    /// <summary>The ENet peer is still open (a quit's goodbye may still be on its way out); false once it closed.</summary>
    public bool TransportOpen => _peer is not null;

#if DEBUG
    /// <summary>
    /// Test only: sends what is due and polls between two ticks (a paced bot calls it while it waits for its next
    /// frame), so the test conditions' delay isn't rounded up to whole frames. What arrives is stamped with its arrival
    /// time (for <see cref="RoundTripMs"/>) and handed to the session on the next tick, as a real client reads it.
    /// Disconnects wait for the next tick too.
    /// </summary>
    public void Service()
    {
        if (_peer is null || _session is null || _serverGone || HoldForTest) return;
        _servicing = true;
        try
        {
            Exchange();
        }
        finally
        {
            _servicing = false;
        }
    }

    /// <summary>Test only: sends a join even when one was sent (the town refuses a second join on a joined connection).</summary>
    public void SendJoinAgainForTest(string sessionToken, Guid characterId) => Send(new JoinTownMessage(sessionToken, characterId));

    /// <summary>
    /// Test only: while true the connection neither polls nor hands on anything, as a client whose reads stall (ENet acknowledges
    /// nothing meanwhile); what arrived is read once it is false again.
    /// </summary>
    public bool HoldForTest { get; set; }

    /// <summary>
    /// Test only: while true, every packet this client sends is held back, as a stalled link holds it (the client itself ticks on);
    /// set false, they go out at once, in order, through <see cref="Conditions"/> if set.
    /// </summary>
    public bool HoldSendsForTest
    {
        get => _holdSends;
        set
        {
            _holdSends = value;
            if (value) return;
            var held = _heldSends.ToArray();
            _heldSends.Clear();
            foreach (var h in held) Put(h.Packet, h.Delivery, h.Channel);
        }
    }

    private bool _holdSends;
    private readonly List<Held> _heldSends = [];

    /// <summary>Test only: closes the transport under the client, as a socket error does (no disconnect signal).</summary>
    public void CloseTransportForTest() => _peer?.Close();

    private void HandOnArrived()
    {
        if (_arrived.Count == 0) return;
        // Copied: a handler may quit or reconnect, which clears the list.
        var arrived = _arrived.ToArray();
        _arrived.Clear();
        SessionPackets.HandOn(arrived, () => _session, a => OnPacket(a.Packet.From, a.Packet.Packet, a.Packet.Channel, a.Packet.Delivery, a.ArrivedUs));
    }
#endif

    public override void _PhysicsProcess(double delta)
    {
        if (_resolveId >= 0)
        {
            PollResolve();
            return;
        }
        if (_peer is null || _session is null) return;
#if DEBUG
        if (HoldForTest) return;
#endif
        _tick++;
#if DEBUG
        HandOnArrived();
        if (_peer is null) return;
#endif
        Exchange();
        if (_peer is null) return;
        // A socket error closes the peer without the disconnect signal, so a closed peer after the connect is a loss too.
        if (_serverGone || (_transportUp && _peer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Disconnected)) OnServerDisconnected();
        // A connect that fails emits no signal: ENet just closes, so the status says it.
        else if (!_transportUp && _peer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Disconnected) OnConnectionFailed();
        if (_peer is null) return;
        _log!.Flush(_tick);
        if (Status == ConnectionStatus.Connecting && Time.GetTicksMsec() - _helloSentMs > (ulong)AnswerTimeoutMs)
        {
            GD.Print($"{Tag} no answer from the server within {AnswerTimeoutMs / 1000} s");
            _session.TransportClosed();
            Close();
            SetStatus(ConnectionStatus.Failed, ConnectionText.CouldNotConnect);
        }
        // A joined answer without the player's item or skill state is no answer: the game can't show the town without both. A handoff
        // answers a join too (routed to the dungeon holding the character).
        else if (Status == ConnectionStatus.Connected && _joinSent && Handoff is null && (JoinResult is null || (JoinResult.Joined && (OwnItems is null || OwnSkills is null)))
                 && Time.GetTicksMsec() - _joinSentMs > (ulong)JoinTimeoutMs)
        {
            GD.Print($"{Tag} no full answer to the join within {JoinTimeoutMs / 1000} s (answer {JoinResult is not null}, items {OwnItems is not null}, skills {OwnSkills is not null})");
            if (_session.Quit() is { } bye && _transportUp)
            {
                Send(bye);
                CloseAfterSent();
            }
            else Close();
            SetStatus(ConnectionStatus.Failed, ConnectionText.JoinNoAnswer);
        }
    }

    /// <summary>Sends what is due, polls ENet and hands on the packets that arrived (and, under test conditions, those now due).</summary>
    private void Exchange()
    {
#if DEBUG
        // What the test link now releases goes out at once: every send flushes ENet.
        ReleaseOut(all: false);
        if (_disconnectWhenSent && _outLink is not { Held: > 0 })
        {
            _disconnectWhenSent = false;
            DisconnectLater();
        }
#endif
        // ENet closes the peer on a drop or a failed connect, and polling a closed peer logs an engine error; a bot's
        // Service can poll again before the next tick handles the close.
        if (_peer!.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Disconnected) _peer.Poll();
        // Packets this poll stored are read now; on a drop, ENet and the peer's close discard what arrived with it, so a
        // goodbye arrives only if the server closed with disconnect-later. A handler that reconnects ends the old peer's batch.
        var session = _session;
        while (_peer is not null && ReferenceEquals(_session, session) && _peer.GetAvailablePacketCount() > 0)
        {
            var from = _peer.GetPacketPeer();
            var channel = _peer.GetPacketChannel();
            var delivery = EnetTransport.ToDelivery(_peer.GetPacketMode());
            var packet = _peer.GetPacket();
#if DEBUG
            if (_inLink is not null)
            {
                _inLink.Submit(new Held(from, packet, channel, delivery), delivery, channel, (long)Time.GetTicksUsec());
                continue;
            }
            if (_servicing)
            {
                _arrived.Add((new Held(from, packet, channel, delivery), Time.GetTicksUsec()));
                continue;
            }
#endif
            OnPacket(from, packet, channel, delivery, Time.GetTicksUsec());
        }
#if DEBUG
        // Once the server is gone, what the test conditions still hold is handed on at once, so its goodbye isn't lost.
        ReleaseIn(all: _serverGone);
#endif
    }

    public override void _ExitTree()
    {
        Quit(drain: false);
        SendHeldGoodbye();
        // The goodbye goes out now; the peer is closed right after.
        _peer?.Host?.Flush();
        Close();
    }

    private void OnPeerConnected(long id)
    {
        if (id != ServerId || _session is not { State: ClientState.Connecting } || _peer is null) return;
        _transportUp = true;
        var hello = MessageCatalog.Protocol.Find((byte)MessageKind.Hello)!;
        Put(_session.HelloPacket, hello.Delivery, hello.Channel);
    }

    private void OnPeerDisconnected(long id)
    {
        if (id == ServerId) _serverGone = true;
    }

    private void OnConnectionFailed()
    {
        _session?.TransportClosed();
        Close();
        // Defensive: a quit closes the peer at once, so no failure should follow it; if one does, it isn't shown.
        if (Status == ConnectionStatus.Closed) return;
        GD.Print($"{Tag} the server could not be reached");
        SetStatus(ConnectionStatus.Failed, ConnectionText.CouldNotConnect);
    }

    private void OnServerDisconnected()
    {
        _session?.TransportClosed();
        var state = _session?.State;
        Close();
        // A refusal or goodbye already set the status; a drop without either is a loss, unless the town refused the join and
        // closed the connection quietly.
        if (state != ClientState.Lost) return;
        if (JoinResult is { Joined: false } refused) SetStatus(ConnectionStatus.Refused, ConnectionText.JoinRefused(refused.Refusal));
        else SetStatus(ConnectionStatus.Lost, ConnectionText.Lost);
    }

    private void OnPacket(int id, byte[] packet, int channel, PacketDelivery delivery, ulong arrivedUs)
    {
        if (_session is null || id != ServerId) return;
        var outcome = _session.Receive(packet, channel, delivery, _tick);
        if (outcome.Reply is { } reply) Send(reply);
        switch (outcome.Message)
        {
            case Welcome welcome:
                WelcomeLocalTick = _tick;
                GD.Print($"{Tag} welcomed as peer {welcome.PeerId}");
                SetStatus(ConnectionStatus.Connected, "");
                break;
            case HelloRefused refused:
                GD.Print($"{Tag} refused: {refused.Reason} (server protocol {refused.ServerProtocolVersion}, data {LogText.Clean(refused.ServerDataVersion)})");
                if (refused.Reason == HandshakeRefusal.DataVersion) WarnDataRefusal(refused);
                SetStatus(ConnectionStatus.Refused, ConnectionText.Refused(refused));
                break;
            case Disconnect bye:
                GD.Print($"{Tag} the server said goodbye: {bye.Reason} {LogText.Clean(bye.Detail)}");
                // Before the welcome the goodbye turns this client away (the session says refused); after it, the connection is lost.
                SetStatus(_session.State == ClientState.Refused ? ConnectionStatus.Refused : ConnectionStatus.Lost, ConnectionText.Goodbye(bye));
                break;
            case Pong pong when _pingSentUs.Remove(pong.Sequence, out var sentUs):
                RoundTripMs = (arrivedUs - sentUs) / 1000.0;
                break;
            case JoinResultMessage result when JoinResult is { Joined: true } || result.Refusal == JoinRefusal.AlreadyJoining:
                // An extra join is refused; the first join goes on unless the extra joins closed the connection.
                GD.Print($"{Tag} join answer {result.Refusal} ignored: {(JoinResult is { Joined: true } ? "this connection already joined" : "it answers an extra join")}");
                IgnoredJoinAnswers++;
                return;
            case JoinResultMessage result:
                JoinResult = result;
                if (result.Joined) Joins++;
                GD.Print(result.Joined
                    ? $"{Tag} joined as player {result.PlayerId} (character {result.CharacterId})"
                    : $"{Tag} join refused: {result.Refusal}");
                break;
            case ItemStateMessage items:
                OwnItems = items;
                break;
            case SkillStateMessage skills:
                OwnSkills = skills;
                break;
            case StartPoseMessage start:
                StartPose = start;
                break;
            case ChatSetupMessage setup:
                ChatMaxChars = setup.MaxMessageChars;
                break;
            case DungeonHandoffMessage handoff:
                Handoff = handoff;
                break;
            case ConsoleSetupMessage console:
                ConsoleCommands = [.. console.Commands];
                ConsoleSetups++;
                break;
        }
        if (outcome.Message is { } accepted) MessageReceived?.Invoke(accepted);
        if (outcome.Close) DisconnectLater();
    }

    private void Send(IMessage message)
    {
        if (_peer?.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected) return;
        if (!EnetTransport.TryEncode(message, out var bytes, out var type, out var refusal))
        {
            GD.PushError($"{Tag} could not encode {message.Kind}: {refusal}");
            return;
        }
        Put(bytes, type.Delivery, type.Channel);
    }

    private void Put(byte[] packet, PacketDelivery delivery, int channel)
    {
#if DEBUG
        if (_holdSends)
        {
            _heldSends.Add(new Held(ServerId, packet, channel, delivery));
            return;
        }
        if (_outLink is not null)
        {
            _outLink.Submit(new Held(ServerId, packet, channel, delivery), delivery, channel, (long)Time.GetTicksUsec());
            return;
        }
#endif
        PutNow(packet, delivery, channel);
    }

    private void PutNow(byte[] packet, PacketDelivery delivery, int channel)
    {
        // A packet the test link held past a silent close has no one to go to (sending on a closed peer logs an error).
        if (_peer is not { } peer || peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected) return;
        peer.SetTargetPeer(ServerId);
        EnetTransport.Put(peer, packet, delivery, channel);
    }

#if DEBUG
    private void ReleaseOut(bool all)
    {
        if (_outLink is null) return;
        _due.Clear();
        if (all) _outLink.TakeAll(_due);
        else _outLink.TakeDue((long)Time.GetTicksUsec(), _due);
        // A packet whose connection closed while it was held is gone, as it would be on a real link.
        foreach (var h in _due)
            if (_peer?.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected) PutNow(h.Packet, h.Delivery, h.Channel);
    }

    private void ReleaseIn(bool all)
    {
        if (_inLink is null) return;
        _due.Clear();
        if (all) _inLink.TakeAll(_due);
        else _inLink.TakeDue((long)Time.GetTicksUsec(), _due);
        var now = Time.GetTicksUsec();
        // Copied: a status handler may quit, and a reconnect would reuse the list.
        var due = _due.ToArray();
        if (_servicing)
        {
            foreach (var h in due) _arrived.Add((h, now));
            return;
        }
        SessionPackets.HandOn(due, () => _session, h => OnPacket(h.From, h.Packet, h.Channel, h.Delivery, now));
    }
#endif

    private void DisconnectLater()
    {
        if (_peer?.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected && _peer.GetPeer(ServerId) is { } server)
            server.PeerDisconnectLater();
    }

    private void Close()
    {
        _disconnectWhenSent = false;
        SetPhysicsProcess(false);
        if (_resolveId >= 0)
        {
            IP.EraseResolveItem(_resolveId);
            _resolveId = -1;
        }
        if (_peer is not null)
        {
            _peer.PeerConnected -= OnPeerConnected;
            _peer.PeerDisconnected -= OnPeerDisconnected;
            _peer.Close();
            _peer = null;
        }
    }

    private void SetStatus(ConnectionStatus status, string text)
    {
        if (Status == status && StatusText == text) return;
        Status = status;
        StatusText = text;
        StatusChanged?.Invoke(status);
    }
}
