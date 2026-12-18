using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery;

/// <summary>
/// Google's BigQuery tables for one FHIR version (Cloud Healthcare API, schema ANALYTICS_V2), read from the layout
/// file that tools/HotSearch.DataGen writes. It has the core columns of each table, the column paths of each search
/// parameter and the parameters of each compartment. Instances do not change and are safe to share between threads.
/// </summary>
internal sealed class Layout
{
    private static readonly Lazy<Layout> Stu3 = new(() => Load(FhirVersion.Stu3, "stu3", "STU3"));
    private static readonly Lazy<Layout> R4 = new(() => Load(FhirVersion.R4, "r4", "R4"));
    private static readonly Lazy<Layout> R5 = new(() => Load(FhirVersion.R5, "r5", "R5"));

    // Google's types for the FHIR primitive types. date, dateTime and time keep their text. R5's integer64 as INT64 is
    // a call. Check 5 confirms it (R249).
    private static readonly Dictionary<string, string> Primitives = new(StringComparer.Ordinal)
    {
        ["boolean"] = "BOOL",
        ["integer"] = "INT64",
        ["integer64"] = "INT64",
        ["positiveInt"] = "INT64",
        ["unsignedInt"] = "INT64",
        ["decimal"] = "FLOAT64",
        ["instant"] = "TIMESTAMP",
        ["base64Binary"] = "STRING",
        ["canonical"] = "STRING",
        ["code"] = "STRING",
        ["date"] = "STRING",
        ["dateTime"] = "STRING",
        ["id"] = "STRING",
        ["markdown"] = "STRING",
        ["oid"] = "STRING",
        ["string"] = "STRING",
        ["time"] = "STRING",
        ["uri"] = "STRING",
        ["url"] = "STRING",
        ["uuid"] = "STRING",
        ["xhtml"] = "STRING",
    };

    private static readonly Dictionary<string, string> NoProfiles = new(StringComparer.Ordinal);

    // A resource held in an element, such as Parameters.parameter.resource, is a struct of its type URL and its JSON.
    private static readonly Field[] HeldResource =
    [
        new("typeUrl", ["string"], NoProfiles, false, false, [], null, null, true),
        new("value", ["string"], NoProfiles, false, false, [], null, null, true),
    ];

    private readonly FhirDefinitions _definitions;
    private readonly int _depth;
    private readonly Dictionary<string, Dictionary<string, Field>> _types;
    private readonly Dictionary<string, Dictionary<string, Field>> _resources;
    private readonly Dictionary<string, Dictionary<string, ParameterColumns>> _parameters;
    private readonly Dictionary<string, Dictionary<string, IReadOnlyList<string>>> _compartments;
    private readonly ConcurrentDictionary<string, Table> _tables = new(StringComparer.Ordinal);

    private Layout(FhirVersion version, string versionName, JsonElement root)
    {
        if (root.GetProperty("version").GetString() != versionName)
        {
            throw new InvalidOperationException($"The {versionName} layout is for another version.");
        }

        Version = version;
        _definitions = FhirDefinitions.For(version);
        _depth = root.GetProperty("depth").GetInt32();
        _types = root.GetProperty("types").EnumerateObject()
            .ToDictionary(t => t.Name, t => ReadFields(t.Value), StringComparer.Ordinal);
        _resources = root.GetProperty("resources").EnumerateObject()
            .ToDictionary(r => r.Name, r => ReadFields(r.Value), StringComparer.Ordinal);
        _parameters = root.GetProperty("parameters").EnumerateObject()
            .ToDictionary(
                r => r.Name,
                r => r.Value.EnumerateObject().ToDictionary(p => p.Name, p => ReadParameter($"{r.Name}.{p.Name}", p.Value), StringComparer.Ordinal),
                StringComparer.Ordinal);
        _compartments = root.GetProperty("compartments").EnumerateObject()
            .ToDictionary(
                c => c.Name,
                c => c.Value.EnumerateObject()
                    .ToDictionary(m => m.Name, m => (IReadOnlyList<string>)Strings(m.Value), StringComparer.Ordinal),
                StringComparer.Ordinal);
        ResourceTypes = Array.AsReadOnly(_resources.Keys.Order(StringComparer.Ordinal).ToArray());

        var fields = _types.Values.Concat(_resources.Values).SelectMany(AllFields).ToList();
        var unknown = fields.SelectMany(f => f.Types.Concat(f.Profiles.Values))
            .FirstOrDefault(t => !Primitives.ContainsKey(t) && !_types.ContainsKey(t) && !_resources.ContainsKey(t) && t != "Resource");
        if (unknown is not null)
        {
            throw new InvalidOperationException($"The {versionName} layout names the unknown type {unknown}.");
        }

        if (fields.FirstOrDefault(f => f.Types.Count == 0 && f.Fields is null && f.Ref is null) is { } empty)
        {
            throw new InvalidOperationException($"The {versionName} layout has a field {empty.Name} with no type.");
        }
    }

