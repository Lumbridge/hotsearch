using System.Text.RegularExpressions;
using HotSearch.Definitions;

namespace HotSearch.BigQuery;

/// <summary>
/// Checks the mappings of the options and works out the columns of each. A mapping's column has a shape: which of its
/// fields repeat and which FHIR type its value has. The shape comes from the first of these that applies. A core
/// path takes it from the layout. An extension path takes it from the path itself: each level repeats and the last
/// step names the value type. Any other path takes it from the column list.
/// </summary>
internal static partial class MappedColumns
{
    /// <summary>The checked mappings.</summary>
    /// <param name="Columns">The columns of each mapped parameter by resource type and code.</param>
    /// <param name="NewParameters">The mapped parameters that no definition had. They are for SQL only.</param>
    internal sealed record Checked(
        IReadOnlyDictionary<(string Resource, string Code), ParameterColumns> Columns,
        IReadOnlyList<ParameterDefinition> NewParameters);

    internal static readonly Checked None = new(new Dictionary<(string, string), ParameterColumns>(), []);

    /// <summary>Checks each mapping in order. The first bad one throws.</summary>
    /// <param name="layout">Google's tables.</param>
    /// <param name="mappings">The mappings. Null for none.</param>
    /// <param name="columns">The column list. Null for none.</param>
    /// <param name="extra">The extra parameters of the translator options.</param>
    /// <exception cref="ArgumentException">A mapping is not good. The message starts <c>Mapping n:</c>.</exception>
    internal static Checked Check(Layout layout, ColumnMappings? mappings, ColumnList? columns, IReadOnlyList<ParameterDefinition> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        if (mappings is null || mappings.Items.Count == 0)
        {
            return None;
        }

        var definitions = FhirDefinitions.For(layout.Version);
        if (extra.Count > 0)
        {
            definitions = definitions.WithParameters(extra);
        }

        var result = new Dictionary<(string, string), ParameterColumns>();
        var added = new List<ParameterDefinition>();
        for (var i = 0; i < mappings.Items.Count; i++)
        {
            var number = i + 1;
            var mapping = mappings.Items[i];
            var name = $"{mapping.Resource} {mapping.Parameter}";
            if (!layout.ResourceTypes.Contains(mapping.Resource))
            {
                throw Bad(number, $"{mapping.Resource} is not a resource type that has a table.");
            }

            if (result.ContainsKey((mapping.Resource, mapping.Parameter)))
            {
                throw Bad(number, $"{name} is mapped twice.");
            }

            var known = definitions.Find(mapping.Resource, mapping.Parameter);
            ParameterType type;
            if (known is not null)
            {
                type = known.Type;
                if (mapping.Type is { } given && given != known.Type)
                {
                    throw Bad(number, $"{name} is a {Name(known.Type)} parameter. The mapping says {Name(given)}.");
                }

                if (!IsMappable(type))
                {
                    throw Bad(number, $"{name} is a {Name(type)} parameter. It cannot be mapped to a column.");
                }
            }
            else
            {
                if (mapping.Type is not { } given)
                {
                    throw Bad(number, $"{name} is a new parameter. It needs a type.");
                }

                if (!NewCodePattern().IsMatch(mapping.Parameter))
                {
                    throw Bad(number, $"The parameter {mapping.Parameter} is not a name of letters, digits, hyphens and underscores.");
                }

                type = given;
            }

            var path = Resolve(layout, columns, mapping, type, number);
            result[(mapping.Resource, mapping.Parameter)] = new ParameterColumns([path], null);
            if (known is null)
            {
                var description = mapping.Parameter.Replace('-', ' ').Replace('_', ' ').Trim();
                added.Add(new ParameterDefinition(
                    mapping.Resource, mapping.Parameter, type, description, null, path.Steps.Any(s => s.Repeats),
                    type == ParameterType.Reference, [path.Type], [], [], []));
            }
        }

        return new Checked(result, added);
    }

    private static bool IsMappable(ParameterType type) =>
        type is ParameterType.Token or ParameterType.String or ParameterType.Date or ParameterType.Number
            or ParameterType.Quantity or ParameterType.Reference or ParameterType.Uri;

    private static string Name(ParameterType type) => type.ToString().ToLowerInvariant();

    private static ArgumentException Bad(int number, string problem) => new($"Mapping {number}: {problem}");

