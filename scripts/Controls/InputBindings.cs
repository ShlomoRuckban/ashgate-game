using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace Ashgate.Controls;

/// <summary>
/// Autoload. Fills the InputMap from <see cref="DefaultsPath"/>, then applies
/// the player's own bindings from <see cref="UserPath"/> if that file exists.
/// Both files use the same format: <c>{"version": 1, "bindings": {"jump": ["Space"], ...}}</c>.
/// Input names are Godot key names (<c>W</c>, <c>Shift</c>, <c>NumLock</c>, <c>1</c>)
/// matched by physical key, or <c>MouseLeft</c>, <c>MouseRight</c>, <c>MouseMiddle</c>,
/// <c>MouseBack</c>, <c>MouseForward</c>, <c>WheelUp</c>, <c>WheelDown</c>.
/// A user entry that doesn't parse keeps the default for that action.
/// </summary>
public partial class InputBindings : Node
{
    public const string DefaultsPath = "res://config/input_bindings.json";
    public const string UserPath = "user://input_bindings.json";
    public const int FormatVersion = 1;

    public override void _Ready()
    {
        var defaults = LoadDefaults(out var problems);
        foreach (var p in problems) GD.PushError($"[input] {DefaultsPath}: {p}");

        var bindings = defaults;
        // Scenarios must not depend on a player's local rebinds.
        if (!OS.GetCmdlineUserArgs().Contains("--scenario") && FileAccess.FileExists(UserPath))
        {
            var user = Parse(FileAccess.GetFileAsString(UserPath), out var userProblems);
            foreach (var p in userProblems) GD.PushWarning($"[input] {UserPath}: {p} (default kept)");
            var mergeProblems = new List<string>();
            bindings = Merge(defaults, user, mergeProblems);
            foreach (var p in mergeProblems) GD.PushWarning($"[input] {UserPath}: {p}");
        }
        Apply(bindings);
    }

    /// <summary>Reads the shipped defaults; every action in <see cref="InputActions.All"/> must be there.</summary>
    public static Dictionary<string, InputEvent[]> LoadDefaults(out List<string> problems)
    {
        var text = FileAccess.FileExists(DefaultsPath) ? FileAccess.GetFileAsString(DefaultsPath) : null;
        if (string.IsNullOrEmpty(text))
        {
            problems = [$"missing or empty ({FileAccess.GetOpenError()})"];
            return [];
        }
        var defaults = Parse(text, out problems);
        foreach (var action in defaults.Keys.Where(a => !InputActions.All.Contains(a)))
            problems.Add($"unknown action '{action}'");
        foreach (var action in InputActions.All.Where(a => !defaults.ContainsKey(a)))
            problems.Add($"no binding for '{action}'");
        return defaults;
    }

