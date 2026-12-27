using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace Ashgate.Online.Protocol;

/// <summary>
/// Writes little-endian fields. A value the wire format can't carry (text over its limit, invalid UTF-16)
/// marks the writer failed instead of throwing; <see cref="MessageCodec.TryEncode"/> then refuses the message.
/// </summary>
public sealed class PacketWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new(64);

    public RefusalReason? Refusal { get; private set; }
    public int Length => _buffer.WrittenCount;

    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();

    public void Fail(RefusalReason reason) => Refusal ??= reason;

    private void Advance(int count) => _buffer.Advance(count);

    public void U8(byte value)
    {
        _buffer.GetSpan(1)[0] = value;
        Advance(1);
    }

    public void U16(ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.GetSpan(2), value);
        Advance(2);
    }

    public void U32(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.GetSpan(4), value);
        Advance(4);
    }

    public void I32(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.GetSpan(4), value);
        Advance(4);
    }

    public void I64(long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(_buffer.GetSpan(8), value);
        Advance(8);
    }

    /// <summary>A 4-byte float; NaN or an infinity fails the writer (no message carries one).</summary>
    public void F32(float value)
    {
        if (!float.IsFinite(value)) Fail(RefusalReason.OutOfRange);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.GetSpan(4), float.IsFinite(value) ? value : 0f);
        Advance(4);
    }

    /// <summary>A byte-backed enum as one byte; another backing type or an undefined value fails the writer.</summary>
    public void Enum8<T>(T value) where T : struct, Enum
    {
        if (Enum.GetUnderlyingType(typeof(T)) != typeof(byte) || !Enum.IsDefined(value))
        {
            Fail(RefusalReason.OutOfRange);
            U8(0);
            return;
        }
        U8(Unsafe.As<T, byte>(ref value));
    }

    public void Text(string value, int minBytes, int maxBytes)
    {
        // Encoding.UTF8 would replace a lone surrogate silently; refuse it instead.
        if (!IsWellFormed(value))
        {
            Fail(RefusalReason.BadText);
            U16(0);
            return;
        }
        var bytes = Encoding.UTF8.GetByteCount(value);
        if (bytes < minBytes || bytes > maxBytes || bytes > ushort.MaxValue)
        {
            Fail(RefusalReason.OutOfRange);
            U16(0);
            return;
        }
        U16((ushort)bytes);
        Advance(Encoding.UTF8.GetBytes(value, _buffer.GetSpan(bytes)));
    }

    private static bool IsWellFormed(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            else if (char.IsSurrogate(value[i])) return false;
        }
        return true;
    }
}
