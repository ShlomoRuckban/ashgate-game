using System.Buffers.Binary;
using System.Text;
using System.Text.Unicode;

namespace Ashgate.Online.Protocol;

/// <summary>
/// Reads little-endian fields from an untrusted packet without throwing. The first failed read records its
/// reason in <see cref="Refusal"/>; every read after that fails too.
/// </summary>
public sealed class PacketReader(ReadOnlyMemory<byte> packet)
{
    private readonly ReadOnlyMemory<byte> _packet = packet;
    private int _position;

    public RefusalReason? Refusal { get; private set; }
    public int Remaining => _packet.Length - _position;

    public bool Fail(RefusalReason reason)
    {
        Refusal ??= reason;
        return false;
    }

    /// <summary>Skips everything left (for a message from another protocol version that may carry more fields).</summary>
    public void SkipRest() => _position = _packet.Length;

    private bool Take(int count, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        if (Refusal is not null) return false;
        if (Remaining < count) return Fail(RefusalReason.Truncated);
        bytes = _packet.Span.Slice(_position, count);
        _position += count;
        return true;
    }

    public bool U8(out byte value)
    {
        value = 0;
        if (!Take(1, out var b)) return false;
        value = b[0];
        return true;
    }

    public bool U16(out ushort value)
    {
        value = 0;
        if (!Take(2, out var b)) return false;
        value = BinaryPrimitives.ReadUInt16LittleEndian(b);
        return true;
    }

    public bool U32(out uint value)
    {
        value = 0;
        if (!Take(4, out var b)) return false;
        value = BinaryPrimitives.ReadUInt32LittleEndian(b);
        return true;
    }

    public bool I32(out int value)
    {
        value = 0;
        if (!Take(4, out var b)) return false;
        value = BinaryPrimitives.ReadInt32LittleEndian(b);
        return true;
    }

    public bool I64(out long value)
    {
        value = 0;
        if (!Take(8, out var b)) return false;
        value = BinaryPrimitives.ReadInt64LittleEndian(b);
        return true;
    }

    /// <summary>A 4-byte float; NaN or an infinity is <see cref="RefusalReason.OutOfRange"/>.</summary>
    public bool F32(out float value)
    {
        value = 0;
        if (!Take(4, out var b)) return false;
        var read = BinaryPrimitives.ReadSingleLittleEndian(b);
        if (!float.IsFinite(read)) return Fail(RefusalReason.OutOfRange);
        value = read;
        return true;
    }

    /// <summary>An enum stored as one byte; a value the enum doesn't define is <see cref="RefusalReason.OutOfRange"/>.</summary>
    public bool Enum8<T>(out T value) where T : struct, Enum
    {
        value = default;
        if (!U8(out var raw)) return false;
        if (Enum.GetUnderlyingType(typeof(T)) != typeof(byte)) return Fail(RefusalReason.OutOfRange);
        var v = (T)Enum.ToObject(typeof(T), raw);
        if (!Enum.IsDefined(v)) return Fail(RefusalReason.OutOfRange);
        value = v;
        return true;
    }

    /// <summary>UTF-8 text with a 2-byte length; longer than <paramref name="maxBytes"/> or shorter than <paramref name="minBytes"/> is out of range.</summary>
    public bool Text(int minBytes, int maxBytes, out string value)
    {
        value = "";
        if (!U16(out var length)) return false;
        if (length < minBytes || length > maxBytes) return Fail(RefusalReason.OutOfRange);
        if (!Take(length, out var b)) return false;
        if (!Utf8.IsValid(b)) return Fail(RefusalReason.BadText);
        value = Encoding.UTF8.GetString(b);
        return true;
    }
}