    /// <summary>
    /// Parses a bindings file. Actions with an unknown input name are left out
    /// and reported in <paramref name="problems"/>; the rest still load.
    /// An empty list unbinds the action.
    /// </summary>
    public static Dictionary<string, InputEvent[]> Parse(string json, out List<string> problems)
    {
        problems = [];
        var result = new Dictionary<string, InputEvent[]>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add("the file must be a JSON object");
                return result;
            }
            if (root.TryGetProperty("version", out var version)
                && (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != FormatVersion))
            {
                problems.Add($"unsupported version {version}; expected {FormatVersion}");
                return result;
            }
            if (!root.TryGetProperty("bindings", out var bindings) || bindings.ValueKind != JsonValueKind.Object)
            {
                problems.Add("no \"bindings\" object");
                return result;
            }
            foreach (var entry in bindings.EnumerateObject())
            {
                if (ParseInputs(entry.Value, out var error) is { } events) result[entry.Name] = events;
                else problems.Add($"'{entry.Name}': {error}");
            }
        }
        catch (JsonException e)
        {
            problems.Add($"not valid JSON: {e.Message}");
        }
        return result;
    }

    /// <summary>
    /// Defaults with the player's bindings laid over them, per action. Player
    /// entries for actions the game doesn't have, and mouse buttons for the
    /// system menu, are reported and ignored. A default input the player put on
    /// another action is taken off the action that only had it by default, so one
    /// press doesn't fire both.
    /// </summary>
    public static Dictionary<string, InputEvent[]> Merge(
        IReadOnlyDictionary<string, InputEvent[]> defaults, IReadOnlyDictionary<string, InputEvent[]> user, List<string> problems)
    {
        var merged = new Dictionary<string, InputEvent[]>(defaults);
        var rebound = new List<string>();
        foreach (var (action, events) in user)
        {
            if (!defaults.ContainsKey(action)) problems.Add($"unknown action '{action}' (ignored)");
            // Every click (or scroll) would toggle the menu.
            else if (action == InputActions.SystemMenu && events.Any(e => e is InputEventMouseButton))
                problems.Add($"'{action}' can't be a mouse button (default kept)");
            else
            {
                merged[action] = events;
                rebound.Add(action);
            }
        }
        foreach (var action in defaults.Keys.Where(a => !rebound.Contains(a)))
        {
            var kept = new List<InputEvent>();
            foreach (var e in merged[action])
            {
                var owner = rebound.FirstOrDefault(other => merged[other].Any(u => SameInput(u, e)));
                if (owner is null) kept.Add(e);
                else problems.Add($"'{action}' loses its default {Describe(e)}, which this file binds to '{owner}'");
            }
            if (kept.Count != merged[action].Length) merged[action] = [.. kept];
        }
        return merged;
    }

    private static bool SameInput(InputEvent a, InputEvent b) => (a, b) switch
    {
        (InputEventKey x, InputEventKey y) => x.PhysicalKeycode == y.PhysicalKeycode,
        (InputEventMouseButton x, InputEventMouseButton y) => x.ButtonIndex == y.ButtonIndex,
        _ => false,
    };

    private static string Describe(InputEvent e) => e switch
    {
        InputEventKey k => OS.GetKeycodeString(k.PhysicalKeycode),
        InputEventMouseButton m => $"mouse button {m.ButtonIndex}",
        _ => e.AsText(),
    };

    /// <summary>Creates or replaces each action's events in the InputMap.</summary>
    public static void Apply(IReadOnlyDictionary<string, InputEvent[]> bindings)
    {
        foreach (var (action, events) in bindings)
        {
            if (InputMap.HasAction(action)) InputMap.ActionEraseEvents(action);
            else InputMap.AddAction(action);
            foreach (var e in events) InputMap.ActionAddEvent(action, e);
        }
    }

    private static InputEvent[]? ParseInputs(JsonElement value, out string? error)
    {
        error = null;
        if (value.ValueKind != JsonValueKind.Array)
        {
            error = "expected a list of input names";
            return null;
        }
        var events = new List<InputEvent>();
        foreach (var item in value.EnumerateArray())
        {
            var name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || EventFor(name.Trim()) is not { } e)
            {
                error = $"unknown input {item}";
                return null;
            }
            events.Add(e);
        }
        return [.. events];
    }

    /// <summary>The InputEvent for one input name, or null if the name is unknown.</summary>
    public static InputEvent? EventFor(string name)
    {
        var mouse = name switch
        {
            "MouseLeft" => MouseButton.Left,
            "MouseRight" => MouseButton.Right,
            "MouseMiddle" => MouseButton.Middle,
            "MouseBack" => MouseButton.Xbutton1,
            "MouseForward" => MouseButton.Xbutton2,
            "WheelUp" => MouseButton.WheelUp,
            "WheelDown" => MouseButton.WheelDown,
            _ => MouseButton.None,
        };
        if (mouse != MouseButton.None) return new InputEventMouseButton { ButtonIndex = mouse };

        // Single keys only: "Ctrl+A" style combinations would need modifier
        // matching rules nobody has designed yet.
        if (name.Contains('+')) return null;
        var key = OS.FindKeycodeFromString(name);
        if (key == Key.None || key == Key.Unknown) return null;
        // Physical keys, so WASD stays in place on AZERTY and other layouts.
        return new InputEventKey { PhysicalKeycode = key };
    }
}
