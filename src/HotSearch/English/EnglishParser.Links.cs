using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// The links between two nouns (R51 to R55): which parameter, in which direction, and "via" to name it; and "for patient
// 23", which gives the id of the linked resource (R96).
internal sealed partial class EnglishParser
{
    private readonly Dictionary<(string Types, string Code), IReadOnlyList<string>> _reachable = [];

    private readonly Dictionary<(string Types, string Type), IReadOnlyList<LinkChoice>> _sharedLinks = [];

    /// <summary>A link between two nouns.</summary>
    /// <param name="Link">The parameter and its direction.</param>
    /// <param name="Next">The token after the noun and any <c>via</c>.</param>
    /// <param name="Chosen">True when the link rules chose it, false when <c>via</c> named it.</param>
    private readonly record struct NamedLink(LinkChoice Link, int Next, bool Chosen);

    // Opens a noun of a type, with any adjectives, for each link to the draft's noun. Nothing when there is none, after
    // recording why.
    private void Typed(
        Draft draft, NounStart start, int at, string type, int next, IReadOnlyList<AdjectiveCriterion> adjectives, List<(Draft Draft, int Next)> results)
    {
        if (LinksTo(draft, type, start.Form == NounForm.ReferredTo, at, next, next) is not { } links)
        {
            return;
        }

        foreach (var (link, end, chosen) in links)
        {
            var opened = Open(draft, start, type, link, end);
            if (chosen && link.LeftOut.Count > 0)
            {
                opened = opened.Add(OtherLinks(draft, type, link, at, next));
            }

            results.Add((AddAdjectives(opened, adjectives), end));
        }
    }

    /// <summary>
    /// The links between the draft's noun and a type: those that <c>via</c> names, else those that the link rules choose.
    /// Null when there is none, after recording why.
    /// </summary>
    /// <param name="draft">The draft.</param>
    /// <param name="type">The other type.</param>
    /// <param name="onlyReverse">True after <c>referred to by</c>.</param>
    /// <param name="at">The first token of the type name.</param>
    /// <param name="to">The token after the type name.</param>
    /// <param name="next">The token where <c>via</c> can be: after the name, or after the id.</param>
    private List<NamedLink>? LinksTo(Draft draft, string type, bool onlyReverse, int at, int to, int next)
    {
        var noun = draft.Noun;
        var definitions = _vocabulary.Definitions;
        if (noun is { AnyType: true, Types.Count: > 1 })
        {
            // "whose subject's name is X with an observation": the link depends on what the subject is.
            if (!noun.Types.Any(t => LinkResolver.AllLinks(definitions, t, type).Count > 0))
            {
                NoLink(draft, type, at, to);
                return null;
            }

            _blocked = true;
            Fail(to, Decisive, Error(
                MessageCodes.ChainTargetUnclear,
                $"{noun.Link!.Code} can refer to several types ({TypeWords(noun)}), so it is not clear how {ResourceNames.WithArticle(type)} is linked to it. Name its type.",
                noun.From,
                noun.To));
            return null;
        }

        // The links of several types are those that every type has, with the same parameter.
        var all = noun.Types.Count == 0 ? [] : SharedLinks(noun, type).Where(l => l.Reverse || !onlyReverse).ToList();
        if (all.Count == 0)
        {
            if (noun.Types.Count < 2 || !NoSharedLink(draft, type, at, to, next))
            {
                NoLink(draft, type, at, to);
            }

            return null;
        }

        if (IsWord(next, "via"))
        {
            return Via(noun, type, all, next);
        }

        if (noun.Types.Count > 1)
        {
            return ChosenOfAll(noun, type, all, at, to, next);
        }

        var chosen = LinkResolver.Resolve(definitions, noun.Types[0], type).Where(l => l.Reverse || !onlyReverse);
        if (onlyReverse)
        {
            // The note names only links that "via" can name here (R52), and not those of the other direction.
            chosen = chosen.Select(c => c with { LeftOut = [.. c.LeftOut.Where(p => all.Any(l => ReferenceEquals(l.Parameter, p)))] });
        }

        return [.. (chosen.Any() ? chosen : all).Select(l => new NamedLink(l, next, true))];
    }

