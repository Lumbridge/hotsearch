using HotSearch.Query;

namespace HotSearch.English;

// The end of a parse, where each "or" of the text finds its place (EitherOr) and becomes a list of values or one _filter
// (FilterBuilder); and "matching filter (...)", which gives a filter as it is (R148).
internal sealed partial class EnglishParser
{
    // The drafts that read the whole text: the list and the nouns closed, each "or" in its place, and the notes for "not" that
    // "with any" did not answer. None after recording why not.
    private IEnumerable<Draft> Complete(Draft draft)
    {
        if (Close(draft, _tokens.Count) is not { } flushed)
        {
            return [];
        }

        if (flushed.Group is { } group)
        {
            Fail(_tokens.Count, Decisive, Error(MessageCodes.Incomplete, "This bracket is not closed.", group.OpenAt, group.OpenAt + 1));
            return [];
        }

        if (CloseTo(flushed, Floor(flushed), _tokens.Count) is not { } closed)
        {
            return [];
        }

        closed = WithValuesOnce(closed);
        var criteria = closed.CriteriaInOrder();
        var joints = Chain<Joint>.InOrder(closed.Joints);
        if (!joints.Exists(j => j.Kind is JointKind.Or or JointKind.CommaOr or JointKind.Either))
        {
            var all = criteria.Count == 0 ? null : Condition.Join(ConditionKind.All, criteria.Select(Condition.One));
            return [WithFilterNote(WithNotNotes(closed, all), joints)];
        }

        var (readings, problem, at) = EitherOr.Arrange(_tokens, criteria, joints, Step);
        if (problem != ArrangeProblem.None)
        {
            Fail(_tokens.Count, Decisive, Problem(problem, at, joints));
            return [];
        }

        return readings.Select(r => WithFilterNote(WithFilters(WithNotNotes(closed, r), r, joints), joints));
    }

    // "female patients or female patients", "named Smith or Smith": a value that is there twice is written once.
    private static Draft WithValuesOnce(Draft draft)
    {
        Chain<ParsedCriterion>? criteria = null;
        var changed = false;
        foreach (var parsed in draft.CriteriaInOrder())
        {
            var once = parsed.Criterion is ParameterCriterion { Values.Count: > 1 } criterion && Once(criterion.Values) is var values && values.Count < criterion.Values.Count
                ? parsed with { Criterion = criterion with { Values = values } }
                : parsed;
            changed |= !ReferenceEquals(once, parsed);
            criteria = new Chain<ParsedCriterion>(once, criteria);
        }

        return changed ? draft with { Criteria = criteria } : draft;
    }

    private static ValueList<SearchValue> Once(IEnumerable<SearchValue> values) => [.. values.Distinct()];

    private Message Problem(ArrangeProblem problem, int at, List<Joint> joints)
    {
        if (problem == ArrangeProblem.EitherAlone)
        {
            return EitherAlone(joints.FindLast(j => j.Kind == JointKind.Either)!.At);
        }

        var or = at >= 0 ? at : joints.Find(j => j.Kind is JointKind.Or or JointKind.CommaOr)!.At;
        var (code, text) = problem switch
        {
            ArrangeProblem.NoCondition => (
                MessageCodes.OrNeedsFilter,
                "\"or\" needs a condition on a resource on each side. A part that is about the whole search, such as whose record to search, cannot be one side: write it after \"and\"."),
            ArrangeProblem.OptionAfterOr => (
                MessageCodes.OrNeedsFilter,
                "What is after this \"or\" is about the whole search, as sorting, a page size and an include are, so it cannot be one side of \"or\". Write a comma in place of \"or\"."),
            ArrangeProblem.OptionBeforeOr => (
                MessageCodes.OrNeedsFilter,
                "What is before this \"or\" is about the whole search, as sorting, a page size and an include are, so it cannot be one side of \"or\". Write a condition before it, or a comma in place of \"or\"."),
            _ => (
                MessageCodes.AndOrUnclear,
                "It is not clear which conditions \"and\" and \"or\" join here. Put brackets around the conditions that belong together, as in \"with (gender male or language FR) and born after 1980\"."),
        };
        return Error(code, text, or, or + 1);
    }

