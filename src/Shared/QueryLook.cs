using System.Text.RegularExpressions;

namespace HotSearch;

/// <summary>Tells whether a text looks like a FHIR search query. The command line and the browser tool both use it.</summary>
internal static partial class QueryLook
{
    private static readonly string[] QueryStarts = ["http://", "https://", "GET ", "POST ", "[base]", "/"];

    /// <summary>
    /// True when the text looks like a query: it starts with an address, a method, <c>[base]</c> or <c>/</c>; with a
    /// word and a <c>?</c>; or with a word that starts with a capital and a <c>/</c> (<c>Patient/123/Observation</c>).
    /// It also looks like one when it has an <c>=</c> before its first space. Anything else is English.
    /// </summary>
    public static bool IsQuery(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        var space = trimmed.IndexOf(' ', StringComparison.Ordinal);
        var equals = trimmed.IndexOf('=', StringComparison.Ordinal);
        return QueryStarts.Any(s => trimmed.StartsWith(s, StringComparison.Ordinal))
            || WordAndQuestionMark().IsMatch(trimmed)
            || TypeAndSlash().IsMatch(trimmed)
            || (equals >= 0 && (space < 0 || equals < space));
    }

    [GeneratedRegex(@"\A[A-Za-z_$][A-Za-z0-9_$-]*\?", RegexOptions.CultureInvariant)]
    private static partial Regex WordAndQuestionMark();

    [GeneratedRegex(@"\A[A-Z][A-Za-z]*/", RegexOptions.CultureInvariant)]
    private static partial Regex TypeAndSlash();
}
