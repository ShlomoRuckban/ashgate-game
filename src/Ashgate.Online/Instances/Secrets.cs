using System.Security.Cryptography;
using System.Text;

namespace Ashgate.Online.Instances;

/// <summary>Where instance secrets and join tokens get their random bytes (tests inject a fixed source).</summary>
public interface ISecretSource
{
    void Fill(Span<byte> bytes);
}

/// <summary>The operating system's cryptographic random generator.</summary>
public sealed class CryptoSecretSource : ISecretSource
{
    public static CryptoSecretSource Instance { get; } = new();

    public void Fill(Span<byte> bytes) => RandomNumberGenerator.Fill(bytes);
}

/// <summary>Instance secrets and join tokens: 32 random bytes as 64 lowercase hex characters.</summary>
public static class Secrets
{
    public const int Bytes = 32;
    public const int TextLength = Bytes * 2;

    public static string New(ISecretSource source)
    {
        Span<byte> bytes = stackalloc byte[Bytes];
        source.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>
    /// The SHA-256 of a secret, as 64 lowercase hex characters: what the town's range file keeps, so a restarted town can check a
    /// relinking dungeon's secret without the file holding it.
    /// </summary>
    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret ?? "")));

    /// <summary>Whether <paramref name="given"/> is <paramref name="expected"/>, in time independent of where they differ.</summary>
    public static bool Match(string expected, string given)
    {
        // The length is public (always 64), so only the content is compared in constant time.
        if (expected.Length != TextLength || given.Length != TextLength) return false;
        Span<byte> a = stackalloc byte[TextLength * 3];
        Span<byte> b = stackalloc byte[TextLength * 3];
        var na = Encoding.UTF8.GetBytes(expected, a);
        var nb = Encoding.UTF8.GetBytes(given, b);
        return na == nb && CryptographicOperations.FixedTimeEquals(a[..na], b[..nb]);
    }
}
