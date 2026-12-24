namespace Ashgate.Steam;

/// <summary>What <see cref="ISteamApi.Start"/> found: Steam's app id, user and persona name, or why Steam isn't there.</summary>
public sealed record SteamStart(bool Ok, uint AppId, ulong UserId, string PersonaName, string Reason)
{
    public static SteamStart Running(uint appId, ulong userId, string personaName) => new(true, appId, userId, personaName, "");

    public static SteamStart Unavailable(string reason) => new(false, 0, 0, "", reason);
}

/// <summary>The few Steam calls the game makes. <see cref="SteamworksApi"/> is the real one; scenarios pass fakes.</summary>
public interface ISteamApi
{
    /// <summary>Starts Steam for <paramref name="appId"/>. Never throws: any failure comes back as <see cref="SteamStart.Unavailable"/>.</summary>
    SteamStart Start(uint appId);

    /// <summary>Called once a frame while started. May throw: <see cref="SteamHost"/> then treats Steam as gone.</summary>
    void RunCallbacks();

    /// <summary>Called once, after a start that returned Ok.</summary>
    void Shutdown();
}
