using System.Globalization;
using System.Text;

namespace HotSearch.Cli;

/// <summary>
/// How text is written to a terminal. Input can hold control characters, which a terminal would act on, so nothing
/// from the input is written as it is.
/// </summary>
internal static class Display
{
    /// <summary>Text from the input for people to read: each control character becomes one space.</summary>
    public static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
        }

        return builder.ToString();
    }

    /// <summary>A query: each control character is percent-encoded, as the bytes of UTF-8.</summary>
    public static string EncodeControls(string query)
    {
        var builder = new StringBuilder(query.Length);
        foreach (var c in query)
        {
            builder.Append(char.IsControl(c) ? Uri.EscapeDataString(c.ToString()) : c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Writes a message. A message about a part of the text shows the text and carets under that part. The carets
    /// count text elements and not UTF-16 units, so that an emoji or an accent is one place on the screen.
    /// </summary>
    /// <param name="error">Where the message goes.</param>
    /// <param name="message">The message.</param>
    /// <param name="text">The text that the message's position is in.</param>
    /// <param name="source">What the message comes from, before its severity, such as <c>server</c>; or empty.</param>
    public static void WriteMessage(TextWriter error, Message message, string text, string source = "")
    {
        var label = message.Severity.ToString().ToLowerInvariant();
        error.WriteLine($"{(source.Length == 0 ? "" : source + " ")}{label}: {Clean(message.Text)}");
        if (message.Length > 0 && message.Start >= 0 && message.Start < text.Length)
        {
            var length = Math.Min(message.Length, text.Length - message.Start);
            var before = new StringInfo(text[..message.Start]).LengthInTextElements;
            var under = Math.Max(1, new StringInfo(text.Substring(message.Start, length)).LengthInTextElements);
            error.WriteLine("  " + Clean(text));
            error.WriteLine("  " + new string(' ', before) + new string('^', under));
        }

        foreach (var suggestion in message.Suggestions)
        {
            error.WriteLine($"  Suggestion: {Clean(suggestion)}");
        }
    }
}
