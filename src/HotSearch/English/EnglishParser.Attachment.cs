using HotSearch.Definitions;

namespace HotSearch.English;

// Which noun a clause is about (R59 to R61). The open nouns are the draft's noun and its parents, down to the subject or
// to the noun of an open bracket. A clause is read for each of them that has the parameter; reading it for an outer noun
// closes the nouns inside that one. A comma closes all but the outermost, and a bracket closes the nouns in it.
internal sealed partial class EnglishParser
{
    private static readonly string[] BirthAndDeath = ["birthdate", "death-date"];

    // The words of a clause that describes the noun straight before it: "a practitioner named Jones". Not "for", which can
    // go on about an outer noun, as in "encounters with a practitioner for patient 5" (R151), and not "with a", which
    // does so after "for" or an adjective (R212).
    private static readonly string[] DescribingWords = ["named", "born", "aged", "older", "younger", "whose", "referred"];

    // The open nouns where the clause families now run, innermost first, for messages.
    private List<Noun> _open = [];

    // Set by a clause family when the clause is about its noun but cannot be said or chosen. Then it is not read for an
    // outer noun, which would be a near match.
    private bool _blocked;

    // The clauses at a position, for each open noun.
    private void EachNoun(Draft draft, int position, bool afterConnector, List<(Draft Draft, int Next)> results)
    {
        _open = OpenNouns(draft);
        _included = Included(draft, position);
        if (_included is not null && DescribesIncluded(draft, _included, position))
        {
            return;
        }

        // A date with no name finds its noun itself.
        var first = results.Count;
        Read(Unnamed, draft, position, afterConnector, results);
        for (var i = first; _included is not null && i < results.Count; i++)
        {
            results[i] = (AfterInclude(draft, results[i].Draft, results[i].Draft.Noun, position, results[i].Next, _included, date: true), results[i].Next);
        }

        foreach (var parser in _wholeClauses)
        {
            Read(parser, draft, position, afterConnector, results);
        }

        var with = WithWords.Match(_tokens, position).Any();
        var isFor = IsWord(position, "for") || IsWord(position, "at");
        var whose = IsWord(position, "whose");
        var underWhose = !whose && afterConnector && IsWord(position - 1, "and") && !IsWord(position - 2, ",") ? draft.Whose : null;
        var straightAfter = !afterConnector && !isFor && draft.Noun.Parent is not null && position == draft.Noun.To;

        // A phrase that opens a noun is about the noun straight before it only when nothing is said about that one, not
        // even an adjective, and "for" did not bring it in (R212): "encounters for patients with a practitioner" can mean
        // the encounter's practitioner too.
        var opensOnItsNoun = straightAfter && draft.Noun.Form != NounForm.For && IsUnused(draft);
        for (var focused = draft; ;)
        {
            var before = results.Count;
            _blocked = false;
            foreach (var parser in _clauses)
            {
                Read(parser, focused, position, afterConnector, results);
            }

            var opened = false;
            for (var i = before; i < results.Count; i++)
            {
                var read = results[i].Draft;
                if (whose || underWhose is not null)
                {
                    read = UnderWhose(focused, position, whose ? position + 1 : position, underWhose, read);
                }

                if (_included is not null)
                {
                    read = AfterInclude(focused, read, focused.Noun, position, results[i].Next, _included);
                }

                results[i] = (read, results[i].Next);
                if (!ReferenceEquals(read.LastNoun, focused.LastNoun))
                {
                    opened = true;
                }
                else if (with)
                {
                    results[i] = (read with { With = focused.Noun }, results[i].Next);
                }
            }

            var describes = straightAfter && results.Count > before && ((opened && opensOnItsNoun) || DescribingWords.Any(w => IsWord(position, w)) || DescribesStraight(position));
            if (_blocked || describes || IsFloor(focused))
            {
                break;
            }

            // "encounters with a service provider for patient 5" has a reading about the encounters too, so the service
            // provider is one that exists.
            if (CloseNoun(focused, position, exists: isFor && results.Count > before) is not { } outer)
            {
                break;
            }

            focused = outer;
            straightAfter = false;
        }
    }

    // The clauses after "and" or a comma. A comma closes the nouns down to the subject or the bracket. "and" straight
    // after a noun closes that noun: "patients with an organization and named Smith" names the patient.
    private void ConnectedClauses(Draft draft, int connectorAt, int position, List<(Draft Draft, int Next)> results)
    {
        var comma = _tokens[connectorAt].Is(",");
        if ((comma ? CloseTo(draft, Floor(draft), connectorAt) : CloseUnused(draft, connectorAt)) is not { } closed)
        {
            return;
        }

        var before = results.Count;
        Clauses(closed with { OpenValue = -1 }, position, true, results);
        if (results.Count == before && !ReferenceEquals(closed.Noun, draft.Noun))
        {
            EndedTooSoon(draft, connectorAt, position, comma);
        }
    }

