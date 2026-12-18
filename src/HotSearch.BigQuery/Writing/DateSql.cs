using System.Globalization;
using System.Text.RegularExpressions;
using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// SQL for date parameters. The stored value is a range by its precision. So is the search value. The prefix compares
/// the two ranges by the rules of the FHIR search page.
/// </summary>
/// <remarks>
/// <para>
/// Google stores a date and a dateTime as the text written: <c>1975</c>, <c>1975-02</c>, <c>1975-02-03</c> or a date
/// with a time and a time zone. An instant is a TIMESTAMP. A Period is a struct of a start and an end. The length of
/// the text gives the precision of a stored date: 4 characters are a year, 7 a month and 10 a day. A longer text has a
/// time. <see cref="ByPrecision"/> is the one place that reads it.
/// </para>
/// <para>
/// A search value with no time compares days. A stored date is read as written. A time and its time zone are not
/// read. An instant is compared by its UTC day, with a note. A search value with a time compares instants. A stored
/// date with no time is its UTC day. A stored time is read with its own time zone and is a range by its precision: a
/// second or the last of its fractional digits.
/// </para>
/// <para>
/// The stored range is written as its first and its last point: a day for DATE, a microsecond for TIMESTAMP. The last
/// point never leaves the calendar. A stored 9999-12-31 can still be compared. The search range is written as its
/// start and its end (the first point after it). A bound outside the calendar becomes a comparison with the first or
/// the last point of the calendar that means the same. Stored text is read with the SAFE forms. A value that does not
/// read is NULL. It matches nothing and it never fails the query.
/// </para>
/// <para>
/// A Period with no start is open at the start. A Period with no end is open at the end. A Period with neither has
/// no value. A Timing has no SQL. Neither have the other types of a choice, such as a string or an Age. They are left
/// out of a parameter with other columns, with a warning.
/// </para>
/// </remarks>
internal static partial class DateSql
{
    /// <summary>True for the types of a choice that this writer searches.</summary>
    internal static bool Searches(string type) => type is "date" or "dateTime" or "instant" or "Period";

    private const long MicrosPerDay = 86_400_000_000;
    private const long MicrosPerSecond = 1_000_000;

    // The last day and the last microsecond that BigQuery's DATE and TIMESTAMP hold: 9999-12-31.
    private static readonly long LastDay = DateOnly.MaxValue.DayNumber;
    private static readonly long LastMicro = ((LastDay + 1) * MicrosPerDay) - 1;

    /// <summary>The scale of a comparison: whole days (DATE) or microseconds (TIMESTAMP).</summary>
    internal enum Scale
    {
        Days,
        Micros,
    }

    /// <summary>A part of a stored date by its precision.</summary>
    internal enum Part
    {
        Year,
        Month,
        Day,
        Time,
    }

    // A side of the stored range: its first or its last point.
    private enum Side
    {
        First,
        Last,
    }

    // A bound of the search range: its start, its end (the first point after it), those of the range widened for ap,
    // the point after its start or its last point. The last two are for _filter co.
    private enum Bound
    {
        Start,
        End,
        WideStart,
        WideEnd,
        AfterStart,
        Last,
    }

    /// <summary>
    /// A search value as the range [<paramref name="Start"/>, <paramref name="End"/>) in microseconds from
    /// 0001-01-01T00:00Z. Either bound can lie outside the calendar.
    /// </summary>
    /// <param name="Prefix">The prefix. No prefix is eq.</param>
    /// <param name="Start">The first microsecond of the range.</param>
    /// <param name="End">The first microsecond after the range.</param>
    /// <param name="HasTime">True when the value has a time. Without one, both bounds are at midnight UTC.</param>
    /// <param name="NoZone">True when the value has a time with no time zone. It is read as UTC.</param>
    internal sealed record SearchRange(Prefix Prefix, long Start, long End, bool HasTime, bool NoZone);

    // One comparison: the stored range's first or last point is at least a bound of the search range or is before it.
    private readonly record struct Term(Side Side, bool AtLeast, Bound Bound);

    // The comparisons of a prefix. All: they are joined with AND, else with OR.
    private sealed record Rule(Term[] Terms, bool All);

