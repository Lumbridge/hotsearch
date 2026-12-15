using System.Globalization;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>What a comparison phrase does.</summary>
internal enum CompareKind
{
    /// <summary>Gives its prefix to the value, such as <c>over</c>.</summary>
    Prefix,

    /// <summary><c>on</c> or <c>in</c> before a date: no prefix, and only on a date.</summary>
    OnDate,

    /// <summary><c>between A and B</c>.</summary>
    Between,

    /// <summary><c>from A</c>, or <c>from A to B</c>.</summary>
    From,
}

/// <summary>A comparison phrase, such as <c>at least</c>.</summary>
/// <param name="Prefix">The prefix it gives, or null.</param>
/// <param name="Kind">What it does.</param>
/// <param name="DateWord">True when it starts a date clause with no parameter name, such as <c>after 2020</c>.</param>
/// <param name="AgeWord">True when it works on an age, such as <c>aged over 60</c>.</param>
internal sealed record CompareWord(Prefix? Prefix, CompareKind Kind, bool DateWord, bool AgeWord);

/// <summary>How a comparison is read.</summary>
/// <param name="NeedPhrase">True when the value must start with a comparison phrase.</param>
/// <param name="DateWordsOnly">True when only the phrases of <see cref="CompareWord.DateWord"/> count.</param>
/// <param name="NotBareNumber">True when a number alone, such as 1980, is not a date: it is a quantity.</param>
/// <param name="Quiet">
/// True for a clause with no parameter name, where <c>on</c> or <c>in</c> with no date after it can start a clause of
/// another kind, such as <c>in list 42</c>: then nothing is recorded, so only the general failure remains.
/// </param>
internal readonly record struct ReadMode(bool NeedPhrase = false, bool DateWordsOnly = false, bool NotBareNumber = false, bool Quiet = false);

/// <summary>One number, date or quantity of a comparison, with no prefix yet.</summary>
internal readonly record struct Operand(SearchValue Value, int From, int Next, bool Open, DateOrder Order, Message? Note);

