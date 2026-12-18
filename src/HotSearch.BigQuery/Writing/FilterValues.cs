using System.Text;
using System.Text.RegularExpressions;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Reads the value of a <c>_filter</c> test as the <see cref="SearchValue"/> that the writer of its type reads. A number
/// or a date is not checked here. Its writer checks it and gives an error that does not repeat it.
/// </summary>
/// <remarks>
/// The systems <c>loinc</c>, <c>snomed</c>, <c>rxnorm</c> and <c>ucum</c> stand for their URLs, as the <c>_filter</c>
/// page says (R242). In a token or a quantity <c>\|</c>, <c>\,</c>, <c>\$</c> and <c>\\</c> stand for the character.
/// </remarks>
internal static partial class FilterValues
{
    private static readonly Dictionary<string, string> Systems = new(StringComparer.Ordinal)
    {
        ["loinc"] = "http://loinc.org",
        ["snomed"] = "http://snomed.info/sct",
        ["rxnorm"] = "http://www.nlm.nih.gov/research/umls/rxnorm",
        ["ucum"] = "http://unitsofmeasure.org",
    };

    /// <summary>
    /// The value of a test. For <c>pr</c> it is the value of <c>:missing</c>: <c>pr true</c> is <c>:missing=false</c>.
    /// Null when the value has no form for the type.
    /// </summary>
    internal static SearchValue? Read(ParameterType type, FilterOperator op, string value)
    {
        if (op == FilterOperator.Pr)
        {
            return value.Equals("true", StringComparison.OrdinalIgnoreCase) ? new BooleanValue(false)
                : value.Equals("false", StringComparison.OrdinalIgnoreCase) ? new BooleanValue(true)
                : null;
        }

        return type switch
        {
            ParameterType.Token => Token(value),
            ParameterType.String or ParameterType.Uri => new TextValue(value),
            ParameterType.Date or ParameterType.Number => new OrderedValue(PrefixOf(op), value),
            ParameterType.Quantity => Quantity(op, value),
            ParameterType.Reference => Reference(value),
            _ => null,
        };
    }

    // The prefix of the search with the operator's name. Null for an operator that no prefix has, such as co.
    private static Prefix? PrefixOf(FilterOperator op) => op switch
    {
        FilterOperator.Eq => Prefix.Eq,
        FilterOperator.Ne => Prefix.Ne,
        FilterOperator.Gt => Prefix.Gt,
        FilterOperator.Lt => Prefix.Lt,
        FilterOperator.Ge => Prefix.Ge,
        FilterOperator.Le => Prefix.Le,
        FilterOperator.Ap => Prefix.Ap,
        FilterOperator.Sa => Prefix.Sa,
        FilterOperator.Eb => Prefix.Eb,
        _ => null,
    };

    // system|code, |code, system| or code.
    private static TokenValue? Token(string value)
    {
        var parts = Split(value);
        return parts switch
        {
            [var code] when code.Length > 0 => new TokenValue(null, Unescape(code)),
            [var system, var code] when system.Length > 0 || code.Length > 0 =>
                new TokenValue(System(Unescape(system)), code.Length == 0 ? null : Unescape(code)),
            _ => null,
        };
    }

    // number or number|system|code.
    private static QuantityValue? Quantity(FilterOperator op, string value)
    {
        var parts = Split(value);
        return parts switch
        {
            [var number] => new QuantityValue(PrefixOf(op), Unescape(number), null, null),
            [var number, var system, var code] => new QuantityValue(
                PrefixOf(op),
                Unescape(number),
                system.Length == 0 ? null : System(Unescape(system)),
                code.Length == 0 ? null : Unescape(code)),
            _ => null,
        };
    }

    // Type/id, Type/id/_history/v or a bare id. An absolute URL, with the version after /_history/.
    private static SearchValue? Reference(string value)
    {
        if (value.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("urn:", StringComparison.OrdinalIgnoreCase))
        {
            var history = value.LastIndexOf("/_history/", StringComparison.Ordinal);
            var version = history < 0 ? null : value[(history + "/_history/".Length)..];
            return version is { Length: > 0 } && !version.Contains('/', StringComparison.Ordinal)
                ? new UrlReferenceValue(value[..history], version)
                : new UrlReferenceValue(value, null);
        }

        var match = ReferencePattern().Match(value);
        return match.Success
            ? new ReferenceValue(
                match.Groups[1].Success ? match.Groups[1].Value : null,
                match.Groups[2].Value,
                match.Groups[3].Success ? match.Groups[3].Value : null)
            : null;
    }

    private static string System(string system) => Systems.TryGetValue(system, out var url) ? url : system;

    // Splits on each | with no \ before it. The parts keep their escapes.
    private static List<string> Split(string value)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\')
            {
                i++;
            }
            else if (value[i] == '|')
            {
                parts.Add(value[start..i]);
                start = i + 1;
            }
        }

        parts.Add(value[start..]);
        return parts;
    }

    // \|, \,, \$ and \\ stand for the character. Any other \ is kept.
    private static string Unescape(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '|' or ',' or '$' or '\\')
            {
                i++;
            }

            result.Append(text[i]);
        }

        return result.ToString();
    }

    [GeneratedRegex(@"^(?:([A-Z][A-Za-z]*)/)?([^/]+)(?:/_history/([^/]+))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();
}
