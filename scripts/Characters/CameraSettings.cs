using System.Text.Json;
using Godot;

namespace Ashgate.Characters;

/// <summary>Which shoulder the camera sits behind.</summary>
public enum ShoulderSide
{
    Left,
    Right,
}

/// <summary>
/// The player's camera settings file, <c>{"version": 1, "shoulder": "left"}</c>.
/// Anything missing, unreadable or unknown falls back to <see cref="DefaultSide"/>.
/// </summary>
public static class CameraSettings
{
    public const string UserPath = "user://camera_settings.json";
    public const int FormatVersion = 1;
    public const ShoulderSide DefaultSide = ShoulderSide.Left;

    /// <summary>The side stored in <paramref name="json"/>, or <see cref="DefaultSide"/> with a <paramref name="problem"/>.</summary>
    public static ShoulderSide Parse(string? json, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            problem = "empty file";
            return DefaultSide;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                problem = "the file must be a JSON object";
            else if (root.TryGetProperty("version", out var version)
                && (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != FormatVersion))
                problem = $"unsupported version {version}; expected {FormatVersion}";
            else if (!root.TryGetProperty("shoulder", out var shoulder) || shoulder.ValueKind != JsonValueKind.String)
                problem = "no \"shoulder\" text";
            else
            {
                switch (shoulder.GetString()?.Trim().ToLowerInvariant())
                {
                    case "left": return ShoulderSide.Left;
                    case "right": return ShoulderSide.Right;
                    default: problem = $"unknown shoulder {shoulder}"; break;
                }
            }
        }
        catch (JsonException e)
        {
            problem = $"not valid JSON: {e.Message}";
        }
        return DefaultSide;
    }

    public static string Format(ShoulderSide side) =>
        $"{{\"version\": {FormatVersion}, \"shoulder\": \"{(side == ShoulderSide.Right ? "right" : "left")}\"}}\n";

    /// <summary>Reads the side from <paramref name="path"/>; a missing file is the default without a warning.</summary>
    public static ShoulderSide Load(string path)
    {
        if (!FileAccess.FileExists(path)) return DefaultSide;
        var side = Parse(FileAccess.GetFileAsString(path), out var problem);
        if (problem is not null) GD.PushWarning($"[camera] {path}: {problem} (using the {DefaultSide} shoulder)");
        return side;
    }

    /// <summary>Writes the side to <paramref name="path"/>; a failed write is a warning, the game goes on.</summary>
    public static bool Save(string path, ShoulderSide side)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file is null)
        {
            GD.PushWarning($"[camera] could not write {path}: {FileAccess.GetOpenError()}");
            return false;
        }
        file.StoreString(Format(side));
        return true;
    }
}
