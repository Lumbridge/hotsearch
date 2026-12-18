using System.Globalization;
using System.Text;
using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// SQL for string parameters. A plain search ignores case and accents. It matches the start of the text. A string
/// search on a HumanName or an Address looks at each of the string parts that the FHIR search page lists.
/// </summary>
/// <remarks>
/// <para>
/// <c>:exact</c> is equality. It keeps case and accents. <c>:contains</c> uses the same folding as the plain search on
/// both sides and tests with <c>STRPOS</c>. The text is never a pattern. A <c>%</c> or an <c>_</c> in the value needs
/// no escape. A <c>LIKE</c> would need an escape for them and the folding of an escaped pattern is easy to get wrong.
/// </para>
/// <para>
/// The folding is done in SQL: NFD form with the marks taken out and then lower case. The same expression is written
/// for the column and for the value. A character without a decomposition (such as the Danish o with a stroke) keeps its
/// form on both sides.
/// </para>
/// <para>
/// In <c>_filter</c>, <c>eq</c>, <c>ne</c> and <c>ew</c> fold both sides the same way (R243). <c>ne</c> is "a value
/// is unequal". A value that is not there is not unequal. Its test is NULL and never matches.
/// </para>
/// <para>
/// <c>phonetic</c> needs a sounds-like match. SQL has none that the specification names. It gives an error. A type
/// that the writer does not know gives an error too. It never gives a wider match.
/// </para>
/// </remarks>
internal static class StringSql
{
    private enum Mode
    {
        StartsWith,
        Exact,
        Contains,
        Equal,
        NotEqual,
        EndsWith,
    }

    // The string parts of a HumanName and an Address as the search page lists them. A star means that it repeats.
    private static readonly string[] HumanNameParts = ["text", "family", "given*", "prefix*", "suffix*"];
    private static readonly string[] AddressParts = ["text", "line*", "city", "district", "state", "postalCode", "country"];

