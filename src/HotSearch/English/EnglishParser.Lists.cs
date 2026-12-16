using HotSearch.Definitions;

namespace HotSearch.English;

// Lists of values (R42 to R44): "male or female", "Smith, Jones or Brown", "neither male nor female", "not male and
// not female", "or" and a clause, which adds to the list when it is of the same parameter, and the errors for "and" and a
// bare value and a comma with no "or". A list is the draft's open ListState; the core closes it before any other
// clause. "or" between clauses that one parameter cannot hold is in EnglishParser.EitherOr.cs.
internal sealed partial class EnglishParser
{
    private const string AndOrText =
        "It is not clear whether \"and\" or \"or\" comes first here. Give each condition its own name, or split the search.";

    private enum Joiner
    {
        Or,
        Nor,
        Comma,
    }

    /// <summary>
    /// At the position after a list: its next value after <c>or</c>, <c>nor</c> or a comma, or <c>and not</c> and a
    /// value; and the error for <c>and</c> and a bare value (R44). True after <c>or</c> or <c>nor</c>, where no other
    /// clause can start.
    /// </summary>
    private bool ListClause(Draft draft, int position, List<(Draft Draft, int Next)> results)
    {
        var token = _tokens[position];
        if (token.Is("or") || token.Is("nor"))
        {
            Items(draft, position, position + 1, token.Is("or") ? Joiner.Or : Joiner.Nor, results);
            return true;
        }

        if (token.Is(",") && (IsWord(position + 1, "or") || IsWord(position + 1, "nor")))
        {
            Items(draft, position + 1, position + 2, IsWord(position + 1, "or") ? Joiner.Or : Joiner.Nor, results);
            return true;
        }

        if (token.Is(",") && !IsWord(position + 1, "and"))
        {
            Items(draft, position, position + 1, Joiner.Comma, results);
            return false;
        }

        if (Connector(position) is { } next && next < _tokens.Count && (token.Is("and") || token.Is(",")))
        {
            if (IsWord(next, "not"))
            {
                var before = results.Count;
                AndNot(draft, next, results);
                Joined(results, before, KindOf(position), position);
            }
            else
            {
                AndValue(draft, position, next);
            }
        }

        return false;
    }

