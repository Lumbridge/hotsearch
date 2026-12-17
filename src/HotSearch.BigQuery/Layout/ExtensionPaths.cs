using System.Text.RegularExpressions;
using HotSearch.BigQuery.Sql;
using HotSearch.BigQuery.Writing;
using HotSearch.Definitions;

namespace HotSearch.BigQuery;

/// <summary>
/// Finds the columns of an extra search parameter whose expression names extensions by their URLs. Google's export
/// has a column for each extension. It is named after the last segment of the URL with <c>-</c> changed to
/// <c>_</c>. Its value is a struct that holds only the value types that the data used.
/// </summary>
/// <remarks>
/// The expressions read are <c>extension('url')</c> and <c>extension.where(url = 'url')</c>, one level or more,
/// from the resource or from an element that the layout has. Then comes <c>.value</c> with an optional
/// <c>as X</c>, <c>.as(X)</c> or <c>.ofType(X)</c>, or nothing. A <c>|</c> joins expressions. Any other expression
/// has no columns.
/// </remarks>
internal static partial class ExtensionPaths
{
    // Each FHIR type that a value can have, by its name in Google's value struct.
    private static readonly Dictionary<string, string> ValueTypes = BuildValueTypes();

    // The value types that fit each kind of parameter.
    private static readonly Dictionary<ParameterType, string[]> Fits = new()
    {
        [ParameterType.Token] = ["CodeableConcept", "Coding", "code", "id", "string", "boolean", "Identifier", "ContactPoint", "uri"],
        [ParameterType.String] = ["string", "HumanName", "Address"],
        [ParameterType.Date] = ["date", "dateTime", "instant", "Period"],
        [ParameterType.Number] = ["integer", "positiveInt", "unsignedInt", "decimal"],
        [ParameterType.Quantity] = ["Quantity", "Age", "Count", "Distance", "Duration", "Money", "Range"],
        [ParameterType.Uri] = ["uri", "canonical", "url"],
    };

    /// <summary>
    /// The columns of an extra parameter on a resource type with the R4 layout. Either
    /// <see cref="ParameterColumns.Paths"/> or <see cref="ParameterColumns.Unresolved"/> is set. Both are null when
    /// the parameter has no value field. The error that says so is then in the messages of the longer overload.
    /// </summary>
    /// <param name="parameter">The parameter.</param>
    /// <param name="columns">The column list. Null for none.</param>
    internal static ParameterColumns Resolve(ParameterDefinition parameter, ColumnList? columns) =>
        Resolve(parameter, columns, parameter.Resource, Layout.For(FhirVersion.R4), []);

    /// <summary>The columns of an extra parameter on a resource type, with the messages that they give.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <param name="columns">The column list. Null for none.</param>
    /// <param name="resourceType">The concrete resource type of the table. The parameter's own can be abstract.</param>
    /// <param name="layout">Google's tables.</param>
    /// <param name="messages">Gets the messages. Each names the parameter and never a value of a request.</param>
    internal static ParameterColumns Resolve(
        ParameterDefinition parameter, ColumnList? columns, string resourceType, Layout layout, ICollection<Message> messages)
    {
        if (parameter.Type == ParameterType.Reference)
        {
            return Unresolved("a reference inside an extension, whose typed id fields are not known");
        }

        var paths = new List<ColumnPath>();
        var any = false;
        foreach (var part in SplitUnion(parameter.Expression ?? string.Empty))
        {
            switch (ReadPart(part, parameter, resourceType))
            {
                case null:
                    // The part is for another resource type.
                    continue;
                case Failure failure:
                    return Unresolved(failure.Reason);
                case Parsed parsed:
                    any = true;
                    var built = Build(parsed, parameter, columns, resourceType, layout, messages);
                    if (built.Reason is { } reason)
                    {
                        return Unresolved(reason);
                    }

                    if (built.Paths is null)
                    {
                        return new ParameterColumns(null, null);
                    }

                    paths.AddRange(built.Paths);
                    break;
            }
        }

        return any && paths.Count > 0
            ? new ParameterColumns(paths.DistinctBy(PathKey).ToArray(), null)
            : Unresolved("an expression that is not an extension of a known element");
    }

