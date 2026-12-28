using Ashgate.BackendClient;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Instances;

/// <summary>
/// The size of one part of a store call or answer sent over the control link: a body longer than one packet (a large item
/// state) is sent as several parts in order, at most <see cref="MaxParts"/>.
/// </summary>
public static class StoreLinkParts
{
    public const int MaxPartBytes = 60_000;
    public const int MaxParts = 255;

    /// <summary>Cuts <paramref name="body"/> into parts of at most <paramref name="maxPartBytes"/> UTF-8 bytes, never inside a character; null when it needs more than <see cref="MaxParts"/>.</summary>
    public static IReadOnlyList<string>? Split(string body, int maxPartBytes = MaxPartBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPartBytes, 4);
        var parts = new List<string>();
        var start = 0;
        while (true)
        {
            var end = start;
            var bytes = 0;
            while (end < body.Length)
            {
                var width = char.IsHighSurrogate(body[end]) && end + 1 < body.Length ? 2 : 1;
                var size = System.Text.Encoding.UTF8.GetByteCount(body.AsSpan(end, width));
                if (bytes + size > maxPartBytes) break;
                bytes += size;
                end += width;
            }
            parts.Add(body[start..end]);
            if (parts.Count > MaxParts) return null;
            if (end >= body.Length) return parts;
            start = end;
        }
    }
}

/// <summary>
/// The dungeon asks the town to make one call on the town's in-memory store (part <see cref="Part"/> of
/// <see cref="Parts"/>): <see cref="Body"/> is the write's request as JSON, empty for a read. Only a dungeon whose town uses
/// the memory store sends it, so the town's store log holds both processes' calls in the order the town made them.
/// </summary>
public sealed record StoreCallMessage(uint RequestId, int Part, int Parts, StoreCall Call, Guid CharacterId, string Body) : IMessage
{
    public const int MaxBytes = 1 + 4 + 1 + 1 + 1 + LinkWire.GuidBytes + 2 + StoreLinkParts.MaxPartBytes;

    public MessageKind Kind => MessageKind.StoreCall;

    public void Write(PacketWriter w)
    {
        if (!StoreLinkWire.PartsOk(Part, Parts) || !Enum.IsDefined(Call)) w.Fail(RefusalReason.OutOfRange);
        w.U32(RequestId);
        w.U8((byte)Math.Clamp(Part, 0, 255));
        w.U8((byte)Math.Clamp(Parts, 0, 255));
        w.U8((byte)Math.Clamp((int)Call, 0, 255));
        LinkWire.Guid(w, CharacterId);
        w.Text(Body, 0, StoreLinkParts.MaxPartBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var id) || !r.U8(out var part) || !r.U8(out var parts) || !r.U8(out var call) || !LinkWire.Guid(r, out var character)
            || !r.Text(0, StoreLinkParts.MaxPartBytes, out var body)) return null;
        if (!StoreLinkWire.PartsOk(part, parts) || !Enum.IsDefined((StoreCall)call)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new StoreCallMessage(id, part, parts, (StoreCall)call, character, body);
    }
}

/// <summary>
/// The town's answer to a <see cref="StoreCallMessage"/> (part <see cref="Part"/> of <see cref="Parts"/>): the store's
/// outcome and status (0: none), and <see cref="Body"/>, the answer's value as JSON when it succeeded, or its message when not.
/// </summary>
public sealed record StoreAnswerMessage(uint RequestId, int Part, int Parts, BackendFailure Failure, int Status, string Body) : IMessage
{
    public const int MaxBytes = 1 + 4 + 1 + 1 + 1 + 2 + 2 + StoreLinkParts.MaxPartBytes;

    public MessageKind Kind => MessageKind.StoreAnswer;

    public void Write(PacketWriter w)
    {
        if (!StoreLinkWire.PartsOk(Part, Parts) || !Enum.IsDefined(Failure) || Status is < 0 or > 999) w.Fail(RefusalReason.OutOfRange);
        w.U32(RequestId);
        w.U8((byte)Math.Clamp(Part, 0, 255));
        w.U8((byte)Math.Clamp(Parts, 0, 255));
        w.U8((byte)Math.Clamp((int)Failure, 0, 255));
        w.U16((ushort)Math.Clamp(Status, 0, 999));
        w.Text(Body, 0, StoreLinkParts.MaxPartBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var id) || !r.U8(out var part) || !r.U8(out var parts) || !r.U8(out var failure) || !r.U16(out var status)
            || !r.Text(0, StoreLinkParts.MaxPartBytes, out var body)) return null;
        if (!StoreLinkWire.PartsOk(part, parts) || !Enum.IsDefined((BackendFailure)failure) || status > 999) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new StoreAnswerMessage(id, part, parts, (BackendFailure)failure, status, body);
    }
}

internal static class StoreLinkWire
{
    public static bool PartsOk(int part, int parts) => parts is >= 1 and <= StoreLinkParts.MaxParts && part >= 0 && part < parts;
}
