namespace HotSearch.Demo;

/// <summary>What a part of a query is.</summary>
public enum QueryPartKind
{
    /// <summary>What is searched, before the question mark.</summary>
    Path,

    /// <summary>A character between two parts.</summary>
    Separator,

    /// <summary>The name of a parameter, with its modifier or chain.</summary>
    Name,

    /// <summary>The value of a parameter.</summary>
    Value,
}

/// <summary>A part of a query.</summary>
public sealed record QueryPart(QueryPartKind Kind, string Text);

/// <summary>
/// Splits a query so that the page can show names and values apart and break a long one between parameters.
/// </summary>
public static class QueryParts
{
    // The prefixes that FHIR puts before a date, a number or a quantity.
    private static readonly string[] Prefixes = ["eq", "ne", "gt", "lt", "ge", "le", "sa", "eb", "ap"];

    /// <summary>The parts in order. Joined again they are always the query.</summary>
    /// <param name="query">A query or a POST: the path, a new line and the form body.</param>
    public static IReadOnlyList<QueryPart> Split(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<QueryPart>();
        var question = query.IndexOfAny(['?', '\n']);
        Add(parts, QueryPartKind.Path, question < 0 ? query : query[..question]);
        if (question < 0)
        {
            return parts;
        }

        parts.Add(new QueryPart(QueryPartKind.Separator, query[question].ToString()));
        var first = true;
        foreach (var parameter in query[(question + 1)..].Split('&'))
        {
            if (!first)
            {
                parts.Add(new QueryPart(QueryPartKind.Separator, "&"));
            }

            first = false;
            var equals = parameter.IndexOf('=', StringComparison.Ordinal);
            Add(parts, QueryPartKind.Name, equals < 0 ? parameter : parameter[..equals]);
            if (equals >= 0)
            {
                parts.Add(new QueryPart(QueryPartKind.Separator, "="));
                Add(parts, QueryPartKind.Value, parameter[(equals + 1)..]);
            }
        }

        return parts;
    }

    /// <summary>
    /// How long the prefix at the start of a value is, such as gt in gt1980. Zero when it has none. The two letters of
    /// a prefix count only before a digit: gt1980 has one, gentle has none.
    /// </summary>
    /// <param name="value">The value of a parameter.</param>
    public static int PrefixLength(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length > 2 && char.IsAsciiDigit(value[2]) && Prefixes.Contains(value[..2], StringComparer.Ordinal) ? 2 : 0;
    }

    private static void Add(List<QueryPart> parts, QueryPartKind kind, string text)
    {
        if (text.Length > 0)
        {
            parts.Add(new QueryPart(kind, text));
        }
    }
}