    // The next value of the list, after "or", "nor" or a comma.
    private void Items(Draft draft, int joinerAt, int itemStart, Joiner joiner, List<(Draft Draft, int Next)> results)
    {
        var list = draft.List!;
        if (itemStart == _tokens.Count)
        {
            Fail(itemStart, Specific, Error(MessageCodes.Incomplete, $"Give a value after \"{_tokens[joinerAt].Text}\".", joinerAt, itemStart));
            return;
        }

        if (joiner == Joiner.Nor && !list.Reader.Negated)
        {
            Fail(itemStart, Specific, Error(
                MessageCodes.UnknownWord, "\"nor\" follows \"neither\" or \"not\". Write \"or\".", joinerAt, joinerAt + 1, ["or"]));
            return;
        }

        // "after 1980 and before 1990 or after 2000": "and" or "or" can come first. "male or not female or other": is other
        // negated too? A clause with a name of its own is clear.
        var unclear = list.Repeated || list.AfterOrNot;
        if (unclear)
        {
            Fail(itemStart, Decisive, Error(MessageCodes.AndOrUnclear, list.Repeated ? AndOrText : AfterOrNotText, joinerAt, joinerAt + 1));
            if (joiner == Joiner.Comma || StartsUnnamed(itemStart))
            {
                return;
            }
        }

        // "for patient 5 or patient 6": the type can be there again before an id, which is one more value. "or for patient 6"
        // says the condition again.
        if (joiner == Joiner.Or && list.Reader.LinkType is { } linked
            && _vocabulary.Resources.Match(_tokens, itemStart).Where(m => m.Type == linked && m.Next < _tokens.Count && IdToken(m.Next) is not null).ToList() is { Count: > 0 } named)
        {
            foreach (var value in named.SelectMany(m => ReadItem(draft, list.Reader with { Negated = false }, m.Next)))
            {
                AddItem(draft, list, joinerAt, itemStart, value, ListNeeds.None, results);
            }

            return;
        }

        // "or a patient born after 1980" is the subject, unless a patient linked to it was named before.
        var again = joiner == Joiner.Or && SubjectAgain(draft, joinerAt, itemStart, results);
        if (again && !NounsAround(draft.LastNoun).Any(n => n.Types.Contains(SubjectOf(draft).Types[0])))
        {
            return;
        }

        // A noun is not a value (R150): "patients named Smith or patients named Jones".
        var needs = joiner == Joiner.Comma ? (list.Needs == ListNeeds.None ? ListNeeds.Or : list.Needs) : ListNeeds.None;
        var nounAt = SkipBrackets(joiner != Joiner.Comma && IsWord(itemStart, "not") ? itemStart + 1 : itemStart);
        var (nounEnd, bare) = NounEnd(draft, list, nounAt);
        if (list.TakesValues && nounEnd < 0 && !unclear)
        {
            var reader = list.Reader with { Negated = false };
            var token = _tokens[itemStart];

            // A modifier word is a keyword (R38): "text diabetes or text asthma" is one list; "under A or above B"
            // joins two conditions.
            var modifiers = ModifierWords.Match(_tokens, itemStart).Where(m => UsableInList(m.Value, list)).ToList();
            foreach (var (word, next) in modifiers)
            {
                ModifiedItem(draft, list, joinerAt, itemStart, word, next, needs, results);
            }

            // A word that starts a clause, such as "born", is not a value: "Smith or born after 1980" (R50).
            var keyword = modifiers.Count > 0 || (!token.Quoted && Vocabulary.IsClauseStart(token.Text) && !StartsUnnamed(itemStart));
            if (keyword && modifiers.Count == 0 && IsPlainWord(itemStart))
            {
                // "named Smith or First": the word may be a value that needs quotes.
                Fail(itemStart + 1, Specific, Error(
                    MessageCodes.MissingValue,
                    $"\"{token.Text}\" starts a clause, so it is not read as a value. To search for it, put it in quotes.",
                    itemStart,
                    itemStart + 1,
                    [Quote(itemStart, itemStart + 1)]));
            }

            if (!keyword || (list.Reader.Parameter.Type == ParameterType.Token && FixedCodeMatches(list.Reader.Parameter, itemStart).Count > 0))
            {
                foreach (var value in ReadItem(draft, reader, itemStart).Select(v => TypeAsValue(draft, list, itemStart, v)))
                {
                    AddItem(draft, list, joinerAt, itemStart, value, needs, results);
                }
            }

            // "male or not female": a condition of its own, which "or" cannot add to the list (R40).
            if (joiner == Joiner.Or && list.Needs != ListNeeds.Nor && IsWord(itemStart, "not") && itemStart + 1 < _tokens.Count)
            {
                foreach (var value in ReadItem(draft, reader, itemStart + 1))
                {
                    OrNot(draft, list, joinerAt, itemStart, value, results);
                }
            }
        }

        // A comparison with no name after "or" is a value of a list that compares, read above, unless it can be another
        // date; a comma before a clause is "and", which the core reads.
        if (joiner == Joiner.Comma || (StartsUnnamed(itemStart) && !StartsOtherComparison(list, itemStart)))
        {
            return;
        }

        if (joiner == Joiner.Nor && nounEnd < 0)
        {
            // "nor born after 1980" is a condition; "nor First" is a value that needs quotes.
            var nor = Error(MessageCodes.AndOrUnclear, NorText, joinerAt, joinerAt + 1);
            Fail(itemStart, Specific, nor);
            var kept = _failure;
            var conditions = new List<(Draft Draft, int Next)>();
            Clauses(Flush(draft) with { LastComparison = null }, itemStart, true, conditions);
            _failure = kept;
            if (conditions.Count > 0)
            {
                Fail(conditions.Max(c => c.Next), Decisive, nor);
            }

            return;
        }

        // "or" and a clause: the clauses are joined with "or". Where nothing else is near, the same parameter and modifier is
        // one list at the end (WithFilters); else the "or" needs _filter.
        // A noun with nothing said about it ends here, as it does before "and".
        if (CloseUnused(Flush(draft), itemStart) is not { } open)
        {
            return;
        }

        var basis = open with { LastComparison = null };
        var clauses = new List<(Draft Draft, int Next)>();
        var failure = _failure;
        _failure = null;
        _nounAfterOr = nounEnd >= 0;
        Clauses(basis, itemStart, true, clauses);
        _nounAfterOr = false;
        var problem = _failure;
        _failure = failure;
        if (problem is { } found)
        {
            // "observations with code X or born after 1980": what is wrong is that an observation has no birth date, not that
            // "born" has no quotes.
            var lacking = found.Position <= itemStart + 1 && found.Message.Code is MessageCodes.UnknownParameter or MessageCodes.NotSharedByTypes
                && DescribingWords.Any(w => IsWord(itemStart, w));
            Fail(lacking ? itemStart + 1 : found.Position, lacking ? Decisive : found.Priority, found.Message);
        }

        if (joiner == Joiner.Or && list.Needs != ListNeeds.Nor)
        {
            clauses = AfterComma(basis, joinerAt, itemStart, clauses);
        }

        // "identifier X or identifier Y" says the same condition again, not one on another noun that also has an identifier.
        var same = clauses.Where(c => SaysAgain(basis, list, c.Draft)).Select(c => (SaidAgain(list, c.Draft), c.Next)).ToList();
        clauses = same.Count > 0 ? same : SameLink(basis, clauses);

        // "neither male or born after 1980" and "neither male nor an observation" are not read as either.
        if (same.Count == 0 && clauses.Count > 0 && (joiner == Joiner.Nor || list.Needs == ListNeeds.Nor))
        {
            Fail(clauses.Max(c => c.Next), Decisive, Error(MessageCodes.AndOrUnclear, NorText, joinerAt, joinerAt + 1));
            return;
        }

        results.AddRange(clauses.Select(c => (Join(joinerAt, c.Draft), c.Next)));
        var afterOption = !list.TakesValues && draft.OptionEnd == list.ClauseStart;
        if (clauses.Count == 0 && nounEnd < 0 && !list.TakesValues)
        {
            // "in list 42 or 43": nothing names what 43 is about. "only name or practitioner": a type is no condition.
            Fail(itemStart + 1, Decisive, afterOption && _vocabulary.Resources.Match(_tokens, itemStart).Any() ? OrAfterOption(joinerAt) : Error(
                MessageCodes.UnknownWord,
                $"\"{_tokens[itemStart].Text}\" cannot be read here. Write a whole condition after \"{_tokens[joinerAt].Text}\", with its parameter.",
                itemStart,
                itemStart + 1));
        }

        if (clauses.Count == 0 && nounEnd >= 0 && !again)
        {
            // "a patient or a group", "patients or practitioners": what is wrong is the "or", unless the word is a value.
            // One type word can be that, as "procedure" in "category imaging or procedure for patient 5".
            var canBeValue = nounAt == itemStart && TakesAnyWord(list);
            var message = afterOption ? OrAfterOption(joinerAt) : NounAfterOr(draft, joinerAt, nounAt, canBeValue ? Original(nounAt, nounEnd) : null);
            _failure = failure;
            Fail(nounEnd, Decisive, bare && canBeValue
                ? Error(message.Code, message.Text, nounAt, nounEnd, [Quote(nounAt, nounEnd)])
                : message);
        }
    }

