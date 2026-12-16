using System.Globalization;
using System.Text;

namespace HotSearch.Cli;

/// <summary>
/// How text is written to a terminal. Input can hold control characters, which a terminal would act on, and bidi
/// controls, which change the order in which a terminal shows the text, so nothing from the input is written as it is.
/// </summary>
internal static class Display
{
    /// <summary>Text from the input for people to read: each control character or bidi control becomes one space.</summary>
    public static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            builder.Append(IsControl(c) ? ' ' : c);
        }

        return builder.ToString();
    }

    /// <summary>A query: each control character or bidi control is percent-encoded, as the bytes of UTF-8.</summary>
    public static string EncodeControls(string query)
    {
        var builder = new StringBuilder(query.Length);
        foreach (var c in query)
        {
            builder.Append(IsControl(c) ? Uri.EscapeDataString(c.ToString()) : c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Writes a message. A message about a part of the text shows the text and carets under that part. The carets
    /// count the text elements of the text as it is shown, and not UTF-16 units, so that an emoji or an accent is one
    /// place on the screen, and a control character shown as a space is one place too.
    /// </summary>
    /// <param name="error">Where the message goes.</param>
    /// <param name="message">The message.</param>
    /// <param name="text">The text that the message's position is in.</param>
    /// <param name="source">What the message comes from, before its severity, such as <c>server</c>; or empty.</param>
    /// <param name="indent">Spaces before each line, for a message under a reading.</param>
    public static void WriteMessage(TextWriter error, Message message, string text, string source = "", string indent = "")
    {
        var label = message.Severity.ToString().ToLowerInvariant();
        error.WriteLine($"{indent}{(source.Length == 0 ? "" : source + " ")}{label}: {Clean(message.Text)}");
        if (message.Length > 0 && message.Start >= 0 && message.Start < text.Length)
        {
            var shown = Clean(text);

            // Clean changes no length, so a position in the text is the same position in what is shown.
            var starts = StringInfo.ParseCombiningCharacters(shown);
            var end = Math.Min(message.Start + message.Length, shown.Length);
            var first = ElementAt(starts, message.Start);
            var last = ElementAt(starts, end - 1);
            error.WriteLine(indent + "  " + shown);
            error.WriteLine(indent + "  " + new string(' ', first) + new string('^', last - first + 1));
        }

        foreach (var suggestion in message.Suggestions)
        {
            error.WriteLine($"{indent}  Suggestion: {Clean(suggestion)}");
        }
    }

    /// <summary>True for a control character, or a bidi control (from Unicode's list of them).</summary>
    private static bool IsControl(char c) =>
        char.IsControl(c) || c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>The number of the text element that holds the UTF-16 unit at a position.</summary>
    private static int ElementAt(int[] starts, int position)
    {
        var found = Array.BinarySearch(starts, position);
        return found >= 0 ? found : ~found - 1;
    }
}
