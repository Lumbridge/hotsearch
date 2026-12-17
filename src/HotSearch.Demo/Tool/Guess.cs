using System.Text.RegularExpressions;

namespace HotSearch.Demo.Tool;

/// <summary>Guesses whether a text is English or a query so that the tool needs only one box.</summary>
public static partial class Guess
{
    private static readonly string[] QueryStarts = ["http://", "https://", "GET ", "POST ", "[base]", "/"];

    /// <summary>
    /// <see cref="Direction.ToEnglish"/> when the text looks like a query: it starts with an address, a method,
    /// <c>[base]</c> or <c>/</c>; with a word and a <c>?</c>; or with a word that starts with a capital and a <c>/</c>
    /// (<c>Patient/123/Observation</c>). It also looks like one when it has an <c>=</c> before its first space.
    /// Anything else is English.
    /// </summary>
    public static Direction Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        var space = trimmed.IndexOf(' ', StringComparison.Ordinal);
        var equals = trimmed.IndexOf('=', StringComparison.Ordinal);
        var isQuery = QueryStarts.Any(s => trimmed.StartsWith(s, StringComparison.Ordinal))
            || WordAndQuestionMark().IsMatch(trimmed)
            || TypeAndSlash().IsMatch(trimmed)
            || (equals >= 0 && (space < 0 || equals < space));
        return isQuery ? Direction.ToEnglish : Direction.ToQuery;
    }

    [GeneratedRegex(@"\A[A-Za-z_$][A-Za-z0-9_$-]*\?", RegexOptions.CultureInvariant)]
    private static partial Regex WordAndQuestionMark();

    [GeneratedRegex(@"\A[A-Z][A-Za-z]*/", RegexOptions.CultureInvariant)]
    private static partial Regex TypeAndSlash();
}