    // The notes that "not" also finds resources with no value (design rule 7), for the conditions in their places.
    private Draft WithNotNotes(Draft draft, Condition? conditions)
    {
        var hasOr = conditions is { Kind: ConditionKind.Any } || (conditions?.Parts.Any(p => p.Kind == ConditionKind.Any) ?? false);
        foreach (var note in Chain<NotNote>.InOrder(draft.NotNotes))
        {
            var start = _tokens[note.From].Start;
            bool IsAbout(ParsedCriterion c) => ReferenceEquals(c.Noun, note.Noun) && c.Criterion is ParameterCriterion criterion
                && criterion.Code == note.Code && criterion.Steps.Equals(note.Noun.Steps);

            // "with any gender", or another condition on gender that needs a value, already leaves them out when both must
            // match.
            var groups = conditions?.Groups(around: true).Where(g => g.Any(c => IsAbout(c) && c.Start == start)).ToList() ?? [];
            if (groups.Count > 0 && groups.TrueForAll(g => g.Any(c => IsAbout(c) && NeedsAValue((ParameterCriterion)c.Criterion))))
            {
                continue;
            }

            // Near an "or", both conditions need brackets around them.
            var text = Original(note.From, note.To);
            var suggestion = !hasOr ? $"{text} and with any {note.Name}"
                : $"({(IsWord(note.From, "not") ? note.Name + " " : string.Empty)}{text} and with any {note.Name})";
            draft = draft.Add(Message(
                Severity.Note,
                MessageCodes.NotIncludesMissing,
                $"\"not\" also finds {PluralOf(note.Noun)} with no {note.Name}. To leave them out, add \"with any {note.Name}\".",
                note.From,
                note.To,
                [suggestion]));
        }

        return draft with { NotNotes = null };
    }

    // The draft with the conditions of one reading: those that must all match stay as they are, and each "or" becomes a list
    // of values where one parameter can hold it (R142), else one _filter (R187).
    private Draft WithFilters(Draft draft, Condition conditions, List<Joint> joints)
    {
        var all = draft.CriteriaInOrder();
        var subject = SubjectOf(draft);
        Chain<ParsedCriterion>? criteria = null;
        foreach (var part in conditions.Kind == ConditionKind.All ? conditions.Parts : [conditions])
        {
            Step();
            criteria = new Chain<ParsedCriterion>(part.Criterion ?? AsList(part, all) ?? AsFilter(part.Once(), all, subject, joints), criteria);
        }

        return draft with { Criteria = criteria, Joints = null };
    }

