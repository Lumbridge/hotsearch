using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// "or" between conditions that one parameter cannot hold (design rule 5). While the text is read, a draft keeps how its
// clauses are joined (Draft.Joints). Here are the joints, "either", brackets around conditions, the subject said again, and
// the values after "or" that one parameter cannot hold. EnglishParser.Filters.cs turns them into filters at the end.
internal sealed partial class EnglishParser
{
    private const string AfterOrNotText =
        "It is not clear whether \"not\" is also about the value after this \"or\". Give each condition its own name, or split the search.";

    private const string NorText =
        "\"nor\" goes before one more value of the same parameter. Before another condition, write \"and\" and the whole condition.";

    // The list of a clause that takes no values: only another clause can follow "or".
    private static readonly ItemReader NoReader =
        new(new ParameterDefinition(string.Empty, string.Empty, ParameterType.Special, string.Empty, null, false, false, [], [], [], []), null, false);

    private readonly bool _hasOr;

    // True while the first clause after "(" or "either" is read.
    private bool _atStart;

    // True while a clause is read after "or" and a noun, so that its bracket is one around that noun.
    private bool _nounAfterOr;

    private static ListState NoValues(int position) =>
        new(NoReader, string.Empty, position, position, position, -1, -1) { End = position, TakesValues = false };

    // The draft with one more joint. A text with no "or" has one reading whatever the joints are.
    private Draft Joined(Draft draft, JointKind kind, int at) =>
        _hasOr ? draft with { Joints = new Chain<Joint>(new Joint(kind, at), draft.Joints) } : draft;

    // The results from an index on, each with the joint before its clause.
    private void Joined(List<(Draft Draft, int Next)> results, int from, JointKind kind, int at)
    {
        for (var i = from; i < results.Count; i++)
        {
            results[i] = (Joined(results[i].Draft, kind, at), results[i].Next);
        }
    }

    private JointKind KindOf(int connectorAt) =>
        !IsWord(connectorAt, ",") ? JointKind.And : IsWord(connectorAt + 1, "and") ? JointKind.CommaAnd : JointKind.Comma;

    // The read clause, joined with the "or" at the token, or with a comma that an "or" follows later.
    private Draft Join(int joinerAt, Draft read, ListNeeds needs = ListNeeds.None)
    {
        var joined = Joined(read, OrAt(joinerAt), joinerAt);
        return needs == ListNeeds.None || joined.List is null ? joined : joined with { List = joined.List with { Needs = needs } };
    }

    private JointKind OrAt(int joinerAt) =>
        IsWord(joinerAt, "or") && joinerAt > 0 && IsWord(joinerAt - 1, ",") ? JointKind.CommaOr : JointKind.Or;

    // "with either gender male or language FR", "either named Smith or born after 1980".
    private List<(Draft Draft, int Next)> EitherClause(Draft draft, int position, bool afterConnector)
    {
        var at = AfterLead(position, "either");
        if (at < 0)
        {
            return [];
        }

        if (at + 1 == _tokens.Count)
        {
            Fail(at + 1, Specific, Error(MessageCodes.Incomplete, "Give the conditions after \"either\", such as \"either gender male or language FR\".", at, at + 1));
            return [];
        }

        if (!_hasOr)
        {
            Fail(at + 1, Decisive, EitherAlone(at));
            return [];
        }

        return [(Joined(Starting(draft), JointKind.Either, at), at + 1)];
    }

    private Message EitherAlone(int at) =>
        Error(MessageCodes.AndOrUnclear, "\"either\" needs \"or\" and another condition after it. Write \"or\", or leave \"either\" out.", at, at + 1);

    private static Draft Starting(Draft draft) => draft with { AtStart = true, OpenValue = -1, LastComparison = null, List = null };

    // The position of a word at the start of a clause, or after "with" or "whose"; or -1.
    private int AfterLead(int position, string word) =>
        IsWord(position, word) ? position
        : IsWord(position, "whose") && IsWord(position + 1, word) ? position + 1
        : WithWords.Match(_tokens, position).Select(w => w.Next).FirstOrDefault(n => IsWord(n, word), -1);