    /// <summary>
    /// The token after the noun that starts at a position where the next value of the list could be, or -1 when there is
    /// none (R150, R180): "patients", "a patient", "female patients", and the bare "patient" straight before a word that
    /// starts a clause. A quoted word is a value, and so is a fixed code of the parameter, such as a type name after
    /// <c>resource</c>.
    /// </summary>
    private (int End, bool Bare) NounEnd(Draft draft, ListState list, int position)
    {
        var parameter = list is { TakesValues: true, Reader.LinkType: null } ? list.Reader.Parameter : null;
        var end = NounsAt(position).Select(n => n.Next).DefaultIfEmpty(-1).Max();
        var bareEnd = _vocabulary.Resources.Match(_tokens, position)
            .Where(m => IsDescribed(draft, m.Type, m.Next) && !(parameter?.Type == ParameterType.Token && NoSystemWords.Match(_tokens, m.Next).Any()))
            .Select(m => m.Next)
            .DefaultIfEmpty(-1)
            .Max();
        var next = Math.Max(end, bareEnd);
        return next >= 0 && parameter?.Type == ParameterType.Token && FixedCodeMatches(parameter, position).Any(m => m.To >= next)
            ? (-1, false)
            : (next, bareEnd > end);
    }

    // "patients named Smith or patient for practitioner 5": the word before a clause is a resource. Before "with" the
    // clause can be about another noun, as in "title Consent or Contract with status active", so there it is one only when
    // an open noun has that type. "nor" does not start a clause: it goes on with the list.
    private bool IsDescribed(Draft draft, string type, int next)
    {
        var start = SkipClauseOpening(next);
        return IsWord(start, "with") ? OpenNouns(draft).Any(n => n.Types.Contains(type))
            : start < _tokens.Count && !_tokens[start].Quoted && !IsWord(start, "nor") && Vocabulary.IsClauseStart(_tokens[start].Text);
    }

    // The position after the brackets and "either" that can be before a clause. A value has neither before it.
    private int SkipClauseOpening(int position)
    {
        while (IsWord(position, "(") || IsWord(position, "either"))
        {
            position++;
        }

        return position;
    }

    // True when the list is of a parameter that can have any word as a value, so the name of a type in quotes is one.
    private static bool TakesAnyWord(ListState list) =>
        list is { TakesValues: true, Reader: { LinkType: null, Parameter: { Type: ParameterType.String or ParameterType.Uri or ParameterType.Token } parameter } }
        && !HasFixedCodes(parameter);

    // The value, with a warning when it is a type word that is not read as a noun before "with" or a bracket (R180), or
    // before a comma and a clause (R183). A fixed code has none, and neither has a word after a modifier or a code system.
    private ValueParse TypeAsValue(Draft draft, ListState list, int from, ValueParse value)
    {
        var to = value.To;
        if (value.From != from || value.Next != to || !(IsWord(to, "with") || SkipClauseOpening(to) > to || ClauseAfterComma(draft, to)) || HasFixedCodes(list.Reader.Parameter)
            || !_vocabulary.Resources.Match(_tokens, from).Any(m => m.Next == to))
        {
            return value;
        }

        return value with
        {
            Notes =
            [
                .. value.Notes,
                Message(
                    Severity.Warning,
                    MessageCodes.TypeUsedAsValue,
                    $"\"{Original(from, to)}\" is read as a value here, although it is also a type of record. If it is a value, put it in quotes.",
                    from,
                    to,
                    [Quote(from, to)]),
            ],
        };
    }

    // True at a comma with a clause after it, and not another value of the list.
    private bool ClauseAfterComma(Draft draft, int position)
    {
        if (!IsWord(position, ",") || Connector(position) is not { } next || next == _tokens.Count || _tokens[next].Quoted)
        {
            return false;
        }

        // ", (active or born after 1980)"
        if (SkipClauseOpening(next) > next)
        {
            return true;
        }

        // A parameter name or a number with nothing of its own after it is another value. After a comma, a name is of the
        // subject or of the noun of the bracket.
        bool GoesOn(int end) => end < _tokens.Count && !IsWord(end, ",") && !IsWord(end, "or") && !IsWord(end, "and");
        return (Vocabulary.IsClauseStart(_tokens[next].Text) && !IsWord(next, "nor"))
            || NamesOf(Floor(draft), next).Any(n => GoesOn(n.Next))
            || (IsNumberWord(next) && GoesOn(next + 1));
    }

    // True for a modifier word that can start a value of the list: under, below and above only on a code, uri or
    // reference, where they are not comparisons.
    private bool UsableInList(ModifierWord word, ListState list) =>
        word.Kind is not (ModifierKind.Below or ModifierKind.Above)
        || (!_valueGroups.ContainsKey(list.Reader.Parameter)
            && list.Reader.Parameter.Type is ParameterType.Token or ParameterType.Uri or ParameterType.Reference);

