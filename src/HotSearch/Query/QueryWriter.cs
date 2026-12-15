using System.Globalization;
using System.Text;
using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>Writes a <see cref="SearchRequest"/> as a query. The writer does not check the request: it writes what the model holds.</summary>
public static class QueryWriter
{
    /// <summary>Writes the request as a readable query, an encoded query, and a POST path and body.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The version is not a known value.</exception>
    public static SearchQuery Write(SearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rules = VersionRules.For(request.Version);
        var parameters = new List<(string Name, string Value)>();

        var path = WriteScope(request.Scope, parameters);
        foreach (var criterion in request.Criteria)
        {
            WriteCriterion(criterion, request.Version, parameters);
        }

        foreach (var include in request.Includes)
        {
            var name = include.Reverse ? "_revinclude" : "_include";
            if (include.Iterate)
            {
                name += ":" + rules.IterateWord;
            }

            var parts = new[] { include.SourceType, include.Code, include.TargetType }.Where(p => p is not null);
            parameters.Add((name, string.Join(':', parts)));
        }

        WriteOptions(request.Options, parameters);

        var question = parameters.Count > 0 || request.Scope is AllTypesScope ? "?" : string.Empty;
        var readable = path + question + Join(parameters, ReadableValue);
        var encoded = path + question + Join(parameters, EncodedValue);
        var postPath = path.Length == 0 ? "_search" : path + "/_search";
        return new SearchQuery(readable, encoded, postPath, Join(parameters, EncodedValue));
    }

    private static string WriteScope(SearchScope scope, List<(string Name, string Value)> parameters)
    {
        switch (scope)
        {
            case TypeScope type:
                return type.ResourceType;
            case AllTypesScope all:
                if (all.Types.Count > 0)
                {
                    parameters.Add(("_type", string.Join(',', all.Types.Select(ValueEscaping.Escape))));
                }

                return string.Empty;
            case CompartmentScope compartment:
                return $"{compartment.Compartment}/{compartment.Id}/{compartment.ResourceType ?? "*"}";
            default:
                throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown search scope.");
        }
    }

