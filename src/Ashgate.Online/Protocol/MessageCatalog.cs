namespace Ashgate.Online.Protocol;

/// <summary>Fixed message kind ids. An id is never reused for another message, even after its message is retired.</summary>
public enum MessageKind : byte
{
    Hello = 1,
    Welcome = 2,
    HelloRefused = 3,
    Ping = 4,
    Pong = 5,
    Disconnect = 6,
    PlayerRequest = 7,
    RequestResult = 8,
    ItemState = 9,
    SkillState = 10,
    JoinTown = 11,
    JoinResult = 12,
    DungeonHandoff = 13,
    JoinDungeon = 14,
    LeaveRun = 15,
    StartPose = 16,
    // Chat uses 20 to 29.
    ChatSend = 20,
    ChatLine = 21,
    ChatRefused = 22,
    ChatSetup = 23,
    // Parties use 30 to 39.
    PartyCommand = 30,
    PartyCommandResult = 31,
    PartyInvite = 32,
    PartyState = 33,
    PartyNotice = 34,
    PartyCountdown = 35,

    // The control link between the town and its dungeon processes (ids 40 to 69); only ControlLink.Catalog reads them.
    LinkHello = 40,
    Roster = 41,
    InstanceReady = 42,
    TokenRequest = 43,
    TokenIssued = 44,
    PlayerSaved = 45,
    PlayerLeft = 46,
    RunEnded = 47,
    MuteChanged = 48,
    IdRange = 49,
    PartyChatLine = 50,
    DropPlayer = 51,
    ShuttingDown = 52,
    StoreCall = 53,
    StoreAnswer = 54,
    DungeonPartyCommand = 55,
    DungeonSystemLine = 56,
    PlayerConnection = 57,
    PartyMemberLeft = 60,
    IdRangeRequest = 61,
    LinkRelink = 66,
    LinkRelinked = 67,
    // Trading uses 70 to 79.
    TradeRequest = 70,
    TradeAsked = 71,
    TradeAnswer = 72,
    TradeAction = 73,
    TradeView = 74,
    TradeRefused = 75,
    TradeEnded = 76,
    TradeWithdrawn = 77,
    // Town presence uses 80 to 89.
    PoseReport = 80,
    TownSnapshot = 81,
    PlayerShown = 82,
    PlayerHidden = 83,
    // The role-gated console uses 90 to 99.
    ConsoleSetup = 90,
    ConsoleSend = 91,
    ConsoleResult = 92,
    // Players in a dungeon use 100 to 109.
    PlayerReport = 100,
    ForcedState = 101,
    // Rooms and enemies in a dungeon use 110 to 129.
    RoomState = 110,
    EnemySpawned = 111,
    EnemySnapshot = 112,
    TelegraphStarted = 113,
    TelegraphEnded = 114,
    EnemyProjectile = 115,
    EnemyDied = 116,
    // Hits on enemies in a dungeon use 130 to 139.
    HitClaim = 130,
    ActivationClosed = 131,
    HitEvents = 132,
    ClaimsRefused = 133,
    // Hits on players, HP, deaths and revives in a dungeon use 140 to 149.
    PlayerHits = 140,
    PlayerVitals = 141,
    ReviveRequest = 142,
    ReviveRefused = 143,
    // Skills, MP and Wrath in a dungeon use 150 to 159.
    SkillRefused = 150,
    SkillResources = 151,
    // Loot in a dungeon uses 160 to 169.
    PickUp = 160,
    PickUpResult = 161,
    DropsLanded = 162,
    DropsChanged = 163,
}

/// <summary>An engine-free message record that the codec can send.</summary>
public interface IMessage
{
    MessageKind Kind { get; }

    /// <summary>Writes the payload (without the kind byte).</summary>
    void Write(PacketWriter w);
}

/// <summary>Who may send a message kind.</summary>
public enum MessageDirection
{
    ClientToServer,
    ServerToClient,
    Both,
}

/// <summary>How the transport carries a packet (the engine-free copy of ENet's three transfer modes).</summary>
public enum PacketDelivery
{
    Reliable,
    UnreliableOrdered,
    Unreliable,
}

/// <summary>
/// One message kind: its id, its size limit (the whole packet, kind byte included), who may send it, its reader
/// (which returns null after recording why on the reader), and the delivery and channel it always travels on.
/// </summary>
public sealed record MessageType(
    MessageKind Kind,
    int MaxBytes,
    MessageDirection Direction,
    Func<PacketReader, IMessage?> Read,
    PacketDelivery Delivery = PacketDelivery.Reliable,
    int Channel = 0)
{
    public bool ClientMaySend => Direction != MessageDirection.ServerToClient;

    public bool ServerMaySend => Direction != MessageDirection.ClientToServer;

    /// <summary>True when a packet of this kind arrived the way it is always sent.</summary>
    public bool ArrivedAsSent(int channel, PacketDelivery delivery) => channel == Channel && delivery == Delivery;
}