    /// <summary>True when a value of the FHIR type can be searched with a parameter of the type.</summary>
    internal static bool Fit(ParameterType type, string fhirType) => Fits.TryGetValue(type, out var fitting) && fitting.Contains(fhirType);

    /// <summary>The FHIR type that a value field of an extension column names, such as Quantity for quantity. Null if none.</summary>
    internal static string? ValueTypeOf(string field) => ValueTypes.GetValueOrDefault(field);

    private static ParameterColumns Unresolved(string reason) => new(null, reason);

    private static string PathKey(ColumnPath path) => path.Type + ":" + string.Join('.', path.Steps.Select(s => s.Name));

    private sealed record Item(string Name, string? Argument);

    private sealed record Parsed(IReadOnlyList<string> Elements, IReadOnlyList<string> Urls, bool HasValue, string? ValueType);

    private sealed record Failure(string Reason);

    private sealed record Built(IReadOnlyList<ColumnPath>? Paths, string? Reason);

    // Null when the part starts with another resource type's name.
    private static object? ReadPart(string part, ParameterDefinition parameter, string resourceType)
    {
        const string Unsupported = "an expression that is not an extension of a known element";
        if (Scan(part) is not { Count: > 0 } items)
        {
            return new Failure(Unsupported);
        }

        var index = 0;
        if (items[0].Argument is null && items[0].Name.Length > 0 && char.IsUpper(items[0].Name[0]))
        {
            var prefix = items[0].Name;
            if (prefix != resourceType && prefix != parameter.Resource && prefix is not ("Resource" or "DomainResource"))
            {
                return null;
            }

            index = 1;
        }

        var elements = new List<string>();
        while (index < items.Count && items[index].Argument is null && items[index].Name is not ("extension" or "value" or "as"))
        {
            elements.Add(items[index++].Name);
        }

        var urls = new List<string>();
        while (index < items.Count && items[index].Name == "extension")
        {
            string? url;
            if (items[index].Argument is { } argument)
            {
                url = Quoted(argument);
                index++;
            }
            else if (index + 1 < items.Count && items[index + 1] is { Name: "where", Argument: { } where })
            {
                url = UrlCondition(where);
                index += 2;
            }
            else
            {
                return new Failure(Unsupported);
            }

            if (string.IsNullOrEmpty(url))
            {
                return new Failure(Unsupported);
            }

            urls.Add(url);
        }

        if (urls.Count == 0)
        {
            return new Failure(Unsupported);
        }

        var hasValue = false;
        string? valueType = null;
        if (index < items.Count && items[index] is { Name: "value", Argument: null })
        {
            hasValue = true;
            index++;
            if (index < items.Count && items[index] is { Name: "as" or "ofType", Argument: { } type } && TypeName(type) is { } known)
            {
                valueType = known;
                index++;
            }
        }

        return index == items.Count ? new Parsed(elements, urls, hasValue, valueType) : new Failure(Unsupported);
    }