// Comparison clauses and phrases: values of number, date and quantity parameters ("over 5.4 mg", "between 4 and 6",
// "after 01/02/1980", "in the last 7 days"), "born ...", and a comparison with no parameter name, which repeats the
// last one or uses the type's date. Ages are in EnglishParser.Ages.cs, the numbers, dates and quantities themselves in
// EnglishParser.Operands.cs, and "value" in EnglishParser.ValueGroups.cs.
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<CompareWord> CompareWords = new(
    [
        ("after", new CompareWord(Prefix.Gt, CompareKind.Prefix, true, false)),
        ("before", new CompareWord(Prefix.Lt, CompareKind.Prefix, true, false)),
        ("since", new CompareWord(Prefix.Ge, CompareKind.Prefix, true, false)),
        ("on or after", new CompareWord(Prefix.Ge, CompareKind.Prefix, true, false)),
        ("from", new CompareWord(Prefix.Ge, CompareKind.From, true, false)),
        ("up to", new CompareWord(Prefix.Le, CompareKind.Prefix, true, false)),
        ("until", new CompareWord(Prefix.Le, CompareKind.Prefix, true, false)),
        ("on or before", new CompareWord(Prefix.Le, CompareKind.Prefix, true, false)),
        ("on", new CompareWord(null, CompareKind.OnDate, true, false)),
        ("in", new CompareWord(null, CompareKind.OnDate, true, false)),
        ("about", new CompareWord(Prefix.Ap, CompareKind.Prefix, true, false)),
        ("around", new CompareWord(Prefix.Ap, CompareKind.Prefix, true, false)),
        ("approximately", new CompareWord(Prefix.Ap, CompareKind.Prefix, true, false)),
        ("starting after", new CompareWord(Prefix.Sa, CompareKind.Prefix, true, false)),
        ("ending before", new CompareWord(Prefix.Eb, CompareKind.Prefix, true, false)),
        ("between", new CompareWord(null, CompareKind.Between, true, true)),
        ("over", new CompareWord(Prefix.Gt, CompareKind.Prefix, false, true)),
        ("more than", new CompareWord(Prefix.Gt, CompareKind.Prefix, false, true)),
        ("greater than", new CompareWord(Prefix.Gt, CompareKind.Prefix, false, true)),
        (">", new CompareWord(Prefix.Gt, CompareKind.Prefix, false, true)),
        ("under", new CompareWord(Prefix.Lt, CompareKind.Prefix, false, true)),
        ("less than", new CompareWord(Prefix.Lt, CompareKind.Prefix, false, true)),
        ("<", new CompareWord(Prefix.Lt, CompareKind.Prefix, false, true)),
        ("at least", new CompareWord(Prefix.Ge, CompareKind.Prefix, false, true)),
        (">=", new CompareWord(Prefix.Ge, CompareKind.Prefix, false, true)),
        ("at most", new CompareWord(Prefix.Le, CompareKind.Prefix, false, true)),
        ("<=", new CompareWord(Prefix.Le, CompareKind.Prefix, false, true)),
    ]);

    // A symbol joined to the number, such as >5. The longer symbols first.
    private static readonly (string Symbol, CompareWord Word)[] JoinedSymbols =
    [
        (">=", new CompareWord(Prefix.Ge, CompareKind.Prefix, false, true)),
        ("<=", new CompareWord(Prefix.Le, CompareKind.Prefix, false, true)),
        (">", new CompareWord(Prefix.Gt, CompareKind.Prefix, false, true)),
        ("<", new CompareWord(Prefix.Lt, CompareKind.Prefix, false, true)),
    ];

    // After the value: "60 or over".
    private static readonly PhraseTable<Prefix> AfterWords =
        new([("or over", Prefix.Ge), ("or more", Prefix.Ge), ("or under", Prefix.Le), ("or less", Prefix.Le)]);

    private List<(Draft Draft, int Next)> ComparisonClause(Draft draft, int position, bool afterConnector)
    {
        if (IsWord(position, "born"))
        {
            return Born(draft, position);
        }

        return IsWord(position, "aged") ? Aged(draft, position) : Unnamed(draft, position);
    }

    // "born after 1980": the birth date.
    private List<(Draft Draft, int Next)> Born(Draft draft, int position)
    {
        if (BirthDate(draft, position) is not { } parameter)
        {
            return [];
        }

        if (position + 1 == _tokens.Count)
        {
            Fail(position + 1, Specific, Error(MessageCodes.MissingValue, "Give a date after born, such as \"born after 1980\".", position, position + 1));
            return [];
        }

        return
        [
            .. ComparisonValues(draft, parameter, position + 1, new ReadMode())
                .Select(v => (Criterion(draft, parameter.Code, v, position, position, position + 1), v.Next)),
        ];
    }

    private ParameterDefinition? BirthDate(Draft draft, int position)
    {
        if (FindParameter(draft, "birthdate") is { Type: ParameterType.Date } parameter)
        {
            return parameter;
        }

        Fail(position, Specific, Error(
            MessageCodes.UnknownParameter,
            $"{string.Join(" and ", draft.Types)} has no birth date, so \"{_tokens[position].Text}\" cannot be read.",
            position,
            position + 1));
        return null;
    }

    // A comparison with no parameter name: it repeats the comparison just before it when the value fits, else a date
    // word uses the type's date.
    private List<(Draft Draft, int Next)> Unnamed(Draft draft, int position)
    {
        var words = PhraseMatches(position);
        var unclear = DateWords.UnclearPeriod(_tokens, position) is not null;
        if (words.Count == 0 && !unclear)
        {
            return [];
        }

        var results = new List<(Draft Draft, int Next)>();
        if (draft.LastComparison is { } last)
        {
            // After an age, a comparison that is not an age repeats the birth date as a date: "aged over 18 and in
            // the last 2 years".
            // After "value", the repeat is "value" again, so its shape chooses: "value over 5 and under 10".
            var values = last.IsAge ? AgeValues(position, true) : [];
            if (values.Count == 0 && last.Group is { } group && words.Count > 0)
            {
                values = ValueGroupValues(draft, _valueGroups[group], position, quiet: true);
            }
            else if (values.Count == 0)
            {
                values = ComparisonValues(draft, last.Parameter, position, new ReadMode(NeedPhrase: true, Quiet: true));
                last = last with { IsAge = false };
            }

            foreach (var value in values)
            {
                results.Add((Repeat(draft, last, value, position), value.Next));

                // "over 5 mg and under 10": 10 can be any unit, as written, or mg, as in "between 4 and 6 mg".
                if (last.Unit is { } unit && WithUnit(value, unit) is { } withUnit)
                {
                    results.Add((Repeat(draft, last, withUnit, position), value.Next));
                }
            }
        }

        var onDateOnly = words.Count > 0 && words.All(w => w.Word.Kind == CompareKind.OnDate);
        if (!unclear && !words.Any(w => w.Word.DateWord))
        {
            if (draft.LastComparison is null)
            {
                Fail(position, Specific, Error(
                    MessageCodes.UnknownParameter,
                    "Name what to compare, such as \"aged over 60\" or \"with value over 5\".",
                    position,
                    words.Max(w => w.Joined is null ? w.Next : w.Next + 1)));
            }

            return results;
        }

        // A repeat of a date wins over the type's date. A repeat of a number or quantity does not: in
        // "value over 5 since 2020", 2020 can be either, and in "value over 5 since 2 Jan 2020" the date can be the
        // value's or the type's.
        if (results.Count > 0 && draft.LastComparison!.Parameter.Type == ParameterType.Date)
        {
            return results;
        }

        var dates = DefaultDates(draft);
        if (dates.Count == 0)
        {
            if (results.Count == 0)
            {
                Fail(position, onDateOnly ? General : Specific, Error(
                    MessageCodes.UnknownParameter,
                    $"{string.Join(" and ", draft.Types)} has no date parameter. Name the parameter to compare.",
                    position,
                    position + 1));
            }

            return results;
        }

        foreach (var parameter in dates)
        {
            results.AddRange(ComparisonValues(draft, parameter, position, new ReadMode(NeedPhrase: true, DateWordsOnly: true, Quiet: true))
                .Select(v => (Criterion(draft, parameter.Code, v, position, -1, -1), v.Next)));
        }

        return results;
    }

    // The default date parameters of the draft's types.
    private List<ParameterDefinition> DefaultDates(Draft draft) =>
        draft.Types.Count == 0
            ? []
            : [.. DefaultDate.For(_vocabulary.Definitions, draft.Types[0]).Where(p => FindParameter(draft, p.Code) is not null)];

    // The draft with a repeat of the last comparison. An upper limit by today takes away the note that a period
    // such as "in the last 7 days" also matches later dates.
    private Draft Repeat(Draft draft, LastComparison last, ValueParse value, int position)
    {
        if (last.OpenNote is { } note && ReferenceEquals(draft.Messages?.Head, note) && EndsByToday(value.Value))
        {
            draft = draft with { Messages = draft.Messages!.Tail };
        }

        return Criterion(draft, last.Group?.Code ?? last.Parameter.Code, value with { IsAge = last.IsAge }, position, -1, -1);
    }

    // The value with the unit of the comparison before it, when it has no unit of its own; else null.
    private static ValueParse? WithUnit(ValueParse value, QuantityValue unit)
    {
        static SearchValue? Add(SearchValue? v, QuantityValue unit) =>
            v is QuantityValue { System: null, Unit: null } q ? q with { System = unit.System, Unit = unit.Unit } : null;

        if (Add(value.Value, unit) is not { } first)
        {
            return null;
        }

        return value with { Value = first, Second = value.Second is null ? null : Add(value.Second, unit) ?? value.Second };
    }

    private bool EndsByToday(SearchValue value) =>
        value is OrderedValue { Prefix: Prefix.Le or Prefix.Lt or Prefix.Eb } ordered
        && ordered.Literal.Length >= 10
        && DateOnly.TryParseExact(ordered.Literal[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        && date.DayNumber <= _today.DayNumber + (ordered.Prefix == Prefix.Le ? 0 : 1);

    /// <summary>
    /// The values of a number, date or quantity parameter at the position: a comparison phrase and a value, a value
    /// and <c>or over</c>, <c>between A and B</c>, <c>from A to B</c>, a period such as <c>in the last 7 days</c>,
    /// or a value alone.
    /// </summary>
    private List<ValueParse> ComparisonValues(Draft draft, ParameterDefinition parameter, int position, ReadMode mode)
    {
        var results = new List<ValueParse>();
        if (parameter.Type == ParameterType.Date)
        {
            var (period, problem) = DateWords.ReadPeriod(_tokens, position, _now);
            if (problem is not null)
            {
                Fail(position, Specific, Error(MessageCodes.BadDate, problem.Text, position, problem.To));
                return results;
            }

            if (period is not null)
            {
                results.Add(PeriodValue(period, position));
                return results;
            }

            if (DateWords.UnclearPeriod(_tokens, position) is { } unclear)
            {
                Fail(position, Specific, Error(MessageCodes.BadDate, unclear.Problem.Text, position, unclear.Problem.To, [unclear.Suggestion]));
                return results;
            }
        }

        var words = PhraseMatches(position);
        foreach (var (word, next, rest) in words)
        {
            if ((mode.DateWordsOnly && !word.DateWord) || (word.Kind == CompareKind.OnDate && parameter.Type != ParameterType.Date))
            {
                continue;
            }

            var wordMode = word.Kind == CompareKind.OnDate ? mode with { NotBareNumber = false } : mode;
            if (word.Kind is CompareKind.Between or CompareKind.From)
            {
                results.AddRange(Range(draft, parameter, next, word, wordMode));
            }

            if (word.Kind != CompareKind.Between)
            {
                results.AddRange(Operands(draft, parameter, next, rest, wordMode, word).Select(o => Single(o, word.Prefix)));
            }
        }

        if (words.Count > 0 || mode.NeedPhrase)
        {
            return results;
        }

        foreach (var operand in Operands(draft, parameter, position, null, mode, null))
        {
            var after = AfterWords.Match(_tokens, operand.Next).ToList();
            results.AddRange(after.Count == 0
                ? [Single(operand, null)]
                : after.Select(a => Single(operand, a.Value) with { Next = a.Next }));
        }

        return results;
    }

    // "between A and B" or "from A to B": two criteria, ge A and le B. A unit on one end applies to both.
    private List<ValueParse> Range(Draft draft, ParameterDefinition parameter, int position, CompareWord word, ReadMode mode)
    {
        var joiner = word.Kind == CompareKind.Between ? "and" : "to";
        var results = new List<ValueParse>();
        foreach (var low in Operands(draft, parameter, position, null, mode, word))
        {
            if (!IsWord(low.Next, joiner))
            {
                if (word.Kind == CompareKind.Between)
                {
                    Fail(low.Next, Specific, low.Next == _tokens.Count
                        ? Error(MessageCodes.Incomplete, "Give both ends, such as \"between 4 and 6\".", low.Next - 1, low.Next)
                        : Error(MessageCodes.UnknownWord, "Write \"and\" between the two ends, such as \"between 4 and 6\".", low.Next, low.Next + 1));
                }

                continue;
            }

            var inner = low.Order == DateOrder.Unknown ? draft : draft with { DateOrder = low.Order };
            foreach (var high in Operands(inner, parameter, low.Next + 1, null, mode, word))
            {
                var (a, b) = SameUnit(low.Value, high.Value);
                results.Add(new ValueParse(WithPrefix(a, Prefix.Ge), low.From, high.Next, high.Next, high.Open)
                {
                    Second = WithPrefix(b, Prefix.Le),
                    Order = low.Order == DateOrder.Unknown ? high.Order : low.Order,
                    Notes = [.. new[] { low.Note, high.Note }.OfType<Message>()],
                });
            }
        }

        return results;
    }

    // In "between 4 and 6 mg" the unit of one end is the unit of the other, or 4 would match any unit.
    private static (SearchValue Low, SearchValue High) SameUnit(SearchValue low, SearchValue high) =>
        (low, high) switch
        {
            (QuantityValue { Unit: null, System: null } a, QuantityValue { Unit: not null } b) => (a with { System = b.System, Unit = b.Unit }, b),
            (QuantityValue { Unit: not null } a, QuantityValue { Unit: null, System: null } b) => (a, b with { System = a.System, Unit = a.Unit }),
            _ => (low, high),
        };

    private static ValueParse Single(Operand operand, Prefix? prefix) =>
        new(WithPrefix(operand.Value, prefix), operand.From, operand.Next, operand.Next, operand.Open)
        {
            Order = operand.Order,
            Notes = operand.Note is null ? [] : [operand.Note],
        };

    private static SearchValue WithPrefix(SearchValue value, Prefix? prefix) => value switch
    {
        OrderedValue ordered => ordered with { Prefix = prefix },
        QuantityValue quantity => quantity with { Prefix = prefix },
        _ => value,
    };

    // "in the last 7 days": ge the start. "in the next 7 days": ge today and le the end.
    private ValueParse PeriodValue(Period period, int position)
    {
        var value = new ValueParse(new OrderedValue(Prefix.Ge, period.From), position, period.Next, period.Next, false)
        {
            Second = period.To is null ? null : new OrderedValue(Prefix.Le, period.To),
        };
        if (!period.Past)
        {
            return value;
        }

        var note = period.Hours
            ? Message(Severity.Note, MessageCodes.IncludesLaterDates, "Times after now also match, as in any search from a time.", position, period.Next)
            : Message(
                Severity.Note,
                MessageCodes.IncludesLaterDates,
                "Dates after today also match, as in any search from a date. To leave them out, add \"up to today\".",
                position,
                period.Next,
                [Original(position, period.Next) + " up to today"]);
        return value with { Notes = [note] };
    }

    // The comparison phrases at the position, with the position of the value after each, and the value when it is
    // joined to a symbol in the same token, such as >5.
    private List<(CompareWord Word, int Next, string? Joined)> PhraseMatches(int position)
    {
        var matches = CompareWords.Match(_tokens, position).Select(m => (m.Value, m.Next, (string?)null)).ToList();
        if (position < _tokens.Count && !_tokens[position].Quoted)
        {
            var text = _tokens[position].Text;
            foreach (var (symbol, word) in JoinedSymbols)
            {
                if (text.Length > symbol.Length && text.StartsWith(symbol, StringComparison.Ordinal))
                {
                    matches.Add((word, position, text[symbol.Length..]));
                    break;
                }
            }
        }

        return matches;
    }

    /// <summary>
    /// The position after a comparison phrase at the position that is not <c>on</c> or <c>in</c>, or null. A value
    /// joined to a symbol, such as <c>&gt;5</c>, ends with its token.
    /// </summary>
    private (int End, bool Joined)? ComparisonPhraseEnd(int position)
    {
        var matches = PhraseMatches(position).Where(m => m.Word.Kind != CompareKind.OnDate).ToList();
        if (matches.Count == 0)
        {
            return null;
        }

        return matches.Any(m => m.Joined is not null) ? (position + 1, true) : (matches.Max(m => m.Next), false);
    }

    // A comparison where a value that cannot be compared is expected: "gender over 5", or "named After" alone.
    private void ComparisonAsValue(int position, (int End, bool Joined) phrase)
    {
        var (end, joined) = phrase;
        var followed = joined || (end < _tokens.Count && !_tokens[end].IsPunctuation
            && (_tokens[end].Quoted || !Vocabulary.IsReserved(_tokens[end].Text)));
        if (followed)
        {
            Fail(position, Specific, Error(
                MessageCodes.PrefixNotAllowed,
                $"\"{Original(position, end)}\" compares numbers, dates and quantities, so it cannot be used here.",
                position,
                end));
            return;
        }

        Fail(position, Specific, Error(
            MessageCodes.MissingValue,
            $"\"{Original(position, end)}\" is a comparison, so it is not read as a value. To search for it, put it in quotes.",
            position,
            end,
            [Quote(position, end)]));
    }
}
