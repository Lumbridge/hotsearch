using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Includes and result options, in the order of the query.
internal sealed partial class SentenceWriter
{
    private List<Part> OptionParts(SearchRequest request) => [.. IncludeParts(request), .. ResultParts(request)];

    /// <summary>One noun of an include, and the includes that it gives: one for each type searched that has the link.</summary>
    private sealed record IncludeNoun(IReadOnlyList<Include> Includes, IReadOnlyList<string> Types)
    {
        /// <summary>True for <c>then including</c>, and for <c>repeatedly</c>.</summary>
        public bool Iterate => Includes[0].Iterate;
    }

    // Includes that stand together are one list: "including the encounter and their diagnostic reports".
    private List<Part> IncludeParts(SearchRequest request)
    {
        var parts = new List<Part>();
        var nouns = IncludeNouns(SearchPaths.ScopeTypes(request.Scope, _definitions), request.Includes);
        for (var i = 0; i < nouns.Count;)
        {
            var count = 1;
            while (!nouns[i].Iterate && i + count < nouns.Count && !nouns[i + count].Iterate)
            {
                count++;
            }

            parts.Add(IncludePart(nouns.GetRange(i, count)));
            i += count;
        }

        return parts;
    }

    private Part IncludePart(IReadOnlyList<IncludeNoun> nouns) => new(
        PartKind.Include,
        r => r with { Includes = [.. r.Includes, .. nouns.SelectMany(n => n.Includes)] },
        level =>
        {
            var said = nouns.Select(n => IncludeWords(n, level)).ToList();
            var then = nouns[0].Iterate && !level.HasFlag(Explicit.Whose) ? "then " : string.Empty;
            return said.Contains(null) ? null : new Phrase($"{then}including {List([.. said.OfType<string>()], "and")}");
        },
        () => nouns.Count > 1 ? [.. nouns.Select(n => IncludePart([n]))]
            : nouns[0].Includes.Count > 1 ? [.. nouns[0].Includes.Select(i => IncludePart([nouns[0] with { Includes = [i] }]))]
            : []);

    private static List<IncludeNoun> IncludeNouns(IReadOnlyList<string> types, IReadOnlyList<Include> includes)
    {
        var nouns = new List<IncludeNoun>();
        foreach (var include in includes)
        {
            // "including the encounter" on observations and conditions is one for each type.
            if (nouns.Count > 0 && nouns[^1].Includes[^1] is { Reverse: false } before && before == include with { SourceType = before.SourceType }
                && before.SourceType != include.SourceType && (include.Iterate || nouns[^1].Includes.Count < types.Count))
            {
                nouns[^1] = nouns[^1] with { Includes = [.. nouns[^1].Includes, include] };
            }
            else
            {
                nouns.Add(new IncludeNoun([include], types));
            }
        }

        return nouns;
    }

    private string? IncludeWords(IncludeNoun noun, Explicit level)
    {
        var include = noun.Includes[0];
        if (include.Code == "*")
        {
            return include switch
            {
                { Reverse: false, SourceType: not null, TargetType: null } => "everything they refer to",
                { Reverse: true, SourceType: null } => "everything that refers to them",
                _ => null,
            };
        }

        if (include.SourceType is null || _definitions.Find(include.SourceType, include.Code) is null)
        {
            return null;
        }

        var name = level.HasFlag(Explicit.Codes) ? include.Code : Name(include.Code);
        if (!include.Reverse)
        {
            if (level.HasFlag(Explicit.Via))
            {
                return include.TargetType is null ? null : $"their {vocabulary.Resources.Plural(include.TargetType)} via {name}";
            }

            // "whose" is not for an include: that level is "repeatedly" in place of "then".
            return (include.TargetType is null ? $"the {name}" : $"the {name} if it is {ResourceNames.WithArticle(include.TargetType)}")
                + (include.Iterate && level.HasFlag(Explicit.Whose) ? " repeatedly" : string.Empty);
        }

        if (include.TargetType is not null)
        {
            return null;
        }

        var plural = vocabulary.Resources.Plural(include.SourceType);
        var self = noun.Types.Contains(include.SourceType);
        return self || level.HasFlag(Explicit.ReferredTo) ? $"the {plural} that refer to them via {name}"
            : level.HasFlag(Explicit.Via) || (!include.Iterate && !IsTheLink(noun.Types, include.SourceType, include.Code, reverse: true)) ? $"their {plural} via {name}"
            : $"their {plural}";
    }