    private static Built Build(
        Parsed parsed, ParameterDefinition parameter, ColumnList? columns, string resourceType, Layout layout,
        ICollection<Message> messages)
    {
        var steps = new List<ColumnStep>();
        var path = string.Empty;
        var primitive = false;
        for (var i = 0; i < parsed.Elements.Count; i++)
        {
            var name = parsed.Elements[i];
            var next = PathWalk.Join(path, name);
            if (layout.Shape(resourceType, next) is not { } shape)
            {
                return Fail($"the element {next}");
            }

            primitive = shape.FhirType is { Length: > 0 } type && char.IsLower(type[0]);
            if (primitive && i < parsed.Elements.Count - 1)
            {
                return Fail($"an extension below the primitive {next}");
            }

            if (primitive)
            {
                // An extension on a primitive is in a column named after the element with a leading underscore.
                if (shape.Repeats)
                {
                    return Fail($"an extension on the repeating primitive {next}");
                }

                name = "_" + name;
                next = PathWalk.Join(path, name);
                steps.Add(new ColumnStep(name, false, null));
            }
            else
            {
                steps.Add(new ColumnStep(name, shape.Repeats, null));
            }

            path = next;
        }

        for (var level = 0; level < parsed.Urls.Count; level++)
        {
            var url = parsed.Urls[level];
            var (shortName, wholeName) = ColumnNames(url);
            if (shortName is null)
            {
                return Fail("an extension whose URL gives no column name");
            }

            string? chosen = null;
            if (columns is not null)
            {
                chosen = new[] { wholeName, shortName }
                    .FirstOrDefault(c => c is not null && columns.Has(resourceType, PathWalk.Join(path, c)));
            }

            // Google gave an extension named like a core element no column. A whole-URL name is not that case.
            if (level == 0 && !primitive && !(chosen is not null && chosen == wholeName)
                && CoreNames(layout, resourceType, path).Contains(shortName))
            {
                return Fail($"an extension named like the core element {shortName}");
            }

            if (chosen is null && columns is null && url.Contains('/', StringComparison.Ordinal))
            {
                messages.Add(new Message(Severity.Warning, BigQueryMessageCodes.ExtensionNameAssumed,
                    $"{parameter.Code} reads the column {PathWalk.Join(path, shortName)} with no column list. "
                    + "The column name assumes that no other extension URL on that element ends the same way.",
                    0, 0, []));
            }

            var name = chosen ?? shortName;
            steps.Add(new ColumnStep(name, true, null));
            path = PathWalk.Join(path, name);
        }

        steps.Add(new ColumnStep("value", false, null));
        path = PathWalk.Join(path, "value");
        if (parsed.ValueType is { } named)
        {
            return new Built([Value(steps, named)], null);
        }

        var found = new List<ColumnPath>();
        if (columns is not null && Fits.TryGetValue(parameter.Type, out var fitting))
        {
            var prefix = path + ".";
            foreach (var fieldPath in columns.FieldPaths(resourceType))
            {
                if (fieldPath.StartsWith(prefix, StringComparison.Ordinal)
                    && fieldPath.IndexOf('.', prefix.Length) < 0
                    && ValueTypes.TryGetValue(fieldPath[prefix.Length..], out var fhirType)
                    && fitting.Contains(fhirType))
                {
                    found.Add(Value(steps, fhirType));
                }
            }
        }

        if (found.Count > 0)
        {
            return new Built(found, null);
        }

        messages.Add(new Message(Severity.Error, BigQueryMessageCodes.UnknownValueField,
            columns is null
                ? $"{parameter.Code} has no value field. Its expression names no value type. Give a column list or a mapping that names the value field."
                : $"{parameter.Code} has no value field. Its expression names no value type and the column list has no value field that fits.",
            0, 0, []));
        return new Built(null, null);

        static Built Fail(string reason) => new(null, reason);
    }

    private static ColumnPath Value(List<ColumnStep> steps, string type) =>
        new(new ValueList<ColumnStep>([.. steps, new ColumnStep(char.ToLowerInvariant(type[0]) + type[1..], false, null)]), type, []);

    // The names of the fields of the struct at the path, from the layout.
    private static HashSet<string> CoreNames(Layout layout, string resourceType, string path)
    {
        var prefix = path.Length == 0 ? string.Empty : path + ".";
        return layout.Rows(resourceType)
            .Where(r => r.FieldPath.StartsWith(prefix, StringComparison.Ordinal) && r.FieldPath.IndexOf('.', prefix.Length) < 0)
            .Select(r => r.FieldPath[prefix.Length..])
            .ToHashSet(StringComparer.Ordinal);
    }

    // The name after the last segment of the URL and the name after the whole URL without its scheme. A name that is
    // not a column name is null. The whole name is null when it is the same as the short one.
    private static (string? Short, string? Whole) ColumnNames(string url)
    {
        var last = url[(url.LastIndexOf('/') + 1)..].Replace('-', '_');
        var withoutScheme = SchemePattern().Replace(url, string.Empty).Replace('.', '_').Replace('/', '_').Replace('-', '_');
        var shortName = Names.IsField(last) ? last : null;
        var whole = Names.IsField(withoutScheme) && withoutScheme != shortName ? withoutScheme : null;
        return (shortName, whole);
    }

