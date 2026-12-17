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
/// A stored value is one point. <c>gt</c>, <c>ge</c>, <c>lt</c> and <c>le</c> compare it with the number as written.
/// <c>sa</c> is <c>gt</c> and <c>eb</c> is <c>lt</c> there. <c>eq</c> and <c>ne</c> use the range of the precision.
/// <c>ne</c> needs a value. It is written as the two sides of the range. A NULL gives no match. A Range target has a
/// low and a high end. A missing end is open. A Range with neither has no value.
/// </para>
/// <para>
/// A Quantity with a <c>comparator</c> is a range with one open end. The SQL has a branch for each comparator. A
/// comparator that is not one of the four matches nothing. A SimpleQuantity has no comparator column and is a point.
/// A Range target follows the same rules as that open range.
/// </para>
/// <para>
/// The unit part of a quantity: a system and a code compare <c>system</c> and <c>code</c>. A code alone compares
/// <c>code</c> or <c>unit</c>. A number alone matches any unit. Nothing is converted. Money compares the unit with
/// <c>currency</c>. Money has no comparator.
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
        Above,
        Below,
        AtMost,
    }

    // From and To are the search range [From, To). Value is the number itself. Lo and Hi are the bounds of ap, both
    // inclusive.
    private enum Bound
    {
        From,
        To,
        Value,
        Lo,
        Hi,
    }

    // The stored comparator of a Quantity: none or one of the four that FHIR has.
    private enum Comparator
    {
        None,
        Less,
        LessOrEqual,
        GreaterOrEqual,
        Greater,
    }

    // A rule is its terms joined with AND or OR. It can also be a test that the stored value is there or one that never
    // matches.
    private enum Special
    {
        None,
        HasValue,
        Never,
    }

    private readonly record struct Term(Side Side, Op Op, Bound Bound);

    private sealed record Rule(Term[] Terms, bool All, Special Special = Special.None);

    /// <summary>A search value: its range, the number, the ap bounds and its unit part.</summary>
    internal sealed record SearchNumber(Prefix Prefix, decimal From, decimal To, decimal Value, decimal Lo, decimal Hi, string? System, string? Code);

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

        var kind = KindOf(path.Type);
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

    /// <summary>True for the types of a choice that this writer searches.</summary>
    internal static bool Searches(string type) => KindOf(type) is not null;

    /// <summary>What a value of the type is. Null for a type that this writer does not search.</summary>
    internal static Kind? KindOf(string type) => type switch
    {
        "integer" or "positiveInt" or "unsignedInt" or "decimal" => Kind.Number,
        "Quantity" or "Age" or "Count" or "Distance" or "Duration" or "SimpleQuantity" => Kind.Quantity,
        "Money" => Kind.Money,
        "Range" => Kind.Range,
        _ => null,
    };

    /// <summary>What a number or quantity value is.</summary>
    internal enum Kind
    {
        /// <summary>A decimal or an integer: the column itself.</summary>
        Number,

        /// <summary>A Quantity and its profiles, such as Age: value, comparator, unit, system and code.</summary>
        Quantity,

        /// <summary>Money: value and currency.</summary>
        Money,

        /// <summary>A Range: low and high.</summary>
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
        if (Bounds(read.Text, prefix) is not var (from, to, number, lo, hi))
        {
            problem = "It is not a number SQL can hold.";
            return null;
        }

        return new SearchNumber(prefix, from, to, number, lo, hi, read.System, read.Code);
    }

    private static string? Empty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    // The range [from, to) of the written number and the ap bounds. Null when the text is not a number or it does
    // not fit a decimal.
    private static (decimal From, decimal To, decimal Value, decimal Lo, decimal Hi)? Bounds(string text, Prefix prefix)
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
        if (hasExponent && (!int.TryParse(match.Groups[4].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent) || exponent is < -MaxDigits or > MaxDigits))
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
        if (fraction.Length - exponent > MaxDigits - 1 || halfPlace is < -MaxDigits + 1 or > MaxDigits - 1)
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
            return (checked(number - half), checked(number + half), number, Math.Min(a, b), Math.Max(a, b));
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
        var comparator = kind == Kind.Quantity && HasComparator(context, row, field);
        var unit = search.Code is not null;
        var rule = range ? RangeRule(search.Prefix) : PointRule(search.Prefix, Comparator.None);
        var numberParts = comparator || rule.Special != Special.None ? 1 : rule.All ? rule.Terms.Length : 1;
        var conjuncts = numberParts + (unit ? (range || (kind != Kind.Money && search.System is not null) ? 2 : 1) : 0);
        if (conjuncts > 1)
        {
            sql.Sql("(");
        }

        if (comparator)
        {
            WithComparator(context, sql, row, field, search);
        }
        else
        {
            var stored = kind == Kind.Number ? field : PathWalk.Join(field, "value");
            WriteRule(context, sql, row, field, stored, rule, search, range);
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

    /// <summary>
    /// True when the column has a comparator next to its value. A SimpleQuantity has none. An extension column is not
    /// in the layout. The column list says whether its quantity has one.
    /// </summary>
    internal static bool HasComparator(WriterContext context, string row, string field)
    {
        var table = context.TableOf(row);
        var comparator = context.FieldPath(row, PathWalk.Join(field, "comparator"));
        return context.Layout.Shape(table, comparator) is not null || context.Columns?.Has(table, comparator) == true;
    }

    // One branch for each stored comparator. A comparator that is not one of the four matches nothing. A NULL is never a
    // match: a branch that is NULL is not TRUE.
    private static void WithComparator(WriterContext context, SqlText sql, string row, string field, SearchNumber search)
    {
        var comparator = PathWalk.Join(field, "comparator");
        var stored = PathWalk.Join(field, "value");
        sql.Sql("CASE WHEN ");
        context.Column(sql, row, comparator).Sql(" IS NULL THEN ");
        WriteRule(context, sql, row, field, stored, PointRule(search.Prefix, Comparator.None), search, range: false);
        foreach (var (kind, text) in new[] { (Comparator.Less, "'<'"), (Comparator.LessOrEqual, "'<='"), (Comparator.GreaterOrEqual, "'>='"), (Comparator.Greater, "'>'") })
        {
            var branch = PointRule(search.Prefix, kind);
            if (branch.Special == Special.Never)
            {
                continue;
            }

            sql.Sql(" WHEN ");
            context.Column(sql, row, comparator).Sql(" = " + text + " THEN ");
            WriteRule(context, sql, row, field, stored, branch, search, range: false);
        }

        sql.Sql(" ELSE FALSE END");
    }

    private static void WriteRule(WriterContext context, SqlText sql, string row, string field, string stored, Rule rule, SearchNumber search, bool range)
    {
        switch (rule.Special)
        {
            case Special.Never:
                sql.Sql("FALSE");
                return;
            case Special.HasValue:
                context.Column(sql, row, stored).Sql(" IS NOT NULL");
                return;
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
                Compare(sql, () => context.Column(sql, row, stored), term.Op, bound);
            }
        }

        if (group)
        {
            sql.Sql(")");
        }
    }

    // The unit part on a quantity at a field.
    private static void Unit(WriterContext context, SqlText sql, string row, string field, Kind kind, SearchNumber search, bool brackets) =>
        UnitCondition(sql, kind, search.System, search.Code!, brackets, name => context.Column(sql, row, PathWalk.Join(field, name)));

    /// <summary>
    /// Writes the condition of a unit on a quantity or money. A system and a code compare <c>system</c> and
    /// <c>code</c>. A code alone compares <c>code</c> or <c>unit</c>. Money compares <c>currency</c>. A measure in a
    /// named unit uses it too.
    /// </summary>
    /// <param name="sql">The text to write to.</param>
    /// <param name="kind">A quantity or money.</param>
    /// <param name="system">The system of the unit. Null for none.</param>
    /// <param name="code">The code of the unit.</param>
    /// <param name="brackets">True to put a system and a code in brackets.</param>
    /// <param name="field">Writes a field of the stored value, such as code.</param>
    internal static void UnitCondition(SqlText sql, Kind kind, string? system, string code, bool brackets, Action<string> field)
    {
        if (kind == Kind.Money)
        {
            field("currency");
            sql.Sql(" = ").Value(code, SqlType.String);
            return;
        }

        if (system is null)
        {
            sql.Sql("(");
            field("code");
            sql.Sql(" = ").Value(code, SqlType.String).Sql(" OR ");
            field("unit");
            sql.Sql(" = ").Value(code, SqlType.String).Sql(")");
            return;
        }

        if (brackets)
        {
            sql.Sql("(");
        }

        field("system");
        sql.Sql(" = ").Value(system, SqlType.String).Sql(" AND ");
        field("code");
        sql.Sql(" = ").Value(code, SqlType.String);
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
        var open = term.Side == Side.First ? term.Op is Op.Below or Op.AtMost : term.Op is Op.AtLeast or Op.Above;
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
            Op.Above => " > ",
            Op.Below => " < ",
            _ => " <= ",
        });
        sql.Value(bound.ToString(CultureInfo.InvariantCulture), SqlType.Float64);
    }

    private static decimal BoundOf(SearchNumber search, Bound bound) => bound switch
    {
        Bound.From => search.From,
        Bound.To => search.To,
        Bound.Value => search.Value,
        Bound.Lo => search.Lo,
        _ => search.Hi,
    };

    private static Rule Of(bool all, params Term[] terms) => new(terms, all);

    private static readonly Rule Has = new([], true, Special.HasValue);
    private static readonly Rule Never = new([], true, Special.Never);

    // The prefixes on a stored value. A value with no comparator is one point. A comparator makes it a range with one
    // open end: < v is (-inf, v), <= v is (-inf, v], >= v is [v, inf) and > v is (v, inf). eq and ne use the range of
    // the search value's precision. gt, ge, lt and le ask whether some stored value is greater than, at least, less
    // than or at most the number. sa and eb ask it of every stored value. ap overlaps the number plus or minus a tenth.
    // An open range is never inside the search range.
    private static Rule PointRule(Prefix prefix, Comparator comparator)
    {
        var point = comparator == Comparator.None;
        var below = comparator is Comparator.Less or Comparator.LessOrEqual;
        var above = comparator is Comparator.Greater or Comparator.GreaterOrEqual;
        return prefix switch
        {
            Prefix.Eq => point ? Of(true, new Term(Side.First, Op.AtLeast, Bound.From), new Term(Side.Last, Op.Below, Bound.To)) : Never,
            Prefix.Ne => point ? Of(false, new Term(Side.First, Op.Below, Bound.From), new Term(Side.Last, Op.AtLeast, Bound.To)) : Has,
            Prefix.Gt => below || point ? Of(true, new Term(Side.First, Op.Above, Bound.Value)) : Has,
            Prefix.Ge => point || comparator == Comparator.LessOrEqual ? Of(true, new Term(Side.First, Op.AtLeast, Bound.Value))
                : comparator == Comparator.Less ? Of(true, new Term(Side.First, Op.Above, Bound.Value)) : Has,
            Prefix.Lt => above || point ? Of(true, new Term(Side.First, Op.Below, Bound.Value)) : Has,
            Prefix.Le => point || comparator == Comparator.GreaterOrEqual ? Of(true, new Term(Side.First, Op.AtMost, Bound.Value))
                : comparator == Comparator.Greater ? Of(true, new Term(Side.First, Op.Below, Bound.Value)) : Has,
            Prefix.Sa => point || comparator == Comparator.GreaterOrEqual ? Of(true, new Term(Side.First, Op.Above, Bound.Value))
                : comparator == Comparator.Greater ? Of(true, new Term(Side.First, Op.AtLeast, Bound.Value)) : Never,
            Prefix.Eb => point || comparator == Comparator.LessOrEqual ? Of(true, new Term(Side.First, Op.Below, Bound.Value))
                : comparator == Comparator.Less ? Of(true, new Term(Side.First, Op.AtMost, Bound.Value)) : Never,

            // ap: the range of plus or minus a tenth overlaps the stored range. Read lets no other prefix through.
            _ => comparator switch
            {
                Comparator.None => Of(true, new Term(Side.First, Op.AtMost, Bound.Hi), new Term(Side.Last, Op.AtLeast, Bound.Lo)),
                Comparator.Less => Of(true, new Term(Side.First, Op.Above, Bound.Lo)),
                Comparator.LessOrEqual => Of(true, new Term(Side.First, Op.AtLeast, Bound.Lo)),
                Comparator.Greater => Of(true, new Term(Side.First, Op.Below, Bound.Hi)),
                _ => Of(true, new Term(Side.First, Op.AtMost, Bound.Hi)),
            },
        };
    }

    // The same rules on a Range target [low, high], both ends inclusive. First is the low end and Last the high end. A
    // missing end is open.
    private static Rule RangeRule(Prefix prefix) => prefix switch
    {
        Prefix.Eq => Of(true, new Term(Side.First, Op.AtLeast, Bound.From), new Term(Side.Last, Op.Below, Bound.To)),
        Prefix.Ne => Of(false, new Term(Side.First, Op.Below, Bound.From), new Term(Side.Last, Op.AtLeast, Bound.To)),
        Prefix.Gt => Of(true, new Term(Side.Last, Op.Above, Bound.Value)),
        Prefix.Ge => Of(true, new Term(Side.Last, Op.AtLeast, Bound.Value)),
        Prefix.Lt => Of(true, new Term(Side.First, Op.Below, Bound.Value)),
        Prefix.Le => Of(true, new Term(Side.First, Op.AtMost, Bound.Value)),
        Prefix.Sa => Of(true, new Term(Side.First, Op.Above, Bound.Value)),
        Prefix.Eb => Of(true, new Term(Side.Last, Op.Below, Bound.Value)),
        _ => Of(true, new Term(Side.First, Op.AtMost, Bound.Hi), new Term(Side.Last, Op.AtLeast, Bound.Lo)),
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
