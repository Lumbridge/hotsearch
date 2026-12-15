using System.Text.RegularExpressions;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// The numbers, dates and quantities of a comparison, with no prefix, the errors for values that are not one, and the
// sharing of one unit between the numbers of a comparison (R31, R35).
internal sealed partial class EnglishParser
{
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
            if (wholeToken && UnitAt(position + 1) is { } unit && (unit.Quoted || Vocabulary.IsUnitWord(unit.Text)))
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

        // 1e3 is a number, not 1 and the unit e3.
        if (!ValueReader.IsNumber(text) && JoinedUnit().Match(text) is { Success: true } joined)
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
            if (unit.Quoted || Vocabulary.IsUnitWord(unit.Text))
            {
                return [new Operand(new QuantityValue(null, text, null, unit.Text), position, next + 1, !unit.Quoted, DateOrder.Unknown, null)];
            }

            // Not a known unit: the number has no unit, and the word must start the next clause (R49).
            Fail(next, Specific, Error(
                MessageCodes.UnknownWord,
                $"\"{unit.Text}\" is not a known unit. If it is the unit, put it in quotes.",
                next,
                next + 1,
                [Quote(next, next + 1)]));
        }

        return [new Operand(new QuantityValue(null, text, null, null), position, next, false, DateOrder.Unknown, null)];
    }

    // A word that can be a unit after a number: a quoted value, or a word that is not a number, a keyword, a clause
    // start or a comparison. Unquoted, it is a unit only after a code system name or when Vocabulary.IsUnitWord says so.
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

    // The value with the given unit, when it is a number with no unit of its own; else null.
    private static ValueParse? WithUnit(ValueParse value, QuantityValue unit)
    {
        static SearchValue? Add(SearchValue? v, QuantityValue unit) =>
            v is QuantityValue { System: null, Unit: null } q ? q with { System = unit.System, Unit = unit.Unit } : null;

        if (Add(value.Value, unit) is not { } first)
        {
            return null;
        }

        if (value.Second is not null && Add(value.Second, unit) is not { } second)
        {
            return null;
        }

        return value with { Value = first, Second = value.Second is null ? null : Add(value.Second, unit) };
    }

    // The draft with the unit given to the numbers of the run before it, which are its newest criteria, and a note
    // for each.
    private Draft GiveUnit(Draft draft, LastComparison last, QuantityValue unit)
    {
        var count = last.Unitless.Sum(u => u.Criteria);
        var criteria = draft.Criteria;
        var taken = new List<ParsedCriterion>();
        for (var i = 0; i < count; i++)
        {
            if (criteria?.Head is not { Criterion: ParameterCriterion { Values: [QuantityValue { Unit: null, System: null }] } criterion }
                || criterion.Code != last.Parameter.Code)
            {
                return draft;
            }

            taken.Add(criteria.Head);
            criteria = criteria.Tail;
        }

        taken.Reverse();
        draft = draft with { Criteria = criteria };
        var values = new List<SearchValue>();
        foreach (var parsed in taken)
        {
            var criterion = (ParameterCriterion)parsed.Criterion;
            var quantity = (QuantityValue)criterion.Values[0];
            values.Add(quantity);
            draft = draft.Add(parsed with { Criterion = criterion with { Values = [quantity with { System = unit.System, Unit = unit.Unit }] } });
        }

        var at = 0;
        foreach (var unitless in last.Unitless)
        {
            draft = draft.Add(UnitNote(unitless.From, unitless.To, values.GetRange(at, unitless.Criteria), unit));
            at += unitless.Criteria;
        }

        return draft;
    }

    // The note that the numbers of the tokens were read with the unit of another number.
    private Message UnitNote(int from, int to, IEnumerable<SearchValue?> values, QuantityValue unit)
    {
        var read = values.OfType<QuantityValue>().Select(q => $"{q.Number} {unit.Unit}");
        return Message(
            Severity.Note,
            MessageCodes.UnitShared,
            $"\"{Original(from, to)}\" is read as {string.Join(" and ", read)}, with the unit of the number it is compared with.",
            from,
            to);
    }

    // In "between 4 and 6 mg" the unit of one end is the unit of the other, or 4 would match any unit.
    private static (SearchValue Low, SearchValue High) SameUnit(SearchValue low, SearchValue high) =>
        (low, high) switch
        {
            (QuantityValue { Unit: null, System: null } a, QuantityValue { Unit: not null } b) => (a with { System = b.System, Unit = b.Unit }, b),
            (QuantityValue { Unit: not null } a, QuantityValue { Unit: null, System: null } b) => (a, b with { System = a.System, Unit = a.Unit }),
            _ => (low, high),
        };

    // A number joined to its unit, such as 5.4mg or 1e3mg. The unit does not start like an exponent, so 1e3 is no match.
    [GeneratedRegex(@"^([+-]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?)((?![eE][+-]?[0-9])[A-Za-z%\[µ].*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex JoinedUnit();

    [GeneratedRegex(@"^[+-]?[0-9]{1,3}(,[0-9]{3})+(\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Thousands();

    [GeneratedRegex(@"^(eq|ne|gt|lt|ge|le|sa|eb|ap)([0-9.-].*)\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex QueryPrefix();
}