/// <summary>The message kinds a build knows, by id.</summary>
public sealed class MessageCatalog
{
    /// <summary>
    /// No kind may allow more. Sized for the largest player state a client is ever sent (500 bag slots,
    /// 32 equipment slots, 100 rune slots and a chest count: about 52 KB, see the codec tests).
    /// </summary>
    public const int MaxPacketBytes = 64 * 1024;

    /// <summary>The highest channel a kind may use (the server opens this many channels past channel 0).</summary>
    public const int MaxChannel = 7;

    private readonly MessageType?[] _byId = new MessageType?[256];

    public MessageCatalog(IEnumerable<MessageType> types)
    {
        foreach (var t in types)
        {
            if (t.MaxBytes < 1 || t.MaxBytes > MaxPacketBytes)
                throw new ArgumentException($"Message kind {t.Kind} has size limit {t.MaxBytes}, outside 1..{MaxPacketBytes}.", nameof(types));
            if (t.Channel < 0 || t.Channel > MaxChannel)
                throw new ArgumentException($"Message kind {t.Kind} has channel {t.Channel}, outside 0..{MaxChannel}.", nameof(types));
            if (!Enum.IsDefined(t.Delivery))
                throw new ArgumentException($"Message kind {t.Kind} has an undefined delivery {t.Delivery}.", nameof(types));
            if (_byId[(byte)t.Kind] is not null)
                throw new ArgumentException($"Message kind id {(byte)t.Kind} is listed twice.", nameof(types));
            _byId[(byte)t.Kind] = t;
        }
    }