    private static ColumnPath Resolve(Layout layout, ColumnList? columns, ColumnMapping mapping, ParameterType type, int number)
    {
        var segments = mapping.Column.Split('.');
        var table = mapping.Resource;
        if (layout.Shape(table, segments[0]) is not null)
        {
            if (Core(layout, table, segments, type, number, mapping) is { } core)
            {
                return CheckList(core, columns, mapping, number);
            }
        }
        else if (segments.Length >= 3 && segments[^2] == "value" && ExtensionPaths.ValueTypeOf(segments[^1]) is { } valueType)
        {
            return CheckFlags(CheckList(Extension(segments, valueType, type, number, mapping), columns, mapping, number), columns, mapping, number);
        }

        if (columns is null)
        {
            throw Bad(number, $"The shape of the column {mapping.Column} is not known. Give a column list.");
        }

        return FromList(columns, mapping, segments, type, number);
    }

    // A column that the layout has, down to its last field. Null when a field below the first is not in the layout.
    private static ColumnPath? Core(Layout layout, string table, string[] segments, ParameterType type, int number, ColumnMapping mapping)
    {
        var steps = new List<ColumnStep>();
        var path = string.Empty;
        FieldShape? shape = null;
        foreach (var segment in segments)
        {
            path = path.Length == 0 ? segment : path + "." + segment;
            if (layout.Shape(table, path) is not { } found)
            {
                return null;
            }

            shape = found;
            steps.Add(new ColumnStep(segment, found.Repeats, null));
        }

        var fhirType = shape!.FhirType
            ?? throw Bad(number, $"The column {mapping.Column} is not a value that a {Name(type)} parameter can compare.");
        if (type == ParameterType.Reference)
        {
            if (fhirType != "Reference")
            {
                throw Bad(number, $"The column {mapping.Column} is a {fhirType}. A reference parameter needs a Reference column.");
            }

            var targets = layout.TypedIds(table, path)
                .Where(t => t.EndsWith("Id", StringComparison.Ordinal) && t != "resourceId")
                .Select(t => char.ToUpperInvariant(t[0]) + t[1..^2])
                .ToArray();
            return new ColumnPath([.. steps], fhirType, [.. targets]);
        }

        if (!ExtensionPaths.Fit(type, fhirType))
        {
            throw Bad(number, $"The column {mapping.Column} is a {fhirType}. A {Name(type)} parameter cannot compare it.");
        }

        return new ColumnPath([.. steps], fhirType, []);
    }

    // Every level of an extension repeats. The value does not. The last step names the type.
    private static ColumnPath Extension(string[] segments, string valueType, ParameterType type, int number, ColumnMapping mapping)
    {
        if (type == ParameterType.Reference)
        {
            throw Bad(number, $"The column {mapping.Column} is not in the layout. A reference parameter needs a Reference column of Google's tables.");
        }

        if (!ExtensionPaths.Fit(type, valueType))
        {
            throw Bad(number, $"The column {mapping.Column} is a {valueType}. A {Name(type)} parameter cannot compare it.");
        }

        var steps = segments.Select((s, i) => new ColumnStep(s, i < segments.Length - 2, null)).ToArray();
        return new ColumnPath([.. steps], valueType, []);
    }

    private static ColumnPath CheckList(ColumnPath path, ColumnList? columns, ColumnMapping mapping, int number)
    {
        if (columns is not null && !columns.Has(mapping.Resource, mapping.Column))
        {
            throw Bad(number, $"The column {mapping.Column} is not in the column list for {mapping.Resource}.");
        }

        return path;
    }

    // With a column list the steps of an extension path must repeat as the list says.
    private static ColumnPath CheckFlags(ColumnPath path, ColumnList? columns, ColumnMapping mapping, int number)
    {
        if (columns is null)
        {
            return path;
        }

        var name = string.Empty;
        foreach (var step in path.Steps)
        {
            name = name.Length == 0 ? step.Name : name + "." + step.Name;
            var repeats = columns.TypeOf(mapping.Resource, name)?.StartsWith("ARRAY<", StringComparison.Ordinal) == true;
            if (repeats != step.Repeats)
            {
                throw Bad(number, $"The column {mapping.Column} does not repeat the way an extension column does at {name}. "
                    + (step.Repeats ? "The column list has no ARRAY there." : "The column list has an ARRAY there."));
            }
        }

        return path;
    }

