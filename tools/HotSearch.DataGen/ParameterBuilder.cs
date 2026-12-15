using System.Text.Json;
using System.Text.RegularExpressions;

namespace HotSearch.DataGen;

internal sealed record GeneratedComponent(string Code, string Expression);

internal sealed record GeneratedParameter(string Resource, string Code, string Type, string Description,
    string? Expression, bool Repeats, bool AnyTarget, IReadOnlyList<string> ElementTypes, IReadOnlyList<string> Codes,
    IReadOnlyList<string> Targets, IReadOnlyList<GeneratedComponent> Components);

/// <summary>Makes one parameter definition for each resource and code from search-parameters.json.</summary>
internal sealed partial class ParameterBuilder(StructureIndex structures, ValueSetIndex valueSets, IReadOnlyList<string> concreteTypes)
{
    private readonly PathResolver _paths = new(structures);

    /// <summary>Parts of expressions that could not be followed, for the summary.</summary>
    public List<string> Unresolved { get; } = [];

    public List<GeneratedParameter> Build(JsonElement bundle)
    {
        var searchParameters = Json.Resources(bundle, "SearchParameter").ToList();
        var codesByUrl = searchParameters.ToDictionary(p => Json.String(p, "url")!, p => Json.String(p, "code")!, StringComparer.Ordinal);
        var result = new List<GeneratedParameter>();
        foreach (var sp in searchParameters)
        {
            var components = Components(sp, codesByUrl);
            foreach (var resource in Json.Strings(sp, "base"))
            {
                if (structures.Get(resource) is not { IsResource: true })
                {
                    throw new InvalidOperationException($"{Json.String(sp, "id")} has the unknown base {resource}.");
                }

                result.Add(ForResource(sp, resource, components));
            }
        }

        var duplicate = result.GroupBy(p => (p.Resource, p.Code)).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"{duplicate.Key.Resource} has two parameters named {duplicate.Key.Code}.");
        }

        return result.OrderBy(p => p.Resource, StringComparer.Ordinal).ThenBy(p => p.Code, StringComparer.Ordinal).ToList();
    }

    /// <summary>Fails unless the parameters that have comparators are exactly the number, date and quantity ones.</summary>
    public static void CheckComparators(JsonElement bundle)
    {
        var wrong = Json.Resources(bundle, "SearchParameter")
            .Where(p => p.TryGetProperty("comparator", out _) != (Json.String(p, "type") is "number" or "date" or "quantity"))
            .Select(p => Json.String(p, "id"))
            .ToList();
        if (wrong.Count > 0)
        {
            throw new InvalidOperationException("Comparators do not match the parameter types: " + string.Join(", ", wrong));
        }
    }

    private GeneratedParameter ForResource(JsonElement sp, string resource, IReadOnlyList<GeneratedComponent> components)
    {
        var code = Json.String(sp, "code")!;
        var type = Json.String(sp, "type")!;
        var parts = PartsFor(Json.String(sp, "expression"), resource);
        var results = parts.Select(p => (Part: p, Result: _paths.Resolve(p))).ToList();
        foreach (var (part, r) in results.Where(r => !r.Result.Resolved))
        {
            Unresolved.Add($"{resource}.{code}: {part}");
        }

        var allResolved = results.Count > 0 && results.All(r => r.Result.Resolved);
        var ends = results.Where(r => r.Result.Resolved).SelectMany(r => r.Result.Ends).ToList();
        var elementTypes = ends.Select(e => e.Type!.Code).Distinct().Order(StringComparer.Ordinal).ToList();
        var targets = Targets(sp, allResolved ? ends : null);
        return new GeneratedParameter(
            resource,
            code,
            type,
            Description(Json.String(sp, "description") ?? "", resource),
            parts.Count == 0 ? null : string.Join(" | ", parts),
            !allResolved || results.Any(r => r.Result.Repeats),
            type == "reference" && targets.Count >= concreteTypes.Count * 0.9,
            elementTypes,
            type == "token" && allResolved ? RequiredCodes(ends) : [],
            targets,
            components);
    }

    /// <summary>The parts of a union expression that belong to the resource.</summary>
    private List<string> PartsFor(string? expression, string resource)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return [];
        }

        var parts = PathResolver.SplitUnion(expression);
        var own = parts.Where(p => PathResolver.RootName(p) == resource).ToList();
        if (own.Count > 0)
        {
            return own;
        }

        // A part on an abstract base, such as Resource.id, applies to the types that derive from it.
        return parts.Where(p => structures.Get(PathResolver.RootName(p)) is { IsAbstract: true } s
            && structures.DerivesFrom(resource, s.Name)).ToList();
    }

    private List<string> RequiredCodes(List<PathPosition> ends)
    {
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var end in ends)
        {
            // A test such as exists() has no element, and its values are true or false.
            var list = end.Element is null ? null : end.Element.RequiredValueSet is { } url ? valueSets.Codes(url) : null;
            if (list is null)
            {
                return [];
            }

            codes.UnionWith(list);
        }

        return codes.ToList();
    }

    /// <summary>The declared targets, narrowed to the ones the resource's own elements allow.</summary>
    private static List<string> Targets(JsonElement sp, List<PathPosition>? ends)
    {
        var declared = Json.Strings(sp, "target").Distinct().Order(StringComparer.Ordinal).ToList();
        if (ends is null || ends.Count == 0 || ends.Any(e => e.Targets.Count == 0 || e.Targets.Contains("Resource")))
        {
            return declared;
        }

        var allowed = ends.SelectMany(e => e.Targets).ToHashSet(StringComparer.Ordinal);
        var narrowed = declared.Where(allowed.Contains).ToList();
        return narrowed.Count > 0 ? narrowed : declared;
    }

    private static List<GeneratedComponent> Components(JsonElement sp, Dictionary<string, string> codesByUrl)
    {
        var result = new List<GeneratedComponent>();
        if (!sp.TryGetProperty("component", out var components))
        {
            return result;
        }

        foreach (var c in components.EnumerateArray())
        {
            // STU3 gives { "reference": "..." }; R4 and R5 give the canonical URL as a string.
            var definition = c.GetProperty("definition");
            var url = definition.ValueKind == JsonValueKind.String ? definition.GetString()! : Json.String(definition, "reference")!;
            var code = codesByUrl.GetValueOrDefault(url) ?? CodeFromUrl(sp, url)
                ?? throw new InvalidOperationException($"{Json.String(sp, "id")} has the unknown component {url}.");
            result.Add(new GeneratedComponent(code, Json.String(c, "expression") ?? ""));
        }

        return result;
    }

    /// <summary>
    /// Some official components name a URL that no SearchParameter has, such as
    /// SearchParameter/Observation-code in STU3. Such a URL ends in "{Resource}-{code}" for a base of the parameter.
    /// </summary>
    private static string? CodeFromUrl(JsonElement sp, string url)
    {
        var tail = url[(url.LastIndexOf('/') + 1)..];
        var resource = Json.Strings(sp, "base").FirstOrDefault(b => tail.StartsWith(b + "-", StringComparison.Ordinal));
        return resource is null ? null : tail[(resource.Length + 1)..];
    }

    /// <summary>For a shared parameter, the description line of the resource; else the whole description.</summary>
    private static string Description(string description, string resource)
    {
        description = description.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        foreach (Match m in ResourceLine().Matches(description))
        {
            if (m.Groups[1].Value == resource)
            {
                return m.Groups[2].Value.Trim();
            }
        }

        return description;
    }

    [GeneratedRegex(@"^\* \[(\w+)\]\([^)]*\): (.*)$", RegexOptions.Multiline)]
    private static partial Regex ResourceLine();
}
