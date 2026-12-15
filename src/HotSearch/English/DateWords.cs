using System.Globalization;
using System.Text.RegularExpressions;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

/// <summary>Which of day and month comes first in a date such as 01/02/1980.</summary>
internal enum DateOrder
{
    /// <summary>Not settled yet: no date of the text needs one order.</summary>
    Unknown,

    /// <summary>Day first, as in 13/02/1980.</summary>
    DayFirst,

    /// <summary>Month first, as in 02/13/1980.</summary>
    MonthFirst,
}

/// <summary>A date that was read.</summary>
/// <param name="Literal">The FHIR date, such as 1980-01-02.</param>
/// <param name="Next">The position after the words of the date.</param>
/// <param name="Order">The order of day and month that this reading needs, or <see cref="DateOrder.Unknown"/>.</param>
/// <param name="Note">How the date was read, when day and month could be either way round; else null.</param>
internal readonly record struct DateReading(string Literal, int Next, DateOrder Order, string? Note);

/// <summary>Why words that look like a date are not one.</summary>
/// <param name="Text">The message.</param>
/// <param name="To">The position after the words that the message is about.</param>
/// <param name="Suggestion">Words to put in place of the words from the start to <paramref name="To"/>, or null.</param>
internal sealed record DateProblem(string Text, int To, string? Suggestion = null);

/// <summary>A period relative to now, such as <c>in the last 7 days</c>.</summary>
/// <param name="From">The first date or time.</param>
/// <param name="To">The last date or time for a period in the future, else null.</param>
/// <param name="Next">The position after the words of the period.</param>
/// <param name="Past">True for <c>in the last</c> or <c>in the past</c>.</param>
/// <param name="Hours">True when the period is in hours, so the values are UTC times.</param>
internal sealed record Period(string From, string? To, int Next, bool Past, bool Hours);

/// <summary>
/// Reads English dates: FHIR forms, <c>1980/01/02</c>, <c>d/m/yyyy</c> both ways round, <c>2 Jan 1980</c>,
/// <c>January 2, 1980</c>, <c>May 1980</c>, <c>today</c>, and periods such as <c>in the last 7 days</c>. A date
/// with no year or a two-digit year is a problem: the year is never guessed.
/// </summary>
internal static partial class DateWords
{
    private static readonly string[] MonthNames = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[..12];

    private static readonly Dictionary<string, int> Months = BuildMonths();

    /// <summary>True for a word that can name a month, such as Jan or January.</summary>
    public static bool IsMonth(string word) => Months.ContainsKey(word.TrimEnd('.'));

    /// <summary>The dates that the words at the position can be.</summary>
    /// <param name="tokens">The tokens.</param>
    /// <param name="position">The position of the first word.</param>
    /// <param name="first">The text of the first word, which can be part of the token, such as 1980 in <c>&gt;1980</c>.</param>
    /// <param name="today">Today.</param>
    /// <returns>
    /// One reading, or two for a day and month that can be either way round; or a problem when the words look like
    /// a date but are not one; or neither when the words do not look like a date.
    /// </returns>
    public static (List<DateReading> Readings, DateProblem? Problem) Read(IReadOnlyList<Token> tokens, int position, string first, DateOnly today)
    {
        var next = position + 1;
        switch (first.ToUpperInvariant())
        {
            case "TODAY":
                return One(today, 0, next);
            case "YESTERDAY":
                return One(today, -1, next);
            case "TOMORROW":
                return One(today, 1, next);
        }

        if (ValueReader.IsDate(first))
        {
            return ([new DateReading(first, next, DateOrder.Unknown, null)], null);
        }

        if (IsoLike().Match(first) is { Success: true } iso)
        {
            // 1980-1-2 or 1980/01/02: year, month, day.
            return Ymd(iso.Groups[1].Value, iso.Groups[2].Value, iso.Groups[3].Value, next, first);
        }

        if (DayMonthYear().Match(first) is { Success: true } numeric)
        {
            return EitherWay(numeric, next, first);
        }

        if (YearLike().IsMatch(first))
        {
            return ([], new DateProblem($"\"{first}\" is not a date. A year has four digits, from 0001 to 9999.", next));
        }

        if (NoYear().IsMatch(first))
        {
            return ([], new DateProblem($"\"{first}\" has no year. Give the year in full, such as {first}/1980.", next));
        }

        return Words(tokens, position, first);
    }

