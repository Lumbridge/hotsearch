using System.Text.Json;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.Servers;

/// <summary>
/// The limits of the Google Cloud Healthcare API for one FHIR version, from the embedded file
/// <c>Servers/Data/google-cloud-healthcare.json</c>. The file names the documentation page of each limit and the date
/// it was read. A limit that a version's documentation does not state is not in that version.
/// </summary>
internal sealed class GoogleRules : ServerRules
{
    private static readonly Lazy<GoogleRules>[] Cache =
        [.. Enum.GetValues<FhirVersion>().Select(v => new Lazy<GoogleRules>(() => Load(v)))];

    private readonly FhirVersion _version;
    private readonly string _server;
    private readonly HashSet<(string Resource, string Code)> _parameters = [];
    private readonly HashSet<string> _specialParameters = new(StringComparer.Ordinal);
    private readonly HashSet<string> _resultParameters = new(StringComparer.Ordinal);
    private readonly HashSet<string> _summaryValues = new(StringComparer.Ordinal);
    private readonly HashSet<string> _modifiers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _parameterModifiers = new(StringComparer.Ordinal);
    private HashSet<string>? _sortTypes;
    private HashSet<(string Resource, string Code)>? _composites;
    private int? _maxCount;
    private bool _phonetic;
    private bool _contentOperators;
    private bool _contentNeedsType;
    private bool _canonicalReferences;
    private bool _typeCommonOnly;
    private bool _postForm;
    private bool _revincludeWildcard;
    private bool _xml;
    private bool _compartments;

    private GoogleRules(FhirVersion version, string server)
    {
        _version = version;
        _server = $"The {server} ({SearchPaths.VersionName(version)})";
    }

    public static GoogleRules For(FhirVersion version) => Cache[(int)version].Value;

    public override void Check(SearchRequest request, bool asPost, List<Found> found)
    {
        if (request.Version != _version)
        {
            throw new ArgumentException(
                $"The request is {request.Version} but the Google Cloud Healthcare API profile is for {_version}.", nameof(request));
        }

        new Checker(this, request, found).Run(asPost);
    }

