using System.Globalization;
using System.Text.RegularExpressions;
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

// Comparisons: values of number, date and quantity parameters ("over 5.4 mg", "between 4 and 6", "after 01/02/1980",
// "in the last 7 days"), "born ...", "aged ...", a comparison with no parameter name, which repeats the last one or
// uses the type's date, and "value", which stands for value-quantity, value-date, value-concept or value-string.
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

    // The pseudo parameters for "value", with the value parameters that each stands for.
    private readonly Dictionary<ParameterDefinition, IReadOnlyList<ParameterDefinition>> _valueGroups = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string Types, string Code), ParameterDefinition?> _valueGroupsByName = [];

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

    // "aged over 60": the birth date, in completed years.
    private List<(Draft Draft, int Next)> Aged(Draft draft, int position)
    {
        if (BirthDate(draft, position) is not { } parameter)
        {
            return [];
        }

        return
        [
            .. AgeValues(position + 1, false)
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

    /// <summary>
    /// The numbers, dates or quantities at the position, with no prefix.
    /// </summary>
    /// <param name="draft">The draft, whose order of day and month a date keeps.</param>
    /// <param name="parameter">The parameter, which gives the kind of value.</param>
    /// <param name="position">The position of the value.</param>
    /// <param name="rest">The value when it is joined to a symbol in the token, such as 5 in <c>&gt;5</c>; else null.</param>
    /// <param name="mode">How to read.</param>
    /// <param name="word">The comparison phrase before the value, or null.</param>
    private List<Operand> Operands(Draft draft, ParameterDefinition parameter, int position, string? rest, ReadMode mode, CompareWord? word)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give a value for {parameter.Code}.", position - 1, position));
            return [];
        }

        var token = _tokens[position];
        var text = rest ?? token.Text;
        if (rest is null && (token.IsPunctuation || (token.Quoted && text.Length == 0)))
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, $"Give a value for {parameter.Code}.", position, position + 1));
            return [];
        }

        if ((rest is not null || !token.Quoted) && IsQueryForm(parameter, position, text))
        {
            return [];
        }

        return parameter.Type switch
        {
            ParameterType.Date => DateOperands(draft, position, text, rest is null && token.Quoted, mode, word),
            ParameterType.Number => NumberOperands(parameter, position, text, rest is null),
            _ => QuantityOperands(parameter, position, text, rest is null && token.Quoted, rest is null),
        };
    }

    private List<Operand> DateOperands(Draft draft, int position, string text, bool quoted, ReadMode mode, CompareWord? word)
    {
        if (!quoted && text == _tokens[position].Text && DateWords.UnclearPeriod(_tokens, position) is { } unclear)
        {
            Fail(position, Specific, Error(MessageCodes.BadDate, unclear.Problem.Text, position, unclear.Problem.To, [unclear.Suggestion]));
            return [];
        }

        List<DateReading> readings;
        DateProblem? problem;
        if (quoted)
        {
            // A quoted date is read alone: all its words must be the date.
            var (inner, _) = Tokenizer.Tokenize(text);
            (readings, problem) = inner.Count == 0 ? ([], null) : DateWords.Read(inner, 0, inner[0].Text, _today);
            readings = [.. readings.Where(r => r.Next == inner.Count).Select(r => r with { Next = position + 1 })];
            problem = problem is null ? null : problem with { To = position + 1 };
        }
        else
        {
            (readings, problem) = DateWords.Read(_tokens, position, text, _today);
        }

        if (readings.Count == 0)
        {
            if (problem is null && mode.Quiet && word?.Kind == CompareKind.OnDate)
            {
                return [];
            }

            Fail(position, Specific, Error(
                MessageCodes.BadDate,
                problem?.Text ?? $"\"{text}\" is not a date. Give a date such as 2 Jan 1980 or 1980-01-02.",
                position,
                problem?.To ?? position + 1));
            return [];
        }

        // For "value", a number alone such as 1980 is the quantity.
        if (mode.NotBareNumber && !quoted && readings.All(r => r.Next == position + 1) && ValueReader.IsNumber(text))
        {
            return [];
        }

        var kept = readings
            .Where(r => r.Order == DateOrder.Unknown || draft.DateOrder == DateOrder.Unknown || r.Order == draft.DateOrder)
            .ToList();
        if (kept.Count == 0)
        {
            var (other, earlier) = draft.DateOrder == DateOrder.DayFirst ? ("month", "day") : ("day", "month");
            Fail(position, Specific, Error(
                MessageCodes.BadDate,
                $"\"{text}\" can only be read with the {other} first, but an earlier date has the {earlier} first. Write the dates one way, or as yyyy-MM-dd.",
                position,
                readings[0].Next));
            return [];
        }

        return
        [
            .. kept.Select(r => new Operand(
                new OrderedValue(null, r.Literal),
                position,
                r.Next,
                false,
                r.Order,
                r.Note is null ? null : Message(Severity.Note, MessageCodes.DateOrder, r.Note, position, r.Next))),
        ];
    }

    private List<Operand> NumberOperands(ParameterDefinition parameter, int position, string text, bool wholeToken)
    {
        if (ValueReader.IsNumber(text))
        {
            if (wholeToken && UnitAt(position + 1) is not null)
            {
                Fail(position + 1, Specific, Error(
                    MessageCodes.BadValue, $"{parameter.Code} is a number, so it takes no unit.", position + 1, position + 2));
            }

            return [new Operand(new OrderedValue(null, text), position, position + 1, false, DateOrder.Unknown, null)];
        }

        if (JoinedUnit().IsMatch(text))
        {
            Fail(position, Specific, Error(MessageCodes.BadValue, $"{parameter.Code} is a number, so it takes no unit.", position, position + 1));
            return [];
        }

        BadNumber(position, text);
        return [];
    }

    private List<Operand> QuantityOperands(ParameterDefinition parameter, int position, string text, bool quoted, bool wholeToken)
    {
        if (!quoted && text.Contains('|', StringComparison.Ordinal))
        {
            // 5.4|http://unitsofmeasure.org|mg, as in a query.
            var read = ValueReader.Read(string.Join('|', text.Split('|').Select(ValueEscaping.Escape)), parameter, null, null, _vocabulary.Definitions);
            if (read.Value is null)
            {
                Fail(position, Specific, Error(read.Code!, read.Text!, position, position + 1));
                return [];
            }

            return [new Operand(read.Value, position, position + 1, false, DateOrder.Unknown, null)];
        }

        if (JoinedUnit().Match(text) is { Success: true } joined)
        {
            var value = new QuantityValue(null, joined.Groups[1].Value, null, joined.Groups[2].Value);
            return [new Operand(value, position, position + 1, false, DateOrder.Unknown, null)];
        }

        if (!ValueReader.IsNumber(text))
        {
            BadNumber(position, text);
            return [];
        }

        var next = position + 1;
        if (!wholeToken)
        {
            return [new Operand(new QuantityValue(null, text, null, null), position, next, false, DateOrder.Unknown, null)];
        }

        var systems = _vocabulary.CodeSystems.Match(_tokens, next).ToList();
        if (systems.Count > 0)
        {
            var longest = systems.Max(s => s.Next);
            var system = systems.First(s => s.Next == longest).System;
            if (UnitAt(longest) is not { } unitToken)
            {
                Fail(longest, Specific, Error(
                    MessageCodes.MissingValue,
                    $"Give a unit after {system.Name}, such as \"5.4 {system.Name} mg\".",
                    longest == _tokens.Count ? longest - 1 : longest,
                    longest == _tokens.Count ? longest : longest + 1));
                return [];
            }

            var value = new QuantityValue(null, text, system.Url, unitToken.Text);
            return [new Operand(value, position, longest + 1, !unitToken.Quoted, DateOrder.Unknown, null)];
        }

        if (UnitAt(next) is { } unit)
        {
            return [new Operand(new QuantityValue(null, text, null, unit.Text), position, next + 1, !unit.Quoted, DateOrder.Unknown, null)];
        }

        return [new Operand(new QuantityValue(null, text, null, null), position, next, false, DateOrder.Unknown, null)];
    }

    // A unit after a number: a quoted value, or a word that is not a number, a keyword, a clause start or a comparison.
    private Token? UnitAt(int position)
    {
        if (position >= _tokens.Count)
        {
            return null;
        }

        var token = _tokens[position];
        if (token.Quoted)
        {
            return token.Text.Length > 0 ? token : null;
        }

        return token.IsPunctuation || ValueReader.IsNumber(token.Text) || Vocabulary.IsReserved(token.Text) || Vocabulary.IsClauseStart(token.Text)
            || PhraseMatches(position).Count > 0 || _vocabulary.CodeSystems.Match(_tokens, position).Any()
            ? null
            : token;
    }

    private void BadNumber(int position, string text)
    {
        if (Thousands().IsMatch(text))
        {
            var plain = text.Replace(",", string.Empty, StringComparison.Ordinal);
            Fail(position, Specific, Error(
                MessageCodes.BadNumber, $"Write numbers without commas, such as {plain}.", position, position + 1, [plain]));
            return;
        }

        Fail(position, Specific, Error(MessageCodes.BadNumber, $"\"{text}\" is not a number.", position, position + 1));
    }

    // "gt5" is how a query writes it, not English: suggest "over 5".
    private bool IsQueryForm(ParameterDefinition parameter, int position, string text)
    {
        if (QueryPrefix().Match(text) is not { Success: true } match)
        {
            return false;
        }

        var literal = match.Groups[2].Value;
        if (!ValueReader.IsNumber(literal) && !ValueReader.IsDate(literal) && !JoinedUnit().IsMatch(literal)
            && !literal.Contains('|', StringComparison.Ordinal))
        {
            return false;
        }

        var prefix = SyntaxNames.ParsePrefix(match.Groups[1].Value.ToLowerInvariant());
        var date = parameter.Type == ParameterType.Date;
        string? words = prefix switch
        {
            Prefix.Eq => string.Empty,
            Prefix.Gt => date ? "after" : "over",
            Prefix.Lt => date ? "before" : "under",
            Prefix.Ge => date ? "on or after" : "at least",
            Prefix.Le => date ? "on or before" : "at most",
            Prefix.Ap => "about",
            Prefix.Sa => "starting after",
            Prefix.Eb => "ending before",
            _ => null,
        };
        var english = words is null ? null : words.Length == 0 ? literal : $"{words} {literal}";
        Fail(position, Specific, Error(
            MessageCodes.BadValue,
            english is null
                ? $"\"{text}\" is written as in a query. Write the comparison in English."
                : $"\"{text}\" is written as in a query. Write it in English: {english}.",
            position,
            position + 1,
            english is null ? [] : [english]));
        return true;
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

    /// <summary>
    /// The ages at the position, as birth dates in completed years: <c>over 60</c>, <c>60 or over</c>, <c>60</c>,
    /// <c>between 18 and 65</c>, each with an optional <c>years</c> or <c>years old</c>.
    /// </summary>
    /// <param name="position">The position after <c>aged</c>, or of the comparison that repeats an age.</param>
    /// <param name="needPhrase">True when the age must start with a comparison phrase.</param>
    private List<ValueParse> AgeValues(int position, bool needPhrase)
    {
        var results = new List<ValueParse>();
        var words = PhraseMatches(position);
        if (words.Count > 0 && words.All(w => !w.Word.AgeWord))
        {
            if (!needPhrase)
            {
                Fail(position, Specific, Error(
                    MessageCodes.BadValue,
                    "Give an age with over, under, at least, at most or between, such as \"aged over 60\".",
                    position,
                    position + 1));
            }

            return results;
        }

        foreach (var (word, next, rest) in words.Where(w => w.Word.AgeWord))
        {
            if (word.Kind == CompareKind.Between)
            {
                if (Age(next, null, null) is not { } low)
                {
                    continue;
                }

                if (!IsWord(low.Next, "and"))
                {
                    Fail(low.Next, Specific, low.Next == _tokens.Count
                        ? Error(MessageCodes.Incomplete, "Give both ages, such as \"between 18 and 65\".", low.Next - 1, low.Next)
                        : Error(MessageCodes.UnknownWord, "Write \"and\" between the two ages, such as \"between 18 and 65\".", low.Next, low.Next + 1));
                    continue;
                }

                if (Age(low.Next + 1, null, null) is { } high && AgeLimit(Prefix.Ge, low.Years, next) is { } from
                    && AgeLimit(Prefix.Le, high.Years, low.Next + 1) is { } to)
                {
                    results.Add(new ValueParse(from, next, high.Next, high.Next, false) { Second = to, IsAge = true });
                }

                continue;
            }

            if (Age(next, rest, word.Prefix) is { } age && AgeLimit(word.Prefix!.Value, age.Years, next) is { } limit)
            {
                results.Add(new ValueParse(limit, next, age.Next, age.Next, false) { IsAge = true });
            }
        }

        if (words.Count > 0 || needPhrase || Age(position, null, null) is not { } exact)
        {
            return results;
        }

        var after = AfterWords.Match(_tokens, exact.Next).ToList();
        foreach (var (prefix, end) in after)
        {
            if (AgeLimit(prefix, exact.Years, position) is { } limit)
            {
                results.Add(new ValueParse(limit, position, exact.Next, end, false) { IsAge = true });
            }
        }

        // "aged 60": both limits.
        if (after.Count == 0 && AgeLimit(Prefix.Le, exact.Years, position) is { } older && AgeLimit(Prefix.Ge, exact.Years, position) is { } younger)
        {
            results.Add(new ValueParse(older, position, exact.Next, exact.Next, false) { Second = younger, IsAge = true });
        }

        return results;
    }

    // A whole number of years, with an optional "years" or "years old".
    private (long Years, int Next)? Age(int position, string? rest, Prefix? prefix)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, "Give an age in years, such as \"aged over 60\".", position - 1, position));
            return null;
        }

        var text = rest ?? _tokens[position].Text;
        if ((rest is null && _tokens[position].Quoted) || text.Length == 0 || !text.All(char.IsAsciiDigit))
        {
            Fail(position, Specific, Error(
                MessageCodes.BadValue,
                ValueReader.IsNumber(text) ? "Give the age in whole years." : $"\"{text}\" is not an age. Give an age in years, such as \"aged over 60\".",
                position,
                position + 1));
            return null;
        }

        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var years) || years > 9999)
        {
            Fail(position, Specific, Error(MessageCodes.BadValue, $"An age of {text} years is before the year 1.", position, position + 1));
            return null;
        }

        var next = position + 1;
        if (IsWord(next, "years") || IsWord(next, "year") || IsWord(next, "yrs"))
        {
            next++;
            if (IsWord(next, "old"))
            {
                next++;
            }

            return (years, next);
        }

        if (next < _tokens.Count && PartOfYear(_tokens[next]) is { } unit)
        {
            var example = DateWords.Shift(_today, unit, -years) is { } date
                ? prefix switch
                {
                    Prefix.Gt => $" such as \"born before {DateWords.Format(date)}\"",
                    Prefix.Ge => $" such as \"born on or before {DateWords.Format(date)}\"",
                    Prefix.Lt => $" such as \"born after {DateWords.Format(date)}\"",
                    Prefix.Le => $" such as \"born on or after {DateWords.Format(date)}\"",
                    _ => string.Empty,
                }
                : string.Empty;
            Fail(next, Specific, Error(
                MessageCodes.BadValue,
                $"Ages are in whole years. For {text} {_tokens[next].Text}, give a birth date{example}.",
                position,
                next + 1));
            return null;
        }

        return (years, next);
    }

    // d, w or m for a unit of age that is not years.
    private static char? PartOfYear(Token token) =>
        token.Quoted
            ? null
            : token.Text.ToUpperInvariant() switch
            {
                "DAY" or "DAYS" => 'd',
                "WEEK" or "WEEKS" => 'w',
                "MONTH" or "MONTHS" => 'm',
                _ => null,
            };

    // The birth date limit of an age comparison. Over 60 is 61 or more, so born on or before today 61 years ago.
    private OrderedValue? AgeLimit(Prefix prefix, long years, int position)
    {
        var (count, birthPrefix) = prefix switch
        {
            Prefix.Gt => (years + 1, Prefix.Le),
            Prefix.Ge => (years, Prefix.Le),
            Prefix.Lt => (years, Prefix.Gt),
            _ => (years + 1, Prefix.Gt),
        };
        if (DateWords.YearsBefore(_today, count) is not { } date)
        {
            Fail(position, Specific, Error(MessageCodes.BadValue, $"An age of {years} years is before the year 1.", position, position + 1));
            return null;
        }

        return new OrderedValue(birthPrefix, DateWords.Format(date));
    }

    /// <summary>
    /// The pseudo parameter that <c>value</c>, <c>component value</c> or <c>combo value</c> names on the draft's types,
    /// or null when the code is not one of them or the types have none of its parameters.
    /// </summary>
    private ParameterDefinition? ValueGroup(Draft draft, string code)
    {
        if (!ParameterNames.ValueGroups.Contains(code) || draft.Types.Count == 0)
        {
            return null;
        }

        var key = (string.Join(',', draft.Types), code);
        if (!_valueGroupsByName.TryGetValue(key, out var group))
        {
            var members = ParameterNames.ValueSuffixes
                .Select(s => FindParameter(draft, $"{code}-{s}"))
                .OfType<ParameterDefinition>()
                .ToList();
            group = members.Count == 0
                ? null
                : new ParameterDefinition(draft.Types[0], code, ParameterType.Special, "The value parameters.", null, false, false, [], [], [], []);
            if (group is not null)
            {
                _valueGroups[group] = members;
            }

            _valueGroupsByName[key] = group;
        }

        return group;
    }

    // "value": the value parameter that the shape of the value gives. A number, with or without a unit, is the
    // quantity; another date form is the date; a code system or a | is the concept; quotes or letters are the string;
    // a word with letters and digits can be the string or the code.
    /// <param name="draft">The draft.</param>
    /// <param name="members">The value parameters of the group.</param>
    /// <param name="position">The position of the value.</param>
    /// <param name="quiet">True for a repeat with no name, where "in" or "on" with no date can start another clause.</param>
    private List<ValueParse> ValueGroupValues(Draft draft, IReadOnlyList<ParameterDefinition> members, int position, bool quiet = false)
    {
        var group = members[0].Code[..members[0].Code.LastIndexOf('-')];
        ParameterDefinition? Member(string suffix) => members.FirstOrDefault(m => m.Code == $"{group}-{suffix}");
        var (quantity, date, concept, text) = (Member("quantity"), Member("date"), Member("concept"), Member("string"));
        var results = new List<ValueParse>();

        void Read(ParameterDefinition? member, string kind, Func<ParameterDefinition, List<ValueParse>> read)
        {
            if (member is null)
            {
                Fail(position, Specific, Error(MessageCodes.BadValue, $"There is no {group} parameter for a {kind}.", position, position + 1));
                return;
            }

            results.AddRange(read(member).Select(v => v with { Code = member.Code }));
        }

        var words = PhraseMatches(position);
        if (words.Count > 0)
        {
            var shapes = words.Select(w => (w.Word, Shape: w.Next == _tokens.Count ? ValueShape.Other : Shape(w.Next, w.Joined))).ToList();
            var numbers = shapes.Any(s => s.Shape == ValueShape.Number && s.Word.Kind != CompareKind.OnDate);
            var dates = shapes.Any(s => s.Shape == ValueShape.Date || s.Word.Kind == CompareKind.OnDate);
            if (numbers)
            {
                Read(quantity, "quantity", m => ComparisonValues(draft, m, position, new ReadMode(NeedPhrase: true, Quiet: quiet)));
            }

            if (dates)
            {
                Read(date, "date", m => ComparisonValues(draft, m, position, new ReadMode(NeedPhrase: true, NotBareNumber: true, Quiet: quiet)));
            }

            if (!numbers && !dates)
            {
                var at = words.Max(w => w.Joined is null ? w.Next : w.Next + 1);
                Fail(at, Specific, at == _tokens.Count
                    ? Error(MessageCodes.MissingValue, $"Give a number or a date to compare {group} with.", at - 1, at)
                    : Error(MessageCodes.BadValue, $"Compare {group} with a number or a date, such as \"{group} over 5.4 mg\".", at, at + 1));
            }

            return results;
        }

        var token = _tokens[position];
        if (token.Quoted)
        {
            Read(text, "string", _ => TextValues(position));
            return results;
        }

        if (token.Text.Contains('|', StringComparison.Ordinal))
        {
            var parts = token.Text.Split('|');
            if (parts.Length == 3 && ValueReader.IsNumber(parts[0]))
            {
                Read(quantity, "quantity", m => ComparisonValues(draft, m, position, new ReadMode()));
            }
            else
            {
                Read(concept, "code", m => TokenValues(m, position, null));
            }

            return results;
        }

        if (_vocabulary.CodeSystems.Match(_tokens, position).Any())
        {
            Read(concept, "code", m => TokenValues(m, position, null));
            return results;
        }

        if (IsQueryForm(quantity ?? members[0], position, token.Text))
        {
            return results;
        }

        switch (Shape(position, null))
        {
            case ValueShape.Date:
                Read(date, "date", m => ComparisonValues(draft, m, position, new ReadMode(NotBareNumber: true)));
                break;
            case ValueShape.Number:
                Read(quantity, "quantity", m => ComparisonValues(draft, m, position, new ReadMode()));
                break;
            default:
                Read(text, "string", _ => TextValues(position));
                if (token.Text.Any(char.IsAsciiDigit))
                {
                    Read(concept, "code", m => TokenValues(m, position, null));
                }

                break;
        }

        return results;
    }

    private enum ValueShape
    {
        Other,
        Number,
        Date,
    }

    // The shape of an unquoted value: a number (also 1980, 5.4mg and 1,000), a date (also one with a problem, such as
    // 2 Jan with no year), or other.
    private ValueShape Shape(int position, string? rest)
    {
        var token = _tokens[position];
        if (rest is null && (token.Quoted || token.IsPunctuation))
        {
            return ValueShape.Other;
        }

        var text = rest ?? token.Text;
        if (DateWords.UnclearPeriod(_tokens, position) is not null)
        {
            return ValueShape.Date;
        }

        if (text.Split('|') is [var first, _, _] && ValueReader.IsNumber(first))
        {
            return ValueShape.Number;
        }

        var (readings, problem) = DateWords.Read(_tokens, position, text, _today);
        var number = ValueReader.IsNumber(text) || JoinedUnit().IsMatch(text) || Thousands().IsMatch(text);
        if (readings.Count > 0)
        {
            return readings.All(r => r.Next == position + 1) && number ? ValueShape.Number : ValueShape.Date;
        }

        // "2 Jan" with no year is a date with a problem, not 2 Jan as a quantity.
        if (number && (problem is null || problem.To == position + 1))
        {
            return ValueShape.Number;
        }

        return problem is not null && !text.All(char.IsLetter) ? ValueShape.Date : ValueShape.Other;
    }

    [GeneratedRegex(@"^([+-]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+))([A-Za-z%\[µ].*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex JoinedUnit();

    [GeneratedRegex(@"^[+-]?[0-9]{1,3}(,[0-9]{3})+(\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Thousands();

    [GeneratedRegex(@"^(eq|ne|gt|lt|ge|le|sa|eb|ap)([0-9.-].*)\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex QueryPrefix();
}
