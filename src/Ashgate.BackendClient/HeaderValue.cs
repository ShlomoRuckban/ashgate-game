namespace Ashgate.BackendClient;

internal static class HeaderValue
{
    /// <summary>Printable ASCII with no spaces: anything else makes .NET throw or refuse the request when it is sent.</summary>
    public static bool IsSafe(string? value) => !string.IsNullOrEmpty(value) && value.All(c => c is >= '!' and <= '~');
}