    // "with (gender male or language FR)", "(named Smith or born after 1980)": conditions on the noun in brackets. A bracket
    // around a noun phrase is read with the noun.
    private List<(Draft Draft, int Next)> BracketClause(Draft draft, int position, bool afterConnector)
    {
        var at = AfterLead(position, "(");
        if (at < 0 && AfterLead(position, "not") is >= 0 and var not && IsWord(not + 1, "("))
        {
            Fail(not + 2, Decisive, Error(
                MessageCodes.UnknownWord, "\"not\" cannot be about everything in brackets. Write \"not\" in each condition, such as \"gender not male\".", not, not + 1));
        }

        if (at < 0 || _nounAfterOr)
        {
            return [];
        }

        var first = SkipBrackets(at);
        if (first == _tokens.Count)
        {
            Fail(first, Specific, Error(MessageCodes.Incomplete, "This bracket is not closed.", at, at + 1));
            return [];
        }

        if (IsWord(first, ")"))
        {
            Fail(first + 1, Decisive, Error(MessageCodes.Incomplete, "There is nothing in these brackets. Write conditions in them, or leave them out.", first - 1, first + 1));
            return [];
        }

        if (IsWord(first, "a") || IsWord(first, "an") || NounsAt(first).Count > 0)
        {
            return [];
        }

        var group = new NounGroup(draft.Noun, at, draft.Group) { Conditions = true };
        return [(Joined(Starting(draft) with { Group = group }, JointKind.Open, at), at + 1)];
    }

    // "and active": the name of a parameter that is true or false, with nothing after it. "deceased before 2020" is not that: the
    // date would be read as another one.
    private List<(Draft Draft, int Next)> BooleanClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (!afterConnector || draft.OrItemAt == position)
        {
            return results;
        }

        foreach (var (parameter, _, next) in Names(draft, position))
        {
            if (parameter.Type != ParameterType.Token || !IsBoolean(parameter) || Vocabulary.IsNotAdjective(parameter.Code)
                || !EndsClause(next) || StartsUnnamed(next) || IsWords.Match(_tokens, next).Any())
            {
                continue;
            }

            var value = new ValueParse(new TokenValue(null, "true"), position, next, next, false);
            var read = Criterion(draft, parameter.Code, value, position, position, next);
            results.Add((read with { List = read.List! with { TakesValues = false } }, next));
        }

