namespace Ashgate.Online.Instances;

public enum JoinCheck
{
    Accepted,
    /// <summary>The character isn't on this dungeon's roster.</summary>
    NotOnRoster,
    /// <summary>No token is open for the character (none issued, or the last one was used or expired).</summary>
    NoToken,
    /// <summary>The token isn't the character's current one (forged, another character's, or replaced by a fresh one).</summary>
    WrongToken,
    Expired,
}

/// <summary>
/// A dungeon's join tokens: at most one open token per roster character, used once, valid for
/// <see cref="InstanceLimits.TokenExpiryTicks"/> after it was issued. Issuing a fresh one replaces the older.
/// Bounded by the roster: one entry per roster character at most.
/// </summary>
public sealed class JoinTokens
{
    private readonly record struct Open(string Token, long ExpiresAtTick)
    {
        public override string ToString() => $"Open {{ Token = (hidden), ExpiresAtTick = {ExpiresAtTick} }}";
    }

    private readonly HashSet<Guid> _roster;
    private readonly Dictionary<Guid, Open> _open = [];
    private readonly int _expiryTicks;
    private readonly ISecretSource _secrets;

    public JoinTokens(IEnumerable<Guid> roster, InstanceLimits? limits = null, ISecretSource? secrets = null)
    {
        _roster = [.. roster];
        _expiryTicks = (limits ?? new InstanceLimits()).Sanitized().TokenExpiryTicks;
        _secrets = secrets ?? CryptoSecretSource.Instance;
    }

    public bool OnRoster(Guid characterId) => _roster.Contains(characterId);

    /// <summary>A fresh token for a roster character (any older open one stops working), or null off the roster.</summary>
    public string? Issue(Guid characterId, long tick)
    {
        if (!_roster.Contains(characterId)) return null;
        var token = Secrets.New(_secrets);
        _open[characterId] = new Open(token, tick + _expiryTicks);
        return token;
    }

    /// <summary>
    /// Takes a character off the roster with its open token (call it once the dungeon reported the character saved),
    /// so it can never join this dungeon again. False when it wasn't on the roster.
    /// </summary>
    public bool Remove(Guid characterId)
    {
        _open.Remove(characterId);
        return _roster.Remove(characterId);
    }

    /// <summary>The tick an open token for the character stops working, or null when none is open.</summary>
    public long? ExpiresAt(Guid characterId) => _open.TryGetValue(characterId, out var o) ? o.ExpiresAtTick : null;

    /// <summary>Checks a join; an accepted token is used up, an expired one dropped. A wrong token leaves the open one as it is.</summary>
    public JoinCheck TryJoin(Guid characterId, string token, long tick)
    {
        if (!_roster.Contains(characterId)) return JoinCheck.NotOnRoster;
        if (!_open.TryGetValue(characterId, out var open)) return JoinCheck.NoToken;
        if (!Secrets.Match(open.Token, token)) return JoinCheck.WrongToken;
        _open.Remove(characterId);
        return tick >= open.ExpiresAtTick ? JoinCheck.Expired : JoinCheck.Accepted;
    }
}