    // A value after "or" with a modifier word: one more value when the list has the same modifier, else a condition
    // of its own joined with "or".
    private void ModifiedItem(Draft draft, ListState list, int joinerAt, int itemStart, ModifierWord word, int next, ListNeeds needs, List<(Draft Draft, int Next)> results)
    {
        if (next == _tokens.Count)
        {
            Fail(next, Specific, Error(
                MessageCodes.MissingValue,
                $"\"{Original(itemStart, next)}\" is a keyword here, so it is not read as a value. To search for it, put it in quotes.",
                itemStart,
                next,
                [Quote(itemStart, next)]));
            return;
        }

        // "code X or starting with Y": not allowed, as in "code starting with Y".
        if (LeadProblem(list.Reader.Parameter, false, new Lead(next, false, -1, ListNeeds.None, word, itemStart, next, -1)))
        {
            return;
        }

        var reader = list.Reader with { Negated = false, Modifier = word.Modifier };
        foreach (var value in ReadItem(draft, reader, next))
        {
            if (word.Modifier == list.Reader.Modifier && !list.Reader.Negated)
            {
                AddItem(draft, list, joinerAt, itemStart, value, needs, results);
                continue;
            }

            // "SNOMED 123 or under 456": both codes are of the system that was named once.
            var flushed = Flush(draft);
            var code = value.Code ?? NamedCode(list);
            foreach (var (item, basis, shared, notes) in ShareAfterOr(flushed, list, next, value))
            {
                var read = WithValueWarning(Criterion(basis, code, item with { Modifier = word.Modifier, Head = next }, itemStart, -1, -1, reader), code, item);
                results.Add((Join(joinerAt, WithShared(read, shared, notes), needs), value.Next));
            }
        }
    }

    // A comparison, an age word or a day, which a clause after "or" starts with no name.
    private bool StartsUnnamed(int position) =>
        PhraseMatches(position).Count > 0 || AgeOnlyWords.Match(_tokens, position).Any()
        || DayWords.Any(d => IsWord(position, d)) || DateWords.UnclearPeriod(_tokens, position) is not null;

    // One more value of the list, with the parts that the values before it named once (R43).
    private void AddItem(Draft draft, ListState list, int joinerAt, int itemStart, ValueParse value, ListNeeds needs, List<(Draft Draft, int Next)> results)
    {
        var code = value.Code ?? NamedCode(list);
        var parameter = ListParameter(draft, list, code);
        value = value with { Modifier = list.Reader.Modifier };

        // "after 1980 or 1950": is 1950 a year or after 1950?
        if (list.Compared is { } compared && value.From == itemStart && PrefixOf(value.Value) is null && value.Second is null
            && parameter.Type is ParameterType.Date or ParameterType.Number or ParameterType.Quantity)
        {
            var suggestion = $"{compared} {Original(itemStart, itemStart + 1)}";
            Fail(value.Next, Decisive, Error(
                MessageCodes.BadValue,
                $"\"{Original(itemStart, itemStart + 1)}\" has no comparison, after a value with \"{compared}\". Say the comparison for each value, such as \"{suggestion}\".",
                itemStart,
                itemStart + 1,
                [suggestion]));
            return;
        }

        // A range, or a value of another parameter, cannot be one value of the list.
        if (list.Range || value.Second is not null || code != list.Code)
        {
            OtherItem(draft, list, joinerAt, itemStart, value, code, needs, results);
            return;
        }

        if (list.UnitlessBefore && value.Value is QuantityValue { Unit: not null })
        {
            UnitForEach(value);
            return;
        }

        var next = list with
        {
            Values = list.Values + 1,
            End = value.Next,
            Needs = needs,
            Compared = !list.Reader.Negated && PrefixOf(value.Value) is not null && itemStart < value.From ? Original(itemStart, value.From) : null,
        };
        foreach (var (item, basis, shared, notes) in Share(draft, list, itemStart, value, next))
        {
            Draft result;
            if (list.Reader.Negated)
            {
                if (Negate(item, parameter, itemStart) is not { } negative)
                {
                    continue;
                }

                result = Criterion(basis, code, negative, itemStart, -1, -1, list.Reader) with
                {
                    List = shared with { Criteria = list.Criteria + 1, Values = list.Values + 1 },
                };
            }
            else
            {
                result = Merge(basis, item.Value, _tokens[item.Next - 1].End, _tokens[item.To - 1].End) with
                {
                    OpenValue = item.Open ? item.Next - 1 : -1,
                    DateOrder = item.Order == DateOrder.Unknown ? basis.DateOrder : item.Order,
                    List = shared,
                };
                foreach (var note in item.Notes)
                {
                    result = result.Add(note);
                }
            }

            foreach (var note in notes)
            {
                result = result.Add(note);
            }

            results.Add((WithValueWarning(result, code, item), item.Next));
        }
    }

    // The draft with the warning that a value of a list is a word used as a code, or as an id, or one about the text of a
    // value unless the list has had it.
    private Draft WithValueWarning(Draft draft, string code, ValueParse value) => value.Warning switch
    {
        ValueWarning.None => draft,
        ValueWarning.WordAsText => draft.MessagesInOrder().Any(m => m.Code == MessageCodes.ValueAsText)
            ? draft
            : draft.Add(WordAsText(code[..code.LastIndexOf('-')], value.From, value.To, [])),
        _ => draft.Add(Message(
            Severity.Warning,
            value.Warning == ValueWarning.WordAsCode ? MessageCodes.WordUsedAsCode : MessageCodes.WordUsedAsId,
            value.Warning == ValueWarning.WordAsCode
                ? $"\"{_tokens[value.From].Text}\" is used as a code of {code}. A code is not a word: give the code, such as LOINC 1234-5, or search the text of the code."
                : $"\"{_tokens[value.From].Text}\" is read as the id of a resource, not as its name.",
            value.From,
            value.To)),
    };

    // The code that the values of the list are given to, unless a value has its own.
    private static string NamedCode(ListState list) => list.Reader.LinkType is null ? list.Reader.Parameter.Code : list.Code;

