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

    // Loaded resources stay referenced for the session, so none is ever owned by a C# wrapper alone (see SceneCache).
    private static readonly List<Resource> Kept = [];

    /// <summary>The data version (64 lowercase hex characters).</summary>
    public static string Current => _current ??= Compute();

    /// <summary>Data files hashed in the last computation.</summary>
    public static int FileCount { get; private set; }

    private static string Compute()
    {
        var started = Time.GetTicksUsec();
        var builder = new DataVersionBuilder();
        foreach (var path in ListTres(DataDir))
        {
            var resource = ResourceLoader.Load(path);
            if (resource is null)
            {
                // Still part of the version: a client missing a file must not match a server that has it.
                builder.Add(path, "(not loadable)");
                continue;
            }
            Kept.Add(resource);
            var text = new StringBuilder();
            Write(resource, text, 0);
            builder.Add(path, text.ToString());
        }
        FileCount = builder.Count;
        var version = builder.Build();
        GD.Print($"[online] data version {version} ({FileCount} files, {(Time.GetTicksUsec() - started) / 1000.0:0.#} ms)");
        return version;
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