    /// <summary>The FHIR version of the tables.</summary>
    public FhirVersion Version { get; }

    /// <summary>The resource types that have a table, in ordinal order.</summary>
    public IReadOnlyList<string> ResourceTypes { get; }

    /// <summary>The layout of a version. Each version is loaded once.</summary>
    public static Layout For(FhirVersion version) => version switch
    {
        FhirVersion.Stu3 => Stu3.Value,
        FhirVersion.R4 => R4.Value,
        FhirVersion.R5 => R5.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown FHIR version."),
    };

    /// <summary>
    /// The columns of a parameter of a resource type, its own or a common one such as _id. Null when the type or the
    /// parameter is not known. Also null when the parameter has no expression, such as _content.
    /// </summary>
    public ParameterColumns? Parameter(string resourceType, string code)
    {
        var owner = _definitions.Find(resourceType, code)?.Resource;
        return owner is not null && _parameters.TryGetValue(owner, out var byCode) ? byCode.GetValueOrDefault(code) : null;
    }

    /// <summary>The parameters that put a resource type in a compartment, such as subject and performer.</summary>
    /// <returns>An empty list when the type is not in the compartment.</returns>
    public IReadOnlyList<string> CompartmentParameters(string compartment, string resourceType) =>
        _compartments.GetValueOrDefault(compartment)?.GetValueOrDefault(resourceType) ?? [];

    /// <summary>A column or struct field of a table by its dotted path, such as name.given; or null.</summary>
    public FieldShape? Shape(string resourceType, string fieldPath) =>
        TableOf(resourceType).Shapes.GetValueOrDefault(fieldPath);

    /// <summary>
    /// The typed id fields of a Reference field by name, such as patientId and groupId for subject. A Reference to any
    /// type has resourceId alone. Empty when the field is not a Reference.
    /// </summary>
    public IReadOnlyList<string> TypedIds(string resourceType, string fieldPath)
    {
        var table = TableOf(resourceType);
        if (table.Shapes.GetValueOrDefault(fieldPath)?.FhirType != "Reference")
        {
            return [];
        }

        // Under a Reference only the typed ids have no FHIR type. Google adds them.
        var prefix = fieldPath + ".";
        return table.Rows
            .Where(r => r.Shape.FhirType is null
                && r.FieldPath.StartsWith(prefix, StringComparison.Ordinal)
                && r.FieldPath.IndexOf('.', prefix.Length) < 0)
            .Select(r => r.FieldPath[prefix.Length..])
            .ToList();
    }

    /// <summary>
    /// The core columns of a table as INFORMATION_SCHEMA.COLUMN_FIELD_PATHS lists them: one row for each column and
    /// each struct field, with the type as BigQuery writes it. Columns for extensions and contained resources depend on
    /// the data and are not included.
    /// </summary>
    public IEnumerable<(string FieldPath, string DataType)> Rows(string resourceType) =>
        TableOf(resourceType).Rows.Select(r => (r.FieldPath, r.Shape.BigQueryType));

    private static Layout Load(FhirVersion version, string name, string versionName)
    {
        using var stream = typeof(Layout).Assembly.GetManifestResourceStream($"HotSearch.BigQuery.Data.{name}.json")
            ?? throw new InvalidOperationException($"The {name} layout is not embedded.");
        using var document = JsonDocument.Parse(stream);
        return new Layout(version, versionName, document.RootElement);
    }

    // Only known types are kept. A name from elsewhere never adds an entry.
    private Table TableOf(string resourceType) =>
        _resources.ContainsKey(resourceType) ? _tables.GetOrAdd(resourceType, Build) : Table.Empty;

    /// <summary>Walks a resource type's fields the way Google's export does.</summary>
    private Table Build(string resourceType)
    {
        var rows = new List<(string FieldPath, FieldShape Shape)>();
        var root = _resources[resourceType];
        foreach (var field in root.Values)
        {
            Describe(root, field, null, [], rows);
        }

        // Google adds this column to every table.
        rows.Add(("commitTimestamp", new FieldShape("TIMESTAMP", null, false)));
        return new Table(rows, rows.ToDictionary(r => r.FieldPath, r => r.Shape, StringComparer.Ordinal));
    }