    // The parameter of a value of the list. The ids after a type, as in "for patient 23", are values of the link.
    private ParameterDefinition ListParameter(Draft draft, ListState list, string code) =>
        list.Reader.LinkType is null ? FindParameter(draft, code) ?? list.Reader.Parameter : list.Reader.Parameter;

    // The parts that a value takes from the values before it, or gives to them: a code system, "without a system", a
    // resource type and a unit. Each reading is the value, the draft it adds to, the list after it and its notes. A
    // part written in a value is not shared (R99); a choice that the text leaves open is one choice for the list
    // (R100, R101).
    private List<(ValueParse Value, Draft Draft, ListState List, List<Message> Notes)> Share(Draft draft, ListState list, int itemStart, ValueParse value, ListState next)
    {
        var plainValue = value.From == itemStart;
        var notes = new List<Message>();

        // An id of a linked resource, or one with the type that the link names, shares only that type.
        if (list.Reader is { LinkType: { } linked, LinkIds: not LinkIds.Reference })
        {
            if (plainValue && !_tokens[value.From].Text.Contains('/', StringComparison.Ordinal))
            {
                notes.Add(TypeNote(value, linked));
            }

            return [(value, draft, next, notes)];
        }

        switch (value.Value)
        {
            case TokenValue { System: null, Code: not null } token when plainValue && list.System is { } system:
                value = value with { Value = token with { System = system.Url } };
                notes.Add(Message(
                    Severity.Note,
                    MessageCodes.SystemShared,
                    $"\"{Original(value.From, value.To)}\" is read as a {system.Name} code, with the system named before it.",
                    value.From,
                    value.To));
                break;
            case TokenValue { System: null, Code: not null } when plainValue && list.Written:
                next = next with { NotShared = (list.NotShared?.From ?? value.From, value.To) };
                break;
            case TokenValue { System: "" } when value.Next == value.To:
                // "|2" is written with an empty system, its own (R99).
                if (list.NotShared is { } empty)
                {
                    notes.Add(NotSharedNote(empty));
                }

                next = next with { System = null, Written = true, NotShared = null };
                break;
            case TokenValue { System: { Length: > 0 } url }:
                // A system ends the codes that had none after a written one.
                if (list.NotShared is { } run)
                {
                    notes.Add(NotSharedNote(run));
                }

                next = itemStart < value.From
                    ? next with { System = new CodeSystemName(url, Original(itemStart, value.From)), Written = false, NotShared = null }
                    : next with { System = null, Written = true, NotShared = null };
                break;
            case ReferenceValue { Type: null } reference when plainValue && list.Type is { } type:
                value = value with { Value = reference with { Type = type } };
                notes.Add(TypeNote(value, type));
                break;
            case ReferenceValue { Type: null } when plainValue && list.Reader.LinkType is { } link:
                notes.Add(TypeNote(value, link));
                break;
            case ReferenceValue { Type: null } when plainValue && list.Earlier.HasFlag(Parts.Type):
                next = next with { TypeNotShared = (list.TypeNotShared?.From ?? value.From, value.To) };
                break;
            case ReferenceValue { Type: { } own }:
                next = next with { Type = own };
                break;
        }

        next = next with { Had = next.Had | PartsOf(value.Value) };
        var readings = new List<(ValueParse Value, Draft Draft, ListState List, List<Message> Notes)> { (value, draft, next, notes) };
        readings = [.. readings.SelectMany(r => ShareUnit(list, r.Value, r.Draft, r.List, r.Notes))];
        return [.. readings.SelectMany(r => ShareNoSystem(list, plainValue, r.Value, r.Draft, r.List, r.Notes))];
    }

    // A number with no unit joins the run since the last unit. A unit ends the run: the run takes it when there was
    // no unit before the run or the same one; between two different units it takes either, both readings (R100).
    private List<(ValueParse Value, Draft Draft, ListState List, List<Message> Notes)> ShareUnit(
        ListState list, ValueParse value, Draft draft, ListState next, List<Message> notes)
    {
        switch (value.Value)
        {
            case QuantityValue { Unit: null, System: null } when value.Second is null:
                var run = list.Unitless ?? new UnitRun(list.Values, value.From, value.To);
                return [(value, draft, next with { Unitless = run with { To = value.To } }, notes)];
            case QuantityValue { Unit: not null } after:
                next = next with { Unit = after, Unitless = null };
                if (list.Unitless is not { } before)
                {
                    return [(value, draft, next, notes)];
                }

                if (list.Unit is not { } earlier || (earlier.System == after.System && earlier.Unit == after.Unit))
                {
                    var text = list.Unit is null ? "given after it" : "given before and after it";
                    return [(value, GiveUnit(draft, list, before, after), next, [.. notes, UnitRunNote(before, after, text)])];
                }

                return
                [
                    (value, GiveUnit(draft, list, before, earlier), next, [.. notes, UnitRunNote(before, earlier, "given before it")]),
                    (value, GiveUnit(draft, list, before, after), next, [.. notes, UnitRunNote(before, after, "given after it")]),
                ];
            default:
                return [(value, draft, next, notes)];
        }
    }

