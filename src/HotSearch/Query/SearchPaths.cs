using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>
/// Finds parameters along a search path. A list of types is where the path is; an empty list means any type, as in a
/// search on all types with no <c>_type</c>.
/// </summary>
internal static class SearchPaths
{
    /// <summary>The known types that a scope searches. Empty for all types.</summary>
    public static IReadOnlyList<string> ScopeTypes(SearchScope scope, FhirDefinitions definitions)
    {
        IEnumerable<string> types = scope switch
        {
            TypeScope t => [t.ResourceType],
            CompartmentScope { ResourceType: { } type } => [type],
            AllTypesScope all => all.Types,
            _ => [],
        };
        return [.. types.Where(t => IsType(t, definitions)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>True for a concrete resource type of the version. Every concrete type has the common parameters.</summary>
    public static bool IsType(string name, FhirDefinitions definitions) => definitions.ParametersFor(name).Count > 0;

    /// <summary>True for a compartment of the version, such as Patient.</summary>
    public static bool IsCompartment(string name, FhirDefinitions definitions) =>
        definitions.ResourceTypes.Any(t => definitions.IsInCompartment(name, t));

    /// <summary>True for a parameter that every type has, such as <c>_id</c>.</summary>
    public static bool IsCommon(ParameterDefinition parameter) => parameter.Resource is "Resource" or "DomainResource";

    /// <summary>The parameter on the first of the types that has it.</summary>
    public static ParameterDefinition? Find(IReadOnlyList<string> types, string code, FhirDefinitions definitions)
    {
        foreach (var type in types.Count > 0 ? types : definitions.ResourceTypes)
        {
            if (definitions.Find(type, code) is { } parameter)
            {
                return parameter;
            }
        }

        return null;
    }

    /// <summary>
    /// A parameter as every one of the types reads it (R111): the same parameter type, both true-or-false or neither,
    /// and the same parts. The result is the same in any order of the types. Its codes are the codes of all the types,
    /// or none when one type takes any code; its element types are those of all, so that a check that needs every
    /// element type to agree sees them all; its targets are those of any type. A type may still lack a code or a
    /// target: <see cref="RequestValidator"/> says so.
    /// </summary>
    /// <param name="types">The types.</param>
    /// <param name="code">The code of the parameter.</param>
    /// <param name="definitions">The definitions of the version.</param>
    /// <param name="every">
    /// True when every type must have it, as in a search of several types. False after a chain with no type (R132), where
    /// only the types that have it can match, so only they must agree.
    /// </param>
    /// <returns>
    /// The parameter, or null with the reason: a type that lacks it, or how the types that have it differ. Both are
    /// null when no type has it.
    /// </returns>
    public static (ParameterDefinition? Parameter, string? Lacking, string? Difference) Shared(
        IReadOnlyList<string> types, string code, FhirDefinitions definitions, bool every = true)
    {
        var sorted = types.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var found = sorted.Select(t => (Type: t, Parameter: definitions.Find(t, code))).ToList();
        var having = found.Where(f => f.Parameter is not null).Select(f => (f.Type, Parameter: f.Parameter!)).ToList();
        if (having.Count == 0)
        {
            return (null, null, null);
        }

        var difference = Difference(code, having);
        var lacking = every ? found.FirstOrDefault(f => f.Parameter is null).Type : null;
        if (lacking is not null || difference is not null)
        {
            return (null, lacking, difference);
        }

        var parameters = having.Select(h => h.Parameter).ToList();
        if (parameters.Count == 1)
        {
            return (parameters[0], null, null);
        }

        var first = parameters[0];
        return (first with
        {
            Repeats = parameters.Any(p => p.Repeats),
            AnyTarget = parameters.All(p => p.AnyTarget),
            ElementTypes = parameters.All(p => p.ElementTypes.Count > 0) ? [.. parameters.SelectMany(p => p.ElementTypes).Distinct(StringComparer.Ordinal)] : [],
            Codes = parameters.All(p => p.Codes.Count > 0) ? [.. parameters.SelectMany(p => p.Codes).Distinct(StringComparer.Ordinal)] : [],
            Targets = [.. parameters.SelectMany(p => p.Targets).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
        }, null, null);
    }

    /// <summary>A chain through a reference with each type that has the parameter after it, such as <c>subject:Patient</c>, for suggestions.</summary>
    public static IReadOnlyList<string> Naming(string reference, IReadOnlyList<string> types, string code, FhirDefinitions definitions) =>
        [.. types.Where(t => definitions.Find(t, code) is not null).Take(Suggestions.Limit).Select(t => $"{reference}:{t}")];

    // How the types that have a parameter read it differently, or null. The types are in ordinal order.
    private static string? Difference(string code, List<(string Type, ParameterDefinition Parameter)> having)
    {
        var kinds = having.GroupBy(h => Kind(h.Parameter), StringComparer.Ordinal).ToList();
        if (kinds.Count > 1)
        {
            var parts = kinds.Select(k => $"{Article(k.Key)} {k.Key} on {string.Join(", ", k.Select(h => h.Type))}");
            return $"{code} is {string.Join(" but ", parts)}, so one value cannot be read the same way for every type.";
        }

        var components = having.GroupBy(h => string.Join("$", h.Parameter.Components.Select(c => c.Code)), StringComparer.Ordinal).ToList();
        return components.Count > 1
            ? $"{code} has other parts on {string.Join(", ", components[1].Select(h => h.Type))} than on {string.Join(", ", components[0].Select(h => h.Type))}."
            : null;
    }

    // The kind of a parameter for R111: its parameter type, or true or false.
    private static string Kind(ParameterDefinition parameter) =>
        parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => t == "boolean")
            ? "true or false value"
            : parameter.Type switch
            {
                ParameterType.Number => "number",
                ParameterType.Date => "date",
                ParameterType.String => "string",
                ParameterType.Token => "token",
                ParameterType.Reference => "reference",
                ParameterType.Composite => "composite",
                ParameterType.Quantity => "quantity",
                ParameterType.Uri => "uri",
                _ => "special parameter",
            };

    private static string Article(string word) => word[0] is 'a' or 'e' or 'i' or 'o' or 'u' && !word.StartsWith("uri", StringComparison.Ordinal) ? "an" : "a";

    /// <summary>The types that a reference parameter on any of the types can refer to, in ordinal order.</summary>
    public static IReadOnlyList<string> Targets(IReadOnlyList<string> types, string code, FhirDefinitions definitions) =>
    [
        .. (types.Count > 0 ? types : definitions.ResourceTypes)
            .Select(t => definitions.Find(t, code))
            .Where(p => p is { Type: ParameterType.Reference })
            .SelectMany(p => p!.Targets)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>The parameter codes of the types, for suggestions.</summary>
    public static IEnumerable<string> Codes(IReadOnlyList<string> types, FhirDefinitions definitions) =>
        (types.Count > 0 ? types : definitions.ResourceTypes).SelectMany(t => definitions.ParametersFor(t)).Select(p => p.Code);

    /// <summary>
    /// For an underscore parameter that this version does not have, the first version that has it, such as R5 for
    /// <c>_in</c> in R4.
    /// </summary>
    public static FhirVersion? OtherVersionWith(string code, FhirVersion version)
    {
        if (!code.StartsWith('_') || VersionRules.For(version).HasParameter(code))
        {
            return null;
        }

        foreach (var other in Enum.GetValues<FhirVersion>())
        {
            if (VersionRules.For(other).HasParameter(code))
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>The name of a version as FHIR writes it.</summary>
    public static string VersionName(FhirVersion version) => version switch
    {
        FhirVersion.Stu3 => "STU3",
        FhirVersion.R4 => "R4",
        FhirVersion.R5 => "R5",
        _ => version.ToString(),
    };
}
