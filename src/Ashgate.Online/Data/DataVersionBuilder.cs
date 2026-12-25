using System.Security.Cryptography;
using System.Text;

namespace Ashgate.Online.Data;

/// <summary>
/// Builds the data version the handshake compares: a SHA-256 over every data file's path and its loaded content in a
/// canonical text form (the game's glue writes that text), in path order, as 64 lowercase hex characters. The order
/// files are added in doesn't matter; a path added twice is a setup error.
/// </summary>
public sealed class DataVersionBuilder
{
    private readonly SortedDictionary<string, string> _files = new(StringComparer.Ordinal);

    public int Count => _files.Count;

    public void Add(string path, string canonicalContent)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(canonicalContent);
        if (!_files.TryAdd(path, canonicalContent)) throw new ArgumentException($"Data file {path} is added twice.", nameof(path));
    }

    public string Build()
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, content) in _files)
        {
            // Length-prefixed, so no path and content pair can run into the next one.
            Append(sha, path);
            Append(sha, content);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    /// <summary>
    /// Each file's path with the first 8 hex characters of a SHA-256 over its content, in path order: logged on a
    /// refusal, so comparing both sides' lists names the file that differs.
    /// </summary>
    public IReadOnlyList<(string Path, string Digest)> FileDigests() =>
        _files.Select(f => (f.Key, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(f.Value)))[..8])).ToList();

    private static void Append(IncrementalHash sha, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Span<byte> length = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(length, bytes.Length);
        sha.AppendData(length);
        sha.AppendData(bytes);
    }
}
