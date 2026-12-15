using System.Collections.ObjectModel;
using System.Text.Json;

namespace HotSearch.Definitions;

/// <summary>A resource type in a data file, abstract or concrete.</summary>
internal sealed record ResourceInfo(string Name, string? Base, bool IsAbstract, IReadOnlyList<string> Elements);

/// <summary>The contents of one embedded data file, made by tools/HotSearch.DataGen.</summary>
internal sealed record DefinitionData(
    IReadOnlyList<ResourceInfo> Resources,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Compartments,
    IReadOnlyList<ParameterDefinition> Parameters)
{
    public static DefinitionData Load(FhirVersion version)
    {
        var name = version switch
        {
            FhirVersion.Stu3 => "stu3",
            FhirVersion.R4 => "r4",
            FhirVersion.R5 => "r5",
            _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown FHIR version."),
        };

        using var stream = typeof(DefinitionData).Assembly.GetManifestResourceStream($"HotSearch.Definitions.Data.{name}.json")
            ?? throw new InvalidOperationException($"The {name} definitions are not embedded.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        var resources = root.GetProperty("resources").EnumerateArray()
            .Select(r => new ResourceInfo(
                r.GetProperty("name").GetString()!,
                OptionalString(r, "base"),
                r.TryGetProperty("abstract", out var a) && a.GetBoolean(),
                Strings(r, "elements")))
            .ToList();

        var compartments = root.GetProperty("compartments").EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!, c => (IReadOnlyList<string>)Strings(c, "members"), StringComparer.Ordinal);

        var parameters = root.GetProperty("parameters").EnumerateArray().Select(ReadParameter).ToList();
        return new DefinitionData(resources, compartments, parameters);
    }

    private static ParameterDefinition ReadParameter(JsonElement p) => new(
        p.GetProperty("resource").GetString()!,
        p.GetProperty("code").GetString()!,
        ParseType(p.GetProperty("type").GetString()!),
        p.GetProperty("description").GetString()!,
        OptionalString(p, "expression"),
        p.TryGetProperty("repeats", out var r) && r.GetBoolean(),
        p.TryGetProperty("anyTarget", out var t) && t.GetBoolean(),
        Strings(p, "elementTypes"),
        Strings(p, "codes"),
        Strings(p, "targets"),
        p.TryGetProperty("components", out var components)
            ? components.EnumerateArray()
                .Select(c => new CompositeComponent(c.GetProperty("code").GetString()!, c.GetProperty("expression").GetString()!))
                .ToArray()
                .AsReadOnly()
            : []);

    private static ParameterType ParseType(string type) => type switch
    {
        "number" => ParameterType.Number,
        "date" => ParameterType.Date,
        "string" => ParameterType.String,
        "token" => ParameterType.Token,
        "reference" => ParameterType.Reference,
        "composite" => ParameterType.Composite,
        "quantity" => ParameterType.Quantity,
        "uri" => ParameterType.Uri,
        "special" => ParameterType.Special,
        _ => throw new InvalidOperationException($"Unknown parameter type {type}."),
    };

    private static string? OptionalString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.GetString() : null;

    // Read-only wrappers, so that a caller cannot change the cached definitions.
    private static ReadOnlyCollection<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
            ? Array.AsReadOnly(v.EnumerateArray().Select(x => x.GetString()!).ToArray())
            : ReadOnlyCollection<string>.Empty;
}
