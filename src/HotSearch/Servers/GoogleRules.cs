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

    /// <summary>
    /// The name of a criterion for the limits on special parameters such as <c>_filter</c>, or null when it has a
    /// path. Every kind of criterion is named here, so a new kind is one more line.
    /// </summary>
    private static string? SpecialName(Criterion criterion) => criterion switch
    {
        ParameterCriterion { Steps.Count: 0 } parameter => parameter.Code,
        RawCriterion raw => raw.Name.Split(':', '.')[0],
        _ => null,
    };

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
            for (var i = 0; i < request.Criteria.Count; i++)
            {
                _position = Positions.Criterion(i);
                CheckCriterion(request.Criteria[i]);
            }

            for (var i = 0; i < request.Includes.Count; i++)
            {
                _position = _positions.Include(i);
                if (rules._revincludeWildcard && request.Includes[i] is { Reverse: true, Code: "*" })
                {
                    Warn("does not support a wildcard (*) in _revinclude.");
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

        private void CheckCriterion(Criterion criterion)
        {
            var name = SpecialName(criterion);
            if (name is not null && rules._specialParameters.Contains(name))
            {
                Warn($"does not support {name}.");
                return;
            }

            if (name == "_content")
            {
                CheckContent(criterion);
            }

            if (criterion is ParameterCriterion parameter)
            {
                foreach (var p in Path(parameter))
                {
                    CheckParameter(p, parameter.Modifier);
                }
            }
        }

        private void CheckContent(Criterion criterion)
        {
            if (rules._contentNeedsType && request.Scope is AllTypesScope { Types.Count: 0 } or CompartmentScope { ResourceType: null })
            {
                Warn("needs a resource type for _content, in the path or in _type. Without one it ignores _content, or rejects the search.");
            }

            IEnumerable<string> texts = criterion switch
            {
                ParameterCriterion p => p.Values.Select(v => v switch
                {
                    TextValue t => t.Text,
                    TokenValue t => t.Code ?? string.Empty,
                    _ => string.Empty,
                }),
                RawCriterion raw => [raw.Value],
                _ => [],
            };

            if (rules._contentOperators && texts.Any(HasAndOrBrackets))
            {
                Warn("does not support AND or brackets in _content. Words are always combined with AND.");
            }
        }

        private static bool HasAndOrBrackets(string text) =>
            text.AsSpan().IndexOfAny('(', ')') >= 0
            || text.Split((char[])[' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Any(w => string.Equals(w, "and", StringComparison.OrdinalIgnoreCase));

        private IEnumerable<PathParameter> Path(ParameterCriterion criterion)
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

            yield return new PathParameter(types, criterion.Code, SearchPaths.Find(types, criterion.Code, _definitions), first, true);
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

            if (options.Summary is { } summary && rules._summaryValues.Contains(summary))
            {
                Warn($"does not support _summary={summary}.");
            }

            if (options.Contained is not null && rules._resultParameters.Contains("_contained"))
            {
                Warn("does not support _contained.");
            }

            if (options.ContainedType is not null && rules._resultParameters.Contains("_containedType"))
            {
                Warn("does not support _containedType.");
            }

            if (options.Count > rules._maxCount)
            {
                Warn($"allows a page size (_count) of at most {rules._maxCount}.");
            }

            if (rules._xml && options.Format?.Contains("xml", StringComparison.OrdinalIgnoreCase) == true)
            {
                Warn("does not support XML (_format).");
            }
        }

        private void Warn(string text) =>
            found.Add(Make(_position, Severity.Warning, MessageCodes.ServerUnsupported, $"{rules._server} {text}"));
    }
}
