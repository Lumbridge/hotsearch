using System.Globalization;
using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>
/// Finds criteria of one parameter that together can never match (R45): the parameter does not repeat on the type and
/// has no <c>_has</c> before it, and the criteria want different codes, texts or references, or an empty range. Criteria
/// through the same chain are about one resource when no link of it repeats (A8). It warns only when that is certain, so
/// most pairs are left alone.
/// </summary>
internal static class NeverMatches
{
    // A resource date can be as wide as its precision: a year, with a day for the time zone. A range narrower than
    // that can still match a date of lower precision.
    private static readonly TimeSpan WidestDate = TimeSpan.FromDays(367);

    // The element types whose one value has one code, so two different codes cannot both match.
    private static readonly string[] OneCodeTypes = ["code", "boolean", "Coding", "Identifier", "ContactPoint", "string", "id", "uri", "canonical"];

    private static readonly string[] PointDateTypes = ["date", "dateTime", "instant"];

    private static readonly string[] NumberTypes = ["decimal", "integer", "positiveInt", "unsignedInt"];

    // Quantities that are one value. A Range or SampledData can match both ends of a gap.
    private static readonly string[] PointQuantityTypes =
        ["Quantity", "Age", "Duration", "Count", "Distance", "SimpleQuantity", "Money", "MoneyQuantity"];

    /// <summary>
    /// For each parameter whose criteria can never match together, the index of the criterion that makes it so, the
    /// chain before it, and the parameter code. At most one for each chain and parameter.
    /// </summary>
    /// <param name="criteria">The criteria of the request.</param>
    /// <param name="find">
    /// The parameter of a code at the end of a chain, or on the types of the search with no chain, when none of the types
    /// there repeats it and no link of the chain repeats; else null.
    /// </param>
    public static List<(int Index, IReadOnlyList<PathStep> Steps, string Code)> Find(
        IReadOnlyList<Criterion> criteria, Func<IReadOnlyList<PathStep>, string, ParameterDefinition?> find)
    {
        var found = new List<(int, IReadOnlyList<PathStep>, string)>();
        var groups = criteria
            .Select((c, i) => (Criterion: c as ParameterCriterion, Index: i))
            .Where(c => c.Criterion is not null && c.Criterion.Steps.All(s => s is ChainStep))
            .GroupBy(c => (Chain: string.Join('|', c.Criterion!.Steps.Select(s => s is ChainStep chain ? $"{chain.Code}:{chain.TargetType}" : string.Empty)), c.Criterion!.Code));
        foreach (var group in groups)
        {
            var items = group.Select(c => (c.Criterion!, c.Index)).ToList();
            var steps = items[0].Item1.Steps;
            if (items.Count < 2 || find(steps, group.Key.Code) is not { Repeats: false } parameter)
            {
                continue;
            }

            var index = parameter.Type switch
            {
                ParameterType.Token or ParameterType.String or ParameterType.Reference => FirstDisjoint(items, parameter),
                ParameterType.Date or ParameterType.Number or ParameterType.Quantity => FirstEmpty(items, parameter),
                _ => null,
            };
            if (index is { } i)
            {
                found.Add((i, steps, group.Key.Code));
            }
        }

        return found;
    }

    // The first criterion none of whose values can be equal to any value of an earlier criterion.
    private static int? FirstDisjoint(List<(ParameterCriterion Criterion, int Index)> items, ParameterDefinition parameter)
    {
        var usable = items.Where(c => IsCertain(c.Criterion, parameter)).ToList();
        for (var j = 1; j < usable.Count; j++)
        {
            for (var k = 0; k < j; k++)
            {
                if (usable[j].Criterion.Values.All(a => usable[k].Criterion.Values.All(b => Differ(a, b))))
                {
                    return usable[j].Index;
                }
            }
        }

        return null;
    }

    // Tokens with one code, exact strings and references, with values whose difference is certain.
    private static bool IsCertain(ParameterCriterion criterion, ParameterDefinition parameter) => parameter.Type switch
    {
        ParameterType.Token => criterion.Modifier is null && parameter.ElementTypes.Count > 0
            && parameter.ElementTypes.All(t => OneCodeTypes.Contains(t, StringComparer.Ordinal))
            && criterion.Values.All(v => v is TokenValue { Code: not null }),
        ParameterType.String => criterion.Modifier == Modifier.Exact && criterion.Values.All(v => v is TextValue),
        ParameterType.Reference => criterion.Modifier is null && criterion.Values.All(v => v is ReferenceValue { Version: null }),
        _ => false,
    };

    private static bool Differ(SearchValue a, SearchValue b) => (a, b) switch
    {
        (TokenValue x, TokenValue y) => !string.Equals(x.Code, y.Code, StringComparison.Ordinal),
        (TextValue x, TextValue y) => !string.Equals(x.Text, y.Text, StringComparison.Ordinal),
        (ReferenceValue x, ReferenceValue y) => string.Equals(x.Type, y.Type, StringComparison.Ordinal) && !string.Equals(x.Id, y.Id, StringComparison.Ordinal),
        _ => false,
    };