        return results;
    }

    // "female patients or patients born after 1980": a word before the subject is a condition too, so the subject can be said
    // again straight after it.
    private void SubjectAfterSubject(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        var joinerAt = IsWord(position, ",") ? position + 1 : position;
        if (draft.Criteria is not null && IsWord(joinerAt, "or") && joinerAt + 1 < _tokens.Count)
        {
            SubjectAgain(draft, joinerAt, joinerAt + 1, results, first: true);
        }
    }

    // True when something is said about the subject said again: a word before it, or a clause or bracket straight after it.
    private bool SaysSomething(bool described, int next) =>
        described || (next < _tokens.Count && (!_tokens[next].IsPunctuation || IsWord(next, "(")) && !IsWord(next, "and") && !IsWord(next, "or") && !IsWord(next, "nor"));

    // "or patients born after 1980": the subject said again changes nothing (R185). What follows is about the subject. True
    // when the words are the subject and something is said about it. Straight after the first subject there is no value before
    // the "or", so "or patient" is not one more.
    private bool SubjectAgain(Draft draft, int joinerAt, int itemStart, List<(Draft Draft, int Next)> results, bool first = false)
    {
        var subject = SubjectOf(draft);
        if (subject.AllTypes || subject.Types.Count != 1 || !ReferenceEquals(Floor(draft), subject) || draft.List is { Needs: ListNeeds.Nor })
        {
            return false;
        }

        var article = IsWord(itemStart, "a") || IsWord(itemStart, "an");
        var at = article ? itemStart + 1 : itemStart;
        var singular = article || first;
        var nouns = (singular ? _vocabulary.Resources.Match(_tokens, at) : _vocabulary.Resources.MatchPlural(_tokens, at))
            .Select(m => (m.Type, m.Next, Adjectives: (IReadOnlyList<AdjectiveCriterion>)[]))
            .Concat(DescribedNouns(at, quiet: !first)
                .Where(d => singular || _vocabulary.Resources.MatchPlural(_tokens, d.Noun.NounStart).Any(p => p.Next == d.Noun.Next))
                .SelectMany(d => d.Readings.Select(r => (d.Noun.Type, d.Noun.Next, Adjectives: r))))
            .Where(n => n.Type == subject.Types[0] && SaysSomething(n.Adjectives.Count > 0, n.Next))
            .ToList();
        if (nouns.Count == 0 || CloseTo(Flush(draft), subject, itemStart) is not { } closed)
        {
            return false;
        }

        // "female patients or male patients born after 1980": with only a word before the noun on both sides, what follows can
        // be about both.
        var kind = OrAt(joinerAt);
        var before = first || OnlyDescribed(draft);
        foreach (var (_, next, adjectives) in nouns)
        {
            var again = AddAdjectives(closed with { LastNoun = null, With = null, OpenValue = -1, LastComparison = null, List = null }, adjectives);
            var joint = new Joint(kind, joinerAt) { SubjectTo = next, AboutBoth = before && adjectives.Count > 0 };
            results.Add((again with { Joints = new Chain<Joint>(joint, again.Joints) }, next));
        }

        return true;
    }

    // True when nothing is said about the subject after it was last named, but for result options and includes.
    private bool OnlyDescribed(Draft draft)
    {
        var node = draft.Joints;
        while (node is { Head.SubjectTo: < 0, Tail: { } tail })
        {
            node = tail;
        }

        return draft.LastNoun is null && draft.Criteria is { Head: var last } && node is { Head: var joint }
            && last.Start < _tokens[Math.Max(joint.SubjectTo, joint.At)].Start;
    }

    // "patients named Smith or practitioners named Jones", "a patient or a group". With a word that could be meant as a
    // value, the text says how to write one.
    private Message NounAfterOr(Draft draft, int joinerAt, int nounAt, string? noun)
    {
        var types = NounsAt(nounAt).Select(n => n.Type).ToHashSet(StringComparer.Ordinal);
        var linked = NounsAround(draft.LastNoun).FirstOrDefault(n => n.Form is NounForm.For or NounForm.With && types.Overlaps(n.Types));
        var text = IsWord(joinerAt, "nor") ? NorText
            : types.Overlaps(SubjectOf(draft).Types)
            ? $"Say something about the {PluralOf(SubjectOf(draft))} after \"or\", such as \"or with\" and a parameter."
            : linked is not null ? $"Write \"{(linked.Form == NounForm.For ? "for" : "with")}\" again after \"or\", before the next {PluralOf(linked)}."
            : $"A type of record is not a condition, so it cannot be read after \"or\". FHIR cannot search for two types with a condition on each: search each type on its own.";
        return Error(
            MessageCodes.OrNeedsFilter,
            text + (noun is null ? string.Empty : $" If \"{noun}\" is a value, put it in quotes."),
            joinerAt,
            joinerAt + 1);
    }

    // After ", or" a clause is about the subject, or the noun of the bracket, when that has it, as after ", and"; else about
    // another noun around the innermost one, which the comma ends. Only a clause that none of them has is about the innermost.
    private List<(Draft Draft, int Next)> AfterComma(Draft basis, int joinerAt, int itemStart, List<(Draft Draft, int Next)> clauses)
    {
        if (OrAt(joinerAt) != JointKind.CommaOr || IsFloor(basis) || CloseTo(basis, Floor(basis), itemStart) is not { } closed)
        {
            return clauses;
        }

        var outer = new List<(Draft Draft, int Next)>();
        Clauses(closed, itemStart, true, outer);
        if (outer.Count == 0 && CloseNoun(basis, itemStart) is { } around && !IsFloor(around))
        {
            Clauses(around, itemStart, true, outer);
        }

        return outer.Count > 0 ? outer : clauses;
    }

    // "for patients named Smith or for patients named Jones": a noun phrase with the same link as one before it is beside that
    // one, not linked to it, as "identifier X or identifier Y" is one list.
    private static List<(Draft Draft, int Next)> SameLink(Draft basis, List<(Draft Draft, int Next)> clauses)
    {
        var before = NounsAround(basis.LastNoun).ToList();
        var beside = clauses.Where(c => c.Draft.LastNoun is { } noun && !ReferenceEquals(noun, basis.LastNoun) && before.Any(b =>
            ReferenceEquals(b.Parent, noun.Parent) && b.Form == noun.Form && b.Reverse == noun.Reverse && b.Link?.Code == noun.Link?.Code
            && b.Types.SequenceEqual(noun.Types, StringComparer.Ordinal))).ToList();
        return beside.Count > 0 ? beside : clauses;
    }

    // A linked noun and the linked nouns around it.
    private static IEnumerable<Noun> NounsAround(Noun? noun)
    {
        for (; noun?.Parent is not null; noun = noun.Parent)
        {
            yield return noun;
        }
    }

    // A comparison with no name after "or" that can be a condition of its own: an age, or a date after a list of something
    // else. "value over 5 or after 2020" can be the date of the record as well as a value.
    private bool StartsOtherComparison(ListState list, int position)
    {
        if (list.Reader.IsAge)
        {
            return false;
        }

        if (AgeOnlyWords.Match(_tokens, position).Any())
        {
            return true;
        }

        var type = list.TakesValues ? list.Reader.Parameter.Type : ParameterType.Special;
        if (type == ParameterType.Date)
        {
            return false;
        }

        var words = PhraseMatches(position);
        var isAmount = type is ParameterType.Number or ParameterType.Quantity || (list.TakesValues && _valueGroups.ContainsKey(list.Reader.Parameter));
        return words.Count == 0 || (isAmount ? ReadingsAfterAmount(words).Date : words.Any(w => w.Word.DateWord));
    }

    // "male or not female": a negated condition of its own, joined with "or".
    private void OrNot(Draft draft, ListState list, int joinerAt, int notAt, ValueParse value, List<(Draft Draft, int Next)> results)
    {
        if (list.Reader.Modifier is not null)
        {
            Fail(value.Next, Specific, Error(MessageCodes.ModifierNotAllowed, "\"not\" cannot be used with a modifier such as \"exactly\" or \"text\".", notAt, notAt + 1));
            return;
        }

        var code = value.Code ?? NamedCode(list);
        foreach (var (item, basis, shared, notes) in ShareAfterOr(Flush(draft), list, notAt + 1, value))
        {
            if (Negate(item, ListParameter(draft, list, code), notAt) is { } negative)
            {
                var read = WithShared(Criterion(basis, code, negative, notAt, -1, -1, list.Reader with { Negated = true }), shared, notes);
                read = WithValueWarning(read, code, item);
                results.Add((Join(joinerAt, read with { List = read.List! with { AfterOrNot = true } }), negative.Next));
            }
        }
    }

    // The parts that a value after "or" shares with the list before it, which is closed.
    private List<(ValueParse Value, Draft Draft, ListState List, List<Message> Notes)> ShareAfterOr(Draft closed, ListState list, int itemStart, ValueParse value)
    {
        var open = list with { Unitless = null, NotShared = null, TypeNotShared = null };
        return Share(closed, open, itemStart, value, open with { Values = list.Values + 1 });
    }

    // The draft with the parts that its new list shares with the one before it, and the notes about them.
    private static Draft WithShared(Draft read, ListState shared, List<Message> notes)
    {
        var result = read with
        {
            List = read.List! with
            {
                System = shared.System,
                Written = shared.Written,
                NotShared = shared.NotShared,
                NoSystem = shared.NoSystem,
                Type = shared.Type,
                Unit = shared.Unit,
            },
        };
        return notes.Aggregate(result, (draft, note) => draft.Add(note));
    }

    // One more item of a list that one parameter cannot hold with the others: a range, or a value of another parameter. It is
    // a condition of its own: one that must also match after "not", else one joined with "or".
    private void OtherItem(
        Draft draft, ListState list, int joinerAt, int itemStart, ValueParse value, string code, ListNeeds needs, List<(Draft Draft, int Next)> results)
    {
        if (list.Reader.Negated)
        {
            var notAt = IsWord(joinerAt, "not") ? joinerAt : itemStart;
            if (Negate(value, ListParameter(draft, list, code), notAt) is { } negative)
            {
                var also = Criterion(Flush(draft), code, negative, itemStart, -1, -1, list.Reader);
                results.Add((also with { List = also.List! with { Needs = needs } }, negative.Next));
            }

            return;
        }

        // A unit is given to the numbers with none before and after it, when there is only one unit (R100).
        var unit = new[] { value.Value, value.Second }.OfType<QuantityValue>().FirstOrDefault(q => q.Unit is not null);
        var before = list.Unitless
            ?? (list is { Range: true, Unit: null } && draft.Criteria!.Head.Criterion is ParameterCriterion { Values: [QuantityValue] }
                ? new UnitRun(0, list.HeadTo, list.End)
                : null);
        if (unit is not null && (list.UnitlessBefore || (before is not null && list.Unit is { } earlier && (earlier.System, earlier.Unit) != (unit.System, unit.Unit))))
        {
            UnitForEach(value);
            return;
        }

        var notes = new List<Message>();
        if (unit is not null && before is not null && list.Unit is null)
        {
            list = list with { Unitless = null };
            draft = GiveUnit(draft, list, before, unit) with { List = list };
            notes.Add(UnitRunNote(before, unit, "given after it"));
            before = null;
        }
        else if (unit is null && list.Unit is { } given && code == list.Code && WithUnit(value, given) is { } shared)
        {
            notes.Add(UnitNote(value.From, value.To, [value.Value, value.Second], given));
            value = shared;
        }

        var read = Criterion(Flush(draft), code, value with { Notes = [.. value.Notes, .. notes] }, itemStart, -1, -1, list.Reader);
        var unitless = list.UnitlessBefore || (before is not null && list.Unit is null);
        results.Add((Join(joinerAt, read with { List = read.List! with { UnitlessBefore = unitless } }, needs), value.Next));
    }

    // "value 5 or between 2 and 4 or 10 mg": does the unit belong to all of them?
    private void UnitForEach(ValueParse value) =>
        Fail(value.Next, Decisive, Error(
            MessageCodes.BadValue, "It is not clear which of the numbers before it have this unit too. Give the unit for each number.", value.From, value.Next));
}