    // When only a noun that the connector closed can have the clause, the error says so and shows the text that keeps
    // the noun open.
    private void EndedTooSoon(Draft draft, int connectorAt, int position, bool comma)
    {
        var failure = _failure;
        var kept = new List<(Draft Draft, int Next)>();
        Clauses(draft with { OpenValue = -1 }, position, true, kept);
        _failure = failure;
        if (kept.Count == 0 || connectorAt == 0)
        {
            return;
        }

        var word = Original(position, position + 1);
        var joined = comma && !IsUnused(draft) ? " and " + word
            : WithWords.Match(_tokens, position).Any() || Vocabulary.IsClauseStart(word) ? " " + word
            : " with " + word;
        var noun = kept[0].Draft.Criteria?.Head.Noun ?? draft.Noun;
        Fail(kept.Max(k => k.Next), Decisive, Error(
            MessageCodes.UnknownParameter,
            $"The {(comma ? "comma" : "\"and\"")} ends the part about {NounWords(draft.Noun)}, so \"{Original(position, kept[0].Next)}\" would be about {NounWords(Floor(draft))}, which does not have it. "
            + $"To say it about {NounWords(noun)}, leave the {(comma ? "comma" : "\"and\"")} out.",
            connectorAt - 1,
            position + 1,
            [Original(connectorAt - 1, connectorAt) + joined]));
    }

    // "with a practitioner Jones": a name or an id needs a word before it.
    private void ValueAfterNoun(Noun noun, int position)
    {
        var token = _tokens[position];
        if (Vocabulary.IsClauseStart(token.Text) || !EndsClause(position + 1))
        {
            return;
        }

        var suggestion = !token.Text.All(char.IsLetter) ? $"with id {token.Text}"
            : ParameterOf(noun, "name") is { Type: ParameterType.String } ? $"named {token.Text}"
            : null;
        if (suggestion is not null)
        {
            Fail(position, Specific, Error(
                MessageCodes.UnknownWord,
                $"\"{token.Text}\" cannot be read after {NounWords(noun)}. Write \"{suggestion}\" if that is what it is.",
                position,
                position + 1,
                [suggestion]));
        }
    }

    private static string NounWords(Noun noun) =>
        noun is { AnyType: true, Link: { } link } ? $"the {link.Code}"
        : noun.Types.Count == 1 ? $"the {string.Join(' ', ResourceNames.Words(noun.Types[0]))}"
        : "the resource";

    // At ")": the draft with the bracket closed. True when the position is the end of a bracket.
    private bool CloseBracket(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        if (draft.Group is not { } group || !_tokens[position].Is(")"))
        {
            return false;
        }

        if (CloseTo(draft, group.Floor, position) is not { } closed)
        {
            return true;
        }

        // After a bracket around conditions on a noun, more can be said about it.
        var joints = Joined(closed, JointKind.Close, position).Joints;
        if (group.Conditions)
        {
            results.Add((closed with { Group = group.Outer, OpenValue = -1, LastComparison = null, List = NoValues(position), Joints = joints }, position + 1));
            return true;
        }

        // In "((patients named Smith) with identifier X)" the outer bracket keeps the noun open.
        if (!ReferenceEquals(group.Outer?.Floor, group.Floor))
        {
            if (CloseNoun(closed, position) is not { } outer)
            {
                return true;
            }

            closed = outer;
        }

        results.Add((closed with { Group = group.Outer, OpenValue = -1, LastComparison = null, Whose = null, List = NounList(group.Floor, position + 1), Joints = joints }, position + 1));
        return true;
    }

    // The noun that only its bracket can close, or the subject.
    private static Noun Floor(Draft draft) => draft.Group?.Floor ?? SubjectOf(draft);

    private static Noun SubjectOf(Draft draft)
    {
        var noun = draft.Noun;
        while (noun.Parent is { } parent)
        {
            noun = parent;
        }

        return noun;
    }

    private static bool IsFloor(Draft draft) => draft.Noun.Parent is null || ReferenceEquals(draft.Noun, draft.Group?.Floor);

    private List<Noun> OpenNouns(Draft draft)
    {
        var nouns = new List<Noun>();
        for (var noun = draft.Noun; ; noun = noun.Parent)
        {
            Step();
            nouns.Add(noun);
            if (noun.Parent is null || ReferenceEquals(noun, draft.Group?.Floor))
            {
                return nouns;
            }
        }
    }

    // True when nothing is said about the innermost noun yet. While it is open, only a clause about the whole search, such
    // as a raw parameter, adds a criterion about the subject.
    private static bool IsUnused(Draft draft)
    {
        if (draft.Noun.Parent is null)
        {
            return false;
        }

        var node = draft.Criteria;
        while (node is not null && node.Count > draft.Noun.CriteriaBefore && node.Head.Noun.Parent is null)
        {
            node = node.Tail;
        }

        return Chain<ParsedCriterion>.CountOf(node) == draft.Noun.CriteriaBefore;
    }

    // True, after recording why, for a clause about the whole search inside brackets, which are about a linked resource.
    private bool InBrackets(Draft draft, int from, int to)
    {
        if (draft.Group is not { } group)
        {
            return false;
        }

        Fail(to, Decisive, Error(
            MessageCodes.ScopeConflict,
            $"\"{Original(from, to)}\" is about the whole search, so it cannot be in the brackets around {(group.Conditions ? "conditions" : NounWords(group.Floor))}. Put it after the brackets.",
            from,
            to));
        return true;
    }

    // The draft with its innermost noun closed if nothing is said about it. Null when something must be.
    private Draft? CloseUnused(Draft draft, int position) => IsUnused(draft) && !IsFloor(draft) ? CloseNoun(draft, position) : draft;

    // The draft with the nouns inside the target closed. Null when something must be said about one of them, or when the
    // target is not open: outside the bracket, which then would never close.
    private Draft? CloseTo(Draft draft, Noun target, int position)
    {
        while (!ReferenceEquals(draft.Noun, target))
        {
            Step();
            if (IsFloor(draft) || CloseNoun(draft, position) is not { } closed)
            {
                return null;
            }

            draft = closed;
        }

        return draft;
    }

    /// <summary>
    /// The draft with its innermost noun closed. A noun with nothing said about it means that one exists (R57). Null,
    /// after recording why, when something must be said about it, unless <paramref name="exists"/>.
    /// </summary>
    private Draft? CloseNoun(Draft draft, int position, bool exists = false)
    {
        var noun = draft.Noun;
        var result = draft;
        if (IsUnused(draft))
        {
            if (noun.NeedsClause && !exists)
            {
                Fail(position, Specific, Error(
                    MessageCodes.MissingValue,
                    $"Say something about the {noun.Link!.Code}, such as \"named Smith\" or \"with identifier 123\".",
                    noun.From,
                    noun.To));
                return null;
            }

            result = Exists(draft, noun);
        }

        return result with { Noun = noun.Parent!, LastComparison = null, List = null };
    }

    // The criterion for "with an observation" and nothing more: the reference has a value, where its type is certain,
    // else the linked resource has an id, as every resource does.
    private Draft Exists(Draft draft, Noun noun)
    {
        var last = noun.Steps[^1];
        var byId = last is not ChainStep { TargetType: null };
        var criterion = byId
            ? new ParameterCriterion(noun.Steps, "_id", Modifier.Missing, [new BooleanValue(false)])
            : new ParameterCriterion(noun.Parent!.Steps, noun.Link!.Code, Modifier.Missing, [new BooleanValue(false)]);
        var start = _tokens[noun.From].Start;
        var result = draft.Add(new ParsedCriterion(criterion, start, _tokens[noun.To - 1].End - start, noun));
        if (!byId)
        {
            return result;
        }

        return result.Add(Message(
            Severity.Note,
            MessageCodes.ExistsById,
            $"Nothing more is said about {NounWords(noun)}, so the search asks only that there is one, with _id:missing=false: every resource has an id. Some servers may not support that.",
            noun.From,
            noun.To));
    }

    // True for a noun that a clause can still be about.
    private static bool IsOpen(Draft draft, Noun noun)
    {
        for (var open = draft.Noun; open is not null; open = open.Parent)
        {
            if (ReferenceEquals(open, noun))
            {
                return true;
            }

            if (ReferenceEquals(open, draft.Group?.Floor))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// The date parameters that a date with no name can be (R61), each with the draft where its noun is the innermost.
    /// The nouns with one clear date win over those with several. Birth and death dates count only when no open noun has
    /// another date, or as the clear date of their noun.
    /// </summary>
    private List<(Draft Draft, ParameterDefinition Parameter)> OpenDates(Draft draft, int position)
    {
        var found = new List<(Draft Draft, List<ParameterDefinition> Dates)>();
        for (var focused = draft; ;)
        {
            Step();
            if (DefaultDates(focused) is { Count: > 0 } dates)
            {
                found.Add((focused, dates));
            }

            if (IsFloor(focused) || CloseNoun(focused, position) is not { } outer)
            {
                break;
            }

            focused = outer;
        }

        var clear = found.Where(f => f.Dates.Count == 1).ToList();
        if (!clear.Any(f => IsEvent(f.Dates[0])) && found.Any(f => f.Dates.Any(IsEvent)))
        {
            clear.AddRange(found.Where(f => f.Dates.Count > 1).Select(f => (f.Draft, f.Dates.Where(IsEvent).ToList())));
        }
        else if (!clear.Any(f => IsEvent(f.Dates[0])))
        {
            clear = found;
        }

        return [.. clear.SelectMany(f => f.Dates.Select(d => (f.Draft, d)))];

        static bool IsEvent(ParameterDefinition date) => !BirthAndDeath.Contains(date.Code, StringComparer.Ordinal);
    }
}