    /// <summary>Writes the condition for one column path.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        var mode = criterion.Modifier switch
        {
            null => Mode.StartsWith,
            Modifier.Exact => Mode.Exact,
            Modifier.Contains => Mode.Contains,
            _ => (Mode?)null,
        };
        if (mode is null)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:{ModifierName(criterion.Modifier!.Value)} has no SQL.");
        }

        var name = criterion.Modifier is null ? criterion.Code : $"{criterion.Code}:{ModifierName(criterion.Modifier.Value)}";
        return Write(context, row, path, criterion, mode.Value, name, sql);
    }

    /// <summary>Writes a <c>_filter</c> operator that no string search has: <c>eq</c>, <c>ne</c> or <c>ew</c>.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteFilter(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, FilterOperator op, SqlText sql)
    {
        Mode? mode = op switch
        {
            FilterOperator.Eq => Mode.Equal,
            FilterOperator.Ne => Mode.NotEqual,
            FilterOperator.Ew => Mode.EndsWith,
            _ => null,
        };
        return mode is null
            ? context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL.")
            : Write(context, row, path, criterion, mode.Value, criterion.Code, sql);
    }

    // Writes the condition in a mode. The name is the parameter and modifier that the messages name.
    private static bool Write(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, Mode mode, string name, SqlText sql)
    {
        if (Problem(path.Type, mode, criterion) is { } problem)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. {problem}");
        }

        var values = criterion.Values.Select(v => ((TextValue)v).Text).ToList();
        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
        {
            switch (path.Type)
            {
                case "HumanName":
                    Parts(context, sql, leafRow, field, HumanNameParts, mode, values);
                    break;
                case "Address":
                    Parts(context, sql, leafRow, field, AddressParts, mode, values);
                    break;
                default:
                    PathWalk.Alternatives(sql, values, v => Test(context, sql, leafRow, field, mode, v));
                    break;
            }
        });
        return true;
    }

    /// <summary>
    /// Writes a test that the column starts with the value. Both sides lose their accents and their case first. The
    /// value goes in as a literal or a parameter.
    /// </summary>
    /// <param name="sql">The text to write to.</param>
    /// <param name="column">Writes the column. It writes one term and records the column's use.</param>
    /// <param name="value">The text that the column must start with.</param>
    internal static void StartsWithFolded(SqlText sql, Action<SqlText> column, string value)
    {
        sql.Sql("STARTS_WITH(");
        Folded(sql, column);
        sql.Sql(", ");
        Folded(sql, s => s.Value(value, SqlType.String));
        sql.Sql(")");
    }

    /// <summary>Writes a test that the column has the value anywhere in it. Both sides are folded the same way.</summary>
    internal static void ContainsFolded(SqlText sql, Action<SqlText> column, string value)
    {
        sql.Sql("STRPOS(");
        Folded(sql, column);
        sql.Sql(", ");
        Folded(sql, s => s.Value(value, SqlType.String));
        sql.Sql(") > 0");
    }

    private static void Folded(SqlText sql, Action<SqlText> term)
    {
        sql.Sql("LOWER(REGEXP_REPLACE(NORMALIZE(");
        term(sql);
        sql.Sql(@", NFD), r'\pM', ''))");
    }

    // The reason that the SQL cannot write this search. Null when it can. It never repeats a value.
    /// <summary>True for the types of a choice that this writer searches.</summary>
    internal static bool Searches(string type) => type is "string" or "markdown" or "HumanName" or "Address";

    private static string? Problem(string type, Mode mode, ParameterCriterion criterion)
    {
        if (criterion.Code == "phonetic")
        {
            return "It needs a sounds-like match.";
        }

        if (!Searches(type))
        {
            return $"SQL cannot search its {type} values.";
        }

        var values = criterion.Values;
        if (values.Count == 0)
        {
            return "It has no value.";
        }

        if (values.Any(v => v is not TextValue))
        {
            return "It takes text.";
        }

        // An empty value is not a search. Marks alone are taken out by the folding and leave nothing.
        if (values.Any(v => ((TextValue)v).Text.Length == 0 || (mode != Mode.Exact && IsOnlyMarks(((TextValue)v).Text))))
        {
            return "It has an empty value.";
        }

        return null;
    }

    /// <summary>
    /// True when the text has only combining marks. The folding takes them out and leaves nothing. A search for
    /// nothing would match every value.
    /// </summary>
    internal static bool IsOnlyMarks(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
            {
                return false;
            }
        }

        return true;
    }

    // The parts are alternatives. A repeating part looks in each of its values.
    private static void Parts(WriterContext context, SqlText sql, string row, string field, string[] parts, Mode mode, IReadOnlyList<string> values)
    {
        sql.Sql("(");
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                sql.Sql(" OR ");
            }

            var repeats = parts[i].EndsWith('*');
            var part = PathWalk.Join(field, parts[i].TrimEnd('*'));
            if (!repeats)
            {
                PathWalk.Alternatives(sql, values, v => Test(context, sql, row, part, mode, v));
                continue;
            }

            var alias = context.NextUnnestAlias(row, part);
            sql.Sql("EXISTS (SELECT 1 FROM UNNEST(");
            context.Column(sql, row, part).Sql($") AS {alias} WHERE ");
            PathWalk.Alternatives(sql, values, v => Test(context, sql, alias, string.Empty, mode, v));
            sql.Sql(")");
        }

        sql.Sql(")");
    }

    private static void Test(WriterContext context, SqlText sql, string row, string field, Mode mode, string value)
    {
        switch (mode)
        {
            case Mode.Exact:
                context.Column(sql, row, field).Sql(" = ").Value(value, SqlType.String);
                break;
            case Mode.Contains:
                ContainsFolded(sql, s => context.Column(s, row, field), value);
                break;
            case Mode.Equal or Mode.NotEqual:
                Folded(sql, s => context.Column(s, row, field));
                sql.Sql(mode == Mode.Equal ? " = " : " <> ");
                Folded(sql, s => s.Value(value, SqlType.String));
                break;
            case Mode.EndsWith:
                sql.Sql("ENDS_WITH(");
                Folded(sql, s => context.Column(s, row, field));
                sql.Sql(", ");
                Folded(sql, s => s.Value(value, SqlType.String));
                sql.Sql(")");
                break;
            default:
                StartsWithFolded(sql, s => context.Column(s, row, field), value);
                break;
        }
    }

    private static string ModifierName(Modifier modifier) => modifier switch
    {
        Modifier.Exact => "exact",
        Modifier.Contains => "contains",
        Modifier.Text => "text",
        Modifier.Not => "not",
        Modifier.Above => "above",
        Modifier.Below => "below",
        Modifier.In => "in",
        Modifier.NotIn => "not-in",
        Modifier.OfType => "of-type",
        Modifier.Identifier => "identifier",
        Modifier.CodeText => "code-text",
        Modifier.TextAdvanced => "text-advanced",
        _ => "this modifier",
    };
}
