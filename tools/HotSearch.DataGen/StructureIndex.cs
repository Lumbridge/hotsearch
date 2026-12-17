using System.Text.Json;

namespace HotSearch.DataGen;

/// <summary>One element of a StructureDefinition snapshot. A prohibited element has max 0.</summary>
internal sealed record ElementInfo(
    string Path,
    bool Repeats,
    IReadOnlyList<ElementType> Types,
    string? ContentReference,
    string? RequiredValueSet,
    int Min,
    bool Prohibited);

/// <summary>
/// One allowed type of an element, with the target types of a reference and the profile that the value conforms to,
/// such as SimpleQuantity.
/// </summary>
internal sealed record ElementType(string Code, IReadOnlyList<string> Targets, string? Profile = null);

/// <summary>A resource or data type definition.</summary>
internal sealed record StructureInfo(string Name, string Type, bool IsResource, bool IsAbstract, string? Base,
    IReadOnlyDictionary<string, ElementInfo> Elements);

/// <summary>The resource and data type definitions of one version, read from profiles-resources.json and profiles-types.json.</summary>
internal sealed class StructureIndex
{
    private const string FhirTypeExtension = "http://hl7.org/fhir/StructureDefinition/structuredefinition-fhir-type";
    private readonly Dictionary<string, StructureInfo> _byName = new(StringComparer.Ordinal);

    public StructureIndex(JsonElement resourcesBundle, JsonElement typesBundle)
    {
        foreach (var bundle in new[] { resourcesBundle, typesBundle })
        {
            foreach (var sd in Json.Resources(bundle, "StructureDefinition"))
            {
                var kind = Json.String(sd, "kind");
                if (kind is not ("resource" or "complex-type" or "primitive-type"))
                {
                    continue;
                }

                // Profiles such as SimpleQuantity are constraints; their paths start with the base type.
                var name = Json.String(sd, "name")!;
                var derivation = Json.String(sd, "derivation");
                if (kind == "resource" && derivation == "constraint")
                {
                    continue;
                }

                var info = new StructureInfo(
                    name,
                    Json.String(sd, "type") ?? name,
                    kind == "resource",
                    sd.TryGetProperty("abstract", out var a) && a.GetBoolean(),
                    LastSegment(Json.String(sd, "baseDefinition")),
                    ReadElements(sd));
                _byName.TryAdd(name, info);
            }
        }
    }

    public IEnumerable<StructureInfo> Resources => _byName.Values.Where(s => s.IsResource);

    public StructureInfo? Get(string name) => _byName.GetValueOrDefault(name);

    /// <summary>True when <paramref name="type"/> is <paramref name="ancestor"/> or derives from it.</summary>
    public bool DerivesFrom(string type, string ancestor)
    {
        for (var current = Get(type); current is not null; current = current.Base is null ? null : Get(current.Base))
        {
            if (current.Name == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    public static string? LastSegment(string? url)
    {
        if (url is null)
        {
            return null;
        }

        var bar = url.IndexOf('|', StringComparison.Ordinal);
        if (bar >= 0)
        {
            url = url[..bar];
        }

        return url[(url.LastIndexOf('/') + 1)..];
    }

    private static Dictionary<string, ElementInfo> ReadElements(JsonElement sd)
    {
        var elements = new Dictionary<string, ElementInfo>(StringComparer.Ordinal);
        if (!sd.TryGetProperty("snapshot", out var snapshot))
        {
            return elements;
        }

        foreach (var e in snapshot.GetProperty("element").EnumerateArray())
        {
            var path = Json.String(e, "path")!;
            var max = Json.String(e, "max");
            var types = new List<ElementType>();
            if (e.TryGetProperty("type", out var typeArray))
            {
                foreach (var t in typeArray.EnumerateArray())
                {
                    types.Add(new ElementType(TypeCode(t), Targets(t), Profile(t)));
                }
            }

            var contentReference = Json.String(e, "contentReference");
            if (contentReference is not null)
            {
                contentReference = contentReference[(contentReference.IndexOf('#', StringComparison.Ordinal) + 1)..];
            }

            var min = e.TryGetProperty("min", out var minValue) && minValue.ValueKind == JsonValueKind.Number
                ? minValue.GetInt32()
                : 0;
            elements.TryAdd(path,
                new ElementInfo(path, max != "1", types, contentReference, RequiredValueSet(e), min, max == "0"));
        }

        return elements;
    }

    private static string TypeCode(JsonElement type)
    {
        var code = Json.String(type, "code") ?? "";
        if (!code.StartsWith("http://hl7.org/fhirpath/System.", StringComparison.Ordinal))
        {
            return code;
        }

        // R4 and R5 give id and primitive values a FHIRPath system type, with the FHIR type in an extension.
        if (type.TryGetProperty("extension", out var extensions))
        {
            foreach (var x in extensions.EnumerateArray())
            {
                if (Json.String(x, "url") == FhirTypeExtension)
                {
                    return Json.String(x, "valueUrl") ?? Json.String(x, "valueUri") ?? code;
                }
            }
        }

        return code["http://hl7.org/fhirpath/System.".Length..].ToLowerInvariant();
    }

    private static List<string> Targets(JsonElement type)
    {
        var targets = new List<string>();
        if (!type.TryGetProperty("targetProfile", out var profile))
        {
            return targets;
        }

        // STU3 gives one string; R4 and R5 give an array.
        if (profile.ValueKind == JsonValueKind.String)
        {
            targets.Add(LastSegment(profile.GetString())!);
        }
        else
        {
            targets.AddRange(profile.EnumerateArray().Select(p => LastSegment(p.GetString())!));
        }

        return targets;
    }

    private static string? Profile(JsonElement type)
    {
        // STU3 gives one string; R4 and R5 give an array.
        if (!type.TryGetProperty("profile", out var profile))
        {
            return null;
        }

        var url = profile.ValueKind == JsonValueKind.String
            ? profile.GetString()
            : profile.EnumerateArray().Select(p => p.GetString()).FirstOrDefault();
        return LastSegment(url);
    }

    private static string? RequiredValueSet(JsonElement element)
    {
        if (!element.TryGetProperty("binding", out var binding) || Json.String(binding, "strength") != "required")
        {
            return null;
        }

        var url = Json.String(binding, "valueSet") ?? Json.String(binding, "valueSetUri");
        if (url is null && binding.TryGetProperty("valueSetReference", out var reference))
        {
            url = Json.String(reference, "reference");
        }

        if (url is null)
        {
            return null;
        }

        var bar = url.IndexOf('|', StringComparison.Ordinal);
        return bar >= 0 ? url[..bar] : url;
    }
}
