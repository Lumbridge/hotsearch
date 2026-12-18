using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HotSearch.DataGen;

/// <summary>
/// Writes a transaction Bundle with one resource of each concrete type. Each resource holds only its required
/// elements (min 1 or more). All values are synthetic. The bundle exists so a test FHIR store has a row for every
/// type and the exported column layout can be recorded.
/// </summary>
internal static class MinimalBundleWriter
{
    private const int MaxDepth = 8;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Writes the bundle and returns the number of entries.</summary>
    public static int Write(StructureIndex structures, ValueSetIndex valueSets, string path)
    {
        var filler = new Filler(structures, valueSets);
        var entries = new JsonArray();
        foreach (var resource in structures.Resources.Where(r => !r.IsAbstract).OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var id = "min-" + resource.Name.ToLowerInvariant();
            var body = new JsonObject { ["resourceType"] = resource.Name, ["id"] = id };
            filler.AddRequired(body, resource, resource.Type, 0);
            entries.Add(new JsonObject
            {
                ["resource"] = body,
                ["request"] = new JsonObject { ["method"] = "PUT", ["url"] = resource.Name + "/" + id },
            });
        }

        var bundle = new JsonObject
        {
            ["resourceType"] = "Bundle",
            ["type"] = "transaction",
            ["entry"] = entries,
        };

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, bundle.ToJsonString(Options) + "\n", new UTF8Encoding(false));
        foreach (var note in filler.Notes.Order(StringComparer.Ordinal))
        {
            Console.WriteLine("  note: " + note);
        }

