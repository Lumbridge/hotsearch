using HotSearch.Definitions;

namespace HotSearch.Demo.Tool;

/// <summary>Which type the search parameters panel shows.</summary>
public static class ParameterChoice
{
    /// <summary>
    /// The type that a person chose, else the type of the search, as long as the version has it; null when neither is
    /// a type of the version, as after a change of version.
    /// </summary>
    public static string? Shown(FhirVersion version, string? chosen, string? searched)
    {
        var types = FhirDefinitions.For(version).ResourceTypes;
        return new[] { chosen, searched }.FirstOrDefault(t => t is not null && types.Contains(t));
    }
}
