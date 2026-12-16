using System.Diagnostics.CodeAnalysis;

namespace HotSearch.Definitions;

/// <summary>
/// The rules of one FHIR version that the official definitions do not contain: which modifiers and prefixes are
/// valid, which underscore parameters exist, and how an include is repeated. Instances do not change and are safe to
/// share between threads.
/// </summary>
internal sealed class VersionRules
{
    private static readonly Lazy<VersionRules>[] Cache =
        [.. Enum.GetValues<FhirVersion>().Select(v => new Lazy<VersionRules>(() => new VersionRules(v)))];

    private static readonly string[] CommonParameters =
    [
        "_id", "_lastUpdated", "_tag", "_profile", "_security", "_text", "_content", "_list", "_has", "_type", "_query",
        "_filter", "_sort", "_count", "_include", "_revinclude", "_summary", "_elements", "_contained", "_containedType",
        "_format", "_pretty",
    ];

    private static readonly string[] R4Parameters = ["_source", "_total"];

    private static readonly string[] R5Parameters = ["_in", "_language", "_maxresults", "_graph", "_score"];

    private readonly FhirVersion _version;
    private readonly HashSet<string> _underscoreParameters;

    private VersionRules(FhirVersion version)
    {
        _version = version;
        IEnumerable<string> names = CommonParameters;
        if (version >= FhirVersion.R4)
        {
            names = names.Concat(R4Parameters);
        }

        if (version >= FhirVersion.R5)
        {
            names = names.Concat(R5Parameters);
        }

        _underscoreParameters = new HashSet<string>(names, StringComparer.Ordinal);
    }

    /// <summary>The rules of a version. Each version has one instance.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The version is not a known value.</exception>
    public static VersionRules For(FhirVersion version)
    {
        if (!Enum.IsDefined(version))
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown FHIR version.");
        }

        return Cache[(int)version].Value;
    }

    /// <summary>The word that repeats an include on included resources: "recurse" in STU3, "iterate" after.</summary>
    public string IterateWord => _version == FhirVersion.Stu3 ? "recurse" : "iterate";

    /// <summary>True when an include can be the wildcard <c>*</c> alone (R5). <c>Type:*</c> is allowed in every version.</summary>
    public bool AllowsFullIncludeWildcard => _version >= FhirVersion.R5;

    /// <summary>True when the modifier is valid on the parameter in this version.</summary>
    /// <remarks><see cref="Modifier.OfType"/> is also allowed only when the element type includes Identifier.</remarks>
    public bool Allows(Modifier modifier, ParameterDefinition parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        var r4 = _version >= FhirVersion.R4;
        var r5 = _version >= FhirVersion.R5;
        return parameter.Type switch
        {
            ParameterType.String => modifier is Modifier.Missing or Modifier.Exact or Modifier.Contains or Modifier.Text,
            ParameterType.Token => modifier switch
            {
                Modifier.Missing or Modifier.Text or Modifier.Not or Modifier.Above or Modifier.Below or Modifier.In
                    or Modifier.NotIn => true,
                Modifier.OfType => r4 && parameter.ElementTypes.Contains("Identifier"),
                Modifier.CodeText or Modifier.TextAdvanced => r5,
                _ => false,
            },
            ParameterType.Reference => modifier switch
            {
                Modifier.Missing => true,
                Modifier.Identifier or Modifier.Above or Modifier.Below => r4,
                Modifier.CodeText or Modifier.TextAdvanced or Modifier.NotIn or Modifier.Text => r5,
                _ => false,
            },
            ParameterType.Uri => modifier switch
            {
                Modifier.Missing or Modifier.Above or Modifier.Below => true,
                Modifier.Contains => r5,
                _ => false,
            },
            ParameterType.Number or ParameterType.Date or ParameterType.Quantity => modifier == Modifier.Missing,
            _ => false,
        };
    }

    /// <summary>True when a value of this parameter type can start with a prefix such as <c>gt</c>: number, date and quantity.</summary>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "The rule is the same in every version today, but belongs to the version's rules.")]
    public bool AllowsPrefix(ParameterType type) =>
        type is ParameterType.Number or ParameterType.Date or ParameterType.Quantity;

    /// <summary>
    /// True when the name is a search or result parameter that starts with an underscore, such as <c>_count</c>, in
    /// this version. Names are case-sensitive.
    /// </summary>
    public bool HasParameter(string underscoreName)
    {
        ArgumentNullException.ThrowIfNull(underscoreName);
        return _underscoreParameters.Contains(underscoreName);
    }
}
