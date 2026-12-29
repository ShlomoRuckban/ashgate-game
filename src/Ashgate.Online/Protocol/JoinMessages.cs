using System.Text;
using Ashgate.BackendClient;
using Ashgate.Online.Instances;

namespace Ashgate.Online.Protocol;

/// <summary>Why the town refused a join (or <see cref="None"/>: joined). Values never change meaning; later versions may add some.</summary>
public enum JoinRefusal : byte
{
    None = 0,

    /// <summary>This connection already joined, or a join from it is still being checked.</summary>
    AlreadyJoining = 1,

    /// <summary>The session token isn't one the backend knows (log in again).</summary>
    BadSession = 2,

    /// <summary>The character isn't one of the session's account's characters.</summary>
    NotYourCharacter = 3,

    /// <summary>The join couldn't be checked now (the backend didn't answer); nothing is trusted without the check.</summary>
    CheckUnavailable = 4,

    /// <summary>The character couldn't be read or loaded now.</summary>
    CharacterUnavailable = 5,

    /// <summary>The character doesn't exist any more (read the list again).</summary>
    CharacterGone = 6,

    /// <summary>The character's last save didn't go through; it stays on this server, unchanged, until the server restarts.</summary>
    HeldUntilRestart = 7,

    /// <summary>The server is stopping.</summary>
    ServerStopping = 8,

    /// <summary>The server isn't ready for joins yet (try again shortly).</summary>
    ServerStarting = 9,

    /// <summary>A newer join for the same account came in while this one was being checked.</summary>
    Replaced = 10,

    /// <summary>The character's stored data is something the backend never accepts back, so its saves could never go through.</summary>
    CantBeSaved = 11,

    /// <summary>A dungeon holds the character (it just left for one or is coming back from one); try again shortly.</summary>
    InDungeon = 12,

    /// <summary>A dungeon join's token is wrong, used already, out of time, or for a character not on that dungeon's roster.</summary>
    BadToken = 13,

    /// <summary>The dungeon couldn't load the character and gave it back to the town as stored: join the town again (never retried at the dungeon, whose token is used).</summary>
    BackToTown = 14,
}

/// <summary>
/// The client asks to join the town as one of its characters, with its own session token for the check (until the backend
/// can check a player for game servers). The server never stores, logs or sends the token on, so
/// <see cref="ToString"/> hides it.
/// </summary>
public sealed record JoinTownMessage(string SessionToken, Guid CharacterId) : IMessage
{
    public const int MaxBytes = 1 + 2 + PlayerTokenClient.MaxTokenLength + LinkWire.GuidBytes;

    public MessageKind Kind => MessageKind.JoinTown;

    public void Write(PacketWriter w)
    {
        if (CharacterId == Guid.Empty) w.Fail(RefusalReason.OutOfRange);
        w.Text(SessionToken, 1, PlayerTokenClient.MaxTokenLength);
        LinkWire.Guid(w, CharacterId);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Text(1, PlayerTokenClient.MaxTokenLength, out var token) || !LinkWire.Guid(r, out var id)) return null;
        if (id == Guid.Empty) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new JoinTownMessage(token, id);
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"SessionToken = (hidden), CharacterId = {CharacterId}");
        return true;
    }
}

/// <summary>
/// The town's answer to a join: joined as <see cref="PlayerId"/> (the server's id for the player while it is online) with
/// the character's id and name, followed by the player's own item and skill state; or the refusal, with no player.
/// </summary>
public sealed record JoinResultMessage(JoinRefusal Refusal, long PlayerId, Guid CharacterId, string CharacterName) : IMessage
{
    /// <summary>Character names are 3 to 12 ASCII characters (backend rule), with room to spare.</summary>
    public const int MaxNameBytes = 32;

    public const int MaxBytes = 1 + 1 + 8 + LinkWire.GuidBytes + 2 + MaxNameBytes;

    public MessageKind Kind => MessageKind.JoinResult;

    public static JoinResultMessage Refused(JoinRefusal refusal) => new(refusal, 0, Guid.Empty, "");

    public bool Joined => Refusal == JoinRefusal.None;

    public void Write(PacketWriter w)
    {
        if (!Shaped(Refusal, PlayerId, CharacterId, CharacterName)) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Refusal);
        w.I64(PlayerId);
        LinkWire.Guid(w, CharacterId);
        w.Text(CharacterName, 0, MaxNameBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Enum8<JoinRefusal>(out var refusal) || !r.I64(out var player) || !LinkWire.Guid(r, out var id)
            || !r.Text(0, MaxNameBytes, out var name)) return null;
        if (!Shaped(refusal, player, id, name)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new JoinResultMessage(refusal, player, id, name);
    }

    // A join names its player and character; a refusal names neither.
    private static bool Shaped(JoinRefusal refusal, long player, Guid id, string name) => refusal == JoinRefusal.None
        ? player >= 1 && id != Guid.Empty && name.Length > 0
        : player == 0 && id == Guid.Empty && name.Length == 0;
}
