using System.Globalization;
using System.Text.RegularExpressions;
using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// SQL for number and quantity parameters. A search value is a range from the precision it is written with. The
/// prefix compares that range with the stored value by the rules of the FHIR search page.
/// </summary>
/// <remarks>
/// <para>
/// Google stores <c>decimal</c> as FLOAT64 and <c>integer</c>, <c>positiveInt</c> and <c>unsignedInt</c> as INT64. A
/// Quantity (also Age, Count, Distance, Duration and SimpleQuantity) is a STRUCT with <c>value</c>, <c>comparator</c>,
/// <c>unit</c>, <c>system</c> and <c>code</c>. Money has <c>value</c> and <c>currency</c>. A Range has <c>low</c> and
/// <c>high</c>. Each is a SimpleQuantity.
/// </para>
/// <para>
/// The bounds are worked out in C# with <c>decimal</c> from the written text. <c>100</c> is [99.5, 100.5) and
/// <c>5.4</c> is [5.35, 5.45). A number with an exponent has one more digit of precision than its mantissa shows at
/// its scaled place: <c>1e2</c> is [95, 105). A bound goes into SQL as a FLOAT64 literal. BigQuery compares it with
/// both FLOAT64 and INT64 columns. The text of the bound is parsed to the double that the stored text parses to. So a
/// stored value on a bound compares as it should. An INT64 above 2^53 loses its last digits in the comparison.
/// </para>
/// <para>
/// A stored value is one point. <c>sa</c> is <c>gt</c> and <c>eb</c> is <c>lt</c> there. <c>ne</c> needs a value. It is
/// written as the two sides of the range. A NULL gives no match. A Range target has a low and a high end. A missing
/// end is open. A Range with neither has no value. The prefixes follow <see cref="DateSql"/>'s rules for a Period.
/// </para>
/// <para>
/// The unit part of a quantity: a system and a code compare <c>system</c> and <c>code</c>. A code alone compares
/// <c>code</c> or <c>unit</c>. A number alone matches any unit. Nothing is converted. Money compares the unit with
/// <c>currency</c>. A Quantity's stored comparator is not read. A stored <c>&lt;5</c> is compared as 5.
/// </para>
/// </remarks>
internal static partial class NumberSql
{
    private const string Iso4217 = "urn:iso:std:iso:4217";
    private const int MaxDigits = 28;

    private enum Side
    {
        First,
        Last,
    }

    // The comparison of a stored point with a bound.
    private enum Op
    {
        AtLeast,
        Below,
        AtMost,
    }

    // From and To are the search range [From, To). Lo and Hi are the bounds of ap, both inclusive.
    private enum Bound
    {
        From,
        To,
        Lo,
        Hi,
    }

    private readonly record struct Term(Side Side, Op Op, Bound Bound);

    private sealed record Rule(Term[] Terms, bool All);

    /// <summary>A search value: its range, the ap bounds and its unit part.</summary>
    internal sealed record SearchNumber(Prefix Prefix, decimal From, decimal To, decimal Lo, decimal Hi, string? System, string? Code);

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

        var searches = new List<SearchNumber>(criterion.Values.Count);
        foreach (var value in criterion.Values)
        {
            if (Read(value, out var problem) is not { } search)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. {problem}");
            }