    // The links that every type of the noun has to the type, in the same direction and with a parameter of the same code.
    // For several types the parameter is the one that they share, and the order of the types does not matter.
    private IReadOnlyList<LinkChoice> SharedLinks(Noun noun, string type)
    {
        if (noun.Types.Count == 1)
        {
            return LinkResolver.AllLinks(_vocabulary.Definitions, noun.Types[0], type);
        }

        if (!_sharedLinks.TryGetValue((noun.Key, type), out var links))
        {
            var types = LinkedTypes(noun);
            links =
            [
                .. LinkResolver.AllLinks(_vocabulary.Definitions, types[0], type)
                    .Where(l => types.All(t => LinkResolver.AllLinks(_vocabulary.Definitions, t, type).Any(o => IsSameLink(o, l))))
                    .Select(l => l.Reverse ? l : l with { Parameter = ParameterOf(noun, l.Parameter.Code) ?? l.Parameter }),
            ];
            _sharedLinks[(noun.Key, type)] = links;
        }

        return links;
    }

    private static bool IsSameLink(LinkChoice one, LinkChoice other) =>
        one.Reverse == other.Reverse && one.Parameter.Code == other.Parameter.Code;

    // The types of a noun that links are looked up for, in ordinal order. Parameters has no endpoint, so a server keeps
    // none, and no parameter refers to one: it does not count in a search of all types.
    private static List<string> LinkedTypes(Noun noun) =>
        [.. noun.Types.Where(t => !noun.AllTypes || t != "Parameters").Order(StringComparer.Ordinal)];

    /// <summary>
    /// The links that the rules choose for several types: each shared link that is the choice of at least one type, when
    /// every type has a choice among them. A link that reads the same element as the choice of a type counts as its
    /// choice, such as target for patient of Provenance. Null, after recording why, when a type would be linked in a
    /// way that the others are not.
    /// </summary>
    private List<NamedLink>? ChosenOfAll(Noun noun, string type, List<LinkChoice> all, int at, int to, int next)
    {
        var chosen = new HashSet<LinkChoice>(ReferenceEqualityComparer.Instance);
        var leftOut = new HashSet<string>(StringComparer.Ordinal);
        foreach (var own in LinkedTypes(noun))
        {
            Step();
            var choices = LinkResolver.Resolve(_vocabulary.Definitions, own, type);
            leftOut.UnionWith(choices.SelectMany(c => c.LeftOut).Select(p => p.Code));
            var same = all.Where(l => choices.Any(c => IsSameLink(c, l))).ToList();
            if (same.Count == 0)
            {
                same = [.. all.Where(l => choices.Any(c => c.Reverse == l.Reverse && ElementRead(l, own) is { } element && ElementRead(c, own) == element))];
            }

            if (same.Count > 0)
            {
                chosen.UnionWith(same);
                continue;
            }

            var words = Original(at, to);
            var codes = all.Select(l => l.Parameter.Code).Distinct(StringComparer.Ordinal).ToList();
            Fail(to, Specific, Error(
                MessageCodes.NotSharedByTypes,
                $"{SharedBy(noun)} linked to {type} by {string.Join(" and ", codes)}, but {own} is linked by {string.Join(" or ", choices.Select(c => c.Parameter.Code).Distinct(StringComparer.Ordinal))} when it is searched on its own. Name the parameter to use, such as \"{words} via {codes[0]}\".",
                at,
                to,
                [.. codes.Select(c => $"{words} via {c}")]));
            return null;
        }

        // The note names only links that every type has, which "via" can name.
        var others = all.Where(l => !chosen.Contains(l) && leftOut.Contains(l.Parameter.Code)).Select(l => l.Parameter).ToList();
        return [.. all.Where(chosen.Contains).Select(l => new NamedLink(l with { LeftOut = others }, next, true))];

        string? ElementRead(LinkChoice link, string own) =>
            _vocabulary.Definitions.Find(link.Reverse ? type : own, link.Parameter.Code)?.Expression is { Length: > 0 } expression
                ? LinkResolver.ElementOf(expression)
                : null;
    }