    // "gender male or with gender female": one criterion with every value, when the conditions are the same but for the value;
    // or null. On a path that can reach several records, they must be about one, or be all that is said about each. Raw stays
    // as it is, so it is not one of them (R210).
    private ParsedCriterion? AsList(Condition either, IReadOnlyList<ParsedCriterion> all)
    {
        if (either.Parts[0].Criterion is not { Raw: false, Criterion: ParameterCriterion first } head
            || first.Modifier is Modifier.Not or Modifier.NotIn or Modifier.Missing)
        {
            return null;
        }

        var parts = new List<ParsedCriterion>();
        foreach (var part in either.Parts)
        {
            if (part.Criterion is not { Raw: false, Criterion: ParameterCriterion c } parsed || c.Code != first.Code || c.Modifier != first.Modifier || !c.Steps.Equals(first.Steps))
            {
                return null;
            }

            parts.Add(parsed);
        }

        var nouns = parts.Select(p => p.Noun).ToHashSet<Noun>(ReferenceEqualityComparer.Instance);
        if (nouns.Count > 1 && RecordGrouping.PathRepeats(head.Noun, _vocabulary.Definitions) && all.Any(c => IsInside(c.Noun) && !parts.Contains(c)))
        {
            return null;
        }

        var end = parts.Max(p => p.Start + p.Length);
        return head with
        {
            Criterion = first with { Values = Once(parts.SelectMany(p => ((ParameterCriterion)p.Criterion).Values)) },
            Length = end - head.Start,
            ValueLength = head.ValueStart < 0 ? 0 : parts.Max(p => p.ValueStart + p.ValueLength) - head.ValueStart,
        };

        bool IsInside(Noun? noun)
        {
            for (; noun is not null; noun = noun.Parent)
            {
                if (nouns.Contains(noun))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // The _filter for an "or", or the error that says which part of it _filter cannot say (R143).
    private ParsedCriterion AsFilter(Condition either, IReadOnlyList<ParsedCriterion> all, Noun subject, List<Joint> joints)
    {
        var (start, end) = (either.Criteria().Min(c => c.Start), either.Criteria().Max(c => c.Start + c.Length));
        var builder = new FilterBuilder(_vocabulary.Definitions, all);
        if (builder.Build(either, subject) is { } expression)
        {
            return new ParsedCriterion(new FilterCriterion(expression), start, end - start, subject)
            {
                Conditions = either,
            };
        }

        var (what, advice) = builder.Refusal!.Value;
        var ors = joints.FindAll(j => j.Kind is JointKind.Or or JointKind.CommaOr);
        var at = (ors.Find(j => _tokens[j.At].Start > start) ?? ors[0]).At;
        var text = $"\"or\" here needs _filter, which cannot say {what}.";
        if (SaysAgain(either))
        {
            advice += " To give one condition several values, write its name once, as in \"gender male or female\".";
        }

        return new ParsedCriterion(new RawCriterion(string.Empty, string.Empty), start, end - start, subject)
        {
            Conditions = either,
            Refused = Error(MessageCodes.OrNeedsFilter, $"{text} {advice}", at, at + 1),
            RefusedWithSuggestion = [.. builder.RefusedReverse is { } link ? OtherDirection(link, text) : [], .. WithComma(either, joints).Take(Suggestions.Limit)],
        };
    }

    // "with a patient named Smith or with a practitioner named Jones": the practitioner can be the patient's, or the subject's. For
    // each "or" after a linked noun, the error that suggests a comma before it, which ends what is said about that noun.
    private IEnumerable<Message> WithComma(Condition either, List<Joint> joints)
    {
        var criteria = either.Criteria().OrderBy(c => c.Start).ToList();
        foreach (var at in joints.Where(j => j.Kind == JointKind.Or).Select(j => j.At))
        {
            var next = criteria.FindIndex(c => c.Start > _tokens[at].Start);
            if (next <= 0 || NounsAround(criteria[next - 1].Noun).LastOrDefault(n => n.From > OpenBracket(joints, at)) is not { } noun)
            {
                continue;
            }

            var reason = NounsAround(criteria[next].Noun).Contains(noun)
                ? $"What is after this \"or\" can be about {NounWords(noun)}, which _filter cannot say."
                : "There is a way to read this \"or\" that _filter cannot say.";
            yield return Error(
                MessageCodes.OrNeedsFilter, $"{reason} Write a comma before \"or\": it ends what is said about {NounWords(noun)}.", at, at + 1, [", or"]);
        }
    }

    // The innermost bracket around a token, or -1. A comma does not end the noun of that bracket, which starts before it.
    private static int OpenBracket(List<Joint> joints, int at)
    {
        var open = new Stack<int>([-1]);
        foreach (var joint in joints.Where(j => j.At < at && j.Kind is JointKind.Open or JointKind.Close))
        {
            if (joint.Kind == JointKind.Open)
            {
                open.Push(joint.At);
            }
            else
            {
                open.Pop();
            }
        }

        return open.Peek();
    }

    // True where the condition after an "or" is the one before it with another value, as in "with gender male or with gender
    // female with an observation".
    private static bool SaysAgain(Condition either) =>
        either.Parts.Zip(either.Parts.Skip(1)).Any(p => p.First.Criteria().Last() is { Raw: false, Criterion: ParameterCriterion before } first
            && p.Second.Criteria().First() is { Raw: false, Criterion: ParameterCriterion after } second
            && ReferenceEquals(first.Noun, second.Noun) && before.Code == after.Code && before.Modifier == after.Modifier);

    // "observations with an encounter": the encounter that the observation refers to, or one that refers to the observation,
    // which _filter cannot say. For each parameter of the first direction, the error that names it with "via". None when the
    // text says the direction.
    private IEnumerable<Message> OtherDirection(Noun link, string text)
    {
        if (link.Form is not (NounForm.With or NounForm.For) || link.Parent is not { Types.Count: > 0 } parent
            || Enumerable.Range(link.From, link.To - link.From).Any(i => IsWord(i, "via")))
        {
            return [];
        }

        var type = link.Types[0];
        var links = parent.Types.Count == 1 ? LinkResolver.Resolve(_vocabulary.Definitions, parent.Types[0], type) : SharedLinks(parent, type);
        return links.Where(l => !l.Reverse).Select(l => l.Parameter.Code).Distinct(StringComparer.Ordinal).Take(Suggestions.Limit).Select(code => Error(
            MessageCodes.OrNeedsFilter,
            $"{text} The text can also mean {ResourceNames.WithArticle(type)} that {NounWords(parent)} refers to: for that one only, write \"via {code}\" after it.",
            link.From,
            link.To,
            [$"{Original(link.From, link.To)} via {code}"]));
    }

    // The warning that many servers do not support _filter (R146). It is at the first "or" between conditions or "matching
    // filter", so it is the same for each reading with a filter. A quantity has a message of its own.
    private Draft WithFilterNote(Draft draft, List<Joint> joints)
    {
        var filters = draft.CriteriaInOrder().Where(c => c.Criterion is FilterCriterion).ToList();
        if (filters.Count == 0)
        {
            return draft;
        }

        var from = joints.Where(j => j.Kind is JointKind.Or or JointKind.CommaOr).Select(j => j.At)
            .Concat(Enumerable.Range(0, _tokens.Count).Where(IsMatchingFilter))
            .Min();
        draft = draft.Add(Message(
            Severity.Warning,
            MessageCodes.FilterSupport,
            "This needs the _filter parameter, which many servers do not support. A server that does not know it can return an error, or ignore it and find too much.",
            from,
            IsWord(from, "or") ? from + 1 : from + 2));
        return filters.SelectMany(f => f.Conditions?.Criteria() ?? []).SelectMany(QuantityWarnings).Aggregate(draft, (d, warning) => d.Add(warning));
    }

    // The filter page gives no format for a quantity, so what was written is a choice (R194, R197). A filter that the text
    // gives as it is has none: the user chose the format.
    private static IEnumerable<Message> QuantityWarnings(ParsedCriterion parsed)
    {
        var quantities = parsed.Criterion is ParameterCriterion criterion ? criterion.Values.OfType<QuantityValue>() : [];
        foreach (var hasUnit in quantities.Select(q => q is not { System: null, Unit: null }).Distinct())
        {
            yield return new Message(
                Severity.Warning,
                MessageCodes.FilterQuantity,
                "FHIR does not say how to write a quantity in _filter. "
                    + (hasUnit
                        ? "One with a unit is written as in an ordinary parameter, number|system|unit, and a server can read that in another way."
                        : "One with no unit is written as the number alone, and a server can leave out the values that have a unit."),
                parsed.ValueStart >= 0 ? parsed.ValueStart : parsed.Start,
                parsed.ValueStart >= 0 ? parsed.ValueLength : parsed.Length,
                []);
        }
    }

    private bool IsMatchingFilter(int position) => IsWord(position, "matching") && IsWord(position + 1, "filter");

    // "matching filter (name co "pet")": the text in the brackets as it is. It is about the resources that the search finds.
    private List<(Draft Draft, int Next)> MatchingFilterClause(Draft draft, int position, bool afterConnector)
    {
        if (!IsMatchingFilter(position))
        {
            return [];
        }

        var open = position + 2;
        if (!IsWord(open, "("))
        {
            Fail(open, Decisive, Error(
                MessageCodes.BadFilter, "Put the filter in brackets after \"matching filter\", such as matching filter (name co \"pet\").", position, open));
            return [];
        }

        var subject = SubjectOf(draft);
        if (!ReferenceEquals(draft.Noun, subject))
        {
            Fail(open, Decisive, Error(
                MessageCodes.ScopeConflict,
                $"\"matching filter\" is about the {PluralOf(subject)} that the search finds, so it cannot follow what is said about {NounWords(draft.Noun)}. Put it straight after the {PluralOf(subject)}, or after a comma.",
                position,
                open));
            return [];
        }

        // The tokenizer keeps the text between the brackets as one token, or none when there is no text.
        var token = _tokens[open + 1];
        var (text, close) = token.Quoted ? (token.Text, open + 2) : (string.Empty, open + 1);
        var from = _tokens[open].End;
        var (expression, problem) = FilterReader.Read(text);
        if (expression is null)
        {
            // At the word where the reader stopped, or at the closing bracket.
            var at = Math.Clamp(problem!.Position, 0, text.Length);
            while (at < text.Length && text[at] == ' ')
            {
                at++;
            }

            var length = at < text.Length ? text.AsSpan(at).IndexOfAny(' ', ')', ']') : 1;
            length = length < 0 ? text.Length - at : Math.Max(length, 1);
            Fail(close + 1, Decisive, new Message(Severity.Error, MessageCodes.BadFilter, problem.Text, from + at, length, []));
            return [];
        }

        var start = _tokens[position].Start;
        var parsed = new ParsedCriterion(new FilterCriterion(expression), start, _tokens[close].End - start, subject)
        {
            ValueStart = from,
            ValueLength = text.Length,
        };
        return [(draft.Add(parsed) with { OpenValue = -1 }, close + 1)];
    }
}
