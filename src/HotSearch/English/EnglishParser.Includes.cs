using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>What the last include brought in, so that <c>then including</c> straight after it can start from it.</summary>
/// <param name="End">The token after the include.</param>
/// <param name="Types">The types it can bring in, or null when it can bring in almost any type.</param>
internal sealed record IncludeState(int End, IReadOnlyList<string>? Types);

// Includes (R76 to R79): "including their encounters", "including the patient", "including their provenances via
// target", "including the subject if it is a patient", "including everything they refer to", "then including its
// requester", "including the partof repeatedly". Includes belong to the subject (R75).
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<string> IncludeWords = new([("including", "including"), ("include", "include")]);

    // "the", "their" and "its" mean the same (R76), but after a linked noun "their" has a warning (R184).
    private static readonly PhraseTable<string> Determiners = new(
    [
        ("the", "the"), ("their", "their"), ("its", "its"), ("all", "all"), ("all the", "all the"), ("all their", "all their"),
        ("all of the", "all of the"), ("all of their", "all of their"), ("any", "any"), ("his", "his"), ("her", "her"),
        ("all its", "all its"), ("all his", "all his"), ("all her", "all her"),
    ]);

    private static readonly PhraseTable<string> IfTypeWords = new(
    [
        ("if it is a", "if it is a"), ("if it is an", "if it is an"), ("if it's a", "if it's a"), ("if it's an", "if it's an"),
        ("if they are", "if they are"), ("when it is a", "when it is a"), ("when it is an", "when it is an"),
    ]);

    private static readonly PhraseTable<string> ReferToWords = new(
    [
        ("they refer to", "they refer to"), ("it refers to", "it refers to"), ("that they refer to", "that they refer to"),
        ("that it refers to", "that it refers to"), ("they reference", "they reference"), ("it references", "it references"),
        ("referred to", "referred to"),
    ]);

    private static readonly PhraseTable<string> RefersToThemWords = new(
    [
        ("that refers to them", "that refers to them"), ("that refers to it", "that refers to it"),
        ("that refer to them", "that refer to them"), ("which refers to them", "which refers to them"),
        ("which refer to them", "which refer to them"), ("referring to them", "referring to them"),
        ("referring to it", "referring to it"),
    ]);

    private static readonly PhraseTable<string> AndWords = new([("and", "and"), (",", ","), (", and", ", and")]);

    private List<(Draft Draft, int Next)> IncludeClause(Draft draft, int position, bool afterConnector)
    {
        var iterate = IsWord(position, "then");
        var start = -1;
        foreach (var (_, next) in IncludeWords.Match(_tokens, iterate ? position + 1 : position))
        {
            start = next;
        }

        if (start < 0)
        {
            if (iterate && position + 1 == _tokens.Count)
            {
                Fail(position + 1, Specific, Error(MessageCodes.Incomplete, "Say what to include next, such as \"then including its requester\".", position, position + 1));
            }

            return [];
        }

        IReadOnlyList<string> sources = draft.Types;
        if (iterate)
        {
            if (draft.LastInclude is not { } last || !OnlyConnectorsBetween(last.End, position))
            {
                Fail(start, Specific, Error(
                    MessageCodes.UnknownWord,
                    "\"then including\" goes straight after an include, as in \"including the prescription, then including its requester\".",
                    position,
                    start));
                return [];
            }

            if (last.Types is null)
            {
                Fail(start, Decisive, Error(
                    MessageCodes.IncludeNeedsType,
                    "The include before this can bring in almost any type, so it is not clear what to include next. Name the type it brings in with \"if it is a ...\", as in \"including the focus if it is a patient\".",
                    position,
                    start));
                return [];
            }

            sources = last.Types;
        }

        if (start == _tokens.Count)
        {
            Fail(start, Specific, Error(MessageCodes.Incomplete, "Say what to include, such as \"including their encounters\".", position, start));
            return [];
        }

        if (sources.Count == 0)
        {
            return [];
        }

        // An include names the type it starts from, so a search of all types cannot have one.
        if (!iterate && draft.AllTypes)
        {
            Fail(start, Decisive, Error(
                MessageCodes.IncludeNeedsType,
                "A search of all types cannot include linked resources: an include starts from one type. Name the types to search, such as \"observations in the record of patient 23 including the encounter\".",
                position,
                start));
            return [];
        }

        // One or more nouns, joined by "and" or a comma: "including the encounter and the patient". What the clause
        // brings in is what all its nouns bring in together (R114).
        var results = new List<(Draft Draft, int Next)?>();
        var pending = new List<(Draft Draft, int At, int Separator, int Before)> { (draft, start, -1, -1) };
        while (pending.Count > 0)
        {
            var more = new List<(Draft Draft, int At, int Separator, int Before)>();
            foreach (var (current, at, separator, before) in pending)
            {
                Step();
                var first = separator < 0;
                var nouns = IncludeNoun(sources, iterate, at, !first, iterate ? OtherResultTypes(draft, sources) : null);
                if (nouns.Count == 0 && !iterate)
                {
                    OnlyInnerHas(draft, position, at, separator);
                }

                foreach (var (includes, brought, notes, next) in nouns)
                {
                    // R115: a noun after "and" or a comma goes on with the list, so a value after it is not a condition.
                    if (!first)
                    {
                        // R127: the reading that ends before "and" would start a condition with this noun.
                        results[before] = EndsBeforeItem(results[before], ConditionInListError(draft, position, separator, at, next).Error);
                        if (ValueAfterListItem(next))
                        {
                            ConditionInList(draft, position, separator, at, next);
                            continue;
                        }
                    }

                    var together = first ? brought : Union(current.LastInclude?.Types, brought);
                    var result = current with { OpenValue = -1, LastInclude = new IncludeState(next, together) };
                    // The same include twice is written once.
                    var given = Chain<Include>.InOrder(current.Includes);
                    foreach (var include in includes.Where(i => !given.Contains(i)))
                    {
                        result = result with { Includes = new Chain<Include>(include, result.Includes) };
                    }

                    result = notes.Aggregate(result, (d, m) => d.Add(m));
                    var whose = iterate ? null : TheirOfSubject(draft, position, at, separator, next);
                    if ((whose ?? TheirOfInclude(draft, current, sources, iterate, position, at, separator, next)) is { } warning)
                    {
                        result = result.Add(warning);
                    }

                    results.Add(EndsBeforeOr((result, next), position, item => IncludeNoun(sources, iterate, item, true).Select(n => n.Next)));
                    foreach (var (_, after) in AndWords.Match(_tokens, next))
                    {
                        if (after < _tokens.Count)
                        {
                            more.Add((result, after, next, results.Count - 1));
                        }
                    }
                }
            }

            pending = more;
        }

        return [.. results.OfType<(Draft Draft, int Next)>()];
    }

    // The types two nouns bring in together, or null when either can bring in almost any type.
    private static IReadOnlyList<string>? Union(IReadOnlyList<string>? first, IReadOnlyList<string>? second) =>
        first is null || second is null ? null : [.. first.Union(second, StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    // True when only commas and "and" are between the two positions.
    private bool OnlyConnectorsBetween(int from, int to)
    {
        if (from > to)
        {
            return false;
        }

        for (var i = from; i < to; i++)
        {
            if (!_tokens[i].Is(",") && !_tokens[i].Is("and"))
            {
                return false;
            }
        }

        return true;
    }

    // One noun of an include, from each source type. Without "then", every type of the subject must have the link
    // (R79); after "then", each included type that has it gives one :iterate (R78), and outside holds the types of the
    // result that the include before did not bring in (A6).
    private List<(List<Include> Includes, IReadOnlyList<string>? Brought, List<Message> Notes, int Next)> IncludeNoun(
        IReadOnlyList<string> sources, bool iterate, int position, bool quiet, IReadOnlyList<string>? outside = null)
    {
        var nounStart = position;
        var at = AfterDeterminers(position);
        var results = new List<(List<Include> Includes, IReadOnlyList<string>? Brought, List<Message> Notes, int Next)>();
        if (at == _tokens.Count)
        {
            Fail(at, Specific, Error(MessageCodes.Incomplete, "Say what to include, such as \"including their encounters\".", at - 1, at));
            return results;
        }

        // "the active conditions": FHIR cannot include only some of the linked resources.
        AdjectiveOnInclude(at);

        // A span that names a parameter of a source type is not also read as a type name for that type (R76). Each
        // type has its own include (R79, R114), so another type can read the same words as a type name.
        var bySource = sources
            .Select(s => IncludeLinks(s, iterate, nounStart, at, [.. ParameterNouns(s, at).Select(p => p.End)]))
            .ToList();
        if (bySource.All(l => l.Count == 0))
        {
            if (!quiet)
            {
                UnknownIncludeNoun(sources, at);
            }

            return results;
        }

        if (iterate)
        {
            IterateReadings(sources, outside ?? [], bySource, nounStart, results);
            return results;
        }

        // Without "then", every type of the search must have the link, and each has its own include (R79): a reading
        // takes one link of each type.
        var ends = bySource.SelectMany(l => l.Select(x => x.Next)).Distinct().Order().ToList();
        List<string>? lacking = null;
        var lackingEnd = 0;
        foreach (var end in ends)
        {
            var choices = bySource.Select(l => l.Where(x => x.Next == end).GroupBy(x => x.Key, StringComparer.Ordinal).ToList()).ToList();
            if (choices.Any(c => c.Count == 0))
            {
                var missing = sources.Where((_, i) => choices[i].Count == 0).ToList();
                if (lacking is null || missing.Count <= lacking.Count)
                {
                    (lacking, lackingEnd) = (missing, end);
                }

                continue;
            }

            var (combinations, cut) = Combinations(choices);
            results.AddRange(combinations.Select(c => WithMore(Reading(sources, [], [.. c.Select((links, source) => (source, links))], nounStart, end), cut, nounStart)));
        }

        if (results.Count == 0 && lacking is not null)
        {
            Fail(lackingEnd, Decisive, Error(
                MessageCodes.NotSharedByTypes,
                $"{string.Join(", ", lacking.Order(StringComparer.Ordinal))} cannot include this. Every type of the search must have the link.",
                nounStart,
                lackingEnd));
        }

        return results;
    }

    private int AfterDeterminers(int position) => Determiners.Match(_tokens, position).Select(d => d.Next).Append(position).Max();

    // One item of each list, in every combination, up to a limit, and true when some were left out (A5).
    private static (List<List<T>> Combinations, bool Cut) Combinations<T>(IEnumerable<List<T>> choices)
    {
        const int MostReadings = 16;
        var combinations = new List<List<T>> { new() };
        var cut = false;
        foreach (var items in choices.Where(c => c.Count > 0))
        {
            var all = combinations.Count * items.Count;
            combinations = [.. combinations.SelectMany(c => items.Select(item => (List<T>)[.. c, item])).Take(MostReadings)];
            cut |= all > MostReadings;
        }

        return (combinations, cut);
    }

    // The reading of an include, with the warning that more readings were left out when the combinations of links were cut.
    private (List<Include> Includes, IReadOnlyList<string>? Brought, List<Message> Notes, int Next) WithMore(
        (List<Include> Includes, IReadOnlyList<string>? Brought, List<Message> Notes, int Next) reading, bool cut, int nounStart)
    {
        if (cut)
        {
            reading.Notes.Add(Message(
                Severity.Warning,
                MessageCodes.MoreReadings,
                "The include can have more readings than are shown: the links of the types are too many to try them all. Name the link with \"via\" to choose one.",
                nounStart,
                reading.Next));
        }

        return reading;
    }

    // A6: the types of the result that the include before "then" did not bring in: those searched and those of the other
    // includes. A :iterate is for them too. An include that can bring in almost any type adds none.
    private List<string> OtherResultTypes(Draft draft, IReadOnlyList<string> sources)
    {
        var types = new SortedSet<string>(draft.Types, StringComparer.Ordinal);
        foreach (var include in Chain<Include>.InOrder(draft.Includes))
        {
            switch (include)
            {
                case { Reverse: true, SourceType: { } source }:
                    types.Add(source);
                    break;
                case { Reverse: false, TargetType: { } target }:
                    types.Add(target);
                    break;
                case { Reverse: false, SourceType: { } from } when _vocabulary.Definitions.Find(from, include.Code) is { } parameter && !AnyTarget(parameter):
                    types.UnionWith(Targets(parameter));
                    break;
            }
        }

        types.ExceptWith(sources);
        return [.. types];
    }

    // "including the active conditions": an include brings in every linked resource, so FHIR cannot say an adjective
    // on the included noun. The error suggests the noun alone.
    private void AdjectiveOnInclude(int at)
    {
        foreach (var noun in Nouns(at).Where(n => n.From < n.NounStart))
        {
            if (Adjectives(noun.Type, noun.From, noun.NounStart, noun.Next, quiet: true).Count == 0)
            {
                continue;
            }

            var words = Original(noun.From, noun.NounStart);
            var plural = Original(noun.NounStart, noun.Next);
            Fail(noun.Next, Decisive, Error(
                MessageCodes.AdjectiveOnInclude,
                $"An include brings in every {noun.Type} that is linked, so FHIR cannot include only the {words} {plural}. Leave out \"{words}\" to include all of them, or search for {words} {plural} on their own.",
                noun.From,
                noun.Next,
                [plural]));
        }
    }

    // After "then", each source type that has the link gives its own :iterate (R78, R114). A type with more than one
    // link for the words gives a reading for each; one reading takes a link from every type that has one. A link that
    // a type name makes from a type to itself, such as an Organization's partof for "organizations", gives further
    // readings (R126): one without it, and one with each such link added to the links of the other types; when no
    // other type has a link, the self links alone.
    private void IterateReadings(
        IReadOnlyList<string> sources,
        IReadOnlyList<string> outside,
        List<List<(string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)>> bySource,
        int nounStart,
        List<(List<Include> Includes, IReadOnlyList<string>? Brought, List<Message> Notes, int Next)> results)
    {
        foreach (var end in bySource.SelectMany(l => l.Select(x => x.Next)).Distinct().Order())
        {
            var choices = new List<List<(int Source, IGrouping<string, (string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> Links)>>();
            var selfLinks = new List<(int Source, IGrouping<string, (string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> Links)>();
            for (var i = 0; i < bySource.Count; i++)
            {
                var source = sources[i];
                var groups = bySource[i].Where(x => x.Next == end).GroupBy(x => x.Key, StringComparer.Ordinal).ToList();
                selfLinks.AddRange(groups.Where(g => IsSelfLink(g.Key, source)).Select(g => (i, g)));
                choices.Add([.. groups.Where(g => !IsSelfLink(g.Key, source)).Select(g => (i, g))]);
            }

            var (combinations, cut) = Combinations(choices);
            var others = combinations.Where(c => c.Count > 0).ToList();
            foreach (var combination in others)
            {
                results.Add(WithMore(Reading(sources, outside, combination, nounStart, end), cut, nounStart));
            }

            foreach (var self in selfLinks)
            {
                foreach (var combination in others.Count > 0 ? others : [[]])
                {
                    results.Add(WithMore(Reading(sources, outside, [.. combination, self], nounStart, end), cut, nounStart));
                }
            }
        }

        // A link by a type name (key f|code|type|next or r|code|type|next) from the source to itself.
        static bool IsSelfLink(string key, string source) =>
            key.Split('|') is [("f" or "r"), _, var type, _] && type == source;
    }

    // One reading of the links chosen for the source types (by their index), with the notes that depend on the links
    // of the other types: the note about other links leaves out a link that is in the query, and a _revinclude chosen
    // for one type that can also refer to another type of the search, by a link not chosen for it, brings in more (R168).
    // After "then", so does one that can refer to a type of the result outside the sources (A6).
    private (List<Include> Includes, IReadOnlyList<string>? Brought, List<Message> Notes, int Next) Reading(
        IReadOnlyList<string> sources, IReadOnlyList<string> outside, IReadOnlyList<(int Source, IGrouping<string, (string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> Links)> chosen, int nounStart, int end)
    {
        var (includes, brought) = Together([.. chosen.SelectMany(c => c.Links)]);
        var notes = new List<Message>();
        foreach (var (source, links) in chosen)
        {
            foreach (var link in links.Where(l => l.Note is not null))
            {
                // A note comes only with a link by a type name: key f|code|type|next or r|code|type|next.
                var key = link.Key.Split('|');
                var type = key[2];
                var leftOut = LinkResolver.Resolve(_vocabulary.Definitions, sources[source], type)
                    .Where(c => c.Parameter.Code == key[1] && c.Reverse == (key[0] == "r"))
                    .SelectMany(c => c.LeftOut)
                    .Where(p => !includes.Any(i => i.Code == p.Code && i.SourceType == p.Resource))
                    .ToList();
                if (leftOut.Count > 0)
                {
                    notes.Add(OtherLinksNote(sources[source], type, leftOut, nounStart, end));
                }
            }
        }

        foreach (var include in includes.Where(i => i.Reverse && i.Code != "*" && i.SourceType is not null))
        {
            if (_vocabulary.Definitions.Find(include.SourceType!, include.Code) is not { } parameter)
            {
                continue;
            }

            var others = sources
                .Where((type, i) => !chosen.Any(c => c.Source == i && c.Links.Any(l => l.Include == include))
                    && (AnyTarget(parameter) || Targets(parameter).Contains(type)))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var beyond = include.Iterate
                ? outside.Where(type => AnyTarget(parameter) || Targets(parameter).Contains(type)).ToList()
                : [];
            if (others.Count > 0 || beyond.Count > 0)
            {
                notes.Add(BringsInMore(sources, include, [.. others, .. beyond], beyond.Count > 0, nounStart, end));
            }
        }

        return (includes, brought, [.. notes.DistinctBy(m => m.Text)], end);
    }

    // R168: the warning that a _revinclude also brings in what refers to other types of the search. When the
    // parameter links every type searched, and only by a reverse link, the suggestion names it with "via".
    // When the result has more than the sources, a :iterate is for those too, and no "via" helps (A6).
    private Message BringsInMore(IReadOnlyList<string> sources, Include include, List<string> others, bool beyond, int nounStart, int end)
    {
        var type = include.SourceType!;
        var code = include.Code;
        var noun = Original(nounStart, end);
        var every = !beyond && !Enumerable.Range(nounStart, end - nounStart).Any(i => IsWord(i, "via")) && LinksOnlyBack(sources, type, code);
        var whose = string.Join(" or ", others.Select(o => ResourceNames.WithArticle(o)));
        var why = beyond ? "an include that goes back with :iterate is for every resource of the result, those searched too"
            : include.Iterate ? "an include that goes back is for every type that the include before it brought in"
            : "an include that goes back is for every type searched";
        return Message(
            Severity.Warning,
            MessageCodes.IncludeBringsInMore,
            $"{type}:{code} also brings in the {_vocabulary.Resources.Plural(type)} whose {code} is {whose}, because {why}.{(every ? $" To include by {code} alone, write \"{noun} via {code}\"." : string.Empty)}",
            nounStart,
            end,
            every ? [$"{noun} via {code}"] : []);
    }

    // True when the parameter links each type to the given type by a reverse link and by nothing else, so that "via"
    // and its name read only that _revinclude.
    private bool LinksOnlyBack(IEnumerable<string> types, string type, string code) =>
        types.All(s => LinkResolver.AllLinks(_vocabulary.Definitions, s, type)
            .Where(l => string.Equals(Plain(l.Parameter.Code), Plain(code), StringComparison.OrdinalIgnoreCase))
            .ToList() is [{ Reverse: true } link] && link.Parameter.Code == code);

    // A link name as "via" compares it: without hyphens or spaces.
    private static string Plain(string text) => text.Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);

    // The links taken together: their includes, and what they bring in (null when one brings in almost any type).
    private static (List<Include> Includes, IReadOnlyList<string>? Brought) Together(List<(string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> links)
    {
        var includes = links.Select(x => x.Include).Distinct().ToList();
        IReadOnlyList<string>? brought = links.Any(x => x.Brought is null)
            ? null
            : [.. links.SelectMany(x => x.Brought!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return (includes, brought);
    }

    // The links of one source type that the noun at the position names: a key that is the same for the same link on
    // another type, the include, what it brings in (null for almost any type), a note, and the position after.
    private List<(string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> IncludeLinks(
        string source, bool iterate, int nounStart, int at, HashSet<int> named)
    {
        var links = new List<(string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)>();
        if (IsWord(at, "everything"))
        {
            Everything(source, iterate, at, links);
            return links;
        }

        // A singular name of a reference parameter names it (R76), and a plural one that is not a type name.
        foreach (var (parameter, end) in ParameterNouns(source, at))
        {
            if (parameter.Type != ParameterType.Reference)
            {
                Fail(end, Specific, Error(
                    MessageCodes.IncludeNeedsReference,
                    $"{parameter.Code} is not a reference to another resource, so it cannot be included.",
                    at,
                    end));
                continue;
            }

            ParameterInclude(source, parameter, iterate, at, end, links);
        }

        // A type name uses the link rules, in both directions (R76).
        foreach (var (type, end) in _vocabulary.Resources.Match(_tokens, at))
        {
            if (named.Contains(end))
            {
                continue;
            }

            if (IsWord(end, "via"))
            {
                Via(source, type, iterate, end, links);
                continue;
            }

            // "the locations that refer to them via partof": the reverse link alone, also from a type to itself (R157).
            foreach (var (_, after) in RefersToThemWords.Match(_tokens, end).Where(m => IsWord(m.Next, "via")))
            {
                Via(source, type, iterate, after, links, onlyReverse: true);
            }

            var choices = LinkResolver.Resolve(_vocabulary.Definitions, source, type);
            if (choices.Count == 0)
            {
                Fail(end, Specific, Error(
                    MessageCodes.NoLink,
                    $"{source} and {type} are not linked by any search parameter, so one cannot include the other.",
                    at,
                    end));
                continue;
            }

            foreach (var choice in choices)
            {
                var note = choice.LeftOut.Count == 0 ? null : OtherLinksNote(source, type, choice.LeftOut, nounStart, end);
                links.Add(LinkInclude(source, type, choice.Parameter, choice.Reverse, iterate, note, end));
            }
        }

        return links;
    }

    // "everything they refer to" is Type:*; "everything that refers to them" is the bare wildcard, which is R5 (R79).
    private void Everything(
        string source, bool iterate, int at, List<(string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> links)
    {
        var found = false;
        foreach (var (_, next) in ReferToWords.Match(_tokens, at + 1))
        {
            found = true;
            links.Add(($"*|{next}", new Include(false, iterate, source, "*", null), null, null, next));
        }

        foreach (var (_, next) in RefersToThemWords.Match(_tokens, at + 1))
        {
            found = true;
            if (!_vocabulary.Definitions.Rules.AllowsFullIncludeWildcard)
            {
                Fail(next, Decisive, Error(
                    MessageCodes.NotInVersion,
                    $"An include of everything that refers to the results (_revinclude=*) is in R5, not {SearchPaths.VersionName(_vocabulary.Definitions.Version)}. Name the type that refers to them, such as \"including their provenances\".",
                    at,
                    next));
                continue;
            }

            links.Add(($"rev*|{next}", new Include(true, iterate, null, "*", null), null, null, next));
        }

        if (!found)
        {
            Fail(at + 1, Specific, Error(
                MessageCodes.Incomplete,
                "Say \"everything they refer to\" or \"everything that refers to them\".",
                at,
                at + 1,
                ["everything they refer to", "everything that refers to them"]));
        }
    }

    // The reference parameters of the type that the words at the position name: singular, or plural when the words
    // are not also a type name.
    private List<(ParameterDefinition Parameter, int End)> ParameterNouns(string type, int at)
    {
        var found = new List<(ParameterDefinition Parameter, int End)>();
        foreach (var (name, end) in _vocabulary.Parameters.Match(type, _tokens, at))
        {
            if (name.IdentifierSystem is null && _vocabulary.Definitions.Find(type, name.Code) is { } parameter)
            {
                found.Add((parameter, end));
            }
        }

        var typeEnds = _vocabulary.Resources.Match(_tokens, at).Select(t => t.Next).ToHashSet();
        for (var end = at + 1; end <= Math.Min(at + 3, _tokens.Count); end++)
        {
            var last = _tokens[end - 1];
            if (last.Quoted || last.Text.Length < 2 || !last.Text.EndsWith('s') || typeEnds.Contains(end))
            {
                continue;
            }

            foreach (var singular in Singulars(last.Text))
            {
                var words = _tokens.Skip(at).Take(end - at - 1).Append(last with { Text = singular }).ToList();
                foreach (var (name, next) in _vocabulary.Parameters.Match(type, words, 0))
                {
                    if (next == words.Count && name.IdentifierSystem is null
                        && _vocabulary.Definitions.Find(type, name.Code) is { Type: ParameterType.Reference } parameter
                        && !found.Any(f => f.Parameter == parameter && f.End == end))
                    {
                        found.Add((parameter, end));
                    }
                }
            }
        }

        return found;
    }

    private static IEnumerable<string> Singulars(string word)
    {
        if (word.EndsWith("ies", StringComparison.OrdinalIgnoreCase))
        {
            yield return word[..^3] + "y";
        }

        if (word.EndsWith("es", StringComparison.OrdinalIgnoreCase))
        {
            yield return word[..^2];
        }

        yield return word[..^1];
    }

    // An include of a parameter the text named, with "if it is a T" (R77) and "repeatedly" (R78) after it.
    private void ParameterInclude(
        string source, ParameterDefinition parameter, bool iterate, int at, int end,
        List<(string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> links)
    {
        var tails = new List<(string? Target, int Next)> { (null, end) };
        foreach (var (_, typeStart) in IfTypeWords.Match(_tokens, end))
        {
            var types = _vocabulary.Resources.Match(_tokens, typeStart).ToList();
            if (types.Count == 0)
            {
                if (typeStart == _tokens.Count)
                {
                    Fail(typeStart, Specific, Error(MessageCodes.Incomplete, "Name the type, such as \"if it is a patient\".", typeStart - 1, typeStart));
                }
                else
                {
                    Fail(typeStart, Specific, Error(
                        MessageCodes.UnknownResource,
                        $"\"{_tokens[typeStart].Text}\" is not a resource type.",
                        typeStart,
                        typeStart + 1,
                        _vocabulary.Resources.Suggest(_tokens[typeStart].Text)));
                }

                continue;
            }

            var targets = Targets(parameter);
            foreach (var (type, next) in types)
            {
                if (targets.Count > 0 && !targets.Contains(type))
                {
                    Fail(next, Decisive, Error(
                        MessageCodes.NotATarget,
                        $"{source}.{parameter.Code} cannot refer to {type}. It can refer to {string.Join(", ", targets.Take(Suggestions.Limit * 2))}{(targets.Count > Suggestions.Limit * 2 ? " and more" : string.Empty)}.",
                        typeStart,
                        next));
                    continue;
                }

                tails.Add((type, next));
            }
        }

        foreach (var (target, next) in tails)
        {
            IReadOnlyList<string>? brought = target is not null ? [target] : AnyTarget(parameter) ? null : Targets(parameter);
            var include = new Include(false, iterate, source, parameter.Code, target);
            links.Add(($"p|{parameter.Code}|{target}|{next}", include, brought, null, next));

            // "including the partof repeatedly": an :iterate on the subject's own type, for a link to itself.
            if (IsWord(next, "repeatedly"))
            {
                if (Targets(parameter).Contains(source) && (brought is null || brought.Contains(source)))
                {
                    links.Add(($"p|{parameter.Code}|{target}|{next + 1}", include with { Iterate = true }, brought, null, next + 1));
                }
                else
                {
                    Fail(next + 1, Decisive, Error(
                        MessageCodes.NoLink,
                        $"{source}.{parameter.Code} does not refer to another {source}, so it cannot be followed repeatedly.",
                        at,
                        next + 1));
                }
            }
        }
    }

    // "including their encounters via diagnosis": every link between the types, either way, any-target ones too (R54).
    private void Via(
        string source, string type, bool iterate, int via, List<(string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next)> links,
        bool onlyReverse = false)
    {
        var all = LinkResolver.AllLinks(_vocabulary.Definitions, source, type).Where(l => l.Reverse || !onlyReverse).ToList();
        if (via + 1 == _tokens.Count)
        {
            Fail(via + 1, Specific, Error(MessageCodes.Incomplete, "Name the link after \"via\".", via, via + 1, [.. all.Select(l => l.Parameter.Code).Distinct()]));
            return;
        }

        var found = false;
        var joined = string.Empty;
        for (var end = via + 2; end <= Math.Min(via + 4, _tokens.Count) && IsPlainWord(end - 1); end++)
        {
            joined += _tokens[end - 1].Text;
            foreach (var link in all.Where(l => string.Equals(Plain(l.Parameter.Code), Plain(joined), StringComparison.OrdinalIgnoreCase)))
            {
                found = true;
                links.Add(LinkInclude(source, type, link.Parameter, link.Reverse, iterate, null, end));
            }
        }

        if (!found)
        {
            var to = via + 2;
            while (to < Math.Min(via + 4, _tokens.Count) && IsPlainWord(to) && !Vocabulary.IsClauseStart(_tokens[to].Text))
            {
                to++;
            }

            Fail(to, Specific, Error(
                MessageCodes.NoLink,
                all.Count == 0
                    ? $"{source} and {type} are not linked by any search parameter."
                    : $"\"{Original(via + 1, to)}\" is not a link between {source} and {type}. The links are {string.Join(", ", all.Select(l => l.Parameter.Code).Distinct())}.",
                via + 1,
                to,
                [.. all.Select(l => l.Parameter.Code).Distinct()]));
        }
    }

    // The include of a link to a type the text named: the type on a forward include when the parameter has more than
    // one target (R77), never on a reverse one.
    private static (string Key, Include Include, IReadOnlyList<string>? Brought, Message? Note, int Next) LinkInclude(
        string source, string type, ParameterDefinition parameter, bool reverse, bool iterate, Message? note, int next)
    {
        var include = reverse
            ? new Include(true, iterate, type, parameter.Code, null)
            : new Include(false, iterate, source, parameter.Code, Targets(parameter).Count > 1 ? type : null);
        return ($"{(reverse ? "r" : "f")}|{parameter.Code}|{type}|{next}", include, [type], note, next);
    }

    // The types a reference parameter can refer to: those its expression names with resolve() is T, else its targets
    // (R94). observation.patient refers only to a Patient, though its targets include Group.
    private static IReadOnlyList<string> Targets(ParameterDefinition parameter) =>
        LinkResolver.ReferredTypes(parameter) is { } named ? [.. named.Order(StringComparer.Ordinal)] : parameter.Targets;

    // True when the parameter can refer to almost any type, and nothing narrows it.
    private static bool AnyTarget(ParameterDefinition parameter) => parameter.AnyTarget && LinkResolver.ReferredTypes(parameter) is null;

    // The note that other parameters also link the types (R76, design rule 2).
    private Message OtherLinksNote(string source, string type, IReadOnlyList<ParameterDefinition> leftOut, int from, int to) =>
        OtherLinks($"{source} and {type} are also linked by ", leftOut.OrderBy(p => p.Code, StringComparer.Ordinal), "included", from, to);

    // A word after "including" that is neither a type nor a reference.
    private void UnknownIncludeNoun(IReadOnlyList<string> sources, int at)
    {
        if (!IsPlainWord(at))
        {
            Fail(at, General, Error(MessageCodes.UnknownWord, $"\"{_tokens[at].Text}\" cannot be included.", at, at + 1));
            return;
        }

        var text = _tokens[at].Text;
        var references = sources
            .SelectMany(s => _vocabulary.Definitions.ParametersFor(s).Where(p => p.Type == ParameterType.Reference))
            .Select(p => p.Code)
            .Distinct(StringComparer.Ordinal);
        List<string> suggestions = [.. _vocabulary.Resources.Suggest(text), .. Suggestions.For(text, references)];
        Fail(at, Specific, Error(
            MessageCodes.UnknownResource,
            $"\"{text}\" is not a resource type or a reference of {string.Join(" or ", sources)}.",
            at,
            at + 1,
            [.. suggestions.Distinct(StringComparer.Ordinal).Take(Suggestions.Limit)]));
    }
}
