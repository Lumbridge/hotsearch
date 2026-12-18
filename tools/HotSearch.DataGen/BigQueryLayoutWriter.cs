using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HotSearch.DataGen;

/// <summary>One element as Google's BigQuery export has it: a column or a field of a struct.</summary>
/// <param name="Name">The element name, without [x].</param>
/// <param name="Types">The type codes. Empty for a backbone element.</param>
/// <param name="Profiles">The profile that a type's values conform to, such as SimpleQuantity for Quantity.</param>
/// <param name="Choice">True for a choice element, which is a struct with one field for each type.</param>
/// <param name="Repeats">True when the column is an array.</param>
/// <param name="Targets">For a Reference, the target types. "Resource" means any type.</param>
/// <param name="Fields">For a backbone element, its own fields.</param>
/// <param name="Ref">For an element that reuses another element's definition, that element's path below the resource.</param>
internal sealed record LayoutField(string Name, IReadOnlyList<string> Types, IReadOnlyDictionary<string, string> Profiles,
    bool Choice, bool Repeats, IReadOnlyList<string> Targets, SortedDictionary<string, LayoutField>? Fields, string? Ref);

/// <summary>A step of a column path, with an optional condition on one of its fields.</summary>
internal sealed record LayoutStep(string Name, bool Repeats, string? WherePath, string? WhereEquals);

/// <summary>The columns that one part of a parameter's expression points at.</summary>
internal sealed record LayoutPath(IReadOnlyList<LayoutStep> Steps, string Type, IReadOnlyList<string> Targets);

/// <summary>
/// The columns of one component of a composite parameter below the composite's element. Either the paths or the part
/// of the component's expression that has no columns.
/// </summary>
internal sealed record LayoutComponent(string Code, IReadOnlyList<LayoutPath>? Paths, string? Unresolved);

/// <summary>
/// Writes the layout of Google's BigQuery tables (Cloud Healthcare API, schema ANALYTICS_V2) for one version: the
/// fields of each data type and resource type, the column paths of each search parameter and the parameters of each
/// compartment. HotSearch.BigQuery embeds the file. It applies the rest of Google's rules when it reads it.
/// </summary>
internal sealed partial class BigQueryLayoutWriter
{
    /// <summary>The recursion depth of Google's export. A deeper export has more columns, which do no harm.</summary>
    public const int Depth = 2;

    private static readonly JsonWriterOptions LineOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly IReadOnlyDictionary<string, string> NoProfiles = new Dictionary<string, string>();

    private readonly StructureIndex _structures;
    private readonly string _version;
    private readonly SortedDictionary<string, SortedDictionary<string, LayoutField>> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SortedDictionary<string, LayoutField>> _resources = new(StringComparer.Ordinal);

    // Why the last part could not be followed, for the summary.
    private string _failure = "";

    public BigQueryLayoutWriter(StructureIndex structures, string version)
    {
        _structures = structures;
        _version = version;
        foreach (var resource in structures.Resources)
        {
            _resources[resource.Name] = Fields(resource, resource.Type, true);
        }

        // Each data type that a resource uses. Then each type that those types use.
        var pending = new Queue<string>(_resources.Values.SelectMany(UsedTypes));
        while (pending.TryDequeue(out var code))
        {
            if (_types.ContainsKey(code))
            {
                continue;
            }

            var structure = structures.Get(code) ?? throw new InvalidOperationException($"The type {code} is not defined.");
            var fields = Fields(structure, structure.Type, false);
            _types[code] = fields;
            foreach (var used in UsedTypes(fields))
            {
                pending.Enqueue(used);
            }
        }
    }

    /// <summary>
    /// The parameters whose expression has no columns, as "Type.code: part (reason)", for the summary.
    /// </summary>
    public List<string> Unresolved { get; } = [];

    /// <summary>
    /// The components of composite parameters that have no columns below the composite's element, as
    /// "Type.code component: part (reason)", for the summary.
    /// </summary>
    public SortedSet<string> UnresolvedComponents { get; } = new(StringComparer.Ordinal);

