using HotSearch.Definitions;
using HotSearch.English;
using HotSearch.Query;

namespace HotSearch.Tests.Spec;

// Goal 4: for every parameter of every type, with each modifier and prefix that the version allows on it, the English
// translates to the same request. The whole set takes about 40 seconds, so the suite runs a fixed part of it. To run all of
// it, set HOTSEARCH_EVERY to 1.
public class EveryParameterTests
{
    private const int Part = 23;

    // Names and words that are also keywords, types, units or numbers, and text that needs quotes.
    private static readonly string[] Words =
    [
        "Smith", "And", "May", "Via", "Near", "First", "Only", "Raw", "Patient", "mg", "1980", "heart attack", "a \"b\" c", "O'Brien", "with",
        "patients", "Gender", "under", "text", "LOINC", "in", "(x)", "a, b", "5 mg", "2020-01-02", "x|y", "or", "Dr.", "any", "final", "Not", "a/b", "50%",
    ];

    private static readonly int Step = Environment.GetEnvironmentVariable("HOTSEARCH_EVERY") is { } every ? int.Parse(every, System.Globalization.CultureInfo.InvariantCulture) : Part;

    [Theory]
    [InlineData(FhirVersion.R4)]
    public void Every_parameter_goes_to_English_and_back(FhirVersion version) => Check(version, Parameters(FhirDefinitions.For(version)));

    [Theory]
    [InlineData(FhirVersion.R4)]
    public void Every_link_goes_to_English_and_back(FhirVersion version) => Check(version, Links(FhirDefinitions.For(version)));

    private static void Check(FhirVersion version, IEnumerable<string> queries)
    {
        var definitions = FhirDefinitions.For(version);
        var (done, problems) = (0, new List<string>());
        foreach (var query in queries.Where((_, i) => i % Step == 0))
        {
            var (request, messages) = QueryReader.Read(query, definitions);
            Assert.True(request is not null && messages.All(m => m.Severity != Severity.Error), $"{query}: {string.Join("; ", messages.Select(m => m.Text))}");
            done++;
            var english = EnglishWriter.Write(request, definitions);
            var back = Translators[version].Translate(english);
            if (back.Outcome != Outcome.Success || back.Request != request)
            {
                problems.Add($"{query}: \"{english}\" {back.Outcome} {back.Query?.Readable}");
            }
        }

        Assert.True(done > 100, $"{done}");
        Assert.True(problems.Count == 0, $"{problems.Count} of {done}:\n{string.Join("\n", problems.Take(30))}");
    }

    private static readonly Dictionary<FhirVersion, SearchTranslator> Translators =
        Enum.GetValues<FhirVersion>().ToDictionary(v => v, v => new SearchTranslator(v));

    // One query for each parameter of each type, and one for each modifier and prefix.
    internal static IEnumerable<string> Parameters(FhirDefinitions definitions)
    {
        var n = 0;
        foreach (var type in definitions.ResourceTypes)
        {
            foreach (var parameter in definitions.ParametersFor(type).Where(p => p.Code is not ("_filter" or "_type" or "_has" or "_query" or "near-distance")))
            {
                string Query(string name, string value) => $"{type}?{name}={Uri.EscapeDataString(value)}";
                var value = Value(parameter, null, definitions, n++);
                if (value is null)
                {
                    continue;
                }

                yield return Query(parameter.Code, value);
                if (definitions.Rules.AllowsPrefix(parameter.Type))
                {
                    foreach (var prefix in (string[])["ne", "gt", "lt", "ge", "le", "sa", "eb", "ap"])
                    {
                        yield return Query(parameter.Code, prefix + value);
                    }
                }

                foreach (var modifier in Enum.GetValues<Modifier>().Where(m => definitions.Rules.Allows(m, parameter)))
                {
                    if (Value(parameter, modifier, definitions, n++) is { } modified)
                    {
                        yield return Query($"{parameter.Code}:{SyntaxNames.ModifierName(modifier)}", modified);
                    }
                }
            }
        }
    }