    // The first criterion after which the limits of the single values before it leave nothing. A list, a modifier or a
    // prefix such as ne or ap only widens what can match, so it is left out.
    private static int? FirstEmpty(List<(ParameterCriterion Criterion, int Index)> items, ParameterDefinition parameter)
    {
        var usable = items.Where(c => c.Criterion is { Modifier: null, Values.Count: 1 }
            && c.Criterion.Values[0] switch
            {
                OrderedValue o => o.Prefix is null or Prefix.Eq or Prefix.Gt or Prefix.Ge or Prefix.Lt or Prefix.Le,
                QuantityValue q => q.Prefix is null or Prefix.Eq or Prefix.Gt or Prefix.Ge or Prefix.Lt or Prefix.Le,
                _ => false,
            }).ToList();
        return parameter.Type switch
        {
            ParameterType.Date when parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => PointDateTypes.Contains(t, StringComparer.Ordinal)) =>
                FirstEmptyDates(usable),
            ParameterType.Number when parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => NumberTypes.Contains(t, StringComparer.Ordinal)) =>
                FirstEmptyNumbers(usable.Select(c => c.Criterion.Values[0] is OrderedValue o ? (c.Index, o.Prefix, o.Literal) : (c.Index, Prefix.Ne, string.Empty))),
            ParameterType.Quantity when parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => PointQuantityTypes.Contains(t, StringComparer.Ordinal)) => usable
                .Select(c => (c.Index, Value: c.Criterion.Values[0] as QuantityValue))
                .Where(c => c.Value is not null)
                .GroupBy(c => (c.Value!.System, c.Value.Unit))
                .Select(g => FirstEmptyNumbers(g.Select(c => (c.Index, c.Value!.Prefix, c.Value.Number))))
                .Where(i => i is not null)
                .Min(),
            _ => null,
        };
    }

    // A resource date is a span [rs, re) no wider than WidestDate. gt X needs re after the end of X, ge X re after its
    // start, lt X rs before its start, le X rs before its end, and a date alone the span inside X.
    private static int? FirstEmptyDates(List<(ParameterCriterion Criterion, int Index)> items)
    {
        var (loRs, hiRs, loRe, hiRe) = (DateTime.MinValue, DateTime.MaxValue, DateTime.MinValue, DateTime.MaxValue);
        foreach (var (criterion, index) in items)
        {
            var value = (OrderedValue)criterion.Values[0];
            if (ValueReader.DateSpan(value.Literal) is not var (start, end))
            {
                continue;
            }

            switch (value.Prefix)
            {
                case Prefix.Gt:
                    loRe = Max(loRe, end);
                    break;
                case Prefix.Ge:
                    loRe = Max(loRe, start);
                    break;
                case Prefix.Lt:
                    hiRs = Min(hiRs, start);
                    break;
                case Prefix.Le:
                    hiRs = Min(hiRs, end);
                    break;
                default:
                    (loRs, hiRe) = (Max(loRs, start), Min(hiRe, end));
                    break;
            }

            if (loRs >= hiRs || loRe >= hiRe || loRs >= hiRe
                || (loRe != DateTime.MinValue && hiRs != DateTime.MaxValue && loRe - hiRs >= WidestDate))
            {
                return index;
            }
        }

        return null;
    }

    // A resource number is exact, and a search number covers half a unit of its last digit either way. Only limits that
    // cannot meet whatever the precision count.
    private static int? FirstEmptyNumbers(IEnumerable<(int Index, Prefix? Prefix, string Literal)> items)
    {
        decimal? low = null;
        decimal? high = null;
        foreach (var (index, prefix, literal) in items)
        {
            if (Range(literal) is not var (from, to))
            {
                continue;
            }

            if (prefix is null or Prefix.Eq or Prefix.Gt or Prefix.Ge)
            {
                low = low is { } l ? Math.Max(l, from) : from;
            }

            if (prefix is null or Prefix.Eq or Prefix.Lt or Prefix.Le)
            {
                high = high is { } h ? Math.Min(h, to) : to;
            }

            if (low >= high)
            {
                return index;
            }
        }

        return null;
    }

    // The number less and plus half a unit of its last digit, or null when it does not fit a decimal.
    private static (decimal From, decimal To)? Range(string literal)
    {
        if (!decimal.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        var exponentAt = literal.IndexOfAny(['e', 'E']);
        var mantissa = exponentAt < 0 ? literal : literal[..exponentAt];
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        var places = point < 0 ? 0 : mantissa.Length - point - 1;
        if (exponentAt >= 0)
        {
            if (!int.TryParse(literal.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent))
            {
                return null;
            }

            places -= exponent;
        }

        if (places is < -20 or > 20)
        {
            return null;
        }

        var half = 0.5m;
        for (var i = 0; i < Math.Abs(places); i++)
        {
            half = places > 0 ? half / 10 : half * 10;
        }

        try
        {
            return (value - half, value + half);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}
