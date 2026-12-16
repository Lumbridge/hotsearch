namespace HotSearch.Definitions;

/// <summary>
/// The resource types, search parameters and compartments of one FHIR version, generated from the official
/// definitions. Instances do not change and are safe to share between threads.
/// </summary>
public sealed class FhirDefinitions
{
    private static readonly Lazy<FhirDefinitions>[] Cache =
        [.. Enum.GetValues<FhirVersion>().Select(v => new Lazy<FhirDefinitions>(() => Create(v)))];

    private static readonly ParameterDefinition[] HandWritten =
    [
        Special("_has", "Return resources that are referred to by other resources that match a search (a reverse chain)."),
        Special("_type", "Search more than one resource type, as a comma-separated list of types."),
        Special("_list", "Return the resources that a List resource refers to."),
        Special("_filter", "Search with the filter expression language."),
    ];

    private readonly DefinitionData _data;
    private readonly Dictionary<string, IReadOnlyList<ParameterDefinition>> _parametersByType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, ParameterDefinition>> _lookup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _rootElements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _compartments = new(StringComparer.Ordinal);

    private FhirDefinitions(FhirVersion version, DefinitionData data)
    {
        Version = version;
        Rules = VersionRules.For(version);
        _data = data;
        var resources = data.Resources.ToDictionary(r => r.Name, StringComparer.Ordinal);
        var parametersByResource = data.Parameters.ToLookup(p => p.Resource, StringComparer.Ordinal);
        foreach (var p in data.Parameters.Where(p => !resources.ContainsKey(p.Resource)))
        {
            throw new ArgumentException($"{p.Code} is for the unknown resource type {p.Resource}.", nameof(data));
        }

        var concrete = data.Resources.Where(r => !r.IsAbstract).Select(r => r.Name).Order(StringComparer.Ordinal).ToArray();
        ResourceTypes = Array.AsReadOnly(concrete);
        foreach (var type in concrete)
        {
            // The type's own parameters, then those of each abstract type it derives from.
            var byCode = new Dictionary<string, ParameterDefinition>(StringComparer.Ordinal);
            for (var r = resources[type]; ; r = resources[r.Base!])
            {
                foreach (var p in parametersByResource[r.Name])
                {
                    byCode.TryAdd(p.Code, p);
                }

                if (r.Base is null || !resources.ContainsKey(r.Base))
                {
                    break;
                }
            }

            _lookup[type] = byCode;
            _parametersByType[type] = Array.AsReadOnly(byCode.Values.OrderBy(p => p.Code, StringComparer.Ordinal).ToArray());
            _rootElements[type] = resources[type].Elements;
        }

        foreach (var (name, members) in data.Compartments)
        {
            _compartments[name] = new HashSet<string>(members, StringComparer.Ordinal);
        }
    }

    /// <summary>The definitions of a version. Each version is loaded once.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The version is not a known value.</exception>
    public static FhirDefinitions For(FhirVersion version)
    {
        if (!Enum.IsDefined(version))
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown FHIR version.");
        }

        return Cache[(int)version].Value;
    }

    /// <summary>The FHIR version.</summary>
    public FhirVersion Version { get; }

    /// <summary>The modifier, prefix and parameter rules of this version.</summary>
    internal VersionRules Rules { get; }

    /// <summary>The concrete resource types, in ordinal order. Abstract types such as DomainResource are not included.</summary>
    public IReadOnlyList<string> ResourceTypes { get; }

    /// <summary>The parameters of a resource type, its own and the common ones, in ordinal order of code.</summary>
    /// <returns>An empty list for an unknown resource type.</returns>
    public IReadOnlyList<ParameterDefinition> ParametersFor(string resourceType)
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        return _parametersByType.GetValueOrDefault(resourceType) ?? [];
    }

    /// <summary>Finds a parameter of a resource type. Names are compared ordinally and are case-sensitive.</summary>
    /// <returns>The parameter, or null when the type or the code is not known.</returns>
    public ParameterDefinition? Find(string resourceType, string code)
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        ArgumentNullException.ThrowIfNull(code);
        return _lookup.TryGetValue(resourceType, out var byCode) ? byCode.GetValueOrDefault(code) : null;
    }

    /// <summary>The reference parameters of <paramref name="fromType"/> that can refer to <paramref name="toType"/>.</summary>
    public IReadOnlyList<ParameterDefinition> Links(string fromType, string toType)
    {
        ArgumentNullException.ThrowIfNull(fromType);
        ArgumentNullException.ThrowIfNull(toType);
        return
        [
            .. ParametersFor(fromType).Where(p => p.Type == ParameterType.Reference && p.Targets.Contains(toType)),
        ];
    }

    /// <summary>The names of the top-level elements of a resource type, as used by _elements, such as birthDate.</summary>
    /// <returns>An empty list for an unknown resource type.</returns>
    public IReadOnlyList<string> RootElements(string resourceType)
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        return _rootElements.GetValueOrDefault(resourceType) ?? [];
    }

    /// <summary>True when the compartment, such as Patient, can contain the resource type.</summary>
    public bool IsInCompartment(string compartment, string resourceType)
    {
        ArgumentNullException.ThrowIfNull(compartment);
        ArgumentNullException.ThrowIfNull(resourceType);
        return _compartments.TryGetValue(compartment, out var members) && members.Contains(resourceType);
    }

    /// <summary>
    /// A copy of these definitions with more parameters. A parameter with the same resource and code as an existing
    /// one replaces it. The resource of a parameter can be a concrete type or an abstract type such as Resource.
    /// </summary>
    /// <exception cref="ArgumentException">A parameter is for an unknown resource type.</exception>
    public FhirDefinitions WithParameters(IEnumerable<ParameterDefinition> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        var added = extra.ToList();
        if (added.Any(p => p is null))
        {
            throw new ArgumentException("The list contains null.", nameof(extra));
        }

        var replaced = added.Select(p => (p.Resource, p.Code)).ToHashSet();
        var parameters = _data.Parameters.Where(p => !replaced.Contains((p.Resource, p.Code))).Concat(added).ToList();
        try
        {
            return new FhirDefinitions(Version, _data with { Parameters = parameters });
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException(e.Message, nameof(extra), e);
        }
    }

    private static FhirDefinitions Create(FhirVersion version)
    {
        var data = DefinitionData.Load(version);
        if (version == FhirVersion.R5)
        {
            return new FhirDefinitions(version, data);
        }

        // The official STU3 and R4 files do not list these parameters. R5 does.
        var missing = HandWritten.Where(h => !data.Parameters.Any(p => p.Resource == h.Resource && p.Code == h.Code));
        return new FhirDefinitions(version, data with { Parameters = [.. data.Parameters, .. missing] });
    }

    private static ParameterDefinition Special(string code, string description) =>
        new("Resource", code, ParameterType.Special, description, null, false, false, [], [], [], []);
}