    /// <summary>Targets that are not resource types and parameter paths with no typed id, for the summary.</summary>
    public SortedSet<string> Notes { get; } = new(StringComparer.Ordinal);

    public void Write(string path, string version, JsonElement searchParameters, IEnumerable<JsonElement> compartments)
    {
        var text = new StringBuilder();
        text.Append("{\n\"version\": ").Append(Line(w => w.WriteStringValue(version))).Append(",\n");
        text.Append("\"depth\": ").Append(Depth).Append(",\n");

        text.Append("\"types\": {\n");
        text.AppendJoin(",\n", _types.Select(t => Name(t.Key) + Line(w => WriteFields(w, t.Value))));
        text.Append("\n},\n");

        text.Append("\"resources\": {\n");
        text.AppendJoin(",\n", _resources
            .Where(r => _structures.Get(r.Key) is { IsAbstract: false })
            .OrderBy(r => r.Key, StringComparer.Ordinal)
            .Select(r => Block(r.Key, r.Value.Select(f => Name(f.Key) + Line(w => WriteField(w, f.Value))))));
        text.Append("\n},\n");

        text.Append("\"parameters\": {\n");
        text.AppendJoin(",\n", Parameters(searchParameters)
            .Select(r => Block(r.Key, r.Value.Select(p => Name(p.Key) + p.Value))));
        text.Append("\n},\n");

        text.Append("\"compartments\": {\n");
        text.AppendJoin(",\n", Compartments(compartments)
            .Select(c => Block(c.Key, c.Value.Select(m => Name(m.Key) + Line(w => WriteList(w, m.Value))))));
        text.Append("\n}\n}\n");

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }

    /// <summary>
    /// The children of <paramref name="contextPath"/>. Google has no column for extensions, for the id of an element
    /// or for a prohibited element, such as SimpleQuantity.comparator. Contained resources are a column only when
    /// records have them.
    /// </summary>
    private SortedDictionary<string, LayoutField> Fields(StructureInfo structure, string contextPath, bool resourceRoot)
    {
        var fields = new SortedDictionary<string, LayoutField>(StringComparer.Ordinal);
        var prefix = contextPath + ".";
        foreach (var element in structure.Elements.Values)
        {
            if (!element.Path.StartsWith(prefix, StringComparison.Ordinal) || element.Path.IndexOf('.', prefix.Length) >= 0)
            {
                continue;
            }

            var name = element.Path[prefix.Length..];
            var choice = name.EndsWith("[x]", StringComparison.Ordinal);
            if (choice)
            {
                name = name[..^3];
            }

            if (name is "extension" or "modifierExtension" || (name == "id" && !resourceRoot)
                || (resourceRoot && name == "contained") || element.Prohibited || IsLeftOut(structure, element))
            {
                continue;
            }

            if (element.ContentReference is { } reused)
            {
                // The element reuses the definition of another element, such as Questionnaire.item.item.
                var below = reused[(reused.IndexOf('.', StringComparison.Ordinal) + 1)..];
                fields[name] = new LayoutField(name, [], NoProfiles, false, element.Repeats, [], null, below);
            }
            else if (element.Types is [{ Code: "BackboneElement" or "Element" }])
            {
                var own = Fields(structure, element.Path, false);
                fields[name] = new LayoutField(name, [], NoProfiles, false, element.Repeats, [], own, null);
            }
            else
            {
                // Google has no field named id below the root. So a choice of every type, such as
                // Parameters.parameter.value[x], has no field for the type id.
                var types = element.Types.Select(HeldType).Distinct().Where(t => !(choice && t == "id")).ToList();
                if (types.Count == 0)
                {
                    throw new InvalidOperationException($"{element.Path} has no type.");
                }

                fields[name] = new LayoutField(
                    name, types, Profiles(element), choice, element.Repeats, Targets(element), null, null);
            }
        }

        return fields;
    }

