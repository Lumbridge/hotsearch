using System.Text.Json;

namespace HotSearch.DataGen;

/// <summary>
/// Expands value sets from valuesets.json. A value set is expanded only when every include and exclude names
/// concepts, or names a whole code system that the same file holds in full. Otherwise there is no code list.
/// </summary>
internal sealed class ValueSetIndex
{
    private readonly Dictionary<string, JsonElement> _valueSets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _codeSystems = new(StringComparer.Ordinal);

    public ValueSetIndex(JsonElement bundle)
    {
        foreach (var vs in Json.Resources(bundle, "ValueSet"))
        {
            _valueSets.TryAdd(Json.String(vs, "url")!, vs);
        }

        foreach (var cs in Json.Resources(bundle, "CodeSystem"))
        {
            _codeSystems.TryAdd(Json.String(cs, "url")!, cs);
        }
    }

    /// <summary>The codes of the value set, or null when the file cannot give all of them.</summary>
    public IReadOnlyList<string>? Codes(string valueSetUrl)
    {
        if (!_valueSets.TryGetValue(valueSetUrl, out var vs) || !vs.TryGetProperty("compose", out var compose)
            || !compose.TryGetProperty("include", out var includes))
        {
            return null;
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var include in includes.EnumerateArray())
        {
            var part = ComponentCodes(include);
            if (part is null)
            {
                return null;
            }

            codes.UnionWith(part);
        }

        if (compose.TryGetProperty("exclude", out var excludes))
        {
            foreach (var exclude in excludes.EnumerateArray())
            {
                var part = ComponentCodes(exclude);
                if (part is null)
                {
                    return null;
                }

                codes.ExceptWith(part);
            }
        }

        return codes.Count == 0 ? null : codes.Order(StringComparer.Ordinal).ToList();
    }

    private List<string>? ComponentCodes(JsonElement component)
    {
        if (component.TryGetProperty("filter", out _) || component.TryGetProperty("valueSet", out _))
        {
            return null;
        }

        if (component.TryGetProperty("concept", out var concepts))
        {
            return concepts.EnumerateArray().Select(c => Json.String(c, "code")!).ToList();
        }

        var system = Json.String(component, "system");
        if (system is null || !_codeSystems.TryGetValue(system, out var cs) || Json.String(cs, "content") != "complete")
        {
            return null;
        }

        var codes = new List<string>();
        AddConcepts(cs, codes);
        return codes;
    }

    private static void AddConcepts(JsonElement parent, List<string> codes)
    {
        if (!parent.TryGetProperty("concept", out var concepts))
        {
            return;
        }

        foreach (var concept in concepts.EnumerateArray())
        {
            codes.Add(Json.String(concept, "code")!);
            AddConcepts(concept, codes);
        }
    }
}
