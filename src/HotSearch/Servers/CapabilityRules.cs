using System.Text.Json;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Servers;

/// <summary>
/// The limits that a CapabilityStatement states: resource types, search parameters and includes. A statement cannot
/// state modifiers, prefixes, chains or reverse chains, and often leaves out composite and result parameters, so their
/// use gives a note, once for each kind.
/// </summary>
internal sealed class CapabilityRules : ServerRules
{
    private const string ResultParametersNote = "The capability statement does not say whether the server supports the result parameters of the request, such as _sort.";

    private const string NotJson = "The capability statement is not valid JSON.";
    private const string NotAStatement = "The text is not a CapabilityStatement: it has no resourceType of CapabilityStatement.";
    private const string NoServerRest = "The capability statement has no rest entry in server mode.";

    // Null when the statement does not list them.
    private readonly Dictionary<string, ResourceEntry>? _resources;
    private readonly HashSet<string>? _systemParameters;

    private CapabilityRules(Dictionary<string, ResourceEntry>? resources, HashSet<string>? systemParameters)
    {
        _resources = resources;
        _systemParameters = systemParameters;
    }

    /// <summary>Reads a statement. The exception messages never contain the text.</summary>
    public static CapabilityRules Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            // The inner exception is left out: its message can quote the text.
            throw new ArgumentException(NotJson, nameof(json));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || String(root, "resourceType") != "CapabilityStatement")
            {
                throw new ArgumentException(NotAStatement, nameof(json));
            }

            if (!root.TryGetProperty("rest", out var entries) || entries.ValueKind != JsonValueKind.Array
                || entries.EnumerateArray().FirstOrDefault(r => r.ValueKind == JsonValueKind.Object && String(r, "mode") == "server") is not
                {
                    ValueKind: JsonValueKind.Object,
                } rest)
            {
                throw new ArgumentException(NoServerRest, nameof(json));
            }

            Dictionary<string, ResourceEntry>? resources = null;
            if (rest.TryGetProperty("resource", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                resources = new(StringComparer.Ordinal);
                foreach (var resource in list.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object))
                {
                    if (String(resource, "type") is { } type)
                    {
                        resources.TryAdd(type, new ResourceEntry(
                            Names(resource, "searchParam"), Strings(resource, "searchInclude"), Strings(resource, "searchRevInclude")));
                    }
                }
            }

            return new CapabilityRules(resources, Names(rest, "searchParam"));
        }
    }

    public override void Check(SearchRequest request, bool asPost, List<Found> found) =>
        new Checker(this, request, found).Run();

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static HashSet<string>? Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? new HashSet<string>(
                v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!),
                StringComparer.Ordinal)
            : null;

    private static HashSet<string>? Names(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? new HashSet<string>(
                v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => String(x, "name")).OfType<string>(),
                StringComparer.Ordinal)
            : null;

    /// <summary>One resource of the statement. Each list is null when the statement does not have it.</summary>
    private sealed record ResourceEntry(HashSet<string>? Parameters, HashSet<string>? Includes, HashSet<string>? RevIncludes);

    private sealed class Checker(CapabilityRules rules, SearchRequest request, List<Found> found)
    {
        private readonly FhirDefinitions _definitions = FhirDefinitions.For(request.Version);
        private readonly Positions _positions = new(request);
        private readonly IReadOnlyList<string> _types = ScopeTypes(request.Scope);
        private int _position;

        public void Run()
        {
            _position = Positions.Scope;
            foreach (var type in _types)
            {
                CheckResource(type);
            }

            for (var i = 0; i < request.Criteria.Count; i++)
            {
                _position = Positions.Criterion(i);
                switch (request.Criteria[i])
                {
                    case ParameterCriterion criterion:
                        CheckCriterion(criterion);
                        break;
                    case RawCriterion raw:
                        CheckRaw(raw);
                        break;
                }
            }

            for (var i = 0; i < request.Includes.Count; i++)
            {
                _position = _positions.Include(i);
                CheckInclude(request.Includes[i]);
            }

            _position = _positions.Options;
            CheckOptions(request.Options);
        }

        private static IReadOnlyList<string> ScopeTypes(SearchScope scope) => scope switch
        {
            TypeScope t => [t.ResourceType],
            CompartmentScope { ResourceType: { } type } => [type],
            AllTypesScope all => [.. all.Types.Distinct(StringComparer.Ordinal)],
            _ => [],
        };

        // False when the statement lists resources and this is not one of them.
        private bool CheckResource(string type)
        {
            if (rules._resources is null)
            {
                Note("The capability statement does not list the resource types that the server supports.");
                return true;
            }

            if (rules._resources.ContainsKey(type))
            {
                return true;
            }

            Add(Severity.Warning, MessageCodes.ServerResource, $"The server's capability statement does not list the resource type {type}.");
            return false;
        }

        private void CheckCriterion(ParameterCriterion criterion)
        {
            // R68: a chain is checked by its first parameter on the type searched; a _has by the parameters on the
            // other type. Past a chain, the statement of that type is not used.
            var types = _types;
            var checkFinal = true;
            foreach (var step in criterion.Steps)
            {
                if (step is ChainStep chain)
                {
                    CheckParameter(types, chain.Code);
                    checkFinal = false;
                    break;
                }

                var has = (HasStep)step;
                if (!CheckResource(has.SourceType))
                {
                    checkFinal = false;
                    break;
                }

                types = [has.SourceType];
                CheckParameter(types, has.ReferenceCode);
            }

            if (checkFinal)
            {
                CheckParameter(types, criterion.Code);
            }

            if (criterion.Steps.Any(s => s is ChainStep))
            {
                Note("A capability statement cannot say whether the server supports chained parameters.");
            }

            if (criterion.Steps.Any(s => s is HasStep))
            {
                Note("A capability statement cannot say whether the server supports reverse chains (_has).");
            }

            if (criterion.Modifier is not null)
            {
                Note("A capability statement cannot say whether the server supports search modifiers.");
            }

            if (criterion.Values.Any(HasPrefix))
            {
                Note("A capability statement cannot say whether the server supports comparison prefixes.");
            }
        }

        private void CheckRaw(RawCriterion raw)
        {
            var end = raw.Name.IndexOfAny([':', '.']);
            var name = end < 0 ? raw.Name : raw.Name[..end];
            if (name == "_has")
            {
                Note("A capability statement cannot say whether the server supports reverse chains (_has).");
                return;
            }

            CheckParameter(_types, name);
            if (end >= 0 && raw.Name[end] == '.')
            {
                Note("A capability statement cannot say whether the server supports chained parameters.");
            }
            else if (end >= 0)
            {
                Note("A capability statement cannot say whether the server supports search modifiers.");
            }
        }

        private static bool HasPrefix(SearchValue value) => value switch
        {
            OrderedValue { Prefix: not null } or QuantityValue { Prefix: not null } => true,
            CompositeValue composite => composite.Parts.Any(HasPrefix),
            _ => false,
        };

        private void CheckParameter(IReadOnlyList<string> types, string code)
        {
            if (rules._systemParameters?.Contains(code) == true)
            {
                return;
            }

            if (types.Count == 0)
            {
                if (rules._systemParameters is null)
                {
                    Note("The capability statement does not list the search parameters for a search of all types.");
                }
                else
                {
                    Add(Severity.Warning, MessageCodes.ServerParameter, $"The server's capability statement does not list the search parameter {code} for a search of all types.");
                }

                return;
            }

            foreach (var type in types)
            {
                // A type that is not listed has its own warning, or the statement lists no types.
                if (rules._resources?.GetValueOrDefault(type) is not { } entry)
                {
                    continue;
                }

                if (entry.Parameters is null)
                {
                    Note($"The capability statement does not list the search parameters of {type}.");
                }
                else if (entry.Parameters.Contains(code))
                {
                    continue;
                }
                else if (_definitions.Find(type, code) is { Type: ParameterType.Composite })
                {
                    Note("The capability statement does not say whether the server supports the composite parameters of the request.");
                }
                else
                {
                    Add(Severity.Warning, MessageCodes.ServerParameter, $"The server's capability statement does not list the search parameter {code} for {type}.");
                }
            }
        }

        private void CheckInclude(Include include)
        {
            if (include.Iterate)
            {
                Note($"A capability statement cannot say whether the server supports repeated includes (:{_definitions.Rules.IterateWord}).");
            }

            // The list is on the type searched: for _include, the type that holds the reference; for _revinclude,
            // the type referred to.
            IReadOnlyList<string> holders = include.Reverse
                ? include.TargetType is { } target && _types.Contains(target) ? [target] : _types
                : include.SourceType is { } source ? [source] : _types;
            var lists = holders
                .Select(h => rules._resources?.GetValueOrDefault(h))
                .Select(e => include.Reverse ? e?.RevIncludes : e?.Includes)
                .OfType<HashSet<string>>()
                .ToList();
            var what = include.Reverse ? "reverse include" : "include";
            if (lists.Count == 0)
            {
                Note($"The capability statement does not list the {what}s that the server supports for this search.");
                return;
            }

            if (!lists.Any(l => Allows(l, include)))
            {
                Add(Severity.Warning, MessageCodes.ServerInclude, $"The server's capability statement does not list the {what} {IncludeText(include)}.");
            }
        }

        private static bool Allows(HashSet<string> list, Include include)
        {
            if (list.Contains("*"))
            {
                return true;
            }

            if (include.SourceType is not { } source)
            {
                return false;
            }

            return list.Contains(IncludeText(include)) || list.Contains($"{source}:{include.Code}") || list.Contains($"{source}:*");
        }

        private static string IncludeText(Include include) =>
            include.SourceType is null
                ? include.Code
                : include.TargetType is null
                    ? $"{include.SourceType}:{include.Code}"
                    : $"{include.SourceType}:{include.Code}:{include.TargetType}";

        private void CheckOptions(ResultOptions options)
        {
            // _count, _format and _pretty are not checked (R68).
            string?[] used =
            [
                options.Sort.Count > 0 ? "_sort" : null,
                options.Elements.Count > 0 ? "_elements" : null,
                options.Summary is not null ? "_summary" : null,
                options.Total is not null ? "_total" : null,
                options.Contained is not null ? "_contained" : null,
                options.ContainedType is not null ? "_containedType" : null,
                options.MaxResults is not null ? "_maxresults" : null,
                options.Graph is not null ? "_graph" : null,
                options.Score is not null ? "_score" : null,
            ];

            foreach (var name in used.OfType<string>())
            {
                var listed = rules._systemParameters?.Contains(name) == true
                    || (_types.Count > 0 && _types.All(t => rules._resources?.GetValueOrDefault(t)?.Parameters?.Contains(name) == true));
                if (!listed)
                {
                    Note(ResultParametersNote);
                }
            }
        }

        private void Note(string text) => Add(Severity.Note, MessageCodes.ServerNotStated, text);

        private void Add(Severity severity, string code, string text) => found.Add(Make(_position, severity, code, text));
    }
}
