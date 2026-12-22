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

/// <summary>What a comparison phrase compares.</summary>
internal enum WordUse
{
    /// <summary>Only times, such as <c>after</c>: with a date or a bare year it is a date.</summary>
    Time,

    /// <summary>Times or amounts, such as <c>from</c> or <c>about</c>: the value decides.</summary>
    Either,

    /// <summary>Only amounts, such as <c>over</c>.</summary>
    Amount,
}

/// <summary>A comparison phrase, such as <c>at least</c>.</summary>
/// <param name="Prefix">The prefix it gives, or null.</param>
/// <param name="Kind">What it does.</param>
/// <param name="Use">What it compares.</param>
/// <param name="AgeWord">True when it works on an age, such as <c>aged over 60</c>.</param>
internal sealed record CompareWord(Prefix? Prefix, CompareKind Kind, WordUse Use, bool AgeWord)
{
    /// <summary>True when it starts a date clause with no parameter name, such as <c>after 2020</c>.</summary>
    public bool DateWord => Use != WordUse.Amount;
}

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
    internal static readonly PhraseTable<CompareWord> CompareWords = new(
    [
        ("after", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Time, false)),
        ("before", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Time, false)),
        ("since", new CompareWord(Prefix.Ge, CompareKind.Prefix, WordUse.Time, false)),
        ("on or after", new CompareWord(Prefix.Ge, CompareKind.Prefix, WordUse.Time, false)),
        ("from", new CompareWord(Prefix.Ge, CompareKind.From, WordUse.Either, false)),
        ("up to", new CompareWord(Prefix.Le, CompareKind.Prefix, WordUse.Either, false)),
        ("until", new CompareWord(Prefix.Le, CompareKind.Prefix, WordUse.Time, false)),
        ("on or before", new CompareWord(Prefix.Le, CompareKind.Prefix, WordUse.Time, false)),
        ("on", new CompareWord(null, CompareKind.OnDate, WordUse.Time, false)),
        ("in", new CompareWord(null, CompareKind.OnDate, WordUse.Time, false)),
        ("about", new CompareWord(Prefix.Ap, CompareKind.Prefix, WordUse.Either, false)),
        ("around", new CompareWord(Prefix.Ap, CompareKind.Prefix, WordUse.Either, false)),
        ("approximately", new CompareWord(Prefix.Ap, CompareKind.Prefix, WordUse.Either, false)),
        ("starting after", new CompareWord(Prefix.Sa, CompareKind.Prefix, WordUse.Time, false)),
        ("ending before", new CompareWord(Prefix.Eb, CompareKind.Prefix, WordUse.Time, false)),
        ("between", new CompareWord(null, CompareKind.Between, WordUse.Either, true)),
        ("over", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("more than", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("greater than", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        (">", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("under", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
        ("below", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
        ("above", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("less than", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
        ("<", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
        ("at least", new CompareWord(Prefix.Ge, CompareKind.Prefix, WordUse.Amount, true)),
        (">=", new CompareWord(Prefix.Ge, CompareKind.Prefix, WordUse.Amount, true)),
        ("at most", new CompareWord(Prefix.Le, CompareKind.Prefix, WordUse.Amount, true)),
        ("<=", new CompareWord(Prefix.Le, CompareKind.Prefix, WordUse.Amount, true)),
    ]);

    // A symbol joined to the number, such as >5. The longer symbols first.
    private static readonly (string Symbol, CompareWord Word)[] JoinedSymbols =
    [
        (">=", new CompareWord(Prefix.Ge, CompareKind.Prefix, WordUse.Amount, true)),
        ("<=", new CompareWord(Prefix.Le, CompareKind.Prefix, WordUse.Amount, true)),
        (">", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("<", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
    ];

    // After the value: "60 or over".
    internal static readonly PhraseTable<Prefix> AfterWords =
        new([("or over", Prefix.Ge), ("or more", Prefix.Ge), ("or under", Prefix.Le), ("or less", Prefix.Le)]);

    // Words for ages only: "older than 60", with or without "aged".
    internal static readonly PhraseTable<CompareWord> AgeOnlyWords = new(
    [
        ("older than", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("younger than", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
        ("over the age of", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("above the age of", new CompareWord(Prefix.Gt, CompareKind.Prefix, WordUse.Amount, true)),
        ("under the age of", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
        ("below the age of", new CompareWord(Prefix.Lt, CompareKind.Prefix, WordUse.Amount, true)),
        ("between the ages of", new CompareWord(null, CompareKind.Between, WordUse.Amount, true)),
    ]);

    // After an age: "60 or over", and also "18 and over" and "60 or older".
    internal static readonly PhraseTable<Prefix> AgeAfterWords = new(
    [
        ("or over", Prefix.Ge), ("or more", Prefix.Ge), ("or under", Prefix.Le), ("or less", Prefix.Le),
        ("and over", Prefix.Ge), ("and under", Prefix.Le), ("or older", Prefix.Ge), ("or younger", Prefix.Le),
    ]);

    // Days that are a date alone, with no comparison word: "observations today".
    private static readonly string[] DayWords = ["today", "yesterday", "tomorrow"];

    private List<(Draft Draft, int Next)> ComparisonClause(Draft draft, int position, bool afterConnector)
    {
        if (IsWord(position, "born"))
        {
            return Born(draft, position);
        }

        if (IsWord(position, "aged"))
        {
            return Aged(draft, position);
        }

        return AgeOnlyWords.Match(_tokens, position).Any() ? OlderOrYounger(draft, position) : [];
    }

    // "born after 1980": the birth date.
    private List<(Draft Draft, int Next)> Born(Draft draft, int position)
    {
        if (BirthDate(draft, position) is not { } parameter)
        {
            return [];
        }

        // "born not on 1980-01-02" and "born neither in 1980 nor in 1990" (R40).
        var neither = IsWord(position + 1, "neither");
        var negated = neither || IsWord(position + 1, "not");
        var start = negated ? position + 2 : position + 1;
        if (start == _tokens.Count)
        {
            Fail(start, Specific, Error(MessageCodes.MissingValue, "Give a date after born, such as \"born after 1980\".", position, start));
            return [];
        }

        var results = new List<(Draft Draft, int Next)>();
        foreach (var value in ComparisonValues(draft, parameter, start, new ReadMode()))
        {
            if ((negated ? Negate(value, parameter, position + 1) : value) is { } read)
            {
                var item = read with { Head = start, Needs = neither ? ListNeeds.Nor : ListNeeds.None };
                results.Add((Criterion(draft, parameter.Code, item, position, position, position + 1), read.Next));
            }
        }

        return results;
    }

    private ParameterDefinition? BirthDate(Draft draft, int position)
    {
        if (FindParameter(draft, "birthdate") is { Type: ParameterType.Date } parameter)
        {
            return parameter;
        }

        if (CannotRead(draft.Noun, "birthdate", position, position + 1))
        {
            return null;
        }

        Fail(position, Specific, Error(
            MessageCodes.UnknownParameter,
            $"{Subject(draft)} has no birth date, so \"{_tokens[position].Text}\" cannot be read.",
            position,
            position + 1));
        return null;
    }

    // A comparison with no parameter name. After a date it repeats that date. After a number or quantity the word
    // and the value choose (R34): an amount word repeats it; a time word with a date or a year is the type's date,
    // and with another number a repeat; a word for either takes a date as the type's date, another number as a
    // repeat, and a bare year as both. With no comparison before it, a date
    // word or a day such as "today" uses the type's date. A repeat stays on its noun; the type's date can be that of
    // any open noun (R61).
    private List<(Draft Draft, int Next)> Unnamed(Draft draft, int position, bool afterConnector)
    {
        var words = PhraseMatches(position);
        var unclear = DateWords.UnclearPeriod(_tokens, position) is not null;
        var day = words.Count == 0 && !unclear && DayWords.Any(d => IsWord(position, d));
        if (words.Count == 0 && !unclear && !day)
        {
            return [];
        }

        var results = new List<(Draft Draft, int Next)>();
        var (repeat, date) = (true, true);
        var onlyOthers = false;
        if (draft.LastComparison is { AfterOrList: true } after)
        {
            // "after 2000 or before 1950 and after 1940": "and" or "or" can come first. A date word after a list
            // of amounts can still be the type's date.
            Fail(position, Decisive, Error(MessageCodes.AndOrUnclear, AndOrText, position, position + 1));
            if (after.Parameter.Type == ParameterType.Date || after.IsAge || !(day || unclear || ReadingsAfterAmount(words).Date))
            {
                return results;
            }
        }
        else if (draft.LastComparison is { } last)
        {
            // After an age, a comparison that is not an age repeats the birth date as a date: "aged over 18 and in
            // the last 2 years".
            var values = last.IsAge && words.Count > 0 ? AgeValues(position, true) : [];
            if (values.Count == 0 && last.Parameter.Type == ParameterType.Date)
            {
                values = ComparisonValues(draft, last.Parameter, position, new ReadMode(NeedPhrase: !day, Quiet: true));
                last = last with { IsAge = false };
            }
            else if (last.Parameter.Type != ParameterType.Date)
            {
                (repeat, date) = day || unclear ? (false, true) : ReadingsAfterAmount(words);
                if (repeat)
                {
                    values = ComparisonValues(draft, last.Parameter, position, new ReadMode(NeedPhrase: true, Quiet: true));
                }
            }

            results.AddRange(values.Select(v => (Repeat(draft, last, v, position), v.Next)));

            // A repeat of a date wins over the type's date. But with no "and" before it, or when a date follows an age,
            // it can also be the date of a noun around this one: "observations for patients born after 1980 after 2020".
            if (results.Count > 0 && last.Parameter.Type == ParameterType.Date)
            {
                if (afterConnector && last.IsAge == draft.LastComparison.IsAge)
                {
                    return results;
                }

                onlyOthers = true;
            }
        }

        var ages = NamelessAge(draft, position, words);
        results.AddRange(ages);
        var onDateOnly = words.Count > 0 && words.All(w => w.Word.Kind == CompareKind.OnDate);
        if (!unclear && !day && !words.Any(w => w.Word.DateWord))
        {
            if (draft.LastComparison is null && ages.Count == 0)
            {
                Fail(position, Specific, Error(
                    MessageCodes.UnknownParameter,
                    "Name what to compare, such as \"aged over 60\" or \"with value over 5\".",
                    position,
                    words.Max(w => w.Joined is null ? w.Next : w.Next + 1)));
            }

            return results;
        }

        if (!date)
        {
            return results;
        }

        var subject = SubjectOf(draft);

        // R175: straight after an element of "only" that no parameter searches, such as Observation.issued, the date
        // can be about that element, which FHIR cannot search.
        if (draft.NamedDates is { Dates.Count: 0, Element: { } element } unsearched && IsStraightAfter(unsearched.End, position)
            && UnsearchedDate(
                draft with { Noun = subject }, element, unsearched.ListStart, unsearched.End, position, DefaultDates(draft with { Noun = subject }), day))
        {
            return results;
        }

        // R169: straight after a sort key, a group or an element that is a date, the date can be that one, which is of the
        // subject. The main date of the subject is another reading, when the type has one, and so is the date of an
        // open noun. Brackets around the date change nothing: they are read for each open noun, and here for its dates.
        var named = draft.NamedDates is { Dates.Count: > 0 } before && IsStraightAfter(before.End, position) ? before.Dates : null;
        var dates = named is null || draft.Group is null ? OpenDates(draft, position)
            : [.. OpenDates(draft with { Group = null }, position)
                .Where(d => IsOpen(draft, d.Draft.Noun))
                .Select(d => (d.Draft with { Group = draft.Group }, d.Parameter))];
        if (named is not null && CloseTo(draft, subject, position) is { } outer)
        {
            var main = dates.Where(d => ReferenceEquals(d.Draft.Noun, subject)).ToList();
            if (main.Count != 1 || named.Any(n => n.Code == main[0].Parameter.Code))
            {
                dates.RemoveAll(d => ReferenceEquals(d.Draft.Noun, subject));
            }

            dates.AddRange(named.Select(n => (outer, n)));
        }

        if (onlyOthers)
        {
            dates.RemoveAll(d => ReferenceEquals(d.Draft.Noun, draft.Noun));
        }

        if (dates.Count == 0)
        {
            if (results.Count == 0)
            {
                Fail(position, onDateOnly ? General : Specific, Error(
                    MessageCodes.UnknownParameter,
                    draft.Noun is { Parent: null, Types.Count: > 1 }
                        ? $"{Subject(draft)} has no date that every type has as its date. Name the parameter to compare."
                        : $"{Sentence(string.Join(" or ", OpenWith(draft).Select(TypeWords).Distinct(StringComparer.Ordinal)))} has no date parameter. Name the parameter to compare.",
                    position,
                    position + 1));
            }

            return results;
        }

        var mode = day ? new ReadMode(Quiet: true) : new ReadMode(NeedPhrase: true, DateWordsOnly: true, Quiet: true);
        foreach (var (owner, parameter) in dates)
        {
            results.AddRange(ComparisonValues(owner, parameter, position, mode)
                .Select(v => (Criterion(owner, parameter.Code, v with { Head = position }, position, -1, -1), v.Next)));
        }

        return results;
    }

    // True when nothing but "and" or "or", brackets and "either" is between two positions: they do not say what a date with no
    // name is about (R203). A comma ends what is before it.
    private bool IsStraightAfter(int end, int position) =>
        end <= position && SkipClauseOpening(SkipJoiner(end)) >= position;

    private int SkipJoiner(int position) => IsWord(position, "and") || IsWord(position, "or") ? position + 1 : position;

    // The answers of ReadsOr.
    private readonly Dictionary<string, (bool Joins, bool Says)> _readsOr = new(StringComparer.Ordinal);

    // The error of R175, with the main date named before the date as the suggestion when the type has a main date. False
    // when no date of the type reads the words, which then get the error of a date with no name.
    private bool UnsearchedDate(Draft draft, string element, int listStart, int listEnd, int position, List<ParameterDefinition> dates, bool day)
    {
        var mode = day ? new ReadMode(Quiet: true) : new ReadMode(NeedPhrase: true, DateWordsOnly: true, Quiet: true);
        var ends = dates.SelectMany(d => ComparisonValues(draft, d, position, mode)).Select(v => v.Next).ToList();
        if (ends.Count == 0)
        {
            return false;
        }

        // Where the "or" joins nothing before the list, the date goes on with a comma. Where it joins a condition that a filter
        // cannot say, there is no suggestion: without the "or" it would be another search.
        var to = ends.Max();
        var main = dates.Count == 1 ? dates[0] : null;
        var or = string.Empty;
        if (main is not null && IsWord(listEnd, "or"))
        {
            var (joins, says) = ReadsOr($"{_text[.._tokens[listEnd - 1].End]}, or with {main.Code} {Original(position, to)}");
            main = joins && !says ? null : main;
            or = joins ? "or " : string.Empty;
        }

        var opening = SkipJoiner(listEnd);
        var opened = opening == position ? string.Empty : Original(opening, position) + (IsWord(position - 1, "(") ? string.Empty : " ");
        var suggestion = main is null ? null : $"{Original(listStart, listEnd)}, {or}with {opened}{main.Code} {Original(position, to)}";
        Fail(to, Decisive, Error(
            MessageCodes.ConditionInList,
            $"{element} cannot be searched by date: FHIR has no search parameter for it, so the date after it cannot be about it."
                + (main is null ? " Name the date to compare, with \"with\" before it." : $" To compare {main.Code} instead, write \", {or}with {main.Code}\" before the date."),
            listStart,
            to,
            suggestion is null ? null : [suggestion]));
        return true;
    }

    // Whether the "or" of a text joins something before it, and whether a filter can say that.
    private (bool Joins, bool Says) ReadsOr(string text)
    {
        if (_checking)
        {
            return (true, true);
        }

        if (_readsOr.TryGetValue(text, out var known))
        {
            return known;
        }

        var answer = (Joins: true, Says: false);
        var (tokens, error) = Tokenizer.Tokenize(text);
        if (error is null)
        {
            var parser = new EnglishParser(_vocabulary, text, tokens, _now) { _steps = _steps, _checking = true };
            var readings = parser.Parse().ToList();
            _steps = parser._steps;
            answer = readings.Count > 0
                ? (true, readings.TrueForAll(d => d.CriteriaInOrder().All(c => c.Refused is null)))
                : (parser.Failure().Code != MessageCodes.OrNeedsFilter, false);
        }

        _readsOr.Add(text, answer);
        return answer;
    }

    // After a number or quantity, whether the comparison words at a position repeat it, give the type's date, or
    // both: by the word, and for a word that can be either, by the value after it.
    private (bool Repeat, bool Date) ReadingsAfterAmount(List<(CompareWord Word, int Next, string? Joined)> words)
    {
        var (repeat, date) = (false, false);
        foreach (var (word, next, joined) in words)
        {
            if (joined is not null || word.Use == WordUse.Amount)
            {
                repeat = true;
                continue;
            }

            if (word.Kind == CompareKind.OnDate || next == _tokens.Count)
            {
                date = true;
                continue;
            }

            var shape = Shape(next, null);
            var year = IsBareYear(next);
            if (word.Use == WordUse.Time)
            {
                // "after 2020" is a time; "starting after 5.4" is not.
                date |= year || shape != ValueShape.Number;
                repeat |= !year && shape == ValueShape.Number;
            }
            else
            {
                // "from 2 Jan 2020" is a date, "from 6" an amount, and "from 2020" either.
                date |= shape != ValueShape.Number || year;
                repeat |= shape != ValueShape.Date;
            }
        }

        return (repeat, date);
    }

    // A number of four digits alone, such as 2020, which can be a year or an amount.
    private bool IsBareYear(int position) =>
        position < _tokens.Count && !_tokens[position].Quoted && _tokens[position].Text.Length == 4
        && _tokens[position].Text.All(char.IsAsciiDigit);

    // The default date parameters of the draft's types: for several types, those that are a default of every one, so
    // that the order of the types does not matter (R111). When a type has a default date that the others lack, a date
    // with no name is ambiguous on that type in a way the shared dates cannot say, so there is none: on
    // MedicationRequest, date is not the only default (R116), and observations and medication requests after 2024
    // must not be date=gt2024 alone. None after a chain that can be of several types.
    private List<ParameterDefinition> DefaultDates(Draft draft)
    {
        if (draft.Types.Count == 0 || draft.Noun is { AnyType: true, Types.Count: > 1 })
        {
            return [];
        }

        var codes = DefaultDate.For(_vocabulary.Definitions, draft.Types[0]).Select(p => p.Code).ToList();
        var sets = draft.Types.Distinct(StringComparer.Ordinal)
            .Select(t => DefaultDate.For(_vocabulary.Definitions, t).Select(p => p.Code).ToHashSet(StringComparer.Ordinal))
            .ToList();
        foreach (var others in sets.Skip(1))
        {
            codes.RemoveAll(c => !others.Contains(c));
        }

        if (sets.Any(set => set.Count != codes.Count))
        {
            return [];
        }

        var ordered = draft.Types.Count > 1 ? codes.Order(StringComparer.Ordinal) : codes.AsEnumerable();
        return [.. ordered.Select(c => FindParameter(draft, c)).OfType<ParameterDefinition>()];
    }

    // The draft with a repeat of the last comparison. An upper limit by today takes away the note that a period
    // such as "in the last 7 days" also matches later dates. One unit covers the repeat and the numbers before it
    // (R35): a number with no unit takes the unit before it, and a unit gives itself to the numbers before it that
    // have none.
    private Draft Repeat(Draft draft, LastComparison last, ValueParse value, int position)
    {
        if (last.OpenNote is { } note && ReferenceEquals(draft.Messages?.Head, note) && EndsByToday(value.Value))
        {
            draft = draft with { Messages = draft.Messages!.Tail };
        }

        var notes = new List<Message>();
        if (last.Unit is { } unit && WithUnit(value, unit) is { } shared)
        {
            notes.Add(UnitNote(value.From, value.To, [value.Value, value.Second], unit));
            value = shared;
        }
        else if (last.Unitless.Count > 0 && new[] { value.Value, value.Second }.OfType<QuantityValue>().FirstOrDefault(q => q.Unit is not null) is { } given)
        {
            draft = GiveUnit(draft, last, given);
        }

        var result = Criterion(draft, last.Parameter.Code, value with { IsAge = last.IsAge, Notes = [.. value.Notes, .. notes], Head = position }, position, -1, -1);

        // "and before 1990" after "after 1980": "or" after it is unclear.
        result = result with { List = result.List is null ? null : result.List with { Repeated = true } };

        // A repeat with no unit after numbers with no unit joins their run.
        if (result.LastComparison is { Unitless.Count: > 0 } now && last.Unitless.Count > 0)
        {
            result = result with { LastComparison = now with { Unitless = [.. last.Unitless, .. now.Unitless] } };
        }

        return result;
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
                Fail(position, Specific, Error(
                    MessageCodes.BadDate, problem.Text, position, problem.To, problem.Suggestion is null ? null : [problem.Suggestion]));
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
                var shared = !ReferenceEquals(a, low.Value) ? UnitNote(low.From, low.Next, [low.Value], (QuantityValue)b)
                    : !ReferenceEquals(b, high.Value) ? UnitNote(high.From, high.Next, [high.Value], (QuantityValue)a)
                    : null;
                results.Add(new ValueParse(WithPrefix(a, Prefix.Ge), low.From, high.Next, high.Next, high.Open)
                {
                    Second = WithPrefix(b, Prefix.Le),
                    Order = low.Order == DateOrder.Unknown ? high.Order : low.Order,
                    Notes = [.. new[] { low.Note, high.Note, shared }.OfType<Message>()],
                });
            }
        }

        return results;
    }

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