    /// <summary>Writes the condition for one column path.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        var code = criterion.Code;
        if (criterion.Modifier is { } modifier)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code}:{ModifierName(modifier)} has no SQL.");
        }

        if (criterion.Values.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. It has no value.");
        }

        var ranges = new List<SearchRange>(criterion.Values.Count);
        foreach (var value in criterion.Values)
        {
            if (Read(value, out var problem) is not { } range)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. {problem}");
            }

            ranges.Add(range);
        }

        if (SearchedTypes.Of(ParameterType.Date, path.Type) != TypeSearch.Sql)
        {
            return context.LeaveOut();
        }

        if (path.Steps.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
        }

        if (path.Type == "instant" && ranges.Any(r => !r.HasTime))
        {
            context.Note(BigQueryMessageCodes.UtcDates, $"{code} compares its timestamps by their UTC date.");
        }

        if (ranges.Any(r => r.NoZone))
        {
            context.Note(BigQueryMessageCodes.UtcDates, $"{code} has a time with no time zone. It is read as UTC.");
        }

        var now = context.Clock.GetUtcNow().UtcTicks / TimeSpan.TicksPerMicrosecond;
        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
            PathWalk.Alternatives(sql, ranges, range => Value(context, sql, leafRow, field, path.Type, range, RuleOf(range.Prefix, point: path.Type == "instant"), now)));
        return true;
    }

    /// <summary>
    /// Writes a <c>_filter</c> <c>eq</c>, <c>ne</c>, <c>co</c> or <c>po</c> on one column path (R244). <c>eq</c> is the
    /// same date with the same precision and time zone. On a STRING column it is a text match with <c>Z</c> and
    /// <c>+00:00</c> as one. A TIMESTAMP has lost the precision it was written with. It is compared at the value's
    /// precision in UTC, with a note. <c>ne</c> is <c>eq</c> negated on a value. A Period and a Timing have no single
    /// date. They are left out of <c>eq</c> and <c>ne</c>. <c>co</c> is a stored range that contains the value's range.
    /// It is compared in microseconds. A stored time is then its own range and not its whole day. <c>po</c> is an
    /// overlap of the two ranges. A TIMESTAMP is one point. It has no range to contain a value. It is left out of
    /// <c>co</c>.
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteFilter(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, FilterOperator op, SqlText sql)
    {
        var code = criterion.Code;
        if (op is not (FilterOperator.Eq or FilterOperator.Ne or FilterOperator.Co or FilterOperator.Po)
            || criterion.Modifier is not null
            || criterion.Values is not [OrderedValue value])
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
        }

        if (Read(value, out var problem) is not { } range)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. {problem}");
        }

        var same = op is FilterOperator.Eq or FilterOperator.Ne;
        if (SearchedTypes.Of(ParameterType.Date, path.Type) != TypeSearch.Sql
            || (same && path.Type == "Period")
            || (op == FilterOperator.Co && path.Type == "instant"))
        {
            return context.LeaveOut();
        }

        if (path.Steps.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
        }

        if (path.Type == "instant" && same)
        {
            context.Note(BigQueryMessageCodes.UtcDates, $"{code} compares its timestamps in UTC at the precision of the value. A TIMESTAMP does not keep the precision it was written with.");
        }
        else if (path.Type == "instant" && !range.HasTime)
        {
            context.Note(BigQueryMessageCodes.UtcDates, $"{code} compares its timestamps by their UTC date.");
        }

        if (range.NoZone)
        {
            context.Note(BigQueryMessageCodes.UtcDates, $"{code} has a time with no time zone. It is read as UTC.");
        }

        var equal = op == FilterOperator.Eq;
        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
        {
            if (!same)
            {
                // co needs the exact range of a stored time. On the scale of days a time would be its whole day.
                Value(context, sql, leafRow, field, path.Type, range, FilterRule(op), now: 0, micros: op == FilterOperator.Co);
            }
            else if (path.Type == "instant")
            {
                SameInstant(sql, () => context.Column(sql, leafRow, field), value.Literal, range, equal);
            }
            else
            {
                SameText(sql, () => context.Column(sql, leafRow, field), value.Literal, range, equal);
            }
        });
        return true;
    }

    // The text of a stored date or dateTime is the value's text. A time zone Z is +00:00 on both sides. A time with no
    // time zone is read as UTC.
    private static void SameText(SqlText sql, Action column, string literal, SearchRange range, bool equal)
    {
        if (range.HasTime)
        {
            sql.Sql("REPLACE(");
            column();
            sql.Sql(", 'Z', '+00:00')");
            literal = range.NoZone ? literal + "+00:00" : literal.EndsWith('Z') ? literal[..^1] + "+00:00" : literal;
        }
        else
        {
            column();
        }

        sql.Sql(equal ? " = " : " <> ").Value(literal, SqlType.String);
    }

    // A TIMESTAMP at the value's precision in UTC: its date, month or year for a value with no time. Else the range of
    // the value's time.
    private static void SameInstant(SqlText sql, Action column, string literal, SearchRange range, bool equal)
    {
        if (range.HasTime)
        {
            sql.Sql("(");
            Compare(sql, column, atLeast: equal, range.Start, Scale.Micros);
            sql.Sql(equal ? " AND " : " OR ");
            Compare(sql, column, atLeast: !equal, range.End, Scale.Micros);
            sql.Sql(")");
            return;
        }

        var unit = literal.Length switch
        {
            4 => "YEAR",
            7 => "MONTH",
            _ => null,
        };
        sql.Sql(unit is null ? "DATE(" : "DATE_TRUNC(DATE(");
        column();
        sql.Sql(unit is null ? ")" : $"), {unit})");
        sql.Sql(equal ? " = " : " <> ");
        Literal(sql, range.Start / MicrosPerDay, Scale.Days);
    }

    /// <summary>
    /// Reads a search value. Null when it is not a FHIR date or its time is finer than a microsecond. The problem
    /// never repeats the value.
    /// </summary>
    internal static SearchRange? Read(SearchValue value, out string problem)
    {
        problem = "It takes a date.";
        if (value is not OrderedValue { Literal: var literal } ordered || DatePattern().Match(literal) is not { Success: true } match)
        {
            return null;
        }

        if (ordered.Prefix is { } given && !Enum.IsDefined(given))
        {
            problem = "Its prefix is not known.";
            return null;
        }

        int Group(int i) => match.Groups[i].Success ? int.Parse(match.Groups[i].ValueSpan, CultureInfo.InvariantCulture) : 0;
        int year = Group(1), month = Group(2), day = Group(3), hour = Group(4), minute = Group(5), second = Group(6);
        int zoneHours = Group(10), zoneMinutes = Group(11);
        if (year < 1
            || (match.Groups[2].Success && month is < 1 or > 12)
            || (match.Groups[3].Success && (day < 1 || day > DateTime.DaysInMonth(year, month)))
            || hour > 23 || minute > 59 || second > 59 || zoneHours > 14 || zoneMinutes > 59)
        {
            return null;
        }

        var fraction = match.Groups[7].Value;
        if (fraction.Length > 6)
        {
            problem = "SQL keeps times to the microsecond.";
            return null;
        }

        var start = (long)new DateOnly(year, Math.Max(month, 1), Math.Max(day, 1)).DayNumber * MicrosPerDay;
        long width;
        if (match.Groups[4].Success)
        {
            start += ((((hour * 60L) + minute) * 60) + second) * MicrosPerSecond;
            if (fraction.Length > 0)
            {
                var digits = int.Parse(fraction, CultureInfo.InvariantCulture);
                var unit = (long)Math.Pow(10, 6 - fraction.Length);
                start += digits * unit;
                width = unit;
            }
            else
            {
                width = match.Groups[6].Success ? MicrosPerSecond : 60 * MicrosPerSecond;
            }

            // Local time minus the offset is UTC.
            var offset = ((zoneHours * 60L) + zoneMinutes) * 60 * MicrosPerSecond;
            start -= match.Groups[9].Value == "-" ? -offset : offset;
        }
        else
        {
            var days = match.Groups[3].Success ? 1
                : match.Groups[2].Success ? DateTime.DaysInMonth(year, month)
                : DateTime.IsLeapYear(year) ? 366 : 365;
            width = days * MicrosPerDay;
        }

        var hasTime = match.Groups[4].Success;
        return new SearchRange(ordered.Prefix ?? Prefix.Eq, start, start + width, hasTime, hasTime && !match.Groups[8].Success);
    }

    /// <summary>
    /// Writes the first or the last point of a stored date or dateTime: a DATE for <see cref="Scale.Days"/>, a
    /// TIMESTAMP for <see cref="Scale.Micros"/>. A text that does not read is NULL.
    /// </summary>
    /// <param name="sql">The text to write to.</param>
    /// <param name="column">Writes the column. It writes one term and records the column's use.</param>
    /// <param name="type">date or dateTime.</param>
    /// <param name="scale">The scale.</param>
    /// <param name="last">True for the last point of the range, false for the first.</param>
    internal static void Point(SqlText sql, Action column, string type, Scale scale, bool last)
    {
        ByPrecision(sql, column, time: scale == Scale.Micros && type == "dateTime", part =>
        {
            if (scale == Scale.Days)
            {
                Day(sql, column, part, last);
                return;
            }

            switch (part, last)
            {
                case (Part.Time, false):
                    Time(sql, column);
                    break;
                case (Part.Time, true):
                    // The last microsecond of the time's precision: a second or a unit of its last fractional digit.
                    sql.Sql("TIMESTAMP_ADD(");
                    Time(sql, column);
                    sql.Sql(", INTERVAL (CAST(POW(10, 6 - LEAST(IFNULL(LENGTH(REGEXP_EXTRACT(");
                    column();
                    sql.Sql(@", r'\.([0-9]+)')), 0), 6)) AS INT64) - 1) MICROSECOND)");
                    break;
                case (_, false):
                    sql.Sql("TIMESTAMP(");
                    Day(sql, column, part, last);
                    sql.Sql(", 'UTC')");
                    break;
                default:
                    sql.Sql("TIMESTAMP_ADD(TIMESTAMP(");
                    Day(sql, column, part, last);
                    sql.Sql(", 'UTC'), INTERVAL 86399999999 MICROSECOND)");
                    break;
            }
        });
    }

    /// <summary>
    /// The one place that reads the precision of a stored date or dateTime from the length of its text: 4 characters
    /// are a year, 7 a month and 10 a day. A longer dateTime has a time. Without <paramref name="time"/>, a longer
    /// text is read as the day it starts with.
    /// </summary>
    internal static void ByPrecision(SqlText sql, Action column, bool time, Action<Part> write)
    {
        sql.Sql("CASE LENGTH(");
        column();
        sql.Sql(") WHEN 4 THEN ");
        write(Part.Year);
        sql.Sql(" WHEN 7 THEN ");
        write(Part.Month);
        if (time)
        {
            sql.Sql(" WHEN 10 THEN ");
            write(Part.Day);
            sql.Sql(" ELSE ");
            write(Part.Time);
        }
        else
        {
            sql.Sql(" ELSE ");
            write(Part.Day);
        }

        sql.Sql(" END");
    }

    // The first or the last day of a year, a month or a day as a DATE. A day reads the first 10 characters. A longer
    // text is read as the day it starts with.
    private static void Day(SqlText sql, Action column, Part part, bool last)
    {
        (string Format, string? LastDayOf) read = part switch
        {
            Part.Year => ("%Y", "YEAR"),
            Part.Month => ("%Y-%m", "MONTH"),
            _ => ("%Y-%m-%d", null),
        };
        var lastDay = last ? read.LastDayOf : null;
        if (lastDay is not null)
        {
            sql.Sql("LAST_DAY(");
        }

        sql.Sql($"SAFE.PARSE_DATE('{read.Format}', ");
        if (part == Part.Day)
        {
            sql.Sql("SUBSTR(");
            column();
            sql.Sql(", 1, 10)");
        }
        else
        {
            column();
        }

        sql.Sql(")");
        if (lastDay is not null)
        {
            sql.Sql($", {lastDay})");
        }
    }

    // A time with its time zone. Z is written as +00:00 for %Ez.
    private static void Time(SqlText sql, Action column)
    {
        sql.Sql("SAFE.PARSE_TIMESTAMP('%Y-%m-%dT%H:%M:%E*S%Ez', REPLACE(");
        column();
        sql.Sql(", 'Z', '+00:00'))");
    }

    // The condition of one search value on the value at a field by a rule: its terms joined with AND or OR. With
    // micros the scale is microseconds whatever the value.
    private static void Value(
        WriterContext context, SqlText sql, string row, string field, string type, SearchRange range, Rule rule, long now, bool micros = false)
    {
        var scale = micros || range.HasTime || type == "instant" ? Scale.Micros : Scale.Days;
        if (rule.Terms.Length > 1)
        {
            sql.Sql("(");
        }

        for (var i = 0; i < rule.Terms.Length; i++)
        {
            if (i > 0)
            {
                sql.Sql(rule.All ? " AND " : " OR ");
            }

            var term = rule.Terms[i];
            var bound = BoundOf(range, term.Bound, scale, now);
            if (type == "Period")
            {
                PeriodTerm(context, sql, row, field, term, bound, scale);
            }
            else
            {
                Compare(sql, () => StoredPoint(context, sql, row, field, type, scale, term.Side == Side.Last), term.AtLeast, bound, scale);
            }
        }

        if (rule.Terms.Length > 1)
        {
            sql.Sql(")");
        }
    }

    // A term on a Period. A missing start is before any bound. A missing end is after any bound. Either needs the
    // other end. A Period with neither has no value.
    private static void PeriodTerm(WriterContext context, SqlText sql, string row, string field, Term term, long bound, Scale scale)
    {
        var (own, other) = term.Side == Side.First ? ("start", "end") : ("end", "start");
        var ownField = PathWalk.Join(field, own);
        var open = term.Side == Side.First ? !term.AtLeast : term.AtLeast;
        if (open)
        {
            sql.Sql("(");
        }

        Compare(sql, () => StoredPoint(context, sql, row, ownField, "dateTime", scale, term.Side == Side.Last), term.AtLeast, bound, scale);
        if (open)
        {
            sql.Sql(" OR (");
            context.Column(sql, row, ownField).Sql(" IS NULL AND ");
            context.Column(sql, row, PathWalk.Join(field, other)).Sql(" IS NOT NULL))");
        }
    }

    private static void StoredPoint(WriterContext context, SqlText sql, string row, string field, string type, Scale scale, bool last)
    {
        if (type == "instant")
        {
            // A TIMESTAMP is the range [t, t + 1 microsecond): its first and its last point are t.
            context.Column(sql, row, field);
            return;
        }

        Point(sql, () => context.Column(sql, row, field), type, scale, last);
    }

    // Writes "stored >= bound" or "stored < bound". A bound outside the calendar becomes a comparison with the first or
    // the last point of the calendar that means the same.
    private static void Compare(SqlText sql, Action stored, bool atLeast, long bound, Scale scale)
    {
        var last = scale == Scale.Days ? LastDay : LastMicro;
        stored();
        if (bound > last)
        {
            sql.Sql(atLeast ? " > " : " <= ");
            Literal(sql, last, scale);
        }
        else
        {
            sql.Sql(atLeast ? " >= " : " < ");
            Literal(sql, Math.Max(bound, 0), scale);
        }
    }

    private static void Literal(SqlText sql, long point, Scale scale)
    {
        if (scale == Scale.Days)
        {
            sql.Value(DateOnly.FromDayNumber((int)point).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), SqlType.Date);
            return;
        }

        var time = new DateTime(point * TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
        var format = point % MicrosPerSecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.ffffff";
        sql.Value(time.ToString(format, CultureInfo.InvariantCulture) + "+00:00", SqlType.Timestamp);
    }

    // A bound of the search range on the scale. ap widens the range on each side by a tenth of the time from its start
    // to now. On the scale of days the widened range takes in the whole of its first and last days. The point after
    // the start and the last point are one day or one microsecond from the start and the end.
    private static long BoundOf(SearchRange range, Bound bound, Scale scale, long now)
    {
        var widen = Math.Abs(now - range.Start) / 10;
        var micros = bound switch
        {
            Bound.Start or Bound.AfterStart => range.Start,
            Bound.End or Bound.Last => range.End,
            Bound.WideStart => range.Start - widen,
            _ => range.End + widen,
        };
        var step = bound switch
        {
            Bound.AfterStart => 1,
            Bound.Last => -1,
            _ => 0,
        };
        if (scale == Scale.Micros)
        {
            return micros + step;
        }

        var floor = (micros / MicrosPerDay) - (micros % MicrosPerDay < 0 ? 1 : 0);
        return (bound == Bound.WideEnd && micros % MicrosPerDay != 0 ? floor + 1 : floor) + step;
    }

    // The rules of _filter co and po on a stored range [first, last] and a search range [start, end).
    private static Rule FilterRule(FilterOperator op) => op == FilterOperator.Co
        // The stored range contains the search range: first <= start and last >= the last point of the search range.
        ? new([new(Side.First, false, Bound.AfterStart), new(Side.Last, true, Bound.Last)], All: true)
        // The two ranges overlap.
        : new([new(Side.First, false, Bound.End), new(Side.Last, true, Bound.Start)], All: true);

    // The FHIR search page's prefixes on a stored range [first, last] and a search range [start, end). When the stored
    // range is one point, first and last are the same: ge is first >= start and le is last < end.
    private static Rule RuleOf(Prefix prefix, bool point) => (prefix, point) switch
    {
        (Prefix.Ge, true) => new([new(Side.First, true, Bound.Start)], All: true),
        (Prefix.Le, true) => new([new(Side.Last, false, Bound.End)], All: true),
        _ => RuleOf(prefix),
    };

    private static Rule RuleOf(Prefix prefix) => prefix switch
    {
        // The search range contains the stored range.
        Prefix.Eq => new([new(Side.First, true, Bound.Start), new(Side.Last, false, Bound.End)], All: true),

        // It does not. The stored range has a value.
        Prefix.Ne => new([new(Side.First, false, Bound.Start), new(Side.Last, true, Bound.End)], All: false),

        // The range above the search range overlaps the stored range.
        Prefix.Gt => new([new(Side.Last, true, Bound.End)], All: true),

        // The range below the search range overlaps the stored range.
        Prefix.Lt => new([new(Side.First, false, Bound.Start)], All: true),

        // gt or eq.
        Prefix.Ge => new([new(Side.First, true, Bound.Start), new(Side.Last, true, Bound.End)], All: false),

        // lt or eq.
        Prefix.Le => new([new(Side.First, false, Bound.Start), new(Side.Last, false, Bound.End)], All: false),

        // The stored range starts after the search range.
        Prefix.Sa => new([new(Side.First, true, Bound.End)], All: true),

        // The stored range ends before the search range.
        Prefix.Eb => new([new(Side.Last, false, Bound.Start)], All: true),

        // ap: the widened search range overlaps the stored range. Read lets no other prefix through.
        _ => new([new(Side.First, false, Bound.WideEnd), new(Side.Last, true, Bound.WideStart)], All: true),
    };

    private static string ModifierName(Modifier modifier) => modifier switch
    {
        Modifier.Not => "not",
        Modifier.Exact => "exact",
        Modifier.Contains => "contains",
        Modifier.Text => "text",
        Modifier.Above => "above",
        Modifier.Below => "below",
        Modifier.In => "in",
        Modifier.NotIn => "not-in",
        Modifier.OfType => "of-type",
        Modifier.Identifier => "identifier",
        _ => "this modifier",
    };

    // yyyy, yyyy-MM, yyyy-MM-dd or yyyy-MM-ddThh:mm[:ss[.f]][Z|+hh:mm|-hh:mm], as the core reads a date.
    [GeneratedRegex(
        @"^([0-9]{4})(?:-([0-9]{2})(?:-([0-9]{2})(?:T([0-9]{2}):([0-9]{2})(?::([0-9]{2})(?:\.([0-9]+))?)?(Z|([+-])([0-9]{2}):([0-9]{2}))?)?)?)?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();
}
