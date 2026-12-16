using HotSearch.Definitions;

namespace HotSearch.English;

// Includes and result options with linked nouns. They are about the subject (R75), whatever nouns are open, and they
// close none, so a clause after them can still be about an open noun. "their" in an include can mean an open noun too, and
// so can "the" before words that are not the name of a link of the subject: a warning says whose it was read as, and when
// only that noun has the link, the error says how to write it (R184, R192). The same words can mean what the include
// before brings in (R213).
internal sealed partial class EnglishParser
{
    private static readonly string[] PossessiveWords = ["their", "its", "his", "her"];

    // The answers of IncludesThrough by text, of IncludeEnds by type, and of OnlyAboutTheSearch by all that it reads of a
    // draft: the types searched, and the includes and options so far.
    private readonly Dictionary<string, bool> _throughInner = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Type, int Position), List<int>> _includeEnds = [];
    private readonly Dictionary<(string Types, Chain<Include>? Includes, IncludeState? LastInclude, ResultOptions Options, int Position), bool> _onlyAboutTheSearch = [];

    // The linked nouns that "their" can mean where an include is read: the open nouns but the subject, innermost first.
    private List<Noun> _inner = [];

    // A clause about the whole search, read for the subject. In the brackets of a linked noun it is an error.
    private List<(Draft Draft, int Next)> OfSubject(ClauseParser parser, Draft draft, int position, bool afterConnector)
    {
        var subject = SubjectOf(draft);
        var failure = _failure;
        var open = _open;
        _open = [subject];
        _inner = ReferenceEquals(draft.Noun, subject) && draft.Criteria?.Head.LinkType is null ? [] : InnerNouns(draft, position);
        var results = parser(draft with { Noun = subject }, position, afterConnector).ToList();
        if (draft.Group is { } group)
        {
            // What the subject does not have, the noun of the bracket can: "for (patients sorted by birthdate)".
            _open = [group.Floor];
            results.AddRange(parser(draft with { Noun = group.Floor }, position, afterConnector));
            if (results.Count > 0)
            {
                _failure = failure;
                InBrackets(draft, position, results.Max(r => r.Next));
                results.Clear();
            }
        }

        _open = open;
        _inner = [];
        return
        [
            .. results.Select(r => (r.Draft with
            {
                Noun = draft.Noun,
                OptionEnd = r.Next,
                Joints = _hasOr ? new Chain<Joint>(new Joint(JointKind.Search, position) { SearchTo = r.Next }, r.Draft.Joints) : null,
            }, r.Next)),
        ];
    }

    // The open nouns but the subject, and the resource whose id is straight before: "for patient 23".
    private List<Noun> InnerNouns(Draft draft, int position)
    {
        var inner = OpenNouns(draft).Where(n => n.Parent is not null).ToList();
        var end = _tokens[position - (IsWord(position - 1, "and") && !IsWord(position - 2, ",") ? 2 : 1)].End;
        if (draft.Criteria?.Head is { LinkType: { } type, Criterion: ParameterCriterion criterion } id && id.Start + id.Length == end)
        {
            if (id.Noun.Reverse && criterion.Code == "_id")
            {
                inner.Insert(0, id.Noun);
            }
            else if (_vocabulary.Definitions.Find(id.Noun.Types[0], criterion.Code) is { } link)
            {
                inner.Insert(0, new Noun(-1, [type]) { Parent = id.Noun, Link = link });
            }
        }

        return inner;
    }

    // The nouns of the list that an include can start from for the words at a position, read to the same end.
    private List<Noun> InnerWith(int position, int? end) =>
        [.. _inner.Where(n => n.Types.SelectMany(t => IncludeEnds(t, position)).Any(e => end is null || e == end))];

    // Where the nouns of an include can end that starts from a type, for the words at a position.
    private List<int> IncludeEnds(string type, int position)
    {
        if (!_includeEnds.TryGetValue((type, position), out var ends))
        {
            var failure = _failure;
            var at = AfterDeterminers(position);
            ends = at == _tokens.Count ? [] : [.. IncludeLinks(type, false, position, at, [.. ParameterNouns(type, at).Select(p => p.End)]).Select(l => l.Next).Distinct()];
            _failure = failure;
            _includeEnds.Add((type, position), ends);
        }

        return ends;
    }

    // The warning for "including their encounters" and "including the encounter" after a linked noun that has encounters
    // too, or null.
    private Message? TheirOfSubject(Draft draft, int clauseStart, int nounStart, int separator, int next)
    {
        if (_inner.Count == 0 || !SaysWhose(draft.Types, nounStart, next) || InnerWith(nounStart, next) is not { Count: > 0 } nouns)
        {
            return null;
        }

        // The comma closes the linked nouns. It goes before "and".
        var from = clauseStart - (IsWord(clauseStart - 1, "and") ? 1 : 0);
        var closes = OnlyAboutTheSearch(draft, next);
        List<string> suggestions = closes ? [", " + Original(from, next)] : [];
        var text = string.Empty;
        if (closes && ThroughInner(draft.Types, nouns[0], clauseStart, nounStart, separator, next) is { } through)
        {
            text = $" To include those of {EveryLinked(nouns[0])}, write \"{through}\".";
            suggestions.Add((from < clauseStart ? Original(from, clauseStart) + " " : string.Empty) + through);
        }

        return Message(
            Severity.Warning,
            MessageCodes.IncludeOfSubject,
            $"\"{Original(nounStart, next)}\" is about the {string.Join(" and ", draft.Types.Select(s => _vocabulary.Resources.Plural(s)))} here, not about {string.Join(" or ", nouns.Select(NounWords).Distinct(StringComparer.Ordinal))}.{text}",
            from,
            next,
            suggestions);
    }

    /// <summary>
    /// The warning for "including the encounter and its location", where "its" can mean the encounter's, or null (R213). The
    /// include just before, in the list or straight before the clause, also has a link of that name; the noun is read from
    /// the types the include starts from. The suggestion includes from the one before with "then", unless another noun of
    /// the list follows, which would then start from it too.
    /// </summary>
    /// <param name="draft">The draft where the include clause starts.</param>
    /// <param name="current">The draft with the nouns of the list before this one.</param>
    /// <param name="sources">The types the include starts from.</param>
    /// <param name="iterate">True after "then".</param>
    /// <param name="clauseStart">The first token of the clause: "including" or "then".</param>
    /// <param name="nounStart">The first token of the noun, with "the" or "their".</param>
    /// <param name="separator">The "and" or comma before the noun in the list, or -1 for the first noun.</param>
    /// <param name="next">The token after the noun.</param>
    private Message? TheirOfInclude(
        Draft draft, Draft current, IReadOnlyList<string> sources, bool iterate, int clauseStart, int nounStart, int separator, int next)
    {
        var first = separator < 0;
        var before = first
            ? iterate || draft.LastInclude is not { } last || !OnlyConnectorsBetween(last.End, clauseStart) ? null : last
            : current.LastInclude;
        if (before is null || !SaysWhose(sources, nounStart, next))
        {
            return null;
        }

        var linked = before.Types?.Where(t => IncludeEnds(t, nounStart).Contains(next)).ToList();
        if (linked is { Count: 0 })
        {
            return null;
        }

        var names = linked?.Select(t => string.Join(' ', ResourceNames.Words(t))).ToList();
        var included = names is null ? "what the include before it brings in"
            : names.Count == 1 ? "the included " + names[0]
            : $"the included {string.Join(", ", names.Take(names.Count - 1))} or {names[^1]}";
        string? through = null;
        if (linked is not null && !ListGoesOn(sources, iterate, next))
        {
            through = first
                ? $"then {Original(clauseStart, next)}"
                : $"{Original(clauseStart, separator)}, then including {Original(nounStart, next)}";
        }

        return Message(
            Severity.Warning,
            MessageCodes.IncludeOfSubject,
            $"\"{Original(nounStart, next)}\" is about the {string.Join(" and ", sources.Select(s => _vocabulary.Resources.Plural(s)))} here, not about {included}."
                + (through is null ? string.Empty : $" To include those of {included}, write \"{through}\"."),
            clauseStart,
            next,
            through is null ? [] : [through]);
    }

    // True when another noun of an include list can follow the position.
    private bool ListGoesOn(IReadOnlyList<string> sources, bool iterate, int position)
    {
        var failure = _failure;
        var goesOn = AndWords.Match(_tokens, position).Any(m => m.Next < _tokens.Count && IncludeNoun(sources, iterate, m.Next, quiet: true).Count > 0);
        _failure = failure;
        return goesOn;
    }

    // True when the words before the noun of an include can mean those of one resource: "their", or "the" unless every type
    // searched has a link of that name (R192). "conditions for patients including the encounter" is the condition's own.
    private bool SaysWhose(IReadOnlyList<string> sources, int nounStart, int next)
    {
        var at = AfterDeterminers(nounStart);
        var words = Enumerable.Range(nounStart, at - nounStart).ToList();
        return words.Any(i => PossessiveWords.Any(w => IsWord(i, w)))
            || (words.Any(i => IsWord(i, "the"))
                && !sources.All(s => ParameterNouns(s, at).Any(p => p.Parameter.Type == ParameterType.Reference && p.End <= next)));
    }

    // What an include through a linked noun starts from: an include does not keep the conditions on the noun.
    private string EveryLinked(Noun inner)
    {
        var noun = inner is { AnyType: false, Types: [var type] } ? string.Join(' ', ResourceNames.Words(type)) : inner.Link!.Code;
        var parent = inner.Parent!;
        var to = parent.AnyType ? NounWords(parent) : "the " + string.Join(" and ", parent.Types.Select(t => _vocabulary.Resources.Plural(t)));
        return $"every {noun} linked to {to}, and not only of those that match";
    }

    // The error for "including their GP" when no type searched has a GP and an open linked noun has one.
    private void OnlyInnerHas(Draft draft, int clauseStart, int nounStart, int separator)
    {
        if (_inner.Count == 0 || InnerWith(nounStart, null) is not { Count: > 0 } nouns)
        {
            return;
        }

        var noun = nouns[0];
        var at = AfterDeterminers(nounStart);
        var next = noun.Types.SelectMany(t => IncludeEnds(t, nounStart)).Max();
        var through = OnlyAboutTheSearch(draft, next) ? ThroughInner(draft.Types, noun, clauseStart, nounStart, separator, next) : null;
        Fail(next, Decisive, Error(
            MessageCodes.NoLink,
            $"An include starts from what the search finds, and {string.Join(" and ", draft.Types)} {(draft.Types.Count == 1 ? "has" : "have")} no link to \"{Original(at, next)}\". {Sentence(NounWords(noun))} has one."
                + (through is null ? string.Empty : $" To include that of {EveryLinked(noun)}, write \"{through}\"."),
            clauseStart,
            next,
            through is null ? null : [through]));
    }

    // True when only options and other includes follow, up to the end or a comma. The suggestions close the linked nouns,
    // so a clause there would no longer be about one, and one more noun of the include would change what it starts from.
    private bool OnlyAboutTheSearch(Draft draft, int position)
    {
        var key = (draft.Noun.Key, draft.Includes, draft.LastInclude, draft.Options, position);
        if (_onlyAboutTheSearch.TryGetValue(key, out var only))
        {
            return only;
        }

        var (failure, inner) = (_failure, _inner);
        _inner = [];
        var at = position;
        while (at >= 0 && at < _tokens.Count && !_tokens[at].Is(","))
        {
            Step();
            var from = _tokens[at].Is("and") ? at + 1 : at;
            at = from == _tokens.Count
                ? -1
                : IncludeClause(draft, from, false).Concat(OptionClause(draft, from, false)).Select(r => r.Next).DefaultIfEmpty(-1).Max();
        }

        (_failure, _inner) = (failure, inner);
        _onlyAboutTheSearch.Add(key, at >= 0);
        return at >= 0;
    }

    // The includes that bring in the linked noun and then what the words name, such as "including the patient, then
    // including their GP". Null when the text does not read back as that.
    private string? ThroughInner(IReadOnlyList<string> sources, Noun inner, int clauseStart, int nounStart, int separator, int next)
    {
        var path = new List<Noun>();
        for (var noun = inner; noun.Parent is not null; noun = noun.Parent)
        {
            path.Insert(0, noun);
        }

        var steps = new List<string>();
        foreach (var noun in path)
        {
            var type = noun is { AnyType: false, Types: [var only] } ? only : null;
            if (noun.Reverse && type is null)
            {
                return null;
            }

            steps.Add(
                noun.Reverse ? $"all their {_vocabulary.Resources.Plural(type!)} via {noun.Link!.Code}"
                : $"the {noun.Link!.Code}{(type is not null && Targets(noun.Link).Count > 1 ? $" if it is {ResourceNames.WithArticle(type)}" : string.Empty)}");
        }

        var through = $"including {string.Join(", then including ", steps)}, then including {Original(nounStart, next)}";
        var text = string.Join(" and ", sources.Select(s => _vocabulary.Resources.Plural(s))) + " " + through;
        if (!_throughInner.TryGetValue(text, out var works))
        {
            works = IncludesThrough(text, path);
            _throughInner.Add(text, works);
        }

        return !works ? null : separator < 0 ? through : $"{Original(clauseStart, separator)}, {through}";
    }

    // True when the text, which has no linked nouns, reads only as includes of each link of the path and one more.
    private bool IncludesThrough(string text, List<Noun> path)
    {
        var (tokens, error) = Tokenizer.Tokenize(text);
        if (error is not null)
        {
            return false;
        }

        var parser = new EnglishParser(_vocabulary, text, tokens, _now) { _steps = _steps };
        var readings = parser.Parse().Select(d => Chain<Include>.InOrder(d.Includes)).ToList();
        _steps = parser._steps;
        return readings.Count > 0 && readings.All(includes =>
            includes.Count > path.Count && includes[^1].Iterate
            && path.Select((noun, i) => includes.Any(x => x.Reverse == noun.Reverse && x.Code == noun.Link!.Code && x.Iterate == (i > 0))).All(found => found));
    }
}