    // The error for several types that are not all linked to the type by one parameter. False when none of them is linked.
    private bool NoSharedLink(Draft draft, string type, int at, int to, int next)
    {
        var noun = draft.Noun;
        var types = LinkedTypes(noun);
        var linked = types.Where(t => LinkResolver.AllLinks(_vocabulary.Definitions, t, type).Count > 0).ToList();
        if (linked.Count == 0)
        {
            return false;
        }

        if (noun.AllTypes)
        {
            // "everything for patient 23": what is in the record of the patient.
            var record = draft.Scope is AllTypesScope && IsWord(at - 1, "for") && next > to && SearchPaths.IsCompartment(type, _vocabulary.Definitions)
                ? $"in the record of {Original(at, next)}"
                : null;
            Fail(to, Specific, Error(
                MessageCodes.NotSharedByTypes,
                $"No parameter links every type to {type}, so a search of all types cannot use it. "
                    + (record is null ? "Name the types at the start." : $"To find what is in the record of the {type}, write \"{record}\"."),
                record is null ? at : at - 1,
                record is null ? to : next,
                record is null ? null : [record]));
            return true;
        }

        var lacking = types.Except(linked, StringComparer.Ordinal).ToList();
        Fail(to, Specific, Error(
            MessageCodes.NotSharedByTypes,
            lacking.Count > 0
                ? $"No parameter links {string.Join(" or ", lacking)} to {type}. In a search of several types, every type must have the link."
                : $"No one parameter links every type to {type}: {string.Join(", ", types.Select(t => $"{t} has {string.Join(" and ", LinkResolver.AllLinks(_vocabulary.Definitions, t, type).Select(l => l.Parameter.Code).Distinct(StringComparer.Ordinal))}"))}. Search each type on its own.",
            at,
            to));
        return true;
    }

    // The start of a sentence about the links of a noun: "Condition and Observation are".
    private static string SharedBy(Noun noun) =>
        noun.AllTypes ? "Every type is" : $"{string.Join(" and ", noun.Types.Order(StringComparer.Ordinal))} are";