    // Numbers in words that a period may give, to suggest digits.
    private static readonly Dictionary<string, string> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5", ["six"] = "6", ["seven"] = "7",
        ["eight"] = "8", ["nine"] = "9", ["ten"] = "10", ["eleven"] = "11", ["twelve"] = "12", ["thirteen"] = "13",
        ["fourteen"] = "14", ["fifteen"] = "15", ["sixteen"] = "16", ["seventeen"] = "17", ["eighteen"] = "18",
        ["nineteen"] = "19", ["twenty"] = "20", ["thirty"] = "30", ["forty"] = "40", ["fifty"] = "50", ["sixty"] = "60",
        ["ninety"] = "90", ["hundred"] = "100",
    };

    /// <summary>
    /// A period such as <c>in the last 7 days</c>, <c>in the past year</c> or <c>in the next 24 hours</c> at the
    /// position, or a problem, or neither when the words are not a period.
    /// </summary>
    public static (Period? Period, DateProblem? Problem) ReadPeriod(IReadOnlyList<Token> tokens, int position, DateTimeOffset now)
    {
        if (!Is(tokens, position, "in") || !Is(tokens, position + 1, "the")
            || !(Is(tokens, position + 2, "last") || Is(tokens, position + 2, "past") || Is(tokens, position + 2, "next")))
        {
            return (null, null);
        }

        var past = !Is(tokens, position + 2, "next");
        var at = position + 3;
        var count = 1L;
        if (at < tokens.Count && !tokens[at].Quoted && tokens[at].Text.All(char.IsAsciiDigit) && tokens[at].Text.Length > 0)
        {
            if (!long.TryParse(tokens[at].Text, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count > 100_000_000)
            {
                return (null, new DateProblem($"{tokens[at].Text} is too many: the period goes past the calendar.", at + 1));
            }

            if (count == 0)
            {
                return (null, new DateProblem("Give a period of 1 or more.", at + 1));
            }

            at++;
        }

        // "in the last seven days": the number in words.
        if (at + 1 < tokens.Count && !tokens[at].Quoted && tokens[at].Text.All(char.IsLetter) && Unit(tokens[at + 1]) is not null)
        {
            var digits = NumberWords.TryGetValue(tokens[at].Text, out var n) ? n : null;
            return (null, new DateProblem(
                "Write the number in digits, such as \"in the last 7 days\".",
                at + 2,
                digits is null ? null : $"in the {tokens[position + 2].Text.ToLowerInvariant()} {digits} {tokens[at + 1].Text.ToLowerInvariant()}"));
        }

        if (at == tokens.Count || Unit(tokens[at]) is not { } unit)
        {
            var to = Math.Min(at + 1, tokens.Count);
            return (null, new DateProblem("Say hours, days, weeks, months or years, such as \"in the last 7 days\".", to));
        }

        var next = at + 1;
        if (unit == 'h')
        {
            var utc = now.UtcDateTime;
            var hours = past ? -count : count;
            if (!TryAddHours(utc, hours, out var end))
            {
                return (null, new DateProblem("The period goes past the calendar.", next));
            }

            var (from, last) = past ? (end, (DateTime?)null) : (utc, end);
            return (new Period(Time(from), last is null ? null : Time(last.Value), next, past, true), null);
        }

        var today = DateOnly.FromDateTime(now.DateTime);
        if (Shift(today, unit, past ? -count : count) is not { } other)
        {
            return (null, new DateProblem("The period goes past the calendar.", next));
        }

        return past
            ? (new Period(Format(other), null, next, true, false), null)
            : (new Period(Format(today), Format(other), next, false, false), null);
    }

    /// <summary>
    /// A period whose start is unclear, such as <c>last week</c> or <c>this month</c>, at the position: the problem
    /// and the phrase to suggest. Null when the words are not such a period.
    /// </summary>
    public static (DateProblem Problem, string Suggestion)? UnclearPeriod(IReadOnlyList<Token> tokens, int position)
    {
        if (position >= tokens.Count || tokens[position].Quoted)
        {
            return null;
        }

        var word = tokens[position].Text.ToUpperInvariant();
        if (word is not ("LAST" or "THIS" or "PAST" or "NEXT"))
        {
            return null;
        }

        var at = position + 1;
        string? count = null;
        if (at < tokens.Count && !tokens[at].Quoted && tokens[at].Text.Length > 0 && tokens[at].Text.All(char.IsAsciiDigit))
        {
            count = tokens[at].Text;
            at++;
        }

        if (at >= tokens.Count || Unit(tokens[at]) is not { } unit)
        {
            return null;
        }

        var direction = word == "NEXT" ? "next" : "last";
        var unitText = tokens[at].Text;
        var suggestion = count is not null
            ? $"in the {(word == "PAST" ? "past" : direction)} {count} {unitText}"
            : unit switch
            {
                'w' => $"in the {direction} 7 days",
                'd' when word == "THIS" => "today",
                _ => $"in the {direction} {unitText.ToLowerInvariant()}",
            };
        var text = count is not null
            ? $"Write \"{suggestion}\"."
            : $"\"{tokens[position].Text} {unitText}\" is not read, because where it starts is unclear. Give the period, such as \"{suggestion}\".";
        return (new DateProblem(text, at + 1), suggestion);
    }

    /// <summary>A date in FHIR form, yyyy-MM-dd.</summary>
    public static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A UTC time in FHIR form, yyyy-MM-ddTHH:mm:ssZ.</summary>
    public static string Time(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The date some years before, or null when that is before the year 1.</summary>
    public static DateOnly? YearsBefore(DateOnly date, long years) =>
        years < 0 || years > date.Year - 1 ? null : date.AddYears(-(int)years);

    /// <summary>The date plus a number of days, weeks, months or years (d, w, m or y), or null outside the calendar.</summary>
    public static DateOnly? Shift(DateOnly date, char unit, long count)
    {
        switch (unit)
        {
            case 'd':
            case 'w':
                var days = unit == 'w' ? count * 7 : count;
                var dayNumber = date.DayNumber + days;
                return dayNumber < DateOnly.MinValue.DayNumber || dayNumber > DateOnly.MaxValue.DayNumber
                    ? null
                    : DateOnly.FromDayNumber((int)dayNumber);
            case 'm':
                var month = (date.Year * 12L) + date.Month - 1 + count;
                return month < 12 || month > (9999 * 12) + 11 ? null : date.AddMonths((int)count);
            default:
                var year = date.Year + count;
                return year < 1 || year > 9999 ? null : date.AddYears((int)count);
        }
    }

    private static bool TryAddHours(DateTime utc, long hours, out DateTime result)
    {
        result = default;
        var ticks = utc.Ticks + (hours * TimeSpan.TicksPerHour);
        if (Math.Abs(hours) > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerHour || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        result = new DateTime(ticks, DateTimeKind.Utc);
        return true;
    }

    // h for hours, d for days, w for weeks, m for months, y for years.
    private static char? Unit(Token token)
    {
        if (token.Quoted)
        {
            return null;
        }

        return token.Text.ToUpperInvariant() switch
        {
            "HOUR" or "HOURS" => 'h',
            "DAY" or "DAYS" => 'd',
            "WEEK" or "WEEKS" => 'w',
            "MONTH" or "MONTHS" => 'm',
            "YEAR" or "YEARS" => 'y',
            _ => null,
        };
    }

    private static (List<DateReading>, DateProblem?) One(DateOnly today, int days, int next) =>
        Shift(today, 'd', days) is { } date
            ? ([new DateReading(Format(date), next, DateOrder.Unknown, null)], null)
            : ([], new DateProblem("That date is outside the calendar.", next));

    private static (List<DateReading>, DateProblem?) Ymd(string year, string month, string day, int next, string text)
    {
        var y = int.Parse(year, CultureInfo.InvariantCulture);
        var m = int.Parse(month, CultureInfo.InvariantCulture);
        var d = int.Parse(day, CultureInfo.InvariantCulture);
        return IsReal(y, m, d)
            ? ([new DateReading(Format(new DateOnly(y, m, d)), next, DateOrder.Unknown, null)], null)
            : ([], new DateProblem($"\"{text}\" is not a real date.", next));
    }

    // d/m/yyyy, also with . or -, which can be day first or month first.
    private static (List<DateReading>, DateProblem?) EitherWay(Match match, int next, string text)
    {
        var a = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var b = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        var yearText = match.Groups[4].Value;
        if (yearText.Length != 4)
        {
            return ([], new DateProblem($"\"{text}\" needs the year in full, with four digits.", next));
        }

        var year = int.Parse(yearText, CultureInfo.InvariantCulture);
        var dayFirst = IsReal(year, b, a);
        var monthFirst = IsReal(year, a, b);
        if (a == b && dayFirst)
        {
            return ([new DateReading(Format(new DateOnly(year, a, a)), next, DateOrder.Unknown, null)], null);
        }

        var readings = new List<DateReading>();
        var both = dayFirst && monthFirst;
        if (dayFirst)
        {
            var date = new DateOnly(year, b, a);
            readings.Add(new DateReading(Format(date), next, DateOrder.DayFirst, both ? Note(text, date) : null));
        }

        if (monthFirst)
        {
            var date = new DateOnly(year, a, b);
            readings.Add(new DateReading(Format(date), next, DateOrder.MonthFirst, both ? Note(text, date) : null));
        }

        return readings.Count > 0 ? (readings, null) : ([], new DateProblem($"\"{text}\" is not a real date.", next));
    }

    private static string Note(string text, DateOnly date) =>
        $"{text} is read as {date.Day} {MonthNames[date.Month - 1]} {date.Year}.";

    // 2 Jan 1980, 2nd January 1980, Jan 2 1980, January 2, 1980, May 1980.
    private static (List<DateReading>, DateProblem?) Words(IReadOnlyList<Token> tokens, int position, string first)
    {
        string? Word(int i) => i == position ? first : i < tokens.Count && !tokens[i].Quoted ? tokens[i].Text : null;
        int SkipComma(int i) => Word(i) == "," ? i + 1 : i;

        if (Day(first) is { } day && Month(Word(position + 1)) is { } month)
        {
            return WithYear(day, month, SkipComma(position + 2), position + 2);
        }

        if (Month(first) is { } month2)
        {
            if (Day(Word(position + 1)) is { } day2)
            {
                return WithYear(day2, month2, SkipComma(position + 2), position + 2);
            }

            if (Word(position + 1) is { } y && FourDigits().IsMatch(y))
            {
                var year = int.Parse(y, CultureInfo.InvariantCulture);
                return year >= 1
                    ? ([new DateReading($"{y}-{month2:00}", position + 2, DateOrder.Unknown, null)], null)
                    : ([], new DateProblem($"\"{y}\" is not a year. A year is from 0001 to 9999.", position + 2));
            }

            return ([], new DateProblem($"Give the year in full, such as {first} 1980.", position + 1));
        }

        return ([], null);

        (List<DateReading>, DateProblem?) WithYear(int d, int m, int at, int end)
        {
            var y = Word(at);
            if (y is null || !y.All(char.IsAsciiDigit) || y.Length == 0)
            {
                return ([], new DateProblem("Give the year in full, such as 2 Jan 1980.", end));
            }

            if (y.Length != 4)
            {
                return ([], new DateProblem($"Give the year in full, with four digits, not \"{y}\".", at + 1));
            }

            var year = int.Parse(y, CultureInfo.InvariantCulture);
            return IsReal(year, m, d)
                ? ([new DateReading(Format(new DateOnly(year, m, d)), at + 1, DateOrder.Unknown, null)], null)
                : ([], new DateProblem("That is not a real date.", at + 1));
        }
    }

    private static int? Day(string? word)
    {
        var match = word is null ? null : DayWord().Match(word);
        return match is { Success: true } ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    private static int? Month(string? word) => word is not null && Months.TryGetValue(word.TrimEnd('.'), out var month) ? month : null;

    private static bool IsReal(int year, int month, int day) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);

    private static bool Is(IReadOnlyList<Token> tokens, int position, string word) => position < tokens.Count && tokens[position].Is(word);

    private static Dictionary<string, int> BuildMonths()
    {
        var months = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < 12; i++)
        {
            months[MonthNames[i]] = i + 1;
            months[MonthNames[i][..3]] = i + 1;
        }

        months["Sept"] = 9;
        return months;
    }

    [GeneratedRegex(@"^([0-9]{4})[-/]([0-9]{1,2})[-/]([0-9]{1,2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex IsoLike();

    [GeneratedRegex(@"^([0-9]{1,2})([/.-])([0-9]{1,2})\2([0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DayMonthYear();

    // Starts like a FHIR date but is not one: 0000, 19800, 1980-13, 1980-01-01T25:00. Not 1234-5, which is a code.
    [GeneratedRegex(@"^[0-9]{4,}(-[0-9]{2}.*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex YearLike();

    [GeneratedRegex(@"^[0-9]{1,2}/[0-9]{1,2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NoYear();

    [GeneratedRegex(@"^([0-9]{1,2})(st|nd|rd|th)?\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DayWord();

    [GeneratedRegex(@"^[0-9]{4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FourDigits();
}

/// <summary>The date parameter that a date clause with no parameter name uses.</summary>
internal static class DefaultDate
{
    /// <summary>
    /// The type's only date parameter, not counting <c>_lastUpdated</c>; else the one named <c>date</c>, unless it is
    /// one of a few that mean something narrower; else every date parameter, in ordinal order of code. Empty when the type has none.
    /// </summary>
    public static IReadOnlyList<ParameterDefinition> For(FhirDefinitions d, string resourceType)
    {
        ArgumentNullException.ThrowIfNull(d);
        ArgumentNullException.ThrowIfNull(resourceType);
        var dates = d.ParametersFor(resourceType).Where(p => p.Type == ParameterType.Date && p.Code != "_lastUpdated").ToList();
        if (dates.Count <= 1)
        {
            return dates;
        }

        return dates.FirstOrDefault(p => p.Code == "date") is { } date && !NotTheDefault.Contains((resourceType, date.Code)) ? [date] : dates;
    }

    // Parameters named date that are not the date one means when no date is named (R116). On MedicationRequest (STU3
    // and R4), date is dosageInstruction.timing.event, the dates to take the medicine; authoredon is when the request
    // was written, so a date with no name could mean either.
    private static readonly HashSet<(string Type, string Code)> NotTheDefault = [("MedicationRequest", "date")];
}
