using System.Text.Json;
using System.Text.RegularExpressions;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Servers;

/// <summary>
/// The limits that a CapabilityStatement states: resource types, search parameters (composites too) and includes. A
/// statement cannot state modifiers, prefixes, chains or reverse chains, and often leaves out result parameters, so
/// their use gives a note, once for each kind.
/// </summary>
internal sealed partial class CapabilityRules : ServerRules
{
    private const string ResultParametersNote = "The capability statement does not say whether the server supports the result parameters of the request, such as _sort.";

    private const string NotJson = "The capability statement is not valid JSON.";
    private const string NotAStatement = "The text is not a CapabilityStatement: it has no resourceType of CapabilityStatement.";
    private const string NoServerRest = "The capability statement has no rest entry in server mode.";

    // Null when the statement does not list them.
    private readonly Dictionary<string, ResourceEntry>? _resources;
    private readonly HashSet<string>? _systemParameters;
    private readonly StatementVersion? _version;
    private readonly HashSet<string>? _compartments;

    private CapabilityRules(
        Dictionary<string, ResourceEntry>? resources, HashSet<string>? systemParameters, StatementVersion? version, HashSet<string>? compartments)
    {
        _compartments = compartments;
        _version = version;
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

            return new CapabilityRules(resources, Names(rest, "searchParam"), StatementVersion.Parse(String(root, "fhirVersion")),
                Strings(rest, "compartment"));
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

    // major.minor, then .patch and a -label, both optional. The minor can have one letter, as in 3.5a.0, and leading
    // zeros, as in 0.05: HL7's list has both.
    [GeneratedRegex(@"\A([0-9]{1,4})\.([0-9]{1,4}[a-z]?)(\.[0-9]{1,4})?(-[0-9A-Za-z.-]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    /// <summary>
    /// The FHIR version of a statement (R129, R152), by its major and minor numbers as HL7's official list of versions,
    /// https://hl7.org/fhir/package-list.json (the data behind https://hl7.org/fhir/directory.html), gives them. A
    /// pre-release label, such as <c>-ballot</c>, or a number that the list gives only to ballots, previews or drafts,
    /// makes it a draft of that release.
    /// </summary>
    /// <param name="Number">The major and minor numbers, as this table writes them, never the statement's text.</param>
    /// <param name="Release">The release, such as R4.</param>
    /// <param name="Draft">True for a ballot, preview, snapshot or other draft.</param>
    private sealed record StatementVersion(string Number, string Release, bool Draft)
    {
        private const string Archive = "a version before DSTU1";

        // Every major.minor in the list, read on 2026-12-15, with its release and whether the list has a published
        // (trial-use or normative) version with those numbers.
        private static readonly Dictionary<string, (string Release, bool Draft)> Known = new(StringComparer.Ordinal)
        {
            ["6.0"] = ("R6", true),
            ["5.0"] = ("R5", false),
            ["4.6"] = ("R5", true),
            ["4.5"] = ("R5", true),
            ["4.4"] = ("R5", true),
            ["4.2"] = ("R5", true),
            ["4.3"] = ("R4B", false),
            ["4.1"] = ("R4B", true),
            ["4.0"] = ("R4", false),
            ["3.5a"] = ("R4", true),
            ["3.5"] = ("R4", true),
            ["3.3"] = ("R4", true),
            ["3.2"] = ("R4", true),
            ["3.0"] = ("STU3", false),
            ["1.8"] = ("STU3", true),
            ["1.6"] = ("STU3", true),
            ["1.4"] = ("STU3", true),
            ["1.2"] = ("STU3", true),
            ["1.1"] = ("STU3", true),
            ["1.0"] = ("DSTU2", false),
            ["0.5"] = ("DSTU2", true),
            ["0.4"] = ("DSTU2", true),
            ["0.0"] = ("DSTU1", false),
            ["0.11"] = ("DSTU1", true),
            ["0.06"] = ("DSTU1", true),
            ["0.05"] = ("DSTU1", true),
            ["0.01"] = (Archive, true),
            ["0.00"] = (Archive, true),
        };

        // Versions with the numbers of a published release that the list gives as a ballot: 1.0.0 was the DSTU2
        // QA preview; 1.0.2 is DSTU2.
        private static readonly HashSet<string> DraftVersions = new(StringComparer.Ordinal) { "1.0.0" };

        // Null for no version, or text that is not of the form above, or numbers that are not in the list.
        public static StatementVersion? Parse(string? text)
        {
            if (text is null || VersionPattern().Match(text) is not { Success: true } match
                || !Known.TryGetValue($"{match.Groups[1].Value}.{match.Groups[2].Value}", out var known))
            {
                return null;
            }

            // The number comes from the table's own key, so the message has only text made here.
            var number = Known.Keys.First(k => k == $"{match.Groups[1].Value}.{match.Groups[2].Value}");
            return new StatementVersion(number, known.Release, known.Draft || match.Groups[4].Success || DraftVersions.Contains(text));
        }
    }

    // R134: the official URL of each compartment definition, the same in STU3, R4 and R5, as the definitions at
    // https://hl7.org/fhir/{STU3,R4,R5}/compartmentdefinition-*.json give it. A statement may add |version to it.
    private static readonly Dictionary<string, string> CompartmentUrls = new(StringComparer.Ordinal)
    {
        ["Patient"] = "http://hl7.org/fhir/CompartmentDefinition/patient",
        ["Encounter"] = "http://hl7.org/fhir/CompartmentDefinition/encounter",
        ["RelatedPerson"] = "http://hl7.org/fhir/CompartmentDefinition/relatedPerson",
        ["Practitioner"] = "http://hl7.org/fhir/CompartmentDefinition/practitioner",
        ["Device"] = "http://hl7.org/fhir/CompartmentDefinition/device",
    };

    /// <summary>One resource of the statement. Each list is null when the statement does not have it.</summary>
    private sealed record ResourceEntry(HashSet<string>? Parameters, HashSet<string>? Includes, HashSet<string>? RevIncludes);

    private sealed class Checker(CapabilityRules rules, SearchRequest request, List<Found> found)
    {
        private readonly FhirDefinitions _definitions = FhirDefinitions.For(request.Version);
        private readonly Positions _positions = new(request);
        private readonly IReadOnlyList<string> _types = SearchPaths.ScopeTypes(request.Scope, FhirDefinitions.For(request.Version));
        private int _position;
        private bool _namedQuery;

        public void Run()
        {
            // R129: a statement of another release, once, before the other messages. A draft of the request's own
            // release gives nothing. The text has only the numbers read, never the statement's own text.
            var release = SearchPaths.VersionName(request.Version);
            if (rules._version is { } version && version.Release != release)
            {
                _position = Positions.Statement;
                var draft = version.Draft ? ", a draft" : string.Empty;
                Add(Severity.Warning, MessageCodes.ServerVersion,
                    $"The server's capability statement is for FHIR {version.Number} ({version.Release}{draft}), but the request is {release}. What it lists may not match {release}.");
            }

            _position = Positions.Scope;
            CheckCompartment();
            foreach (var type in _types)
            {
                CheckResource(type);
            }

            var parts = request.Criteria.Select(c => CriterionParts.Of(c, _types, _definitions)).ToList();
            _namedQuery = parts.Any(p => p.FirstName == "_query");

            for (var i = 0; i < request.Criteria.Count; i++)
            {
                _position = Positions.Criterion(i);
                CheckCriterion(parts[i]);
            }

            for (var i = 0; i < request.Includes.Count; i++)
            {
                _position = _positions.Include(i);
                CheckInclude(request.Includes[i]);
            }

            _position = _positions.Options;
            CheckOptions(request.Options);
        }

        // R134. A compartment that is not one of FHIR's has an error from the validator, and no message here.
        private void CheckCompartment()
        {
            if (request.Scope is not CompartmentScope scope || !CompartmentUrls.TryGetValue(scope.Compartment, out var url))
            {
                return;
            }

            if (rules._compartments is null)
            {
                Note("The capability statement does not list the compartments that the server supports.");
            }
            else if (!rules._compartments.Any(c => c == url || c.StartsWith(url + "|", StringComparison.Ordinal)))
            {
                Add(Severity.Warning, MessageCodes.ServerCompartment, $"The server's capability statement does not list the {scope.Compartment} compartment.");
            }
        }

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

        private void CheckCriterion(CriterionParts criterion)
        {
            // R68: _count, _format and _pretty give nothing, and the other result options are checked as options. A
            // raw one is not a search parameter either.
            if (criterion.Option is not null)
            {
                return;
            }

            // R136: with _query, a parameter that the version does not define belongs to the named query, which a
            // statement describes as an operation.
            // R153: the first name counts, also when a chain or a modifier follows it.
            if (_namedQuery && criterion.FirstName is { } own && own is not "_query" and not "_has"
                && !_definitions.Rules.HasParameter(own) && SearchPaths.Find(_types, own, _definitions) is null)
            {
                Note("A capability statement describes the parameters of a named query (_query) as part of an operation, so it cannot say whether the server supports them.");
                return;
            }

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

            if (checkFinal && criterion.Code is { } code && CheckParameter(types, code) && criterion.Name == "_filter")
            {
                Note("A capability statement cannot say which operators and search parameters the server supports inside _filter.");
            }

            if (criterion.Chained)
            {
                Note("A capability statement cannot say whether the server supports chained parameters.");
            }

            if (criterion.ReverseChained)
            {
                Note("A capability statement cannot say whether the server supports reverse chains (_has).");
            }

            if (criterion.HasModifier)
            {
                Note("A capability statement cannot say whether the server supports search modifiers.");
            }

            if (criterion.Values.Any(HasPrefix))
            {
                Note("A capability statement cannot say whether the server supports comparison prefixes.");
            }
        }

        private static bool HasPrefix(SearchValue value) => value switch
        {
            OrderedValue { Prefix: not null } or QuantityValue { Prefix: not null } => true,
            CompositeValue composite => composite.Parts.Any(HasPrefix),
            _ => false,
        };

        // True when the statement lists the parameter for every type that it lists.
        private bool CheckParameter(IReadOnlyList<string> types, string code)
        {
            if (rules._systemParameters?.Contains(code) == true)
            {
                return true;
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

                return false;
            }

            var listed = true;
            foreach (var type in types)
            {
                // A type that is not listed has its own warning, or the statement lists no types.
                if (rules._resources?.GetValueOrDefault(type) is not { } entry)
                {
                    listed = false;
                    continue;
                }

                if (entry.Parameters is null)
                {
                    Note($"The capability statement does not list the search parameters of {type}.");
                    listed = false;
                }
                else if (entry.Parameters.Contains(code))
                {
                    continue;
                }
                else
                {
                    Add(Severity.Warning, MessageCodes.ServerParameter, $"The server's capability statement does not list the search parameter {code} for {type}.");
                    listed = false;
                }
            }

            return listed;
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