    // "via performer": the links whose parameter has that name.
    private List<NamedLink>? Via(Noun noun, string type, List<LinkChoice> all, int viaAt)
    {
        var start = viaAt + 1;
        var links = string.Join(", ", all.Select(l => l.Parameter.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var pair = $"{(noun.AllTypes ? "every type" : string.Join(", ", noun.Types.Order(StringComparer.Ordinal)))} and {type}";
        if (start == _tokens.Count)
        {
            Fail(start, Specific, Error(MessageCodes.Incomplete, $"Name the parameter after \"via\". The links between {pair} are {links}.", viaAt, start));
            return null;
        }

        var found = new List<NamedLink>();
        foreach (var link in all)
        {
            var names = (link.Reverse ? [type] : noun.Types).SelectMany(t => _vocabulary.Parameters.Match(t, _tokens, start));
            found.AddRange(names.Where(n => n.Name.Code == link.Parameter.Code).Select(n => n.Next).Distinct().Select(n => new NamedLink(link, n, false)));
        }

        if (found.Count > 0)
        {
            return found;
        }

        Fail(start, Decisive, Error(
            MessageCodes.NoLink,
            $"\"{_tokens[start].Text}\" is not a link between {pair}. The links are {links}.",
            start,
            start + 1,
            Suggestions.For(_tokens[start].Text, all.Select(l => l.Parameter.Code))));
        return null;
    }

    private void NoLink(Draft draft, string type, int at, int to)
    {
        if (!Keeps(to, Specific))
        {
            return;
        }

        var unlinked = OpenWith(draft).Where(n => !n.Types.Any(t => LinkResolver.AllLinks(_vocabulary.Definitions, t, type).Count > 0)).ToList();
        Fail(to, Specific, Error(
            MessageCodes.NoLink,
            $"No parameter links {string.Join(" or ", (unlinked.Count > 0 ? unlinked : [draft.Noun]).Select(TypeWords).Distinct(StringComparer.Ordinal))} to {type}.",
            at,
            to));
    }

    // The note for a link that was chosen while there are others. It does not name the chosen link, so that it is the
    // same for every reading.
    private Message OtherLinks(Draft draft, string type, LinkChoice link, int from, int to) =>
        OtherLinks(
            draft.Types.Count > 1 ? $"{SharedBy(draft.Noun)} also linked to {type} by " : $"{TypeWords(draft.Noun)} and {type} are also linked by ",
            link.LeftOut,
            "searched",
            from,
            to);

    // The note that other parameters link two types, for a noun ("searched") and for an include ("included"), with a
    // "via" suggestion for each.
    private Message OtherLinks(string linked, IEnumerable<ParameterDefinition> leftOut, string unused, int from, int to)
    {
        var codes = leftOut.Select(p => p.Code).Distinct(StringComparer.Ordinal).ToList();
        var words = Original(from, to);
        return Message(
            Severity.Note,
            MessageCodes.OtherLinks,
            $"{linked}{string.Join(" and ", codes)}, which {(codes.Count == 1 ? "is" : "are")} not {unused}. To use one, name it, such as \"{words} via {codes[0]}\".",
            from,
            to,
            [.. codes.Select(c => $"{words} via {c}")]);
    }

    // The draft with a noun of a known type opened.
    private Draft Open(Draft draft, NounStart start, string type, LinkChoice link, int next)
    {
        // The type is written only when the parameter can refer to several (R53).
        PathStep step = link.Reverse
            ? new HasStep(type, link.Parameter.Code)
            : new ChainStep(link.Parameter.Code, Reachable(draft.Noun, link.Parameter).Count > 1 ? type : null);
        return Open(draft, start, new Noun(draft.Nouns, [type])
        {
            Parent = draft.Noun,
            Steps = Path(draft.Noun, step),
            Link = link.Parameter,
            Reverse = link.Reverse,
            Form = start.Form,
            From = start.From,
            To = next,
            CriteriaBefore = Chain<ParsedCriterion>.CountOf(draft.Criteria),
        });
    }

    // The draft with a noun opened that only a reference parameter names, so that it can be of several types.
    private Draft OpenUntyped(Draft draft, NounStart start, ParameterDefinition parameter, IReadOnlyList<string> targets, int next, TypeHint hint) =>
        Open(draft, start, new Noun(draft.Nouns, targets)
        {
            AnyType = true,
            Parent = draft.Noun,
            Steps = Path(draft.Noun, new ChainStep(parameter.Code, null)),
            Link = parameter,
            Form = start.Form,
            From = start.From,
            To = next,
            CriteriaBefore = Chain<ParsedCriterion>.CountOf(draft.Criteria),
            NeedsClause = true,
            Hint = hint,
        });

    private Draft Open(Draft draft, NounStart start, Noun noun)
    {
        var group = start.Replaced is { } replaced ? Refloor(draft.Group, replaced, noun) : draft.Group;
        for (var i = start.Position; IsWord(i, "("); i++)
        {
            Step();
            group = new NounGroup(noun, i, group);
        }

        return draft with
        {
            Noun = noun,
            Nouns = draft.Nouns + 1,
            LastNoun = noun,
            With = null,
            Group = group,
            OpenValue = -1,
            LastComparison = null,
            List = NounList(noun, noun.To),
        };
    }

    // The path is copied, so each of its steps counts as work. That limits the memory of deep nesting.
    private ValueList<PathStep> Path(Noun parent, PathStep step)
    {
        for (var i = 0; i < parent.Steps.Count; i++)
        {
            Step();
        }

        return [.. parent.Steps, step];
    }

    // The brackets with another noun in place of their own.
    private static NounGroup? Refloor(NounGroup? group, Noun from, Noun to)
    {
        var moved = new Stack<int>();
        while (group is not null && ReferenceEquals(group.Floor, from))
        {
            moved.Push(group.OpenAt);
            group = group.Outer;
        }

        while (moved.Count > 0)
        {
            group = new NounGroup(to, moved.Pop(), group);
        }

        return group;
    }

    // The list of a noun, which takes no values: only another clause can follow "or".
    private static ListState NounList(Noun noun, int end) =>
        new(new ItemReader(noun.Link!, null, false), noun.Link!.Code, noun.From, noun.From, noun.To, -1, -1)
        {
            Start = noun.CriteriaBefore,
            End = end,
            TakesValues = false,
        };

    /// <summary>
    /// The types that a reference parameter of the noun can refer to, in ordinal order. The link rules decide, because
    /// the targets of some parameters name types that their expression leaves out, such as Group for patient.
    /// </summary>
    private IReadOnlyList<string> Reachable(Noun noun, ParameterDefinition parameter)
    {
        if (!_reachable.TryGetValue((noun.Key, parameter.Code), out var types))
        {
            var definitions = _vocabulary.Definitions;
            types =
            [
                .. noun.Types
                    .Where(t => definitions.Find(t, parameter.Code) is { Type: ParameterType.Reference })
                    .SelectMany(t => definitions.Find(t, parameter.Code)!.Targets
                        .Where(to => LinkResolver.AllLinks(definitions, t, to).Any(l => !l.Reverse && l.Parameter.Code == parameter.Code)))
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal),
            ];
            _reachable[(noun.Key, parameter.Code)] = types;
        }

        return types;
    }

    // "for patient 23": a value of the link parameter, or the id of the linked resource when the link is reversed. "via"
    // can follow the id.
    private void ForIds(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        var at = position + 1;
        var types = _vocabulary.Resources.Match(_tokens, at).ToList();
        foreach (var (type, idAt) in types)
        {
            // "for medication request" is not the medication with the id request.
            if (types.Any(t => t.Next > idAt))
            {
                continue;
            }

            // "for patients named Smith" is a noun.
            var plural = _vocabulary.Resources.MatchPlural(_tokens, at).Any(p => p.Next == idAt);
            if (plural && EndsClause(idAt))
            {
                continue;
            }

            var afterId = Math.Min(idAt + 1, _tokens.Count);
            if (LinksTo(draft, type, false, at, idAt, afterId) is not { } links)
            {
                continue;
            }

            if (idAt == _tokens.Count)
            {
                var singular = Original(at, idAt);
                Fail(idAt, Specific, Error(
                    MessageCodes.MissingValue,
                    $"Give the id of the {type}, or write \"{ResourceNames.Article(singular)} {singular}\" for any one.",
                    at,
                    idAt,
                    [$"{ResourceNames.Article(singular)} {singular}"]));
                continue;
            }

            // "for patient born after 1980" says something about one patient.
            if (!_tokens[idAt].Quoted && Vocabulary.IsClauseStart(_tokens[idAt].Text) && ComparisonPhraseEnd(idAt) is null)
            {
                var singular = Original(at, idAt);
                Fail(idAt, Specific, Error(
                    MessageCodes.MissingValue,
                    $"\"{_tokens[idAt].Text}\" starts a clause, so it is not read as the id of {ResourceNames.Article(type)} {type}. Write \"{ResourceNames.Article(singular)} {singular}\" to say something about it.",
                    at,
                    idAt,
                    [$"{ResourceNames.Article(singular)} {singular}"]));
            }
            else if (IdToken(idAt) is { } token)
            {
                // "for patients gender male": the id gender, and a word too many.
                if (IsPlainWord(idAt))
                {
                    foreach (var (_, next) in _vocabulary.Parameters.Match(type, _tokens, idAt).Where(n => !EndsClause(n.Next)))
                    {
                        var noun = plural ? Original(at, idAt) : $"{ResourceNames.Article(Original(at, idAt))} {Original(at, idAt)}";
                        var suggestion = $"{noun} with {Original(idAt, next)}";
                        Fail(next, Specific, Error(
                            MessageCodes.UnknownWord,
                            $"\"{Original(idAt, next)}\" needs a word before it. Write \"{suggestion}\".",
                            at,
                            next,
                            [suggestion]));
                    }
                }

                foreach (var link in links)
                {
                    if (ForId(draft, position, type, idAt, token, link, links.Count == 1) is { } result)
                    {
                        results.Add((result, Math.Max(link.Next, idAt + 1)));
                    }
                }
            }
        }
    }

    private Draft? ForId(Draft draft, int position, string type, int idAt, Token token, NamedLink link, bool only)
    {
        var parameter = link.Link.Parameter;
        var ids = link.Link.Reverse ? LinkIds.Id
            : Reachable(draft.Noun, parameter).Count > 1 ? LinkIds.TypedReference
            : LinkIds.Reference;
        if (ReadId(type, ids, token, idAt) is not { } value)
        {
            return null;
        }

        var at = position + 1;
        var basis = draft;
        if (link.Chosen && link.Link.LeftOut.Count > 0)
        {
            basis = basis.Add(OtherLinks(draft, type, link.Link, at, link.Next));
        }

        if (IsNameAsId(token))
        {
            var plural = _vocabulary.Resources.Plural(type);
            var via = link.Chosen ? string.Empty : " " + Original(idAt + 1, link.Next);
            var suggest = only && _vocabulary.Definitions.Find(type, "name") is { Type: ParameterType.String };
            basis = basis.Add(Message(
                Severity.Warning,
                MessageCodes.WordUsedAsId,
                $"\"{token.Text}\" is used as the id of {ResourceNames.Article(type)} {type}."
                + (suggest ? $" To find {plural} by name, write \"{plural}{via} named {AsValue(idAt)}\"." : string.Empty),
                at,
                link.Next,
                suggest ? [$"{plural}{via} named {AsValue(idAt)}"] : []));
        }

        // The id of a resource that refers to this one is a condition on that resource, which no other clause is about.
        var owner = draft.Noun;
        if (ids == LinkIds.Id)
        {
            owner = new Noun(draft.Nouns, [type])
            {
                Parent = draft.Noun,
                Steps = Path(draft.Noun, new HasStep(type, parameter.Code)),
                Link = parameter,
                Reverse = true,
                Form = NounForm.For,
                From = position,
                To = link.Next,
                CriteriaBefore = Chain<ParsedCriterion>.CountOf(draft.Criteria),
            };
            basis = basis with { Nouns = draft.Nouns + 1 };
        }

        var reader = new ItemReader(parameter, null, false) { LinkType = type, LinkIds = ids };
        var read = ValueParse.One(value, idAt, token) with { Next = link.Next };
        var code = ids == LinkIds.Id ? "_id" : parameter.Code;
        return Criterion(basis with { Noun = owner }, code, read, position, at, idAt, reader) with { Noun = draft.Noun };
    }

    // An id of a type that is not a link, such as that of a compartment or a list.
    private ReferenceValue? ReadId(string type, Token token, int position) => ReadId(type, LinkIds.Reference, token, position) as ReferenceValue;

    // An id, or Type/id where the type is the one named, as the link needs it.
    private SearchValue? ReadId(string type, LinkIds ids, Token token, int position)
    {
        var text = token.Text;
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        var (valueType, id) = slash < 0 ? (null, text) : (text[..slash], text[(slash + 1)..]);
        if ((valueType is null || valueType == type) && ValueReader.IsId(id))
        {
            return ids switch
            {
                LinkIds.Id => new TokenValue(null, id),
                LinkIds.TypedReference => new ReferenceValue(type, id, null),
                _ => new ReferenceValue(valueType, id, null),
            };
        }

        Fail(position, Specific, Error(
            MessageCodes.BadId,
            $"\"{text}\" is not an id of {ResourceNames.Article(type)} {type}. An id is 1 to 64 letters, digits, hyphens and full stops.",
            position,
            position + 1));
        return null;
    }

    // True for an id of letters only, which is almost certainly a name.
    private static bool IsNameAsId(Token token) => token.Text.Length > 0 && token.Text.All(char.IsAsciiLetter);
}
