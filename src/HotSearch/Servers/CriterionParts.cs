using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Servers;

/// <summary>
/// A criterion taken apart for the server checks. Every kind of criterion is taken apart in <see cref="Of"/>, so that
/// a new kind is one more line there, and a kind that is not known is an error, never skipped.
/// </summary>
/// <param name="Name">The parameter name when it has no path, such as <c>_filter</c>; else null.</param>
/// <param name="Steps">The chains and reverse chains that could be read.</param>
/// <param name="Code">The last parameter of the path, or null when it is not known.</param>
/// <param name="Modifier">The modifier, or null when there is none or it cannot be read.</param>
/// <param name="HasModifier">True when a modifier is written, even one that cannot be read.</param>
/// <param name="Chained">True when the name has a chain.</param>
/// <param name="ReverseChained">True when the name has a <c>_has</c>.</param>
/// <param name="Values">The values that could be read.</param>
/// <param name="RawValue">The value as written, for a criterion that the reader could not read; else null.</param>
/// <param name="Option">For a result option that the reader could not read, such as <c>_count</c>, its name; else null.</param>
/// <param name="FirstName">
/// The first parameter name as written, before any modifier or chain, such as <c>_query</c> in <c>_query.x</c>; null
/// when the name is empty.
/// </param>
internal sealed record CriterionParts(
    string? Name,
    ValueList<PathStep> Steps,
    string? Code,
    Modifier? Modifier,
    bool HasModifier,
    bool Chained,
    bool ReverseChained,
    ValueList<SearchValue> Values,
    string? RawValue,
    string? Option,
    string? FirstName)
{
    // The names that the query reader reads as result options and includes, not as search parameters.
    private static readonly HashSet<string> OptionNames = new(StringComparer.Ordinal)
    {
        "_sort", "_count", "_include", "_revinclude", "_summary", "_elements", "_total", "_contained",
        "_containedType", "_maxresults", "_graph", "_score", "_format", "_pretty",
    };

    /// <summary>Takes a criterion apart.</summary>
    /// <param name="criterion">The criterion.</param>
    /// <param name="scopeTypes">The known types searched; empty for any type.</param>
    /// <param name="definitions">The definitions of the request's version.</param>
    /// <exception cref="ArgumentException">The criterion is of a kind that the server check does not know.</exception>
    public static CriterionParts Of(Criterion criterion, IReadOnlyList<string> scopeTypes, FhirDefinitions definitions) => criterion switch
    {
        ParameterCriterion p => new(
            p.Steps.Count == 0 ? p.Code : null,
            p.Steps,
            p.Code,
            p.Modifier,
            p.Modifier is not null,
            p.Steps.Any(s => s is ChainStep),
            p.Steps.Any(s => s is HasStep),
            p.Values,
            null,
            null,
            p.Steps.Count == 0 ? p.Code : p.Steps[0] is ChainStep chain ? chain.Code : "_has"),
        RawCriterion raw => FromRaw(raw.Name, raw.Value, scopeTypes, definitions),

        // The parameter _filter, with no modifier and no chain. Nothing inside the filter is taken apart or kept.
        FilterCriterion => new("_filter", [], "_filter", null, false, false, false, [], null, null, "_filter"),
        _ => throw new ArgumentException($"The server check does not know the kind of criterion {criterion.GetType().Name}.", nameof(criterion)),
    };

    // A raw criterion is still sent to the server, so its name is read as far as it can be.
    private static CriterionParts FromRaw(string name, string value, IReadOnlyList<string> scopeTypes, FhirDefinitions definitions)
    {
        var end = name.IndexOfAny([':', '.']);
        var baseName = end < 0 ? name : name[..end];
        var firstName = baseName.Length > 0 ? baseName : null;
        if (OptionNames.Contains(baseName))
        {
            return new(null, [], null, null, false, false, false, [], value, baseName, firstName);
        }

        if (NameReader.Read(name, scopeTypes, definitions).Name is { } read)
        {
            return new(
                read.Steps.Count == 0 ? read.Code : null,
                read.Steps,
                read.Code,
                read.Modifier,
                read.Modifier is not null,
                read.Steps.Any(s => s is ChainStep),
                read.Steps.Any(s => s is HasStep),
                [],
                value,
                null,
                firstName);
        }

        // A name that cannot be read: only its first parameter, on the types searched, is known.
        if (baseName == "_has")
        {
            return new(null, [], null, null, false, false, true, [], value, null, firstName);
        }

        var chained = name.Contains('.', StringComparison.Ordinal);
        if (chained)
        {
            ValueList<PathStep> steps = baseName.Length > 0 ? [new ChainStep(baseName, null)] : [];
            return new(null, steps, null, null, false, true, false, [], value, null, firstName);
        }

        var modifier = end < 0 ? null : SyntaxNames.ParseModifier(name[(end + 1)..]);
        return new(
            baseName.Length > 0 ? baseName : null,
            [],
            baseName.Length > 0 ? baseName : null,
            modifier,
            end >= 0,
            false,
            false,
            [],
            value,
            null,
            firstName);
    }
}