        return entries.Count;
    }

    private sealed class Filler(StructureIndex structures, ValueSetIndex valueSets)
    {
        public SortedSet<string> Notes { get; } = new(StringComparer.Ordinal);

        /// <summary>Adds each required child of <paramref name="contextPath"/> to <paramref name="target"/>.</summary>
        public void AddRequired(JsonObject target, StructureInfo structure, string contextPath, int depth)
        {
            var prefix = contextPath + ".";
            foreach (var element in structure.Elements.Values)
            {
                if (element.Min < 1 || !element.Path.StartsWith(prefix, StringComparison.Ordinal)
                    || element.Path.IndexOf('.', prefix.Length) >= 0)
                {
                    continue;
                }

                var baseName = element.Path[prefix.Length..];
                var name = baseName;
                var node = Override(structure, baseName, element) ?? Value(structure, element, depth + 1, out name);
                if (node is null)
                {
                    continue;
                }

                var key = baseName.EndsWith("[x]", StringComparison.Ordinal) ? name : baseName;
                target[key] = element.Repeats ? new JsonArray(node) : node;
            }
        }

        // The store keeps canonical URLs unique across resource types. Cloud Healthcare API stores a Subscription only
        // when it is off.
        private static JsonNode? Override(StructureInfo structure, string baseName, ElementInfo element) =>
            element.Path == structure.Type + ".url" && baseName == "url"
                ? "http://example.org/fhir/" + structure.Type + "/min"
                : element.Path == "Subscription.status" ? "off" : null;

        private JsonNode? Value(StructureInfo structure, ElementInfo element, int depth, out string choiceName)
        {
            choiceName = element.Path[(element.Path.LastIndexOf('.') + 1)..];
            if (depth > MaxDepth)
            {
                Notes.Add(element.Path + ": too deep, left out");
                return null;
            }

            // The element reuses the definition of another element, such as Questionnaire.item.item.
            if (element.ContentReference is not null)
            {
                var reused = new JsonObject();
                AddRequired(reused, structure, element.ContentReference, depth);
                return NonEmpty(reused, element, structure, element.ContentReference, depth);
            }

            if (element.Types.Count == 0)
            {
                var plain = new JsonObject();
                AddRequired(plain, structure, element.Path, depth);
                return NonEmpty(plain, element, structure, element.Path, depth);
            }

            var type = element.Types[0];
            if (choiceName.EndsWith("[x]", StringComparison.Ordinal))
            {
                choiceName = choiceName[..^3] + char.ToUpperInvariant(type.Code[0]) + type.Code[1..];
            }

            if (type.Code is "BackboneElement" or "Element")
            {
                var backbone = new JsonObject();
                AddRequired(backbone, structure, element.Path, depth);
                return NonEmpty(backbone, element, structure, element.Path, depth);
            }

            return TypedValue(type.Code, element, depth);
        }

        private JsonNode? TypedValue(string code, ElementInfo element, int depth)
        {
            switch (code)
            {
                case "Reference":
                    return new JsonObject { ["display"] = "synthetic" };
                case "CodeableConcept":
                    return new JsonObject { ["text"] = "x" };
                case "CodeableReference":
                    return new JsonObject { ["concept"] = new JsonObject { ["text"] = "x" } };
                case "Resource" or "DomainResource":
                    Notes.Add(element.Path + ": a resource of any type, left out");
                    return null;
                case "boolean":
                    return true;
                case "integer" or "unsignedInt" or "decimal":
                    return 0;
                case "positiveInt":
                    return 1;
                case "integer64":
                    return "0";
                case "string" or "markdown" or "id" or "uri" or "url" or "canonical":
                    return "x";
                case "oid":
                    return "urn:oid:1.2.3";
                case "uuid":
                    return "urn:uuid:00000000-0000-0000-0000-000000000000";
                case "date" or "dateTime":
                    return "2024-01-10";
                case "instant":
                    return "2024-01-10T12:00:00Z";
                case "time":
                    return "12:00:00";
                case "base64Binary":
                    return "AA==";
                case "xhtml":
                    return "<div xmlns=\"http://www.w3.org/1999/xhtml\">x</div>";
                case "code":
                    return CodeValue(element);
            }

            if (structures.Get(code) is { IsResource: false } complex && char.IsUpper(code[0]))
            {
                var value = new JsonObject();
                AddRequired(value, complex, complex.Type, depth);
                return NonEmpty(value, element, complex, complex.Type, depth);
            }

            Notes.Add($"{element.Path}: type {code} has no rule, left out");
            return null;
        }

        // An empty object is not valid FHIR (rule ele-1). The first primitive child gives the smallest valid content.
        private JsonObject NonEmpty(JsonObject value, ElementInfo element, StructureInfo structure, string contextPath, int depth)
        {
            if (value.Count > 0)
            {
                return value;
            }

            var prefix = contextPath + ".";
            foreach (var child in structure.Elements.Values)
            {
                if (!child.Path.StartsWith(prefix, StringComparison.Ordinal) || child.Path.IndexOf('.', prefix.Length) >= 0
                    || child.Types.Count == 0)
                {
                    continue;
                }

                var baseName = child.Path[prefix.Length..];
                var type = child.Types[0].Code;
                if (baseName is "id" or "extension" || !char.IsLower(type[0]) || type == "xhtml")
                {
                    continue;
                }

                var node = TypedValue(type, child, depth + 1);
                if (node is null)
                {
                    continue;
                }

                var key = baseName.EndsWith("[x]", StringComparison.Ordinal)
                    ? baseName[..^3] + char.ToUpperInvariant(type[0]) + type[1..]
                    : baseName;
                value[key] = child.Repeats ? new JsonArray(node) : node;
                return value;
            }

            // No primitive child. The first complex child that gives content does, such as a CodeableConcept's text.
            foreach (var child in structure.Elements.Values)
            {
                if (!child.Path.StartsWith(prefix, StringComparison.Ordinal) || child.Path.IndexOf('.', prefix.Length) >= 0
                    || child.Types.Count == 0)
                {
                    continue;
                }

                var baseName = child.Path[prefix.Length..];
                var type = child.Types[0].Code;
                if (baseName is "extension" or "modifierExtension" || !char.IsUpper(type[0])
                    || type is "BackboneElement" or "Element")
                {
                    continue;
                }

                var node = TypedValue(type, child, depth + 1);
                if (node is null || node is JsonObject { Count: 0 })
                {
                    continue;
                }

                var key = baseName.EndsWith("[x]", StringComparison.Ordinal)
                    ? baseName[..^3] + char.ToUpperInvariant(type[0]) + type[1..]
                    : baseName;
                value[key] = child.Repeats ? new JsonArray(node) : node;
                return value;
            }

            Notes.Add(element.Path + ": no child gives content, left as an empty object");
            return value;
        }

        private string CodeValue(ElementInfo element)
        {
            if (element.RequiredValueSet is { } url)
            {
                if (valueSets.FirstCode(url) is { } code)
                {
                    return code;
                }

                Notes.Add(string.Create(CultureInfo.InvariantCulture, $"{element.Path}: required value set has no code list, wrote \"x\""));
            }

            return "x";
        }
    }
}
