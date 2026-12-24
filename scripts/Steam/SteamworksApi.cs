using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Steamworks;

namespace Ashgate.Steam;

/// <summary>
/// <see cref="ISteamApi"/> over Steamworks.NET. Every call into the binding is caught: a missing or wrong native
/// library (Linux CI, a zip without <c>steam_api64.dll</c>) throws on the first call, and that means "no Steam".
/// </summary>
public sealed class SteamworksApi : ISteamApi
{
    /// <summary>The native library's name in the binding's <c>DllImport</c>s (Windows x64 build).</summary>
    public const string NativeLibraryName = "steam_api64";

    private static bool _resolverSet;

    /// <summary>
    /// Loads the native library from the folder the build and the export put it in (the app base, beside Ashgate.dll),
    /// else beside the exe. Godot loads the game's assemblies from bytes (no <c>Assembly.Location</c>), so the binding's
    /// own lookup doesn't search that folder.
    /// </summary>
    public static bool TryLoadNative(out IntPtr handle)
    {
        foreach (var dir in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Environment.ProcessPath) })
        {
            if (string.IsNullOrEmpty(dir)) continue;
            var path = Path.Combine(dir, NativeLibraryName + ".dll");
            if (File.Exists(path) && NativeLibrary.TryLoad(path, out handle)) return true;
        }
        return NativeLibrary.TryLoad(NativeLibraryName, typeof(SteamAPI).Assembly, null, out handle);
    }

    private static void SetResolver()
    {
        if (_resolverSet) return;
        _resolverSet = true;
        NativeLibrary.SetDllImportResolver(typeof(SteamAPI).Assembly, Resolve);
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) =>
        name == NativeLibraryName && TryLoadNative(out var handle) ? handle : IntPtr.Zero;

    public SteamStart Start(uint appId)
    {
        var started = false;
        try
        {
            SetResolver();
            // Steam reads the app id from these when the game wasn't launched by Steam, so no steam_appid.txt is
            // needed beside the exe (the same way Facepunch.Steamworks starts an app).
            var id = appId.ToString(CultureInfo.InvariantCulture);
            Environment.SetEnvironmentVariable("SteamAppId", id);
            Environment.SetEnvironmentVariable("SteamGameId", id);
            var result = SteamAPI.InitEx(out var message);
            if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
                return SteamStart.Unavailable(message is { Length: > 0 } ? $"{result}: {message}" : result.ToString());
            started = true;
            return SteamStart.Running(SteamUtils.GetAppID().m_AppId, SteamUser.GetSteamID().m_SteamID, SteamFriends.GetPersonaName() ?? "");
        }
        catch (Exception e)
        {
            if (started) Shutdown();
            return SteamStart.Unavailable($"{e.GetType().Name}: {e.Message}");
        }
    }

    public void RunCallbacks()
    {
        try
        {
            SteamAPI.RunCallbacks();
        }
        catch (Exception)
        {
            // Nothing in the game waits on a callback; a failing pump must not stop the frame.
        }
    }

    public void Shutdown()
    {
        try
        {
            SteamAPI.Shutdown();
        }
        catch (Exception)
        {
            // Shutting down at exit; nothing left to do if the binding fails here.
        }
    }
}
