using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Ashgate.Online.Data;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The data version both sides send in the handshake (ADR 0005): a hash over every data file under
/// <c>res://config/</c> (attack ids, items, skills and every other rule both sides run), worked out once per process
/// on first use through this one code path on client and server. It hashes each file's loaded values, not its
/// bytes, so an export (where text resources become binary) and the editor agree.
/// </summary>
public static class DataVersion
{
    public const string DataDir = "res://config";

    private static string? _current;
    private static IReadOnlyList<(string Path, string Digest)> _digests = [];

    // Kept for the session, so a file they reference (that one comes from the cache) is never owned by a C# wrapper
    // alone (see SceneCache).
    private static readonly List<Resource> Kept = [];

    /// <summary>The data version (64 lowercase hex characters).</summary>
    public static string Current
    {
        get
        {
            if (_current is not null) return _current;
            var started = Time.GetTicksUsec();
            var builder = Compute();
            FileCount = builder.Count;
            _digests = builder.FileDigests();
            _current = builder.Build();
            GD.Print($"[online] data version {_current} ({FileCount} files, {(Time.GetTicksUsec() - started) / 1000.0:0.#} ms)");
            return _current;
        }
    }

    /// <summary>Data files hashed for <see cref="Current"/>.</summary>
    public static int FileCount { get; private set; }

    /// <summary>
    /// One line for a data version refusal: this build's version, file count and each file's short digest, so the
    /// server's and the client's lines name the file that differs.
    /// </summary>
    public static string Describe() => Describe(Current);

    /// <summary>As <see cref="Describe()"/>, naming <paramref name="version"/> (the one a hello carried) with this build's file digests.</summary>
    public static string Describe(string version)
    {
        _ = Current;
        var prefix = $"{DataDir}/";
        var files = _digests.Select(f => $"{(f.Path.StartsWith(prefix, System.StringComparison.Ordinal) ? f.Path[prefix.Length..] : f.Path)}={f.Digest}");
        return $"data version {version} ({FileCount} files): {string.Join(' ', files)}";
    }

#if DEBUG
    /// <summary>Test only: the version worked out again from the files now, leaving <see cref="Current"/> as it is.</summary>
    internal static string ComputeAgain() => Compute().Build();

    /// <summary>Test only: the data files the version covers.</summary>
    internal static IEnumerable<string> Files() => ListTres(DataDir);
#endif

    /// <summary>Set to <c>1</c> to log each data file before its load (CI's scenario step sets it).</summary>
    public const string TraceVariable = "ASHGATE_TRACE_DATA_FILES";

    private static volatile string? _tracing;

    /// <summary>With the trace on, the data file being loaded right now, or null; read by the scenario error logger on any thread.</summary>
    public static string? TracedLoad => _tracing;

    private static DataVersionBuilder Compute()
    {
        // On standard error, like engine errors, so a GC handle error lands right after the file that hit it. Straight to
        // the console: GD.PrintErr cost about 12 ms a line here (measured), about 0.9 s per data version.
        var trace = System.Environment.GetEnvironmentVariable(TraceVariable) == "1";
        var builder = new DataVersionBuilder();
        try
        {
            foreach (var path in ListTres(DataDir))
            {
                if (trace)
                {
                    _tracing = path;
                    System.Console.Error.WriteLine($"[online] data trace: loading {path}");
                }
                // Not from the cache: a cached resource whose C# wrapper was collected can come back empty or with its class
                // defaults. Other files it references still come from the cache, so those must stay kept by their loaders.
                var resource = ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
                if (resource is null)
                {
                    if (trace) System.Console.Error.WriteLine($"[online] data trace: {path} gave no resource");
                    // Still part of the version: a client missing a file must not match a server that has it.
                    builder.Add(path, "(not loadable)");
                    continue;
                }
                Kept.Add(resource);
                var text = new StringBuilder();
                Write(resource, text, 0);
                builder.Add(path, text.ToString());
            }
        }
        finally
        {
            _tracing = null;
        }
        if (trace) System.Console.Error.WriteLine($"[online] data trace: done, {builder.Count} files");
        return builder;
    }

    /// <summary>Every <c>.tres</c> under <paramref name="dir"/>, recursively, in path order (export remaps resolved).</summary>
    private static IEnumerable<string> ListTres(string dir)
    {
        var result = new List<string>();
        foreach (var entry in ResourceLoader.ListDirectory(dir))
        {
            if (entry.EndsWith('/')) result.AddRange(ListTres($"{dir}/{entry.TrimEnd('/')}"));
            else if (entry.EndsWith(".tres")) result.Add($"{dir}/{entry}");
        }
        return result.Order(System.StringComparer.Ordinal);
    }

    private const int MaxDepth = 32;

    /// <summary>Writes a resource's stored properties sorted by name; another file's resource is written as its path.</summary>
    private static void Write(Resource resource, StringBuilder text, int depth)
    {
        if (depth > MaxDepth)
        {
            text.Append("(too deep)");
            return;
        }
        // Sorted, not listed order: a release export lists C# script properties in reverse declaration order (measured).
        var names = new List<string>();
        foreach (var property in resource.GetPropertyList())
        {
            var usage = (PropertyUsageFlags)property["usage"].AsInt64();
            if ((usage & PropertyUsageFlags.Storage) != 0) names.Add(property["name"].AsString());
        }
        names.Sort(System.StringComparer.Ordinal);
        text.Append('{');
        foreach (var name in names)
        {
            text.Append(name).Append('=');
            WriteValue(resource.Get(name), text, depth);
            text.Append(';');
        }
        text.Append('}');
    }

    private static void WriteValue(Variant value, StringBuilder text, int depth)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Object:
                switch (value.AsGodotObject())
                {
                    case null:
                        text.Append("null");
                        break;
                    case Resource r when IsOwnFile(r):
                        text.Append("ext:").Append(r.ResourcePath);
                        break;
                    case Resource r:
                        Write(r, text, depth + 1);
                        break;
                    default:
                        text.Append("object");
                        break;
                }
                break;
            case Variant.Type.Array:
                text.Append('[');
                foreach (var item in value.AsGodotArray())
                {
                    WriteValue(item, text, depth + 1);
                    text.Append(',');
                }
                text.Append(']');
                break;
            case Variant.Type.Dictionary:
                text.Append('(');
                foreach (var (k, v) in value.AsGodotDictionary())
                {
                    WriteValue(k, text, depth + 1);
                    text.Append(':');
                    WriteValue(v, text, depth + 1);
                    text.Append(',');
                }
                text.Append(')');
                break;
            case Variant.Type.Float:
                text.Append(value.AsDouble().ToString("R", CultureInfo.InvariantCulture));
                break;
            default:
                text.Append(GD.VarToStr(value));
                break;
        }
    }

    /// <summary>A resource saved as its own file (a script, another data file), not one embedded in this file.</summary>
    private static bool IsOwnFile(Resource r) => r.ResourcePath.Length > 0 && !r.ResourcePath.Contains("::");
}