    /// <summary>
    /// Adds the rows of a field and of its fields. Returns the field's BigQuery type. Returns null when the recursion
    /// cut leaves the field out.
    /// </summary>
    /// <remarks>
    /// A struct is left out when its name is already on the path as often as the depth. The export showed this for
    /// recursive elements with depth 2. CodeSystem has concept.concept but not concept.concept.concept. Contract has
    /// term.group.group. Patient.identifier.assigner.identifier.assigner has no identifier field. Fields that are not
    /// structs, such as quantity.value, are never left out.
    /// </remarks>
    private string? Describe(Dictionary<string, Field> root, Field field, string? parent, List<string> ancestors,
        List<(string FieldPath, FieldShape Shape)> rows)
    {
        var path = parent is null ? field.Name : parent + "." + field.Name;
        string type;
        string? fhirType;
        var children = Children(root, field);
        if (children is null)
        {
            type = Primitives[field.Types[0]];
            fhirType = field.Added ? null : field.Types[0];
        }
        else
        {
            if (ancestors.Count(a => a == field.Name) >= _depth)
            {
                return null;
            }

            ancestors.Add(field.Name);
            var parts = new List<string>();
            foreach (var child in children.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                var childType = Describe(root, child, path, ancestors, rows);
                if (childType is not null)
                {
                    parts.Add((Names.IsReserved(child.Name) ? $"`{child.Name}`" : child.Name) + " " + childType);
                }
            }

            ancestors.RemoveAt(ancestors.Count - 1);
            type = "STRUCT<" + string.Join(", ", parts) + ">";
            fhirType = field.Choice || field.Types.Count == 0 ? null : SearchedType(field.Types[0]);
        }

        if (field.Repeats)
        {
            type = "ARRAY<" + type + ">";
        }

        rows.Add((path, new FieldShape(type, fhirType, field.Repeats)));
        return type;
    }

    /// <summary>The fields of a struct. Null when the field is a primitive value.</summary>
    private IEnumerable<Field>? Children(Dictionary<string, Field> root, Field field)
    {
        if (field.Fields is not null)
        {
            return field.Fields.Values;
        }

        if (field.Ref is not null)
        {
            // The element reuses the definition of another element, such as Questionnaire.item.item.
            IEnumerable<Field> fields = root.Values;
            foreach (var name in field.Ref.Split('.'))
            {
                fields = Children(root, fields.Single(f => f.Name == name)) ?? [];
            }

            return fields;
        }

        if (field.Choice)
        {
            // A choice element is a struct with one field for each type, named in lower camel case.
            // A value that conforms to a profile, such as SimpleQuantity, has the profile's fields and the type's name.
            return field.Types.Select(t => new Field(
                LowerCamel(t),
                [t],
                field.Profiles.TryGetValue(t, out var profile)
                    ? new Dictionary<string, string>(StringComparer.Ordinal) { [t] = profile }
                    : NoProfiles,
                false,
                false,
                t == "Reference" ? field.Targets : [],
                null,
                null,
                false));
        }

        var type = field.Types[0];
        return type switch
        {
            "Reference" => _types["Reference"].Values.Concat(TypedIds(field.Targets)),

            // R5's CodeableReference is a struct of concept and reference. Google gives the reference the fields of a
            // Reference to any type. It has resourceId and no typed ids, whatever the targets.
            "CodeableReference" => _types["CodeableReference"].Values,
            "Resource" => HeldResource,

            // A resource of one type held in an element, such as R5's Bundle.issues, has the columns of that type.
            _ when _resources.TryGetValue(type, out var held) => held.Values,
            _ => _types.TryGetValue(field.Profiles.GetValueOrDefault(type) ?? type, out var fields) ? fields.Values : null,
        };
    }

    /// <summary>
    /// A Reference has a typed id field for each target type, such as patientId. A Reference to any type has
    /// resourceId.
    /// </summary>
    private static IEnumerable<Field> TypedIds(IReadOnlyList<string> targets) =>
        (targets.Count == 0 ? ["Resource"] : targets)
            .Select(t => new Field(LowerCamel(t) + "Id", ["string"], NoProfiles, false, false, [], null, null, true));