    private static void WriteCriterion(Criterion criterion, FhirVersion version, List<(string Name, string Value)> parameters)
    {
        switch (criterion)
        {
            case RawCriterion raw:
                parameters.Add((raw.Name, raw.Value));
                break;
            case ParameterCriterion parameter:
                WriteParameter(parameter, version, parameters);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(criterion), criterion, "The writer cannot write this criterion.");
        }
    }

    private static void WriteParameter(
        ParameterCriterion criterion, FhirVersion version, List<(string Name, string Value)> parameters)
    {
        var prefix = new StringBuilder();
        foreach (var step in criterion.Steps)
        {
            switch (step)
            {
                case ChainStep chain:
                    prefix.Append(chain.Code);
                    if (chain.TargetType is not null)
                    {
                        prefix.Append(':').Append(chain.TargetType);
                    }

                    prefix.Append('.');
                    break;
                case HasStep has:
                    prefix.Append("_has:").Append(has.SourceType).Append(':').Append(has.ReferenceCode).Append(':');
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(criterion), step, "Unknown path step.");
            }
        }

        var name = prefix + criterion.Code;
        if (criterion.Modifier is { } modifier)
        {
            name += ":" + ModifierName(modifier);
        }

        var values = criterion.Values.Select(v => WriteValue(v, criterion.Code, version)).ToList();
        parameters.Add((name, string.Join(',', values)));

        if (version == FhirVersion.Stu3)
        {
            foreach (var near in criterion.Values.OfType<NearValue>().Where(n => n.Distance is not null))
            {
                var distance = ValueEscaping.Escape(near.Distance!);
                if (near.Units is not null)
                {
                    distance += "||" + ValueEscaping.Escape(near.Units);
                }

                parameters.Add((prefix + "near-distance", distance));
            }
        }
    }

    private static string WriteValue(SearchValue value, string code, FhirVersion version)
    {
        static string E(string text) => ValueEscaping.Escape(text);

        switch (value)
        {
            case TextValue text:
                return code == "_list" && text.Text.StartsWith('$') ? "$" + E(text.Text[1..]) : E(text.Text);
            case OrderedValue ordered:
                return PrefixName(ordered.Prefix) + E(ordered.Literal);
            case TokenValue token:
                return WriteToken(token, code);
            case TypedIdentifierValue typed:
                return $"{E(typed.System)}|{E(typed.Code)}|{E(typed.Value)}";
            case QuantityValue quantity:
                return WriteQuantity(quantity);
            case ReferenceValue reference:
                var id = E(reference.Id);
                var text2 = reference.Type is null ? id : E(reference.Type) + "/" + id;
                return reference.Version is null ? text2 : text2 + "/_history/" + E(reference.Version);
            case UrlReferenceValue url:
                return url.Version is null ? E(url.Url) : E(url.Url) + "|" + E(url.Version);
            case CompositeValue composite:
                return string.Join('$', composite.Parts.Select(p => WriteValue(p, code, version)));
            case NearValue near:
                return WriteNear(near, version);
            case BooleanValue boolean:
                return boolean.Value ? "true" : "false";
            default:
                throw new ArgumentOutOfRangeException(nameof(value), value, "The writer cannot write this value.");
        }
    }

    private static string WriteToken(TokenValue token, string code)
    {
        var codeText = token.Code is null ? null
            : code == "_list" && token.System is null && token.Code.StartsWith('$') ? "$" + ValueEscaping.Escape(token.Code[1..])
            : ValueEscaping.Escape(token.Code);
        return token.System is null
            ? codeText ?? string.Empty
            : ValueEscaping.Escape(token.System) + "|" + codeText;
    }

    private static string WriteQuantity(QuantityValue quantity)
    {
        var text = PrefixName(quantity.Prefix) + ValueEscaping.Escape(quantity.Number);
        if (quantity.System is null && quantity.Unit is null)
        {
            return text;
        }

        return text + "|" + (quantity.System is null ? string.Empty : ValueEscaping.Escape(quantity.System))
            + "|" + (quantity.Unit is null ? string.Empty : ValueEscaping.Escape(quantity.Unit));
    }

    private static string WriteNear(NearValue near, FhirVersion version)
    {
        var latitude = ValueEscaping.Escape(near.Latitude);
        var longitude = ValueEscaping.Escape(near.Longitude);
        if (version == FhirVersion.Stu3)
        {
            return latitude + ":" + longitude;
        }

        var parts = new List<string> { latitude, longitude };
        if (near.Distance is not null || near.Units is not null)
        {
            parts.Add(near.Distance is null ? string.Empty : ValueEscaping.Escape(near.Distance));
        }

        if (near.Units is not null)
        {
            parts.Add(ValueEscaping.Escape(near.Units));
        }

        return string.Join('|', parts);
    }

    private static void WriteOptions(ResultOptions options, List<(string Name, string Value)> parameters)
    {
        if (options.Sort.Count > 0)
        {
            var keys = options.Sort.Select(k =>
                (k.Descending ? "-" : string.Empty) + k.Code + (k.Modifier is { } m ? ":" + ModifierName(m) : string.Empty));
            parameters.Add(("_sort", string.Join(',', keys)));
        }

        Add(parameters, "_count", options.Count?.ToString(CultureInfo.InvariantCulture));
        Add(parameters, "_summary", options.Summary);
        if (options.Elements.Count > 0)
        {
            parameters.Add(("_elements", string.Join(',', options.Elements)));
        }

        Add(parameters, "_total", options.Total);
        Add(parameters, "_contained", options.Contained);
        Add(parameters, "_containedType", options.ContainedType);
        Add(parameters, "_maxresults", options.MaxResults?.ToString(CultureInfo.InvariantCulture));
        Add(parameters, "_graph", options.Graph);
        Add(parameters, "_score", options.Score is { } score ? (score ? "true" : "false") : null);
        Add(parameters, "_format", options.Format);
        Add(parameters, "_pretty", options.Pretty is { } pretty ? (pretty ? "true" : "false") : null);
    }

    private static void Add(List<(string Name, string Value)> parameters, string name, string? value)
    {
        if (value is not null)
        {
            parameters.Add((name, value));
        }
    }

    private static string ModifierName(Modifier modifier) => modifier switch
    {
        Modifier.Missing => "missing",
        Modifier.Exact => "exact",
        Modifier.Contains => "contains",
        Modifier.Text => "text",
        Modifier.Not => "not",
        Modifier.Above => "above",
        Modifier.Below => "below",
        Modifier.In => "in",
        Modifier.NotIn => "not-in",
        Modifier.OfType => "of-type",
        Modifier.Identifier => "identifier",
        Modifier.CodeText => "code-text",
        Modifier.TextAdvanced => "text-advanced",
        _ => throw new ArgumentOutOfRangeException(nameof(modifier), modifier, "Unknown modifier."),
    };

    private static string PrefixName(Prefix? prefix) => prefix is null ? string.Empty : prefix.Value switch
    {
        Prefix.Eq => "eq",
        Prefix.Ne => "ne",
        Prefix.Gt => "gt",
        Prefix.Lt => "lt",
        Prefix.Ge => "ge",
        Prefix.Le => "le",
        Prefix.Sa => "sa",
        Prefix.Eb => "eb",
        Prefix.Ap => "ap",
        _ => throw new ArgumentOutOfRangeException(nameof(prefix), prefix, "Unknown prefix."),
    };

    private static string Join(List<(string Name, string Value)> parameters, Func<string, string> value) =>
        string.Join('&', parameters.Select(p => EncodeName(p.Name) + "=" + value(p.Value)));

    private static string EncodedValue(string value) => Uri.EscapeDataString(value);

    private static string ReadableValue(string value) => PercentEncode(value, c => c is '%' or '&' or '#' or '+');

    private static string EncodeName(string name) =>
        PercentEncode(name, c => c is '%' or '&' or '#' or '+' or '=' || char.IsWhiteSpace(c));

    private static string PercentEncode(string text, Func<char, bool> needs)
    {
        if (!text.Any(needs))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 8);
        Span<byte> bytes = stackalloc byte[4];
        foreach (var c in text)
        {
            if (!needs(c))
            {
                builder.Append(c);
                continue;
            }

            var count = Encoding.UTF8.GetBytes([c], bytes);
            for (var i = 0; i < count; i++)
            {
                builder.Append('%').Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }
}