            searches.Add(search);
        }

        var kind = path.Type switch
        {
            "integer" or "positiveInt" or "unsignedInt" or "decimal" => Kind.Number,
            "Quantity" or "Age" or "Count" or "Distance" or "Duration" or "SimpleQuantity" => Kind.Quantity,
            "Money" => Kind.Money,
            "Range" => Kind.Range,
            _ => (Kind?)null,
        };
        if (kind is null)
        {
            return context.LeaveOut();
        }

        if (path.Steps.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
        }

        if (kind == Kind.Number && searches.Any(s => s.Code is not null))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. A number has no unit to compare.");
        }

        if (kind == Kind.Money && searches.Any(s => s.System is not null && s.System != Iso4217))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. A money amount has the currency system {Iso4217} only.");
        }

        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
            PathWalk.Alternatives(sql, searches, search => Value(context, sql, leafRow, field, kind.Value, search)));
        return true;
    }

    private enum Kind
    {
        Number,
        Quantity,
        Money,
        Range,
    }

    /// <summary>
    /// Reads a search value. Null when it is not a number the SQL can hold or its unit has a system and no code. The
    /// problem never repeats the value.
    /// </summary>
    internal static SearchNumber? Read(SearchValue value, out string problem)
    {
        problem = "It takes a number.";
        (Prefix? Prefix, string Text, string? System, string? Code) read;
        switch (value)
        {
            case OrderedValue ordered:
                read = (ordered.Prefix, ordered.Literal, null, null);
                break;
            case QuantityValue quantity:
                read = (quantity.Prefix, quantity.Number, Empty(quantity.System), Empty(quantity.Unit));
                break;
            default:
                return null;
        }

        if (read.Prefix is { } given && !Enum.IsDefined(given))
        {
            problem = "Its prefix is not known.";
            return null;
        }

        if (read.System is not null && read.Code is null)
        {
            problem = "A unit with a system needs a code.";
            return null;
        }

        var prefix = read.Prefix ?? Prefix.Eq;
        if (Bounds(read.Text, prefix) is not var (from, to, lo, hi))
        {
            problem = "It is a number that SQL cannot hold here.";
            return null;
        }

        return new SearchNumber(prefix, from, to, lo, hi, read.System, read.Code);
    }

    private static string? Empty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    // The range [from, to) of the written number and the ap bounds. Null when the text is not a number or it does
    // not fit a decimal.
    private static (decimal From, decimal To, decimal Lo, decimal Hi)? Bounds(string text, Prefix prefix)
    {
        if (NumberPattern().Match(text) is not { Success: true } match)
        {
            return null;
        }

        var whole = match.Groups[2].Value.TrimStart('0');
        var fraction = match.Groups[3].Value;
        if (match.Groups[2].Length + fraction.Length == 0 || whole.Length + fraction.Length > MaxDigits)
        {
            return null;
        }

        var exponent = 0;
        var hasExponent = match.Groups[4].Success;
        if (hasExponent && (!int.TryParse(match.Groups[4].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent) || Math.Abs(exponent) > MaxDigits))
        {
            return null;
        }

        var negative = match.Groups[1].Value == "-";
        var digits = (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? string.Empty : "." + fraction);
        if (!decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        // The place of the half unit as a power of ten. An exponent form has one more digit than its mantissa shows.
        var halfPlace = hasExponent ? exponent - fraction.Length - 1 : -fraction.Length;
        if (fraction.Length - exponent > MaxDigits - 1 || halfPlace < -MaxDigits + 1 || halfPlace > MaxDigits - 1)
        {
            return null;
        }

        try
        {
            for (var i = 0; i < Math.Abs(exponent); i++)
            {
                number = exponent > 0 ? checked(number * 10) : number / 10;
            }

            var half = 0.5m;
            for (var i = 0; i < Math.Abs(halfPlace); i++)
            {
                half = halfPlace > 0 ? checked(half * 10) : half / 10;
            }

            if (negative)
            {
                number = -number;
            }

            var tenth = prefix == Prefix.Ap ? number / 10 : 0;
            var a = prefix == Prefix.Ap ? number - tenth : 0;
            var b = prefix == Prefix.Ap ? number + tenth : 0;
            return (checked(number - half), checked(number + half), Math.Min(a, b), Math.Max(a, b));
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    // The condition of one search value on the value at a field.
    private static void Value(WriterContext context, SqlText sql, string row, string field, Kind kind, SearchNumber search)
    {
        var range = kind == Kind.Range;
        var rule = RuleOf(search.Prefix, point: !range);
        var unit = search.Code is not null;
        var conjuncts = (rule.All ? rule.Terms.Length : 1) + (unit ? (range || (kind != Kind.Money && search.System is not null) ? 2 : 1) : 0);
        if (conjuncts > 1)
        {
            sql.Sql("(");
        }

        var group = !rule.All && rule.Terms.Length > 1;
        if (group)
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
            var bound = BoundOf(search, term.Bound);
            if (range)
            {
                RangeTerm(context, sql, row, field, term, bound);
            }
            else
            {
                Compare(sql, () => context.Column(sql, row, kind == Kind.Number ? field : PathWalk.Join(field, "value")), term.Op, bound);
            }
        }

        if (group)
        {
            sql.Sql(")");
        }

        if (unit)
        {
            if (range)
            {
                foreach (var end in new[] { "low", "high" })
                {
                    var endField = PathWalk.Join(field, end);
                    sql.Sql(" AND (");
                    context.Column(sql, row, PathWalk.Join(endField, "value")).Sql(" IS NULL OR ");
                    Unit(context, sql, row, endField, kind, search, brackets: true);
                    sql.Sql(")");
                }
            }
            else
            {
                sql.Sql(" AND ");
                Unit(context, sql, row, field, kind, search, brackets: false);
            }
        }

        if (conjuncts > 1)
        {
            sql.Sql(")");
        }
    }

    // The unit part on a quantity at a field.
    private static void Unit(WriterContext context, SqlText sql, string row, string field, Kind kind, SearchNumber search, bool brackets)
    {
        if (kind == Kind.Money)
        {
            context.Column(sql, row, PathWalk.Join(field, "currency")).Sql(" = ").Value(search.Code!, SqlType.String);
            return;
        }

        if (search.System is null)
        {
            sql.Sql("(");
            context.Column(sql, row, PathWalk.Join(field, "code")).Sql(" = ").Value(search.Code!, SqlType.String).Sql(" OR ");
            context.Column(sql, row, PathWalk.Join(field, "unit")).Sql(" = ").Value(search.Code!, SqlType.String).Sql(")");
            return;
        }

        if (brackets)
        {
            sql.Sql("(");
        }

        context.Column(sql, row, PathWalk.Join(field, "system")).Sql(" = ").Value(search.System, SqlType.String).Sql(" AND ");
        context.Column(sql, row, PathWalk.Join(field, "code")).Sql(" = ").Value(search.Code!, SqlType.String);
        if (brackets)
        {
            sql.Sql(")");
        }
    }

    // A term on a Range. A missing low is before any bound. A missing high is after any bound. Either needs the other
    // end. A Range with neither has no value.
    private static void RangeTerm(WriterContext context, SqlText sql, string row, string field, Term term, decimal bound)
    {
        var (own, other) = term.Side == Side.First ? ("low", "high") : ("high", "low");
        var ownField = PathWalk.Join(PathWalk.Join(field, own), "value");
        var open = term.Side == Side.First ? term.Op != Op.AtLeast : term.Op == Op.AtLeast;
        if (open)
        {
            sql.Sql("(");
        }

        Compare(sql, () => context.Column(sql, row, ownField), term.Op, bound);
        if (open)
        {
            sql.Sql(" OR (");
            context.Column(sql, row, ownField).Sql(" IS NULL AND ");
            context.Column(sql, row, PathWalk.Join(PathWalk.Join(field, other), "value")).Sql(" IS NOT NULL))");
        }
    }

    private static void Compare(SqlText sql, Action stored, Op op, decimal bound)
    {
        stored();
        sql.Sql(op switch
        {
            Op.AtLeast => " >= ",
            Op.Below => " < ",
            _ => " <= ",
        });
        sql.Value(bound.ToString(CultureInfo.InvariantCulture), SqlType.Float64);
    }

    private static decimal BoundOf(SearchNumber search, Bound bound) => bound switch
    {
        Bound.From => search.From,
        Bound.To => search.To,
        Bound.Lo => search.Lo,
        _ => search.Hi,
    };

    // The prefixes on a stored range [first, last] and a search range [from, to). A stored single value is a range with
    // the same first and last. There sa is gt and eb is lt. ge is first >= from and le is last < to.
    private static Rule RuleOf(Prefix prefix, bool point) => (prefix, point) switch
    {
        (Prefix.Ge, true) => new([new(Side.First, Op.AtLeast, Bound.From)], All: true),
        (Prefix.Le, true) => new([new(Side.Last, Op.Below, Bound.To)], All: true),
        (Prefix.Sa, true) => RuleOf(Prefix.Gt, point: false),
        (Prefix.Eb, true) => RuleOf(Prefix.Lt, point: false),
        _ => RuleOf(prefix),
    };

    private static Rule RuleOf(Prefix prefix) => prefix switch
    {
        Prefix.Eq => new([new(Side.First, Op.AtLeast, Bound.From), new(Side.Last, Op.Below, Bound.To)], All: true),
        Prefix.Ne => new([new(Side.First, Op.Below, Bound.From), new(Side.Last, Op.AtLeast, Bound.To)], All: false),
        Prefix.Gt => new([new(Side.Last, Op.AtLeast, Bound.To)], All: true),
        Prefix.Lt => new([new(Side.First, Op.Below, Bound.From)], All: true),
        Prefix.Ge => new([new(Side.First, Op.AtLeast, Bound.From), new(Side.Last, Op.AtLeast, Bound.To)], All: false),
        Prefix.Le => new([new(Side.First, Op.Below, Bound.From), new(Side.Last, Op.Below, Bound.To)], All: false),
        Prefix.Sa => new([new(Side.First, Op.AtLeast, Bound.To)], All: true),
        Prefix.Eb => new([new(Side.Last, Op.Below, Bound.From)], All: true),

        // ap: the range of plus or minus a tenth overlaps the stored range. Read lets no other prefix through.
        _ => new([new(Side.First, Op.AtMost, Bound.Hi), new(Side.Last, Op.AtLeast, Bound.Lo)], All: true),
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

    // [sign] digits [. digits] [e [sign] digits], as the core reads a number. A number may start with the point.
    [GeneratedRegex(@"^([+-]?)([0-9]*)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();
}