    /// <summary>
    /// Elements that Google's export leaves out although the definitions have them. The test exports showed them and
    /// no general rule explains them.
    /// </summary>
    private bool IsLeftOut(StructureInfo structure, ElementInfo element) =>
        element.Types is [{ Code: "Resource" } held]
        && (
            // STU3 has no column for a resource held in an element, such as Parameters.parameter.resource.
            _version == "STU3"

            // A Bundle has no column for a resource of any type that it holds: entry.resource and
            // entry.response.outcome. R5's Bundle.issues is an OperationOutcome. It is a column. Elsewhere a resource
            // held in an element is a column, such as Parameters.parameter.resource.
            || (structure.Name == "Bundle" && HeldType(held) == "Resource"));

    /// <summary>
    /// The type of a field. A resource held in an element whose profile is one resource type, such as R5's
    /// Bundle.issues, has that type's columns. So its type is the resource type.
    /// </summary>
    private string HeldType(ElementType type) =>
        type is { Code: "Resource", Profile: { } profile } && _structures.Get(profile) is { IsResource: true } ? profile : type.Code;

    /// <summary>
    /// The profiles of the element's types that constrain a data type, such as SimpleQuantity. Google gives such a
    /// value the profile's fields but names a choice field after the type: dose.quantity has no comparator.
    /// </summary>
    private Dictionary<string, string> Profiles(ElementInfo element)
    {
        var profiles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in element.Types)
        {
            if (type.Profile is { } profile && profile != type.Code && _structures.Get(profile) is { IsResource: false } s
                && s.Type == type.Code)
            {
                profiles[type.Code] = profile;
            }
        }