    private static GoogleRules Load(FhirVersion version)
    {
        using var stream = typeof(GoogleRules).Assembly.GetManifestResourceStream("HotSearch.Servers.Data.google-cloud-healthcare.json")
            ?? throw new InvalidOperationException("The Google Cloud Healthcare API profile is not embedded.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        var rules = new GoogleRules(version, root.GetProperty("server").GetString()!);
        var sources = root.GetProperty("sources");
        foreach (var limit in root.GetProperty("versions").GetProperty(SearchPaths.VersionName(version)).GetProperty("limits").EnumerateArray())
        {
            if (!sources.TryGetProperty(limit.GetProperty("source").GetString()!, out _))
            {
                throw new InvalidOperationException("A limit of the Google Cloud Healthcare API profile has an unknown source.");
            }

            rules.Add(limit);
        }

        return rules;
    }

    private static IEnumerable<string> Values(JsonElement limit) =>
        limit.GetProperty("values").EnumerateArray().Select(v => v.GetString()!);

    // "Location-near" is the near parameter of Location. Resource type names have no hyphen.
    private static (string Resource, string Code) SplitId(string id)
    {
        var hyphen = id.IndexOf('-', StringComparison.Ordinal);
        return (id[..hyphen], id[(hyphen + 1)..]);
    }

    private void Add(JsonElement limit)
    {
        var kind = limit.GetProperty("kind").GetString();
        switch (kind)
        {
            case "parameters":
                _parameters.UnionWith(Values(limit).Select(SplitId));
                break;
            case "composites":
                _composites = [.. Values(limit).Select(SplitId)];
                break;
            case "specialParameters":
                _specialParameters.UnionWith(Values(limit));
                break;
            case "resultParameters":
                _resultParameters.UnionWith(Values(limit));
                break;
            case "summaryValues":
                _summaryValues.UnionWith(Values(limit));
                break;
            case "modifiers":
                _modifiers.UnionWith(Values(limit));
                break;
            case "parameterModifiers":
                _parameterModifiers.UnionWith(Values(limit));
                break;
            case "sortTypes":
                _sortTypes = [.. Values(limit)];
                break;
            case "maxCount":
                _maxCount = limit.GetProperty("value").GetInt32();
                break;
            case "phonetic":
                _phonetic = true;
                break;
            case "contentOperators":
                _contentOperators = true;
                break;
            case "contentNeedsType":
                _contentNeedsType = true;
                break;
            case "canonicalReferences":
                _canonicalReferences = true;
                break;
            case "typeCommonOnly":
                _typeCommonOnly = true;
                break;
            case "postForm":
                _postForm = true;
                break;
            case "revincludeWildcard":
                _revincludeWildcard = true;
                break;
            case "xml":
                _xml = true;
                break;
            case "compartments":
                _compartments = true;
                break;
            default:
                throw new InvalidOperationException($"The Google Cloud Healthcare API profile has an unknown kind of limit: {kind}.");
        }
    }

    private static string TypeName(ParameterType type) => type.ToString().ToLowerInvariant();

    /// <summary>
    /// One parameter on the path of a criterion, with the types it is on. Empty types mean any type. IsFirst marks the
    /// parameter that is on the types searched.
    /// </summary>
    private sealed record PathParameter(IReadOnlyList<string> Types, string Code, ParameterDefinition? Definition, bool IsFirst, bool IsLast);

    private sealed class Checker(GoogleRules rules, SearchRequest request, List<Found> found)
    {
        private readonly FhirDefinitions _definitions = FhirDefinitions.For(request.Version);
        private readonly Positions _positions = new(request);
        private readonly IReadOnlyList<string> _types = SearchPaths.ScopeTypes(request.Scope, FhirDefinitions.For(request.Version));
        private int _position;

        public void Run(bool asPost)
        {
            _position = Positions.Scope;
            if (rules._compartments && request.Scope is CompartmentScope)
            {
                // The reference page of the search methods, source "searchMethod" in the data file:
                // https://docs.cloud.google.com/healthcare-api/docs/reference/rest/v1/projects.locations.datasets.fhirStores.fhir/search-type
                Warn("does not support compartment searches. Search the resource type instead, by its reference to the record, such as patient.");
            }

            for (var i = 0; i < request.Criteria.Count; i++)
            {
                _position = Positions.Criterion(i);
                CheckCriterion(CriterionParts.Of(request.Criteria[i], _types, _definitions));
            }

            for (var i = 0; i < request.Includes.Count; i++)
            {
                _position = _positions.Include(i);
                if (rules._revincludeWildcard && request.Includes[i] is { Reverse: true, Code: "*" })
                {
                    WildcardRevinclude();
                }
            }

            _position = _positions.Options;
            CheckOptions(request.Options);

            _position = _positions.Sending;
            if (asPost && rules._postForm)
            {
                Warn("does not accept search parameters in the form body of a POST _search. Send them in the URL.");
            }
        }

        // The parts come from CriterionParts.Of, the one place where each kind of criterion is taken apart. A raw
        // criterion is checked as far as its name can be read, because it is still sent to the server.
        private void CheckCriterion(CriterionParts criterion)
        {
            if (criterion.Option is { } option)
            {
                CheckRawOption(option, criterion.RawValue ?? string.Empty);
                return;
            }

            // By the first name as written, so that _query.x, which the reader cannot read, still counts as _query.
            if (criterion.FirstName is { } first && rules._specialParameters.Contains(first))
            {
                Warn($"does not support {first}.");
                return;
            }

            var name = criterion.Name;

            if (name == "_content")
            {
                CheckContent(criterion);
            }

            foreach (var p in Path(criterion))
            {
                CheckParameter(p, criterion.Modifier);
            }
        }

        private void CheckContent(CriterionParts criterion)
        {
            // A compartment search with no type is not here: Google does not support compartment searches at all, and
            // says so once for the scope.
            if (rules._contentNeedsType && request.Scope is AllTypesScope { Types.Count: 0 })
            {
                Warn("needs a resource type for _content, in the path or in _type. Without one it ignores _content, or rejects the search.");
            }

            IEnumerable<string> texts = criterion.RawValue is { } raw
                ? [raw]
                : criterion.Values.Select(v => v switch
                {
                    TextValue t => t.Text,
                    TokenValue t => t.Code ?? string.Empty,
                    _ => string.Empty,
                });

            if (rules._contentOperators && texts.Any(HasAndOrBrackets))
            {
                Warn("does not support AND or brackets in _content. Words are always combined with AND.");
            }
        }

        private static bool HasAndOrBrackets(string text) =>
            text.AsSpan().IndexOfAny('(', ')') >= 0
            || text.Split((char[])[' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Any(w => string.Equals(w, "and", StringComparison.OrdinalIgnoreCase));

        private IEnumerable<PathParameter> Path(CriterionParts criterion)
        {
            var types = _types;
            var first = true;
            foreach (var step in criterion.Steps)
            {
                switch (step)
                {
                    case ChainStep chain:
                        yield return new PathParameter(types, chain.Code, SearchPaths.Find(types, chain.Code, _definitions), first, false);
                        types = chain.TargetType is { } target ? [target] : SearchPaths.Targets(types, chain.Code, _definitions);
                        break;
                    case HasStep has:
                        // The first parameter on the types searched is _has itself, which every type has.
                        types = [has.SourceType];
                        yield return new PathParameter(types, has.ReferenceCode, SearchPaths.Find(types, has.ReferenceCode, _definitions), false, false);
                        break;
                }

                first = false;
            }

            if (criterion.Code is { } code)
            {
                yield return new PathParameter(types, code, SearchPaths.Find(types, code, _definitions), first, true);
            }
        }

        // One message for each parameter: the first limit that it breaks.
        private void CheckParameter(PathParameter p, Modifier? modifier)
        {
            var types = p.Types.Count > 0 ? p.Types : _definitions.ResourceTypes;
            if (types.FirstOrDefault(t => rules._parameters.Contains((t, p.Code))) is { } type)
            {
                Warn($"does not support the search parameter {p.Code} on {type}.");
                return;
            }

            if (p.IsLast && modifier is { } named && rules._parameterModifiers.Contains($"{p.Code}:{SyntaxNames.ModifierName(named)}"))
            {
                Warn($"does not support the modifier in {p.Code}:{SyntaxNames.ModifierName(named)}.");
                return;
            }

            if (p.Definition is not { } definition)
            {
                return;
            }

            if (rules._phonetic && p.Code == "phonetic")
            {
                Warn($"does not support search parameters that match by sound, such as {p.Code}.");
            }
            else if (rules._canonicalReferences && definition is { Type: ParameterType.Reference } && definition.ElementTypes.Contains("canonical"))
            {
                Warn($"does not support searches on canonical references, such as {p.Code}. It treats them as plain references.");
            }
            else if (p.IsFirst && rules._typeCommonOnly && request.Scope is AllTypesScope { Types.Count: > 0 } && !SearchPaths.IsCommon(definition))
            {
                Warn($"supports only the parameters common to all resource types with _type, so not {p.Code}.");
            }
            else if (rules._composites is { } composites && definition.Type == ParameterType.Composite
                && !composites.Contains((definition.Resource, definition.Code)))
            {
                Warn($"supports only some composite parameters, and not {p.Code} on {definition.Resource}.");
            }
            else if (p.IsLast && modifier is { } m && rules._modifiers.Contains($"{TypeName(definition.Type)}:{SyntaxNames.ModifierName(m)}"))
            {
                Warn($"does not support the :{SyntaxNames.ModifierName(m)} modifier on {TypeName(definition.Type)} parameters such as {p.Code}.");
            }
        }

        private void CheckOptions(ResultOptions options)
        {
            if (rules._sortTypes is { } sortTypes)
            {
                foreach (var key in options.Sort)
                {
                    if (SearchPaths.Find(_types, key.Code, _definitions) is { } definition && !sortTypes.Contains(TypeName(definition.Type)))
                    {
                        Warn($"can sort only by parameters of type {string.Join(", ", sortTypes.Order(StringComparer.Ordinal))}, so not by {key.Code}.");
                    }
                }
            }

            CheckSummary(options.Summary);
            if (options.Contained is not null)
            {
                CheckResultParameter("_contained");
            }

            if (options.ContainedType is not null)
            {
                CheckResultParameter("_containedType");
            }

            if (options.Total is not null)
            {
                CheckResultParameter("_total");
            }

            if (options.MaxResults is not null)
            {
                CheckResultParameter("_maxresults");
            }

            if (options.Graph is not null)
            {
                CheckResultParameter("_graph");
            }

            if (options.Score is not null)
            {
                CheckResultParameter("_score");
            }

            CheckCount(options.Count);
            CheckFormat(options.Format);
        }

        // A result option that the reader could not read, such as a repeated one, is still sent: check what its
        // name and value show. A _sort or _elements that cannot be read says nothing.
        private void CheckRawOption(string name, string value)
        {
            var values = value.Split(',');
            switch (name)
            {
                case "_summary":
                    foreach (var v in values)
                    {
                        CheckSummary(v);
                    }

                    break;
                case "_contained" or "_containedType" or "_total" or "_maxresults" or "_graph" or "_score":
                    CheckResultParameter(name);
                    break;
                case "_count":
                    CheckCount(int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) ? count : null);
                    break;
                case "_format":
                    CheckFormat(value);
                    break;
                case "_revinclude":
                    if (rules._revincludeWildcard && (value == "*" || value.EndsWith(":*", StringComparison.Ordinal) || value.Contains(":*:", StringComparison.Ordinal)))
                    {
                        WildcardRevinclude();
                    }

                    break;
            }
        }

        private void CheckSummary(string? summary)
        {
            if (summary is not null && rules._summaryValues.FirstOrDefault(v => v == summary) is { } listed)
            {
                Warn($"does not support _summary={listed}.");
            }
        }

        private void CheckResultParameter(string name)
        {
            if (rules._resultParameters.Contains(name))
            {
                Warn($"does not support {name}.");
            }
        }

        private void CheckCount(int? count)
        {
            if (count > rules._maxCount)
            {
                Warn($"allows a page size (_count) of at most {rules._maxCount}.");
            }
        }

        private void CheckFormat(string? format)
        {
            if (rules._xml && format?.Contains("xml", StringComparison.OrdinalIgnoreCase) == true)
            {
                Warn("does not support XML (_format).");
            }
        }

        private void WildcardRevinclude() => Warn("does not support a wildcard (*) in _revinclude.");

        private void Warn(string text) =>
            found.Add(Make(_position, Severity.Warning, MessageCodes.ServerUnsupported, $"{rules._server} {text}"));
    }
}