    // The column list has the shape: an ARRAY of a field repeats and its data type gives the leaf's type.
    private static ColumnPath FromList(ColumnList columns, ColumnMapping mapping, string[] segments, ParameterType type, int number)
    {
        var steps = new List<ColumnStep>();
        var path = string.Empty;
        foreach (var segment in segments)
        {
            path = path.Length == 0 ? segment : path + "." + segment;
            if (columns.TypeOf(mapping.Resource, path) is not { } dataType)
            {
                throw Bad(number, $"The column {mapping.Column} is not in the column list for {mapping.Resource}.");
            }

            steps.Add(new ColumnStep(segment, dataType.StartsWith("ARRAY<", StringComparison.Ordinal), null));
        }

        if (type == ParameterType.Reference)
        {
            throw Bad(number, $"The column {mapping.Column} is not in the layout. A reference parameter needs a Reference column of Google's tables.");
        }

        var leaf = columns.TypeOf(mapping.Resource, path)!;
        var inner = steps[^1].Repeats ? leaf["ARRAY<".Length..^1] : leaf;
        var kind = inner.Split('<', 2)[0].Trim().ToUpperInvariant();
        var children = columns.FieldPaths(mapping.Resource)
            .Where(f => f.StartsWith(path + ".", StringComparison.Ordinal) && f.IndexOf('.', path.Length + 1) < 0)
            .Select(f => f[(path.Length + 1)..])
            .ToHashSet(StringComparer.Ordinal);
        var fhirType = FhirTypeOf(type, kind, children);
        if (fhirType is not null && kind == "STRUCT" && !HasFields(columns, mapping.Resource, path, fhirType))
        {
            fhirType = null;
        }

        if (fhirType is null)
        {
            throw Bad(number, $"The column {mapping.Column} has the type {kind}. A {Name(type)} parameter cannot compare it.");
        }

        return new ColumnPath([.. steps], fhirType, []);
    }

    // The fields that the writers read below a struct of each FHIR type. Each says whether it is an ARRAY. A star
    // means that it is. The writers read all of them whatever the search is. A struct that lacks one makes SQL that
    // BigQuery rejects. Sources: TokenSql (Concept, TextOfConcept, SystemAndCode, the Identifier type), StringSql
    // (HumanNameParts, AddressParts), DateSql.PeriodTerm and NumberSql (Unit; the comparator is optional).
    private static readonly Dictionary<string, string[]> ReadFields = new(StringComparer.Ordinal)
    {
        ["CodeableConcept"] = ["coding*", "coding.system", "coding.code", "coding.display", "text"],
        ["Coding"] = ["system", "code", "display"],
        ["Identifier"] = ["system", "value", "type.coding*", "type.coding.system", "type.coding.code"],
        ["HumanName"] = ["text", "family", "given*", "prefix*", "suffix*"],
        ["Address"] = ["text", "line*", "city", "district", "state", "postalCode", "country"],
        ["Period"] = ["start", "end"],
        ["Quantity"] = ["value", "unit", "code", "system"],
    };

    private static bool HasFields(ColumnList columns, string table, string path, string fhirType) =>
        ReadFields.TryGetValue(fhirType, out var fields)
        && fields.All(field =>
        {
            var repeats = field.EndsWith('*');
            return columns.TypeOf(table, path + "." + field.TrimEnd('*')) is { } dataType
                && dataType.StartsWith("ARRAY<", StringComparison.Ordinal) == repeats;
        });

    // The FHIR type that the writers read a BigQuery column as. Google keeps a date and a dateTime in a STRING.
    private static string? FhirTypeOf(ParameterType type, string kind, HashSet<string> children) => (type, kind) switch
    {
        (ParameterType.Token, "STRING") => "code",
        (ParameterType.Token, "BOOL" or "BOOLEAN") => "boolean",
        (ParameterType.Token, "STRUCT") when children.Contains("coding") => "CodeableConcept",
        (ParameterType.Token, "STRUCT") when children.Contains("system") && children.Contains("code") => "Coding",
        (ParameterType.Token, "STRUCT") when children.Contains("system") && children.Contains("value") => "Identifier",
        (ParameterType.String, "STRING") => "string",
        (ParameterType.String, "STRUCT") when children.Contains("family") || children.Contains("given") => "HumanName",
        (ParameterType.String, "STRUCT") when children.Contains("line") || children.Contains("city") => "Address",
        (ParameterType.Uri, "STRING") => "uri",
        (ParameterType.Date, "STRING") => "dateTime",
        (ParameterType.Date, "TIMESTAMP") => "instant",
        (ParameterType.Date, "STRUCT") when children.Contains("start") && children.Contains("end") => "Period",
        (ParameterType.Number, "INT64") => "integer",
        (ParameterType.Number, "FLOAT64" or "NUMERIC" or "BIGNUMERIC") => "decimal",
        (ParameterType.Quantity, "STRUCT") when children.Contains("value") && (children.Contains("unit") || children.Contains("code")) => "Quantity",
        _ => null,
    };

    [GeneratedRegex(@"\A[A-Za-z0-9_\-]+\z")]
    private static partial Regex NewCodePattern();
}