        return profiles;
    }

    /// <summary>
    /// The target types of a Reference. A Reference to any type has "Resource". R5's CodeableReference has targets
    /// too. Google's export does not use them. The reference of a CodeableReference is a Reference to any type.
    /// </summary>
    private List<string> Targets(ElementInfo element)
    {
        var references = element.Types.Where(t => HasTargets(t.Code)).ToList();
        if (references.Count == 0)
        {
            return [];
        }

        var targets = references.SelectMany(t => t.Targets).Distinct().ToList();
        if (targets.Count == 0 || targets.Contains("Resource"))
        {
            return ["Resource"];
        }

        foreach (var target in targets.Where(t => _structures.Get(t) is not { IsResource: true }))
        {
            Notes.Add($"{element.Path}: the target {target} is not a resource type");
        }

        return targets;
    }

    private IEnumerable<string> UsedTypes(SortedDictionary<string, LayoutField> fields)
    {
        foreach (var field in fields.Values)
        {
            foreach (var code in field.Types.Where(IsComplex))
            {
                yield return field.Profiles.GetValueOrDefault(code) ?? code;
            }

            if (field.Fields is not null)
            {
                foreach (var code in UsedTypes(field.Fields))
                {
                    yield return code;
                }
            }
        }
    }

    // Primitive type codes start with a small letter. A resource held in an element is not a data type.
    private bool IsComplex(string code) => char.IsUpper(code[0]) && _structures.Get(code) is not { IsResource: true };

    private SortedDictionary<string, SortedDictionary<string, string>> Parameters(JsonElement bundle)
    {
        var result = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        var searchParameters = Json.Resources(bundle, "SearchParameter").ToList();
        var byUrl = searchParameters.ToDictionary(p => Json.String(p, "url")!, StringComparer.Ordinal);
        foreach (var sp in searchParameters)
        {
            var code = Json.String(sp, "code")!;
            var declared = Json.Strings(sp, "target").ToHashSet(StringComparer.Ordinal);
            var components = Components(sp, byUrl);
            foreach (var resource in Json.Strings(sp, "base"))
            {
                var parts = PartsFor(Json.String(sp, "expression"), resource);
                if (parts.Count == 0)
                {
                    // A parameter with no expression, such as _content, has no columns and no entry.
                    continue;
                }

                // One part with no columns leaves the whole parameter without columns. Fewer paths would be narrower
                // than the FHIR search.
                string entry;
                var paths = new List<(LayoutPath Path, Position At)>();
                string? unresolved = null;
                foreach (var part in parts)
                {
                    var positions = Positions(part, resource);
                    var narrowed = positions is null ? null : Narrow($"{resource}.{code}", positions.Select(ToPath).ToList(), declared);
                    if (narrowed is null)
                    {
                        unresolved = part;
                        Unresolved.Add($"{resource}.{code}: {part} ({_failure})");
                        break;
                    }

                    // Narrow keeps the order and the number of the paths.
                    paths.AddRange(narrowed.Zip(positions!));
                }

                if (unresolved is not null)
                {
                    entry = Line(w =>
                    {
                        w.WriteStartObject();
                        w.WriteString("unresolved", unresolved);
                        w.WriteEndObject();
                    });
                }
                else
                {
                    var distinct = paths.DistinctBy(p => p.Path, PathComparer.Instance).ToList();
                    var below = components.Count == 0
                        ? null
                        : distinct.Select(p => ComponentsBelow($"{resource}.{code}", p.At, components)).ToList();
                    entry = Line(w => WritePaths(w, distinct.Select(p => p.Path).ToList(), below));
                }

                if (!result.TryGetValue(resource, out var byCode))
                {
                    byCode = new SortedDictionary<string, string>(StringComparer.Ordinal);
                    result[resource] = byCode;
                }

                byCode[code] = entry;
            }
        }

        return result;
    }

    /// <summary>The parts of a union expression that belong to the resource, as the core's data file has them.</summary>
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

        return parts.Where(p => _structures.Get(PathResolver.RootName(p)) is { IsAbstract: true } s
            && _structures.DerivesFrom(resource, s.Name)).ToList();
    }

    /// <summary>
    /// A reference path keeps only the targets that the parameter declares, when it declares any. A Reference to any
    /// type has only resourceId. Its path has no targets. Returns null when a typed reference keeps no target: the FHIR
    /// search would match nothing there.
    /// </summary>
    private List<LayoutPath>? Narrow(string parameter, List<LayoutPath> paths, HashSet<string> declared)
    {
        var narrowed = new List<LayoutPath>();
        foreach (var path in paths)
        {
            if (path.Targets.Contains("Resource"))
            {
                var name = string.Join('.', path.Steps.Select(s => s.Name));
                Notes.Add($"{parameter}: {name} refers to any type and has only resourceId");
                narrowed.Add(path with { Targets = [] });
            }
            else if (path.Targets.Count > 0 && declared.Count > 0)
            {
                var targets = path.Targets.Where(declared.Contains).ToList();
                if (targets.Count == 0)
                {
                    return Fail<List<LayoutPath>>("no typed id for the targets the parameter declares");
                }

                narrowed.Add(path with { Targets = targets });
            }
            else
            {
                narrowed.Add(path);
            }
        }

        return narrowed;
    }

    // A place reached while following an expression: the resource it started from, the steps so far, the type
    // reached and the fields it has.
    private sealed record Position(string Resource, List<LayoutStep> Steps, string Type, IReadOnlyList<string> Targets,
        SortedDictionary<string, LayoutField>? Fields);

    private static LayoutPath ToPath(Position at) => new(at.Steps, at.Type, at.Targets);

    // A component of a composite: the code of the parameter it uses, its expression below the composite's element and
    // the targets that parameter declares.
    private sealed record Component(string Code, string Expression, HashSet<string> Declared);

    /// <summary>The components of a composite parameter, in order. Empty for any other parameter.</summary>
    private static List<Component> Components(JsonElement sp, Dictionary<string, JsonElement> byUrl)
    {
        var result = new List<Component>();
        if (!sp.TryGetProperty("component", out var components))
        {
            return result;
        }

        foreach (var c in components.EnumerateArray())
        {
            // STU3 gives { "reference": "..." }. R4 and R5 give the canonical URL as a string.
            var definition = c.GetProperty("definition");
            var url = definition.ValueKind == JsonValueKind.String ? definition.GetString()! : Json.String(definition, "reference")!;
            if (byUrl.TryGetValue(url, out var parameter))
            {
                result.Add(new Component(
                    Json.String(parameter, "code")!,
                    Json.String(c, "expression") ?? "",
                    Json.Strings(parameter, "target").ToHashSet(StringComparer.Ordinal)));
            }
            else
            {
                var (code, declared) = ByResourceAndCode(sp, url, byUrl.Values)
                    ?? throw new InvalidOperationException($"{Json.String(sp, "id")} has the unknown component {url}.");
                result.Add(new Component(code, Json.String(c, "expression") ?? "", declared));
            }
        }

        return result;
    }

    /// <summary>
    /// Some official components name a URL that no SearchParameter has, such as SearchParameter/Observation-code in
    /// STU3 and SearchParameter/DeviceDefinition-version in R5. Such a URL ends in "{Resource}-{code}" for a base of
    /// the composite. The code is the core's code for the component. Its targets are those of the parameter with that
    /// code on that resource. There are none when no parameter has it. Null when the URL has no such end.
    /// </summary>
    private static (string Code, HashSet<string> Declared)? ByResourceAndCode(JsonElement sp, string url,
        IEnumerable<JsonElement> parameters)
    {
        var tail = url[(url.LastIndexOf('/') + 1)..];
        var resource = Json.Strings(sp, "base").FirstOrDefault(b => tail.StartsWith(b + "-", StringComparison.Ordinal));
        if (resource is null)
        {
            return null;
        }

        var code = tail[(resource.Length + 1)..];
        var parameter = parameters.FirstOrDefault(p => Json.String(p, "code") == code && Json.Strings(p, "base").Contains(resource));
        var declared = parameter.ValueKind == JsonValueKind.Undefined
            ? new HashSet<string>(StringComparer.Ordinal)
            : Json.Strings(parameter, "target").ToHashSet(StringComparer.Ordinal);
        return (code, declared);
    }

    /// <summary>
    /// The columns of each component below the element at <paramref name="at"/>, by the same rules as the paths of a
    /// parameter. A component with a part that has no columns there is unresolved. Its paths would be narrower than the
    /// FHIR search. A path from the resource, such as %resource.x, is not below the element.
    /// </summary>
    private List<LayoutComponent> ComponentsBelow(string parameter, Position at, List<Component> components)
    {
        var result = new List<LayoutComponent>();
        foreach (var component in components)
        {
            var parts = PathResolver.SplitUnion(component.Expression);
            var paths = new List<LayoutPath>();
            string? unresolved = null;
            if (parts.Count == 0)
            {
                _failure = "no expression";
                unresolved = component.Expression;
            }

            foreach (var part in parts)
            {
                var below = Below(at, part);
                var narrowed = below is null ? null : Narrow($"{parameter} {component.Code}", below, component.Declared);
                if (narrowed is null)
                {
                    unresolved = part;
                    break;
                }

                paths.AddRange(narrowed);
            }

            if (unresolved is not null)
            {
                UnresolvedComponents.Add($"{parameter} {component.Code}: {unresolved} ({_failure})");
                result.Add(new LayoutComponent(component.Code, null, unresolved));
            }
            else
            {
                result.Add(new LayoutComponent(component.Code, paths.Distinct(PathComparer.Instance).ToList(), null));
            }
        }

        return result;
    }

    /// <summary>Follows one part of a component's expression from the composite's element. The steps start there.</summary>
    private List<LayoutPath>? Below(Position at, string part)
    {
        var s = StripOuterBrackets(part.Trim());
        var position = 0;
        var name = ReadName(s, ref position);
        var positions = name.Length == 0
            ? Fail<List<Position>>("not a path below the composite's element")
            : Member([at with { Steps = [] }], name);
        return Follow(s, position, positions)?.Select(ToPath).ToList();
    }

    /// <summary>
    /// Follows one part of an expression through the layout. It understands element names, as(Type), ofType(Type),
    /// "as Type", where(resolve() is Type) on a typed Reference and where(child = 'literal'). It returns null for
    /// anything else.
    /// </summary>
    private List<Position>? Positions(string part, string resource)
    {
        var s = StripOuterBrackets(part.Trim());
        var position = 0;
        List<Position>? positions;
        if (s.StartsWith('('))
        {
            // A bracketed group followed by more steps, such as (Observation.value as CodeableConcept).text.
            var group = ReadBracketed(s, ref position);
            positions = group is null ? Fail<List<Position>>("unbalanced brackets") : Positions(group, resource);
        }
        else
        {
            var name = ReadName(s, ref position);
            var known = _resources.TryGetValue(name, out var root) && _structures.DerivesFrom(resource, name);
            positions = known
                ? [new Position(name, [], name, [], root!)]
                : Fail<List<Position>>($"{name} is not the resource");
        }

        return Follow(s, position, positions);
    }

    private List<Position>? Follow(string s, int position, List<Position>? positions)
    {
        while (positions is not null)
        {
            SkipSpaces(s, ref position);
            if (position == s.Length)
            {
                return positions;
            }

            if (s[position] == '.')
            {
                position++;
                var name = ReadName(s, ref position);
                if (position < s.Length && s[position] == '(')
                {
                    var argument = ReadBracketed(s, ref position);
                    positions = argument is null ? Fail<List<Position>>("unbalanced brackets") : name switch
                    {
                        "as" or "ofType" => OfType(positions, argument.Trim()),
                        "where" => Where(positions, argument.Trim()),
                        _ => Fail<List<Position>>($"{name}() has no column"),
                    };
                }
                else
                {
                    positions = Member(positions, name);
                }
            }
            else if (s.AsSpan(position).StartsWith("as ", StringComparison.Ordinal))
            {
                position += 3;
                SkipSpaces(s, ref position);
                positions = OfType(positions, ReadName(s, ref position));
            }
            else
            {
                return Fail<List<Position>>("an indexer or an operator has no column");
            }
        }

        return null;
    }

    private List<Position>? Member(List<Position> positions, string name)
    {
        var next = new List<Position>();
        foreach (var at in positions)
        {
            if (at.Fields is null || !at.Fields.TryGetValue(name, out var field))
            {
                continue;
            }

            var steps = new List<LayoutStep>(at.Steps) { new(name, field.Repeats, null, null) };
            if (field.Ref is not null)
            {
                next.Add(new Position(at.Resource, steps, "BackboneElement", [], FieldsAt(at.Resource, field.Ref)));
            }
            else if (field.Fields is not null)
            {
                next.Add(new Position(at.Resource, steps, "BackboneElement", [], field.Fields));
            }
            else if (field.Choice)
            {
                // A choice element is a struct with one field for each type, named in lower camel case.
                next.AddRange(field.Types.Select(t => new Position(at.Resource,
                    [.. steps, new LayoutStep(LowerCamel(t), false, null, null)], t, HasTargets(t) ? field.Targets : [],
                    FieldsOf(field.Profiles.GetValueOrDefault(t) ?? t))));
            }
            else
            {
                var type = field.Types.Single();
                var targets = HasTargets(type) ? field.Targets : [];
                next.Add(new Position(at.Resource, steps, type, targets, FieldsOf(field.Profiles.GetValueOrDefault(type) ?? type)));
            }
        }

        return next.Count > 0 ? next : Fail<List<Position>>($"{name} has no column");
    }

    private SortedDictionary<string, LayoutField>? FieldsAt(string resource, string path)
    {
        var fields = _resources.GetValueOrDefault(resource);
        foreach (var name in path.Split('.'))
        {
            fields = fields?.GetValueOrDefault(name)?.Fields;
        }

        return fields;
    }

    private SortedDictionary<string, LayoutField>? FieldsOf(string type) =>
        IsComplex(type) ? _types.GetValueOrDefault(type) : null;

    private List<Position>? OfType(List<Position> positions, string type)
    {
        var kept = positions.Where(p => string.Equals(p.Type, type, StringComparison.OrdinalIgnoreCase)).ToList();
        return kept.Count > 0 ? kept : Fail<List<Position>>($"no {type} value");
    }

    private List<Position>? Where(List<Position> positions, string condition)
    {
        var resolve = ResolveIs().Match(condition);
        if (resolve.Success)
        {
            var target = resolve.Groups[1].Value;
            if (_structures.Get(target) is not { IsResource: true })
            {
                return Fail<List<Position>>($"{target} is not a resource type");
            }

            if (positions.Any(p => p.Type != "Reference"))
            {
                return Fail<List<Position>>("resolve() on a value that is not a Reference");
            }

            // A Reference to any type has only resourceId. Its column cannot tell the target's type.
            if (positions.Any(p => p.Targets.Contains("Resource")))
            {
                return Fail<List<Position>>("resolve() on a Reference(Any) element");
            }

            // A Reference that cannot refer to the type never matches.
            var typed = positions
                .Where(p => p.Targets.Contains(target))
                .Select(p => p with { Targets = [target] })
                .ToList();
            return typed.Count > 0 ? typed : Fail<List<Position>>($"no Reference can refer to {target}");
        }

        var equals = ChildEquals().Match(condition);
        if (!equals.Success)
        {
            return Fail<List<Position>>("this where() is not understood");
        }

        var child = equals.Groups[1].Value;
        var value = equals.Groups[2].Value;
        var kept = new List<Position>();
        foreach (var p in positions)
        {
            // The condition goes on the last step. The child must be one value of a primitive type.
            if (p.Steps.Count == 0 || p.Steps[^1].WherePath is not null || p.Fields is null
                || !p.Fields.TryGetValue(child, out var field)
                || field is not { Choice: false, Repeats: false, Types: [var code] } || IsComplex(code))
            {
                return Fail<List<Position>>($"{child} is not one primitive value");
            }

            kept.Add(p with { Steps = [.. p.Steps[..^1], p.Steps[^1] with { WherePath = child, WhereEquals = value }] });
        }

        return kept;
    }

    private T? Fail<T>(string reason)
        where T : class
    {
        _failure = reason;
        return null;
    }

    private static SortedDictionary<string, SortedDictionary<string, List<string>>> Compartments(
        IEnumerable<JsonElement> definitions)
    {
        var result = new SortedDictionary<string, SortedDictionary<string, List<string>>>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            var members = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var resource in definition.GetProperty("resource").EnumerateArray())
            {
                var parameters = Json.Strings(resource, "param").ToList();
                if (parameters.Count > 0)
                {
                    members[Json.String(resource, "code")!] = parameters;
                }
            }

            result[Json.String(definition, "code")!] = members;
        }

        return result;
    }

    private static string LowerCamel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private static bool HasTargets(string type) => type is "Reference" or "CodeableReference";

    private static void WriteFields(Utf8JsonWriter w, SortedDictionary<string, LayoutField> fields)
    {
        w.WriteStartObject();
        foreach (var (name, field) in fields)
        {
            w.WritePropertyName(name);
            WriteField(w, field);
        }

        w.WriteEndObject();
    }

    private static void WriteField(Utf8JsonWriter w, LayoutField field)
    {
        w.WriteStartObject();
        if (field.Choice)
        {
            w.WritePropertyName("type");
            WriteList(w, field.Types);
        }
        else if (field.Types.Count == 1)
        {
            w.WriteString("type", field.Types[0]);
        }

        if (field.Profiles.Count > 0)
        {
            w.WriteStartObject("profiles");
            foreach (var (type, profile) in field.Profiles.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.WriteString(type, profile);
            }

            w.WriteEndObject();
        }

        if (field.Repeats)
        {
            w.WriteBoolean("repeats", true);
        }

        if (field.Targets.Count > 0)
        {
            w.WritePropertyName("targets");
            WriteList(w, field.Targets);
        }

        if (field.Fields is not null)
        {
            w.WritePropertyName("fields");
            WriteFields(w, field.Fields);
        }

        if (field.Ref is not null)
        {
            w.WriteString("ref", field.Ref);
        }

        w.WriteEndObject();
    }

    // A composite has its components below each of its paths: one list for each path, in the same order.
    private static void WritePaths(Utf8JsonWriter w, List<LayoutPath> paths, List<List<LayoutComponent>>? components)
    {
        w.WriteStartObject();
        WritePathList(w, paths);
        if (components is not null)
        {
            w.WriteStartArray("components");
            foreach (var below in components)
            {
                w.WriteStartArray();
                foreach (var component in below)
                {
                    w.WriteStartObject();
                    w.WriteString("code", component.Code);
                    if (component.Paths is { } componentPaths)
                    {
                        WritePathList(w, componentPaths);
                    }
                    else
                    {
                        w.WriteString("unresolved", component.Unresolved);
                    }

                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    private static void WritePathList(Utf8JsonWriter w, IReadOnlyList<LayoutPath> paths)
    {
        w.WriteStartArray("paths");
        foreach (var path in paths)
        {
            w.WriteStartObject();
            w.WriteStartArray("steps");
            foreach (var step in path.Steps)
            {
                w.WriteStartObject();
                w.WriteString("name", step.Name);
                if (step.Repeats)
                {
                    w.WriteBoolean("repeats", true);
                }

                if (step.WherePath is not null)
                {
                    w.WriteStartObject("where");
                    w.WriteString("path", step.WherePath);
                    w.WriteString("equals", step.WhereEquals);
                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteString("type", path.Type);
            if (path.Targets.Count > 0)
            {
                w.WritePropertyName("targets");
                WriteList(w, path.Targets);
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void WriteList(Utf8JsonWriter w, IEnumerable<string> values)
    {
        w.WriteStartArray();
        foreach (var v in values)
        {
            w.WriteStringValue(v);
        }

        w.WriteEndArray();
    }

    private static string Block(string name, IEnumerable<string> lines) =>
        Name(name) + "{\n" + string.Join(",\n", lines) + "\n}";

    private static string Name(string name) => Line(w => w.WriteStringValue(name)) + ": ";

    private static string Line(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, LineOptions))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string StripOuterBrackets(string s)
    {
        while (s.Length > 1 && s[0] == '(')
        {
            var position = 0;
            if (ReadBracketed(s, ref position) is null || position != s.Length)
            {
                break;
            }

            s = s[1..^1].Trim();
        }

        return s;
    }

    private static string? ReadBracketed(string s, ref int position)
    {
        var depth = 0;
        var quoted = false;
        for (var i = position; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && c == '(')
            {
                depth++;
            }
            else if (!quoted && c == ')' && --depth == 0)
            {
                var inner = s[(position + 1)..i];
                position = i + 1;
                return inner;
            }
        }

        return null;
    }

    private static string ReadName(string s, ref int position)
    {
        var start = position;
        while (position < s.Length && (char.IsLetterOrDigit(s[position]) || s[position] == '_'))
        {
            position++;
        }

        return s[start..position];
    }

    private static void SkipSpaces(string s, ref int position)
    {
        while (position < s.Length && s[position] == ' ')
        {
            position++;
        }
    }

    [GeneratedRegex(@"^resolve\(\) is ([A-Za-z]+)$")]
    private static partial Regex ResolveIs();

    [GeneratedRegex(@"^([a-z][A-Za-z]*) ?= ?'([^']*)'$")]
    private static partial Regex ChildEquals();

    private sealed class PathComparer : IEqualityComparer<LayoutPath>
    {
        public static readonly PathComparer Instance = new();

        public bool Equals(LayoutPath? x, LayoutPath? y) =>
            x is not null && y is not null && x.Type == y.Type && x.Steps.SequenceEqual(y.Steps)
            && x.Targets.SequenceEqual(y.Targets);

        public int GetHashCode(LayoutPath obj) => HashCode.Combine(obj.Type, obj.Steps.Count);
    }
}