    /// <summary>The kinds of this protocol version.</summary>
    public static MessageCatalog Protocol { get; } = new(
    [
        new MessageType(MessageKind.Hello, Hello.MaxBytes, MessageDirection.ClientToServer, Hello.Read),
        new MessageType(MessageKind.Welcome, Welcome.MaxBytes, MessageDirection.ServerToClient, Welcome.Read),
        new MessageType(MessageKind.HelloRefused, HelloRefused.MaxBytes, MessageDirection.ServerToClient, HelloRefused.Read),
        new MessageType(MessageKind.Ping, Ping.MaxBytes, MessageDirection.Both, Ping.Read),
        new MessageType(MessageKind.Pong, Pong.MaxBytes, MessageDirection.Both, Pong.Read),
        new MessageType(MessageKind.Disconnect, Disconnect.MaxBytes, MessageDirection.Both, Disconnect.Read),
        new MessageType(MessageKind.PlayerRequest, PlayerRequestMessage.MaxBytes, MessageDirection.ClientToServer, PlayerRequestMessage.Read),
        new MessageType(MessageKind.RequestResult, RequestResultMessage.MaxBytes, MessageDirection.ServerToClient, RequestResultMessage.Read),
        new MessageType(MessageKind.ItemState, ItemStateMessage.MaxBytes, MessageDirection.ServerToClient, ItemStateMessage.Read),
        new MessageType(MessageKind.SkillState, SkillStateMessage.MaxBytes, MessageDirection.ServerToClient, SkillStateMessage.Read),
        new MessageType(MessageKind.JoinTown, JoinTownMessage.MaxBytes, MessageDirection.ClientToServer, JoinTownMessage.Read),
        new MessageType(MessageKind.JoinResult, JoinResultMessage.MaxBytes, MessageDirection.ServerToClient, JoinResultMessage.Read),
        new MessageType(MessageKind.DungeonHandoff, DungeonHandoffMessage.MaxBytes, MessageDirection.ServerToClient, DungeonHandoffMessage.Read),
        new MessageType(MessageKind.JoinDungeon, JoinDungeonMessage.MaxBytes, MessageDirection.ClientToServer, JoinDungeonMessage.Read),
        new MessageType(MessageKind.LeaveRun, LeaveRunMessage.MaxBytes, MessageDirection.ClientToServer, LeaveRunMessage.Read),
        new MessageType(MessageKind.StartPose, StartPoseMessage.MaxBytes, MessageDirection.ServerToClient, StartPoseMessage.Read),
        // Chat has its own reliable channel, so a line never queues behind an item or skill state on channel 0.
        new MessageType(MessageKind.ChatSend, ChatSendMessage.MaxBytes, MessageDirection.ClientToServer, ChatSendMessage.Read,
            PacketDelivery.Reliable, ChatWire.Channel),
        new MessageType(MessageKind.ChatLine, ChatLineMessage.MaxBytes, MessageDirection.ServerToClient, ChatLineMessage.Read,
            PacketDelivery.Reliable, ChatWire.Channel),
        new MessageType(MessageKind.ChatRefused, ChatRefusedMessage.MaxBytes, MessageDirection.ServerToClient, ChatRefusedMessage.Read,
            PacketDelivery.Reliable, ChatWire.Channel),
        new MessageType(MessageKind.ChatSetup, ChatSetupMessage.MaxBytes, MessageDirection.ServerToClient, ChatSetupMessage.Read,
            PacketDelivery.Reliable, ChatWire.Channel),
        new MessageType(MessageKind.PartyCommand, PartyCommandMessage.MaxBytes, MessageDirection.ClientToServer, PartyCommandMessage.Read),
        new MessageType(MessageKind.PartyCommandResult, PartyCommandResultMessage.MaxBytes, MessageDirection.ServerToClient, PartyCommandResultMessage.Read),
        new MessageType(MessageKind.PartyInvite, PartyInviteMessage.MaxBytes, MessageDirection.ServerToClient, PartyInviteMessage.Read),
        new MessageType(MessageKind.PartyState, PartyStateMessage.MaxBytes, MessageDirection.ServerToClient, PartyStateMessage.Read),
        new MessageType(MessageKind.PartyNotice, PartyNoticeMessage.MaxBytes, MessageDirection.ServerToClient, PartyNoticeMessage.Read),
        new MessageType(MessageKind.PartyCountdown, PartyCountdownMessage.MaxBytes, MessageDirection.ServerToClient, PartyCountdownMessage.Read),
        new MessageType(MessageKind.TradeRequest, TradeRequestMessage.MaxBytes, MessageDirection.ClientToServer, TradeRequestMessage.Read),
        new MessageType(MessageKind.TradeAsked, TradeAskedMessage.MaxBytes, MessageDirection.ServerToClient, TradeAskedMessage.Read),
        new MessageType(MessageKind.TradeAnswer, TradeAnswerMessage.MaxBytes, MessageDirection.ClientToServer, TradeAnswerMessage.Read),
        new MessageType(MessageKind.TradeAction, TradeActionMessage.MaxBytes, MessageDirection.ClientToServer, TradeActionMessage.Read),
        new MessageType(MessageKind.TradeView, TradeViewMessage.MaxBytes, MessageDirection.ServerToClient, TradeViewMessage.Read),
        new MessageType(MessageKind.TradeRefused, TradeRefusedMessage.MaxBytes, MessageDirection.ServerToClient, TradeRefusedMessage.Read),
        new MessageType(MessageKind.TradeEnded, TradeEndedMessage.MaxBytes, MessageDirection.ServerToClient, TradeEndedMessage.Read),
        new MessageType(MessageKind.TradeWithdrawn, TradeWithdrawnMessage.MaxBytes, MessageDirection.ServerToClient, TradeWithdrawnMessage.Read),
        // A newer pose or snapshot replaces an older one, so neither is resent; each has its own channel.
        new MessageType(MessageKind.PoseReport, PoseReportMessage.MaxBytes, MessageDirection.ClientToServer, PoseReportMessage.Read,
            PacketDelivery.UnreliableOrdered, PresenceChannels.Reports),
        new MessageType(MessageKind.TownSnapshot, TownSnapshotMessage.MaxBytes, MessageDirection.ServerToClient, TownSnapshotMessage.Read,
            PacketDelivery.UnreliableOrdered, PresenceChannels.Snapshots),
        new MessageType(MessageKind.PlayerShown, PlayerShownMessage.MaxBytes, MessageDirection.ServerToClient, PlayerShownMessage.Read),
        new MessageType(MessageKind.PlayerHidden, PlayerHiddenMessage.MaxBytes, MessageDirection.ServerToClient, PlayerHiddenMessage.Read),
        // Channel 0, so an answer comes after the item and skill state its command changed.
        new MessageType(MessageKind.ConsoleSetup, ConsoleSetupMessage.MaxBytes, MessageDirection.ServerToClient, ConsoleSetupMessage.Read),
        new MessageType(MessageKind.ConsoleSend, ConsoleSendMessage.MaxBytes, MessageDirection.ClientToServer, ConsoleSendMessage.Read),
        new MessageType(MessageKind.ConsoleResult, ConsoleResultMessage.MaxBytes, MessageDirection.ServerToClient, ConsoleResultMessage.Read),
        // A dungeon report replaces the last, like the town's; a forced state is reliable, since the owner must apply every one.
        new MessageType(MessageKind.PlayerReport, PlayerReportMessage.MaxBytes, MessageDirection.ClientToServer, PlayerReportMessage.Read,
            PacketDelivery.UnreliableOrdered, PresenceChannels.Reports),
        new MessageType(MessageKind.ForcedState, ForcedStateMessage.MaxBytes, MessageDirection.ServerToClient, ForcedStateMessage.Read),
        // Every room and enemy event is reliable, as a client must see each spawn, telegraph and death; only snapshots replace each other.
        new MessageType(MessageKind.RoomState, RoomStateMessage.MaxBytes, MessageDirection.ServerToClient, RoomStateMessage.Read),
        new MessageType(MessageKind.EnemySpawned, EnemySpawnedMessage.MaxBytes, MessageDirection.ServerToClient, EnemySpawnedMessage.Read),
        new MessageType(MessageKind.EnemySnapshot, EnemySnapshotMessage.MaxBytes, MessageDirection.ServerToClient, EnemySnapshotMessage.Read,
            PacketDelivery.UnreliableOrdered, RoomWire.SnapshotChannel),
        new MessageType(MessageKind.TelegraphStarted, TelegraphStartedMessage.MaxBytes, MessageDirection.ServerToClient, TelegraphStartedMessage.Read),
        new MessageType(MessageKind.TelegraphEnded, TelegraphEndedMessage.MaxBytes, MessageDirection.ServerToClient, TelegraphEndedMessage.Read),
        new MessageType(MessageKind.EnemyProjectile, EnemyProjectileMessage.MaxBytes, MessageDirection.ServerToClient, EnemyProjectileMessage.Read),
        new MessageType(MessageKind.EnemyDied, EnemyDiedMessage.MaxBytes, MessageDirection.ServerToClient, EnemyDiedMessage.Read),
        // Claims and closes share one reliable ordered channel, so a close comes after its activation's claims; the answers ride it too.
        new MessageType(MessageKind.HitClaim, HitClaimMessage.MaxBytes, MessageDirection.ClientToServer, HitClaimMessage.Read,
            PacketDelivery.Reliable, HitWire.Channel),
        new MessageType(MessageKind.ActivationClosed, ActivationClosedMessage.MaxBytes, MessageDirection.ClientToServer, ActivationClosedMessage.Read,
            PacketDelivery.Reliable, HitWire.Channel),
        new MessageType(MessageKind.HitEvents, HitEventsMessage.MaxBytes, MessageDirection.ServerToClient, HitEventsMessage.Read,
            PacketDelivery.Reliable, HitWire.Channel),
        new MessageType(MessageKind.ClaimsRefused, ClaimsRefusedMessage.MaxBytes, MessageDirection.ServerToClient, ClaimsRefusedMessage.Read,
            PacketDelivery.Reliable, HitWire.Channel),
        // Enemy hits on players ride the hits' channel, in order with the players' hits; HP and revives go on channel 0.
        new MessageType(MessageKind.PlayerHits, PlayerHitsMessage.MaxBytes, MessageDirection.ServerToClient, PlayerHitsMessage.Read,
            PacketDelivery.Reliable, HitWire.Channel),
        new MessageType(MessageKind.PlayerVitals, PlayerVitalsMessage.MaxBytes, MessageDirection.ServerToClient, PlayerVitalsMessage.Read),
        new MessageType(MessageKind.ReviveRequest, ReviveRequestMessage.MaxBytes, MessageDirection.ClientToServer, ReviveRequestMessage.Read),
        new MessageType(MessageKind.ReviveRefused, ReviveRefusedMessage.MaxBytes, MessageDirection.ServerToClient, ReviveRefusedMessage.Read),
        // Channel 0, so the resources sent after a refusal arrive after it, in order with the item and skill state.
        new MessageType(MessageKind.SkillRefused, SkillRefusedMessage.MaxBytes, MessageDirection.ServerToClient, SkillRefusedMessage.Read),
        new MessageType(MessageKind.SkillResources, SkillResourcesMessage.MaxBytes, MessageDirection.ServerToClient, SkillResourcesMessage.Read),
        // Channel 0, so a pick-up's answer and the drops' changes come after the item state they changed.
        new MessageType(MessageKind.PickUp, PickUpMessage.MaxBytes, MessageDirection.ClientToServer, PickUpMessage.Read),
        new MessageType(MessageKind.PickUpResult, PickUpResultMessage.MaxBytes, MessageDirection.ServerToClient, PickUpResultMessage.Read),
        new MessageType(MessageKind.DropsLanded, DropsLandedMessage.MaxBytes, MessageDirection.ServerToClient, DropsLandedMessage.Read),
        new MessageType(MessageKind.DropsChanged, DropsChangedMessage.MaxBytes, MessageDirection.ServerToClient, DropsChangedMessage.Read),
    ]);

    public IEnumerable<MessageType> Types => _byId.OfType<MessageType>();

    public MessageType? Find(byte id) => _byId[id];

    /// <summary>A copy of this catalog with more kinds.</summary>
    public MessageCatalog With(params MessageType[] more) => new(Types.Concat(more));
}