    private static string? TypeName(string text)
    {
        var name = text.Trim();
        return ValueTypes.Values.FirstOrDefault(v => string.Equals(v, name, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Quoted(string text)
    {
        var match = QuotedPattern().Match(text.Trim());
        return match.Success ? Unescape(match.Groups[1].Value) : null;
    }

    private static string? UrlCondition(string text)
    {
        var match = UrlConditionPattern().Match(text.Trim());
        return match.Success ? Unescape(match.Groups[1].Value) : null;
    }

    private static string Unescape(string text) => text.Replace("\\'", "'", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);

    // Splits at each | that is not in quotes or brackets.
    private static IEnumerable<string> SplitUnion(string expression)
    {
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            var c = expression[i];
            if (quoted)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '\'')
                {
                    quoted = false;
                }
            }
            else if (c == '\'')
            {
                quoted = true;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == '|' && depth == 0)
            {
                yield return expression[start..i].Trim();
                start = i + 1;
            }
        }

        yield return expression[start..].Trim();
    }

    // Reads name, name(arguments) and the trailing "as Type" of a dotted path. Null when the text is anything else.
    private static List<Item>? Scan(string text)
    {
        var items = new List<Item>();
        var i = 0;
        while (true)
        {
            Skip(text, ref i);
            var start = i;
            while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }

            if (i == start || char.IsAsciiDigit(text[start]))
            {
                return null;
            }

            var name = text[start..i];
            string? argument = null;
            Skip(text, ref i);
            if (i < text.Length && text[i] == '(')
            {
                var open = ++i;
                var quoted = false;
                var depth = 1;
                for (; i < text.Length && depth > 0; i++)
                {
                    if (quoted)
                    {
                        if (text[i] == '\\')
                        {
                            i++;
                        }
                        else if (text[i] == '\'')
                        {
                            quoted = false;
                        }
                    }
                    else if (text[i] == '\'')
                    {
                        quoted = true;
                    }
                    else if (text[i] == '(')
                    {
                        depth++;
                    }
                    else if (text[i] == ')')
                    {
                        depth--;
                    }
                }

                if (depth != 0)
                {
                    return null;
                }

                argument = text[open..(i - 1)].Trim();
                Skip(text, ref i);
            }

            items.Add(new Item(name, argument));
            if (i >= text.Length)
            {
                return items;
            }

            if (text[i] == '.')
            {
                i++;
                continue;
            }

            // "value as CodeableConcept"
            var tail = AsPattern().Match(text, i);
            if (tail.Success && name == "value" && argument is null && tail.Index + tail.Length == text.Length)
            {
                items.Add(new Item("as", tail.Groups[1].Value));
                return items;
            }

            return null;
        }
    }

    private static void Skip(string text, ref int i)
    {
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }
    }

    private static Dictionary<string, string> BuildValueTypes()
    {
        string[] names =
        [
            "base64Binary", "boolean", "canonical", "code", "date", "dateTime", "decimal", "id", "instant", "integer",
            "markdown", "oid", "positiveInt", "string", "time", "unsignedInt", "uri", "url", "uuid",
            "Address", "Age", "Annotation", "Attachment", "CodeableConcept", "Coding", "ContactPoint", "Count",
            "Distance", "Duration", "HumanName", "Identifier", "Money", "Period", "Quantity", "Range", "Ratio",
            "Reference", "SampledData", "Signature", "Timing",
        ];
        return names.ToDictionary(n => char.ToLowerInvariant(n[0]) + n[1..], n => n, StringComparer.Ordinal);
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9+.\-]*://")]
    private static partial Regex SchemePattern();

    [GeneratedRegex(@"\A'((?:[^'\\]|\\.)*)'\z", RegexOptions.Singleline)]
    private static partial Regex QuotedPattern();

    [GeneratedRegex(@"\Aurl\s*=\s*'((?:[^'\\]|\\.)*)'\z", RegexOptions.Singleline)]
    private static partial Regex UrlConditionPattern();

    [GeneratedRegex(@"\G\s*as\s+([A-Za-z][A-Za-z0-9]*)\s*\z")]
    private static partial Regex AsPattern();
}