    // "without a system" covers every code of the list with no system, or only its own: one choice for the list (R101).
    private static List<(ValueParse Value, Draft Draft, ListState List, List<Message> Notes)> ShareNoSystem(
        ListState list, bool plainValue, ValueParse value, Draft draft, ListState next, List<Message> notes)
    {
        if (value.Value is TokenValue { System: "" } && value.Next > value.To)
        {
            if (list.NoSystem != NoSystemShare.None)
            {
                return [(value, draft, next, notes)];
            }

            var all = MapList(draft, list, 0, v => v is TokenValue { System: null, Code: not null } t ? t with { System = string.Empty } : v);
            return
            [
                (value, all, next with { NoSystem = NoSystemShare.Shared }, notes),
                (value, draft, next with { NoSystem = NoSystemShare.NotShared }, notes),
            ];
        }

        if (!plainValue || value.Value is not TokenValue { System: null, Code: not null } code)
        {
            return [(value, draft, next, notes)];
        }

        var without = value with { Value = code with { System = string.Empty } };
        return list.NoSystem switch
        {
            NoSystemShare.Shared => [(without, draft, next, notes)],
            NoSystemShare.Pending =>
            [
                (without, draft, next with { NoSystem = NoSystemShare.Shared }, notes),
                (value, draft, next with { NoSystem = NoSystemShare.NotShared }, notes),
            ],
            _ => [(value, draft, next, notes)],
        };
    }

    // The parts that a value has.
    private static Parts PartsOf(SearchValue value) => value switch
    {
        TokenValue { System.Length: > 0 } => Parts.System,
        QuantityValue { Unit: not null } => Parts.Unit,
        ReferenceValue { Type: not null } => Parts.Type,
        _ => Parts.None,
    };

    // The draft with the unit given to the run of numbers.
    private static Draft GiveUnit(Draft draft, ListState list, UnitRun run, QuantityValue unit) =>
        MapList(draft, list, run.Index, v => v is QuantityValue { Unit: null, System: null } n ? n with { System = unit.System, Unit = unit.Unit } : v);

    private Message UnitRunNote(UnitRun run, QuantityValue unit, string where) =>
        Message(
            Severity.Note,
            MessageCodes.UnitShared,
            $"\"{Original(run.From, run.To)}\" is read with the unit {unit.Unit}, {where}.",
            run.From,
            run.To);

    private Message UnitNotShared(UnitRun run) =>
        Message(
            Severity.Note,
            MessageCodes.UnitNotShared,
            $"\"{Original(run.From, run.To)}\" is read with no unit: a unit is not shared across a name that is said again. Give the unit for each number, or name the parameter once.",
            run.From,
            run.To);

    private Message NotSharedNote((int From, int To) run) =>
        Message(
            Severity.Note,
            MessageCodes.SystemNotShared,
            $"\"{Original(run.From, run.To)}\" is read with no code system: a system written in a value, or given before the name is said again, is not shared. To give a code a system, write it for each code, or name it once, as in \"LOINC 1234-5 or 5678-9\".",
            run.From,
            run.To);

    // The draft and list with what the list left open settled before it closes or another clause joins it: numbers
    // with no unit after a unit take that unit, and codes, numbers and ids that did not take a part of an earlier group
    // get their note (R108).
    private (Draft Draft, ListState List) Settle(Draft draft, ListState list)
    {
        if (list.Unitless is { } run && list.Unit is { } unit)
        {
            draft = GiveUnit(draft, list, run, unit).Add(UnitRunNote(run, unit, "given before it"));
            list = list with { Unitless = null };
        }
        else if (list.Unitless is { } numbers && list.Earlier.HasFlag(Parts.Unit))
        {
            draft = draft.Add(UnitNotShared(numbers));
            list = list with { Unitless = null };
        }

        if (list.NotShared is { } codes)
        {
            draft = draft.Add(NotSharedNote(codes));
            list = list with { NotShared = null };
        }

        if (list.TypeNotShared is { } ids)
        {
            draft = draft.Add(Message(
                Severity.Note,
                MessageCodes.TypeNotShared,
                $"\"{Original(ids.From, ids.To)}\" is read as an id with no type: a type is not shared across a name that is said again. Give the type for each id, as in Group/6.",
                ids.From,
                ids.To));
            list = list with { TypeNotShared = null };
        }

        return (draft, list);
    }

    private Message TypeNote(ValueParse value, string type) =>
        Message(
            Severity.Note,
            MessageCodes.TypeShared,
            $"\"{Original(value.From, value.To)}\" is read as the id of {ResourceNames.Article(type)} {type}, with the type named before it.",
            value.From,
            value.To);

    // "and" and a bare value: "language FR and NL" is FR or NL, or both? (R44)
    private void AndValue(Draft draft, int connectorAt, int next)
    {
        var list = draft.List!;
        var token = _tokens[next];
        if (!list.TakesValues || token.IsPunctuation
            || (!token.Quoted && (Vocabulary.IsReserved(token.Text) || Vocabulary.IsClauseStart(token.Text)))
            || OpenNouns(draft).Any(n => NamesOf(n, next).Count > 0) || StartsUnnamed(next)
            || _vocabulary.Resources.Match(_tokens, next).Any())
        {
            return;
        }

        // Only a value that ends the clause: in "and gendr male" the word is more likely a misspelt name, so what is
        // wrong with it as a value does not matter.
        var failure = _failure;
        var values = ReadItem(draft, list.Reader with { Negated = false }, next).Where(v => EndsClause(v.Next)).ToList();
        if (values.Count == 0 && !EndsClause(next + 1))
        {
            _failure = failure;
        }

        foreach (var value in values)
        {
            var before = Original(list.HeadFrom, connectorAt);
            var head = list.HeadTo > list.HeadFrom ? Original(list.HeadFrom, list.HeadTo) + " " : string.Empty;
            var item = Original(next, value.To);
            Fail(value.Next, Decisive, Error(
                MessageCodes.AndOrUnclear,
                $"It is not clear whether \"{item}\" is another value that can match, or a second condition that must also match. Write \"or\" for either value, or the name again for both.",
                list.HeadFrom,
                value.To,
                [$"{before} or {item}", $"{before} and {head}{item}"]));
            return;
        }
    }

