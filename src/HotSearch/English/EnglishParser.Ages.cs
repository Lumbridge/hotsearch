using System.Globalization;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Ages: "aged over 60", "aged 60", "aged between 18 and 65", read as birth dates in completed years.
internal sealed partial class EnglishParser
{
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
                .Select(v => (Criterion(draft, parameter.Code, v with { Head = position + 1 }, position, position, position + 1), v.Next)),
        ];
    }

    // "older than 60" or "younger than 18" with no "aged": the birth date.
    private List<(Draft Draft, int Next)> OlderOrYounger(Draft draft, int position)
    {
        if (BirthDate(draft, position) is not { } parameter)
        {
            return [];
        }

        return [.. AgeValues(position, true).Select(v => (Criterion(draft, parameter.Code, v with { Head = position }, position, -1, -1), v.Next))];
    }

    /// <summary>
    /// The ages at the position, as birth dates in completed years: <c>over 60</c>, <c>older than 60</c>,
    /// <c>60 or over</c>, <c>18 and over</c>, <c>60 or older</c>, <c>60</c>,
    /// <c>between 18 and 65</c>, each with an optional <c>years</c> or <c>years old</c>.
    /// </summary>
    /// <param name="position">The position after <c>aged</c>, or of the comparison that repeats an age.</param>
    /// <param name="needPhrase">True when the age must start with a comparison phrase.</param>
    private List<ValueParse> AgeValues(int position, bool needPhrase)
    {
        var results = new List<ValueParse>();
        var words = PhraseMatches(position);
        words.AddRange(AgeOnlyWords.Match(_tokens, position).Select(m => (m.Value, m.Next, (string?)null)));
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

        // "aged 18 to 65".
        if (IsWord(exact.Next, "to") && Age(exact.Next + 1, null, null) is { } last && AgeLimit(Prefix.Ge, exact.Years, position) is { } youngest
            && AgeLimit(Prefix.Le, last.Years, exact.Next + 1) is { } oldest)
        {
            results.Add(new ValueParse(youngest, position, last.Next, last.Next, false) { Second = oldest, IsAge = true });
        }

        var after = AgeAfterWords.Match(_tokens, exact.Next).ToList();
        foreach (var (prefix, end) in after)
        {
            if (AgeLimit(prefix, exact.Years, position) is { } limit)
            {
                results.Add(new ValueParse(limit, position, exact.Next, end, false) { IsAge = true });
            }
        }

        // "aged 60": both limits. After "18 and over" it can also be 18 and another clause, as in "18 and over 65".
        if (after.All(a => IsWord(exact.Next, "and")) && AgeLimit(Prefix.Le, exact.Years, position) is { } older && AgeLimit(Prefix.Ge, exact.Years, position) is { } younger)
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
}