    private static string LowerCamel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>
    /// The type that a value of <paramref name="type"/> is searched as. STU3's Money is a profile of Quantity. It has
    /// Quantity's fields and no currency. It is searched as a Quantity. Any other type is itself.
    /// </summary>
    private string SearchedType(string type) =>
        type == "Money" && _types.TryGetValue("Money", out var money) && !money.ContainsKey("currency") ? "Quantity" : type;

    private static IEnumerable<Field> AllFields(Dictionary<string, Field> fields) =>
        fields.Values.SelectMany(f => f.Fields is null ? [f] : AllFields(f.Fields).Prepend(f));

    private static Dictionary<string, Field> ReadFields(JsonElement fields) =>
        fields.EnumerateObject().ToDictionary(f => f.Name, f => ReadField(f.Name, f.Value), StringComparer.Ordinal);

    private static Field ReadField(string name, JsonElement field)
    {
        var choice = false;
        IReadOnlyList<string> types = [];
        if (field.TryGetProperty("type", out var type))
        {
            choice = type.ValueKind == JsonValueKind.Array;
            types = choice ? Strings(type) : [type.GetString()!];
        }

        return new Field(
            name,
            types,
            field.TryGetProperty("profiles", out var profiles)
                ? profiles.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)
                : NoProfiles,
            choice,
            field.TryGetProperty("repeats", out var repeats) && repeats.GetBoolean(),
            field.TryGetProperty("targets", out var targets) ? Strings(targets) : [],
            field.TryGetProperty("fields", out var fields) ? ReadFields(fields) : null,
            field.TryGetProperty("ref", out var reused) ? reused.GetString() : null,
            false);
    }

    private ParameterColumns ReadParameter(string name, JsonElement parameter)
    {
        if (parameter.TryGetProperty("unresolved", out var unresolved))
        {
            return new ParameterColumns(null, unresolved.GetString());
        }

        var paths = ReadPaths(parameter.GetProperty("paths"));
        if (!parameter.TryGetProperty("components", out var components))
        {
            return new ParameterColumns(paths, null);
        }

        // One list of components for each path, in the same order.
        var below = Array.AsReadOnly(components.EnumerateArray()
            .Select(b => (IReadOnlyList<ComponentColumns>)Array.AsReadOnly(b.EnumerateArray().Select(ReadComponent).ToArray()))
            .ToArray());
        if (below.Count != paths.Count)
        {
            throw new InvalidOperationException($"The layout of {name} has components for {below.Count} of its {paths.Count} paths.");
        }

        return new ParameterColumns(paths, null) { Components = below };
    }

    private ComponentColumns ReadComponent(JsonElement component) => new(
        component.GetProperty("code").GetString()!,
        component.TryGetProperty("paths", out var paths) ? ReadPaths(paths) : null,
        component.TryGetProperty("unresolved", out var unresolved) ? unresolved.GetString() : null);

    private ReadOnlyCollection<ColumnPath> ReadPaths(JsonElement paths) =>
        Array.AsReadOnly(paths.EnumerateArray().Select(p => new ColumnPath(
            new ValueList<ColumnStep>(p.GetProperty("steps").EnumerateArray().Select(ReadStep)),
            SearchedType(p.GetProperty("type").GetString()!),
            new ValueList<string>(p.TryGetProperty("targets", out var targets) ? Strings(targets) : []))).ToArray());

    private static ColumnStep ReadStep(JsonElement step) => new(
        step.GetProperty("name").GetString()!,
        step.TryGetProperty("repeats", out var repeats) && repeats.GetBoolean(),
        step.TryGetProperty("where", out var where)
            ? new StepCondition(where.GetProperty("path").GetString()!, where.GetProperty("equals").GetString()!)
            : null);

    private static ReadOnlyCollection<string> Strings(JsonElement array) =>
        Array.AsReadOnly(array.EnumerateArray().Select(s => s.GetString()!).ToArray());

    /// <summary>An element in the layout file. <paramref name="Added"/> marks a field that only Google adds.</summary>
    private sealed record Field(string Name, IReadOnlyList<string> Types, Dictionary<string, string> Profiles,
        bool Choice, bool Repeats, IReadOnlyList<string> Targets, Dictionary<string, Field>? Fields, string? Ref,
        bool Added);

    private sealed record Table(IReadOnlyList<(string FieldPath, FieldShape Shape)> Rows,
        IReadOnlyDictionary<string, FieldShape> Shapes)
    {
        public static readonly Table Empty = new([], new Dictionary<string, FieldShape>());
    }
}
