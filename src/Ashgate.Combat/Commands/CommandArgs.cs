using System.Globalization;
using System.Numerics;
using System.Text;

namespace Ashgate.Combat.Commands;

/// <summary>Thrown by argument helpers; the registry turns it into an error result with the usage.</summary>
public sealed class CommandArgException(string message) : Exception(message);

/// <summary>The arguments after a command's name, with typed readers, and who runs it.</summary>
public sealed class CommandArgs(string command, IReadOnlyList<string> values, CommandCaller? caller = null)
{
    public string Command { get; } = command;

    /// <summary>Who runs the line; the offline console's own player when none was given.</summary>
    public CommandCaller Caller { get; } = caller ?? CommandCaller.Local;

    public IReadOnlyList<string> Values { get; } = values;
    public int Count => Values.Count;
    public string this[int index] => Values[index];

    public void ExpectAtMost(int count)
    {
        if (Count > count) throw new CommandArgException($"Too many arguments ({Count}, at most {count}).");
    }

    /// <summary>Requires exactly one of the given argument counts.</summary>
    public void ExpectCount(params int[] allowed)
    {
        if (!allowed.Contains(Count))
            throw new CommandArgException($"Expected {string.Join(" or ", allowed)} arguments, got {Count}.");
    }

    /// <summary>A finite number, written with a dot as the decimal separator.</summary>
    public float Float(int index)
    {
        if (index >= Count) throw new CommandArgException($"Missing argument {index + 1}.");
        var text = Values[index];
        if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
            return value;
        throw new CommandArgException($"'{text}' is not a number.");
    }

    public Vector3 Vector3(int first) => new(Float(first), Float(first + 1), Float(first + 2));

    /// <summary>
    /// Reads on/off (also true/false, 1/0). With no argument at
    /// <paramref name="index"/>, flips <paramref name="current"/>.
    /// </summary>
    public bool Toggle(int index, bool current)
    {
        if (index >= Count) return !current;
        return Values[index].ToLowerInvariant() switch
        {
            "on" or "true" or "1" => true,
            "off" or "false" or "0" => false,
            _ => throw new CommandArgException($"'{Values[index]}' is not on or off."),
        };
    }
}

/// <summary>Splits a command line into words. Double quotes group words that contain spaces.</summary>
public static class CommandLine
{
    /// <exception cref="FormatException">A quote is not closed.</exception>
    public static List<string> Split(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken) tokens.Add(current.ToString());
                current.Clear();
                hasToken = false;
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (inQuotes) throw new FormatException("A quote is not closed.");
        if (hasToken) tokens.Add(current.ToString());
        return tokens;
    }
}