    private List<Part> ResultParts(SearchRequest request)
    {
        var options = request.Options;
        var parts = new List<Part>();
        if (options.Sort.Count > 0)
        {
            parts.Add(Option(r => r with { Sort = options.Sort }, SortWords(request, options.Sort, codes: false), SortWords(request, options.Sort, codes: true)));
        }

        if (options.Count is { } count)
        {
            parts.Add(Option(r => r with { Count = count }, count > 0 ? $"{Number(count)} per page" : null));
        }

        if (options.Summary is { } summary)
        {
            parts.Add(Option(r => r with { Summary = summary }, summary switch
            {
                "true" => "summary only",
                "text" => "narrative only",
                "data" => "without narrative",
                "count" => "count only",
                _ => null,
            }));
        }

        if (options.Elements.Count > 0)
        {
            parts.Add(Option(
                r => r with { Elements = options.Elements },
                $"returning only {List([.. options.Elements.Select(e => string.Join(' ', ResourceNames.Words(e)))], "and")}",
                $"returning only {List([.. options.Elements.Select(Quoted)], "and")}",
                $"returning only {string.Join(", ", options.Elements)}"));
        }

        if (options.Total is { } total)
        {
            parts.Add(Option(r => r with { Total = total }, total switch
            {
                "none" => "with no total",
                "accurate" => "with an exact total",
                "estimate" => "with an estimated total",
                _ => null,
            }));
        }

        if (options.Contained is not null || options.ContainedType is not null)
        {
            var contained = options.Contained switch { "true" => "only contained resources", "both" => "including contained resources", _ => null };
            var part = options.ContainedType switch { "container" => "returning the container", "contained" => "returning the contained resource", _ => null };
            parts.Add(Together(
                contained is not null && part is not null ? $"{contained}, {part}" : null,
                options.Contained is { } c ? Option(r => r with { Contained = c }, contained) : null,
                options.ContainedType is { } t ? Option(r => r with { ContainedType = t }, part) : null));
        }

        if (options.MaxResults is { } most)
        {
            parts.Add(Option(r => r with { MaxResults = most }, $"at most {Number(most)} in total"));
        }

        if (options.Graph is { } graph)
        {
            parts.Add(Option(r => r with { Graph = graph }));
        }

        if (options.Score is { } score)
        {
            parts.Add(Option(r => r with { Score = score }));
        }

        if (options.Format is not null || options.Pretty is not null)
        {
            var format = options.Format switch { "json" => "JSON", "xml" => "XML", "ttl" => "Turtle", _ => null };
            parts.Add(Together(
                format is not null && options.Pretty == true ? $"as indented {format}" : null,
                options.Format is { } f ? Option(r => r with { Format = f }, format is null ? null : $"as {format}") : null,
                options.Pretty is { } pretty ? Option(r => r with { Pretty = pretty }, pretty ? "indented" : null) : null));
        }

        // The groups of a breakdown. Its measures are said before the subject.
        if (options.Breakdown is { Groups.Count: > 0 } breakdown)
        {
            parts.Add(BreakdownPart(request, breakdown));
        }

        return parts;
    }

    // An option with its words: the nicest, then with quotes when there are three, then with codes. With none, it has only raw.
    private static Part Option(Func<ResultOptions, ResultOptions> add, params string?[] forms) => new(
        PartKind.Option,
        r => r with { Options = add(r.Options) },
        level => (forms.Length == 0 ? null : level.HasFlag(Explicit.Codes) ? forms[^1] : level.HasFlag(Explicit.Quotes) && forms.Length > 2 ? forms[1] : forms[0]) is { } words ? new Phrase(words) : null,
        () => []);

    // Two options with one phrase, or the one that there is.
    private static Part Together(string? words, Part? first, Part? second) =>
        first is null ? second!
        : second is null ? first
        : new Part(PartKind.Option, r => second.Add(first.Add(r)), _ => words is null ? null : new Phrase(words), () => [first, second]);

    // "newest first", "sorted by status, then date of birth descending"
    private string? SortWords(SearchRequest request, IReadOnlyList<SortKey> keys, bool codes)
    {
        if (keys.Any(k => k.Modifier is not null))
        {
            return null;
        }

        if (!codes && keys is [var only])
        {
            if (only is { Code: "_lastUpdated", Descending: true })
            {
                return "last updated first";
            }

            var types = SearchPaths.ScopeTypes(request.Scope, _definitions);
            if (types.Count > 0 && types.All(t => DefaultDate.For(_definitions, t) is [var date] && date.Code == only.Code))
            {
                return only.Descending ? "newest first" : "oldest first";
            }
        }

        var words = keys.Select(k => (k.Code switch { "_lastUpdated" => "last updated", "_score" => "relevance", _ => codes ? k.Code : Name(k.Code) }) + (k.Descending ? " descending" : string.Empty));
        return "sorted by " + string.Join(", then ", words);
    }
}
