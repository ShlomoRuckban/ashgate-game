namespace Ashgate.Online.Protocol;

/// <summary>Why something a peer sent was refused. Codec reasons come first, then session reasons.</summary>
public enum RefusalReason : byte
{
    /// <summary>The packet has no bytes at all.</summary>
    Empty,
    /// <summary>The first byte names no message kind this build knows.</summary>
    UnknownKind,
    /// <summary>The packet is longer than its kind's size limit.</summary>
    TooLarge,
    /// <summary>The packet ends before its message does.</summary>
    Truncated,
    /// <summary>Bytes are left over after the message.</summary>
    TrailingBytes,
    /// <summary>
    /// A field holds a value outside its allowed range: an undefined enum value, a text too long or too short, a
    /// peer id below 1, a negative tick. An unknown goodbye reason is not one (it reads as a generic disconnect).
    /// </summary>
    OutOfRange,
    /// <summary>A text field is not valid UTF-8.</summary>
    BadText,
    /// <summary>The hello names another protocol version.</summary>
    WrongProtocolVersion,
    /// <summary>The hello names another data version.</summary>
    WrongDataVersion,
    /// <summary>A message the peer's session state doesn't allow (a second hello, a ping before the hello), a kind only the server sends, a client goodbye whose reason isn't quitting, or a packet from a peer the server doesn't hold.</summary>
    UnexpectedMessage,
    /// <summary>The peer didn't say hello within the handshake timeout.</summary>
    HandshakeTimeout,
    /// <summary>The server already holds its peer limit.</summary>
    PeerLimit,
    /// <summary>The transport reported a connection for a peer id the server already holds, or an id of 1 or less (1 is the server's own).</summary>
    BadPeerId,
    /// <summary>A leaving peer the transport didn't drop within the leaving timeout; the server forgets it and force-closes it.</summary>
    LeavingTimeout,
    /// <summary>A control link hello naming no instance that awaits a link, or with the wrong instance secret.</summary>
    BadLinkHello,
    /// <summary>A known kind arrived on another channel or with another delivery than its kind is always sent with.</summary>
    WrongChannel,
    /// <summary>The peer sent more packets in the window than the packet rate limit; the packet was refused unread.</summary>
    PacketRate,
    /// <summary>The peer's address already holds the per-address connection limit.</summary>
    AddressLimit,
    /// <summary>A welcomed peer didn't send its join within the join deadline.</summary>
    JoinTimeout,
}