    // True at the end of the text, or at a word that ends a clause: a connector, a keyword or a word that starts a
    // clause.
    private bool EndsClause(int position) =>
        position == _tokens.Count || _tokens[position].IsPunctuation
        || (!_tokens[position].Quoted && (Vocabulary.IsReserved(_tokens[position].Text) || Vocabulary.IsClauseStart(_tokens[position].Text)));

    // "and not" and a value: a criterion of its own with :not or ne, which a negated list keeps as one of its values.
    private void AndNot(Draft draft, int notAt, List<(Draft Draft, int Next)> results)
    {
        var list = draft.List!;
        if (!list.TakesValues)
        {
            return;
        }

        if (notAt + 1 == _tokens.Count)
        {
            Fail(notAt + 1, Specific, Error(MessageCodes.MissingValue, "Give a value after \"not\".", notAt, notAt + 1));
            return;
        }

        if (list.Reader.Modifier is not null)
        {
            Fail(notAt + 1, Specific, Error(MessageCodes.ModifierNotAllowed, "\"not\" cannot be used with a modifier such as \"exactly\" or \"text\".", notAt, notAt + 1));
            return;
        }

        // "code X and not observations with code Y": a noun is not a value (R150).
        if (NounEnd(draft, list, notAt + 1) is { End: >= 0 and var nounEnd })
        {
            // "not" and a word of the text can be used together only on a code.
            var canBeValue = list.Reader.Parameter.Type == ParameterType.Token && TakesAnyWord(list);
            Fail(nounEnd, Decisive, Error(
                MessageCodes.UnknownWord,
                $"\"{Original(notAt + 1, nounEnd)}\" names a resource, so it is not read as a value.{(canBeValue ? " If it is one, put it in quotes." : string.Empty)}",
                notAt + 1,
                nounEnd,
                canBeValue ? [Quote(notAt + 1, nounEnd)] : []));
            return;
        }

        var reader = list.Reader with { Negated = false };
        if (list.Reader.Negated)
        {
            // "not male and not female": one more value of the negated list.
            foreach (var value in ReadItem(draft, reader, notAt + 1).Select(v => TypeAsValue(draft, list, notAt + 1, v)))
            {
                AddItem(draft, list, notAt, notAt + 1, value, list.Needs, results);
            }

            return;
        }

        if (Close(draft, notAt) is not { } basis)
        {
            return;
        }

        // "LOINC 1234-5 and not 5678-9": a criterion of its own, with the parts that the list named once.
        foreach (var read in ReadItem(basis, reader, notAt + 1))
        {
            var value = TypeAsValue(draft, list, notAt + 1, read);
            var code = value.Code ?? NamedCode(list);
            // The list was settled when it closed.
            var open = list with { Unitless = null, NotShared = null };
            foreach (var (item, variant, shared, notes) in Share(basis, open, notAt + 1, value, open with { Values = list.Values + 1 }))
            {
                if (Negate(item, ListParameter(basis, list, code), notAt) is not { } negative)
                {
                    continue;
                }

                var result = WithValueWarning(Criterion(variant, code, negative, notAt, -1, -1, list.Reader with { Negated = true }), code, item);
                results.Add((WithShared(result, shared, notes), negative.Next));
            }
        }
    }

    // True when a clause after "or" says the condition of the list again: one value of the same parameter of the same noun with
    // the same modifier, on a list that is not negated and has no range (R42). "for observation 5 or for observation 6" names
    // two nouns, but asks for one of either id.
    private static bool SaysAgain(Draft basis, ListState list, Draft read) =>
        !list.Reader.Negated && !list.Range && list.TakesValues
        && read.Criteria is { } criteria && ReferenceEquals(criteria.Tail, basis.Criteria)
        && read.List is { Reader.Negated: false, Range: false, Needs: ListNeeds.None, TakesValues: true }
        && criteria.Head.Criterion is ParameterCriterion { Values.Count: 1 } criterion
        && criterion.Code == list.Code && criterion.Modifier == list.Reader.Modifier
        && basis.Criteria is { Head: { Criterion: ParameterCriterion before } head } && criterion.Steps.Equals(before.Steps)
        && (ReferenceEquals(criteria.Head.Noun, head.Noun) || (list.Reader.LinkType is not null && read.List.Reader.LinkType is not null));

    // The clause that says the condition of the list again. It shares nothing with the values before it (R108), and the notes
    // say so for a part that one of them has and the other has not.
    private Draft SaidAgain(ListState list, Draft read)
    {
        var own = read.List!;
        if (own.Had.HasFlag(Parts.Unit) && list is { Unitless: { } numbers, Unit: null } && !list.Earlier.HasFlag(Parts.Unit))
        {
            read = read.Add(UnitNotShared(numbers));
        }

        var value = ((ParameterCriterion)read.Criteria!.Head.Criterion).Values[0];
        var earlier = list.Earlier | list.Had;
        var noSystem = earlier.HasFlag(Parts.System) && value is TokenValue { System: null, Code: not null };
        var noType = earlier.HasFlag(Parts.Type) && value is ReferenceValue { Type: null } && own.Reader.LinkType is null;
        return read with
        {
            List = own with
            {
                Earlier = earlier,
                Written = own.Written || noSystem,
                NotShared = noSystem ? (own.HeadTo, own.End) : null,
                TypeNotShared = noType ? (own.HeadTo, own.End) : null,
            },
        };
    }

    // The draft with one more value on its newest criterion, which ends at the given character positions.
    private static Draft Merge(Draft draft, SearchValue value, int end, int valueEnd)
    {
        var head = draft.Criteria!.Head;
        var criterion = (ParameterCriterion)head.Criterion;
        var merged = head with
        {
            Criterion = criterion with { Values = [.. criterion.Values, value] },
            Length = end - head.Start,
            ValueLength = valueEnd - head.ValueStart,
        };
        return draft with { Criteria = new Chain<ParsedCriterion>(merged, draft.Criteria.Tail) };
    }

