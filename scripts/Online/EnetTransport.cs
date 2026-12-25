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
