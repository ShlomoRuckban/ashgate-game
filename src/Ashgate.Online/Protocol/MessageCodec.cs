namespace Ashgate.Online.Protocol;

/// <summary>A decoded message, or why the packet was refused (exactly one of the two is set).</summary>
public readonly record struct DecodeResult(IMessage? Message, RefusalReason? Refusal)
{
    public bool Ok => Message is not null;
}

/// <summary>
/// Turns message records into packets and back. A packet is one kind byte followed by the kind's payload in
/// little-endian order. Decoding never throws: anything it can't read is refused with a reason.
/// </summary>
public static class MessageCodec
{
    public static DecodeResult Decode(ReadOnlyMemory<byte> packet, MessageCatalog? catalog = null)
    {
        catalog ??= MessageCatalog.Protocol;
        if (packet.Length == 0) return Refused(RefusalReason.Empty);
        var type = catalog.Find(packet.Span[0]);
        if (type is null) return Refused(RefusalReason.UnknownKind);
        // Checked before reading, so an oversized packet costs no parsing.
        if (packet.Length > type.MaxBytes) return Refused(RefusalReason.TooLarge);
        var reader = new PacketReader(packet[1..]);
        var message = type.Read(reader);
        if (message is null || reader.Refusal is not null) return Refused(reader.Refusal ?? RefusalReason.OutOfRange);
        if (reader.Remaining > 0) return Refused(RefusalReason.TrailingBytes);
        return new DecodeResult(message, null);
    }

    /// <summary>
    /// Encodes <paramref name="message"/>, or refuses it (a value the format can't carry, over its kind's limit,
    /// or a kind the catalog doesn't know) without throwing.
    /// </summary>
    public static bool TryEncode(IMessage message, out byte[] packet, out RefusalReason? refusal, MessageCatalog? catalog = null)
    {
        catalog ??= MessageCatalog.Protocol;
        packet = [];
        var type = catalog.Find((byte)message.Kind);
        if (type is null)
        {
            refusal = RefusalReason.UnknownKind;
            return false;
        }
        var w = new PacketWriter();
        w.U8((byte)message.Kind);
        message.Write(w);
        refusal = w.Refusal ?? (w.Length > type.MaxBytes ? RefusalReason.TooLarge : null);
        if (refusal is not null) return false;
        packet = w.ToArray();
        return true;
    }

    private static DecodeResult Refused(RefusalReason reason) => new(null, reason);
}