    // Each reference parameter as a chain, a _has and an include, with each type that it can refer to.
    internal static IEnumerable<string> Links(FhirDefinitions definitions)
    {
        var n = 0;
        foreach (var type in definitions.ResourceTypes)
        {
            foreach (var parameter in definitions.ParametersFor(type).Where(p => p.Type == ParameterType.Reference))
            {
                yield return $"{type}?_include={type}:{parameter.Code}";
                var targets = LinkResolver.Targets(definitions, [type], parameter.Code);
                yield return $"{type}?{parameter.Code}{(targets.Count > 1 ? ":" + targets[0] : string.Empty)}._id:missing=false";
                foreach (var target in targets.Where((_, i) => i < 6 || (i + n) % 12 == 0))
                {
                    var typed = targets.Count > 1 ? ":" + target : string.Empty;
                    yield return $"{type}?{parameter.Code}{typed}._id={n}";
                    yield return $"{type}?{parameter.Code}{typed}._tag=a&{parameter.Code}{typed}._profile=http://x&_tag=b";
                    yield return $"{target}?_has:{type}:{parameter.Code}:_id={n}";
                    yield return $"{target}?_has:{type}:{parameter.Code}:_tag=a&_has:{type}:{parameter.Code}:_tag=b&_tag=c";
                    yield return $"{type}?_include={type}:{parameter.Code}:{target}&_tag=a";
                    yield return $"{target}?_revinclude={type}:{parameter.Code}&_sort=-_lastUpdated";
                    n++;
                }
            }
        }
    }

    // A value of the parameter that the version accepts, or null when the form needs none here.
    private static string? Value(ParameterDefinition parameter, Modifier? modifier, FhirDefinitions definitions, int n)
    {
        var word = ValueEscaping.Escape(Words[n % Words.Length]);
        switch (modifier)
        {
            case Modifier.Missing:
                return n % 2 == 0 ? "true" : "false";
            case Modifier.In or Modifier.NotIn:
                return "http://example.org/vs";
            case Modifier.OfType:
                return "http://example.org|MR|" + ValueEscaping.Escape("12 3");
            case Modifier.Identifier:
                return "http://example.org|5";
            case Modifier.Text or Modifier.TextAdvanced or Modifier.CodeText:
                return word;
        }

        switch (parameter.Type)
        {
            case ParameterType.Number:
                return "5";
            case ParameterType.Date:
                return (n % 4) switch { 0 => "2020", 1 => "2020-05", 2 => "2020-05-06", _ => "2020-05-06T10:11:12Z" };
            case ParameterType.Quantity:
                return (n % 4) switch { 0 => "5.4", 1 => "5.4||mg", 2 => "5.4|http://unitsofmeasure.org|mg", _ => "5.4|http://example.org|with" };
            case ParameterType.String or ParameterType.Special when parameter.Code == "near":
                return "52.48|-1.89|10|km";
            case ParameterType.String or ParameterType.Special:
                return word;
            case ParameterType.Uri:
                return modifier is null && n % 3 == 0 ? "urn:oid:1.2.3" : "http://example.org/a";
            case ParameterType.Reference:
                return parameter.Targets.Count > 0 && n % 2 == 0 ? parameter.Targets[n % parameter.Targets.Count] + "/5" : modifier is null ? "5" : "http://example.org/a";
            case ParameterType.Token when parameter.Codes.Count > 0:
                return ValueEscaping.Escape(parameter.Codes[n % parameter.Codes.Count]);
            case ParameterType.Token when parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => t == "boolean"):
                return n % 2 == 0 ? "true" : "false";
            case ParameterType.Token when parameter.ElementTypes.Count > 0 && parameter.ElementTypes.All(t => t is "ContactPoint" or "uri" or "boolean"):
                return "x" + n;
            case ParameterType.Token:
                return (n % 6) switch
                {
                    0 => "http://loinc.org|1234-5",
                    1 => "|" + n,
                    2 => "http://example.org|",
                    3 => "http://example.org|" + n,
                    4 => "http://snomed.info/sct|" + word,
                    _ => word,
                };
            case ParameterType.Composite:
                var parts = parameter.Components.Select(c => definitions.Find(parameter.Resource, c.Code) is { } p ? Value(p, null, definitions, n) : null).ToList();
                return parts.Contains(null) ? null : string.Join('$', parts);
            default:
                return word;
        }
    }
}