    // The draft with each value of the list's criteria mapped, from the value with the given index (oldest first);
    // the same draft when none changed.
    private static Draft MapList(Draft draft, ListState list, int from, Func<SearchValue, SearchValue> map)
    {
        var taken = new List<ParsedCriterion>();
        var node = draft.Criteria;
        for (var i = 0; i < list.Criteria; i++)
        {
            if (node is null)
            {
                return draft;
            }

            taken.Add(node.Head);
            node = node.Tail;
        }

        var changed = false;
        var index = 0;
        for (var i = taken.Count - 1; i >= 0; i--)
        {
            var parsed = taken[i];
            if (parsed.Criterion is ParameterCriterion criterion)
            {
                var values = new ValueList<SearchValue>([.. criterion.Values.Select(v => index++ >= from ? map(v) : v)]);
                if (!values.SequenceEqual(criterion.Values))
                {
                    changed = true;
                    parsed = parsed with { Criterion = criterion with { Values = values } };
                }
            }

            node = new Chain<ParsedCriterion>(parsed, node);
        }

        return changed ? draft with { Criteria = node } : draft;
    }

    /// <summary>
    /// The draft with its list closed before another clause, or null when the list still needs <c>or</c> or
    /// <c>nor</c>, after recording why.
    /// </summary>
    private Draft? Close(Draft draft, int position)
    {
        if (draft.List is not { } list)
        {
            return draft;
        }

        if (list.Needs != ListNeeds.None)
        {
            Fail(position, position == _tokens.Count ? Decisive : General, Error(
                MessageCodes.AndOrUnclear,
                list.Needs == ListNeeds.Or
                    ? "Write \"or\" before the last value for any of the values, or the name again before each value for all of them."
                    : "Write \"nor\" before the last value after \"neither\".",
                list.HeadFrom,
                list.End));
            return null;
        }

        return Flush(draft);
    }

    // The draft with its list closed: the warning for a clause that is not about the noun before it is given, the note for
    // "not" on a token is kept for the end, and a comparison with no name after a list of several values cannot repeat it.
    private Draft Flush(Draft draft)
    {
        if (draft.List is not { } list)
        {
            return draft;
        }

        (draft, list) = Settle(draft, list);
        var result = draft with { List = null };
        if (list.Outer is { } outer)
        {
            result = result.Add(OfOuter(outer, list.ClauseStart, list.End));
        }

        var parameter = FindParameter(draft, list.Code);
        if (list.Reader.Negated && parameter is { Type: ParameterType.Token })
        {
            var name = list.NameFrom >= 0 && !_valueGroups.ContainsKey(list.Reader.Parameter) ? Original(list.NameFrom, list.NameTo) : list.Code;
            result = result with { NotNotes = new Chain<NotNote>(new NotNote(list.ClauseStart, list.End, name, list.Code, draft.Noun), draft.NotNotes) };
        }

        if (list.Values > 1 && parameter is { Type: ParameterType.Date or ParameterType.Number or ParameterType.Quantity })
        {
            result = result with { LastComparison = new LastComparison(parameter, list.Reader.IsAge, null, null, []) { AfterOrList = true } };
        }

        return result;
    }

    // True for a criterion that only a resource with a value of the parameter can match.
    private static bool NeedsAValue(ParameterCriterion criterion) => criterion.Modifier switch
    {
        Modifier.Missing => criterion.Values is [BooleanValue { Value: false }],
        Modifier.Not or Modifier.NotIn => false,
        _ => true,
    };

    private static Prefix? PrefixOf(SearchValue value) => value switch
    {
        OrderedValue ordered => ordered.Prefix,
        QuantityValue quantity => quantity.Prefix,
        _ => null,
    };

    /// <summary>The list that a value starts, or null when the parameter is not known.</summary>
    private ListState? NewList(Draft draft, string named, string code, ValueParse value, int clauseStart, int nameFrom, int nameTo, ItemReader? reader)
    {
        var parameter = reader?.Parameter ?? FindParameter(draft, named) ?? ValueGroup(draft, named);
        if (parameter is null)
        {
            return null;
        }

        reader ??= new ItemReader(parameter, value.Negated ? null : value.Modifier, value.Negated) { IsAge = value.IsAge };
        var headTo = value.Head >= 0 ? value.Head : value.From;
        var list = new ListState(reader, code, clauseStart, nameFrom >= 0 ? nameFrom : clauseStart, headTo, nameFrom, nameTo)
        {
            Start = Chain<ParsedCriterion>.CountOf(draft.Criteria),
            Criteria = value.Second is null ? 1 : 2,
            End = value.Next,
            Needs = value.Needs,
            Range = value.Second is not null,
            Compared = !value.Negated && PrefixOf(value.Value) is not null && headTo < value.From ? Original(headTo, value.From) : null,
        };
        list = list with { Had = PartsOf(value.Value) };
        return value.Value switch
        {
            TokenValue { System: "" } when value.Next > value.To => list with { NoSystem = NoSystemShare.Pending },
            TokenValue { System: { } system } when headTo < value.From => list with { System = new CodeSystemName(system, Original(headTo, value.From)) },
            TokenValue { System: not null } => list with { Written = true },
            ReferenceValue { Type: { } type } => list with { Type = type },
            QuantityValue { Unit: not null } quantity => list with { Unit = quantity },
            QuantityValue { System: null } when value.Second is null => list with { Unitless = new UnitRun(0, value.From, value.To) },
            _ => list,
        };
    }
}
