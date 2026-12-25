using System.Text;

namespace Ashgate.Online.Diagnostics;

/// <summary>Makes text a peer sent safe for one log line.</summary>
public static class LogText
{
    /// <summary>
    /// Replaces every control and format character (line breaks, escape sequences, bidirectional overrides) with
    /// <c>?</c> and cuts the text at <paramref name="maxChars"/>, so a peer can't forge or hide log lines.
    /// </summary>
    public static string Clean(string? text, int maxChars = 80)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, maxChars + 3));
        foreach (var rune in text.EnumerateRunes())
        {
            if (sb.Length >= maxChars)
            {
                sb.Append("...");
                break;
            }
            var category = Rune.GetUnicodeCategory(rune);
            var unsafeChar = category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator;
            if (unsafeChar) sb.Append('?');
            else sb.Append(rune.ToString());
        }
        return sb.ToString();
    }
}
