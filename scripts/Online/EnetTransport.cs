using Ashgate.Online.Protocol;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The one place both sides turn messages into ENet packets and back: each kind goes out with its catalog delivery
/// and channel, and a received packet's mode is turned into a <see cref="PacketDelivery"/> for the session's check.
/// </summary>
public static class EnetTransport
{
    public static PacketDelivery ToDelivery(MultiplayerPeer.TransferModeEnum mode) => mode switch
    {
        MultiplayerPeer.TransferModeEnum.Reliable => PacketDelivery.Reliable,
        MultiplayerPeer.TransferModeEnum.UnreliableOrdered => PacketDelivery.UnreliableOrdered,
        _ => PacketDelivery.Unreliable,
    };

    public static MultiplayerPeer.TransferModeEnum ToMode(PacketDelivery delivery) => delivery switch
    {
        PacketDelivery.Reliable => MultiplayerPeer.TransferModeEnum.Reliable,
        PacketDelivery.UnreliableOrdered => MultiplayerPeer.TransferModeEnum.UnreliableOrdered,
        _ => MultiplayerPeer.TransferModeEnum.Unreliable,
    };

    // ENet's defaults (ENET_PEER_PACKET_THROTTLE_INTERVAL, ENET_PEER_PACKET_THROTTLE_ACCELERATION); only the deceleration is 0.
    private const int ThrottleIntervalMs = 5000;
    private const int ThrottleAcceleration = 2;

    /// <summary>
    /// For a server's new connection: ENet's packet throttle drops unreliable packets for a while when the round trip rises (a
    /// busy client): up to a quarter of the snapshots with 16 players. With no deceleration it stays at "send all", at both ends of the link.
    /// </summary>
    public static void KeepSendingAll(ENetPacketPeer? peer) => peer?.ThrottleConfigure(ThrottleIntervalMs, ThrottleAcceleration, 0);

    // ENet's default (ENET_PEER_TIMEOUT_LIMIT); with the minimum equal to the maximum it no longer changes when the peer is dropped.
    private const int TimeoutLimit = 32;

    /// <summary>
    /// For a server's new connection: ENet drops a peer once a reliable packet (its own keep-alive pings among them) goes
    /// unacknowledged for <paramref name="ms"/>, instead of its defaults' 5 to 30 s depending on the round trip.
    /// </summary>
    public static void DropWhenSilent(ENetPacketPeer? peer, int ms) => peer?.SetTimeout(TimeoutLimit, ms, ms);

    /// <summary>Encodes <paramref name="message"/> and finds its kind (for the delivery and channel), or refuses it.</summary>
    public static bool TryEncode(IMessage message, out byte[] packet, out MessageType type, out RefusalReason? refusal)
    {
        type = MessageCatalog.Protocol.Find((byte)message.Kind)!;
        return MessageCodec.TryEncode(message, out packet, out refusal);
    }

    /// <summary>Sends to the peer's current target with the kind's delivery and channel.</summary>
    public static void Put(ENetMultiplayerPeer peer, byte[] packet, MessageType type) => Put(peer, packet, type.Delivery, type.Channel);

    /// <summary>Sends with the given delivery and channel (a kind's own, or a test's deliberately other one).</summary>
    public static void Put(ENetMultiplayerPeer peer, byte[] packet, PacketDelivery delivery, int channel)
    {
        peer.TransferMode = ToMode(delivery);
        peer.TransferChannel = channel;
        peer.PutPacket(packet);
    }
}
