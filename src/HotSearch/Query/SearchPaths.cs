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
