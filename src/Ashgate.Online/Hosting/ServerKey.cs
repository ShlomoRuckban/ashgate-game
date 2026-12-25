namespace Ashgate.Online.Hosting;

/// <summary>
/// The game-server key, read from its file once at start. It never prints: <see cref="ToString"/> hides it, and no
/// error message holds any of the file's content.
/// </summary>
public sealed class ServerKey
{
    /// <summary>More than any key the backend hands out; a bigger file is the wrong file.</summary>
    public const int MaxFileBytes = 4096;

    private ServerKey(string value) => Value = value;

    /// <summary>The key, for the backend client's header only.</summary>
    public string Value { get; }

    public override string ToString() => "(server key hidden)";

    /// <summary>Reads the key from <paramref name="path"/>; on failure <paramref name="error"/> names the path and why.</summary>
    public static ServerKey? Read(string path, out string? error)
    {
        error = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                error = $"key file {path} does not exist";
                return null;
            }
            if (info.Length > MaxFileBytes)
            {
                error = $"key file {path} is larger than {MaxFileBytes} bytes";
                return null;
            }
            var key = File.ReadAllText(path).Trim();
            if (key.Length == 0)
            {
                error = $"key file {path} is empty";
                return null;
            }
            if (key.Any(char.IsControl))
            {
                error = $"key file {path} holds more than one line or a control character";
                return null;
            }
            return new ServerKey(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The exception type only: its message can't hold the content, but keep the line short and fixed.
            error = $"key file {path} could not be read ({e.GetType().Name})";
            return null;
        }
    }
}
