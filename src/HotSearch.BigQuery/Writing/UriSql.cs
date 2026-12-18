using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// SQL for uri parameters. A plain search is exact equality. <c>:below</c> and <c>:above</c> compare on path segments.
/// </summary>
/// <remarks>
/// <para>
/// <c>:below</c> matches a uri that is the value or that continues it after a <c>/</c>. A value that ends with
/// <c>/</c> is already a segment boundary: it matches the uris that start with it. <c>:above</c> matches a uri that
/// the value is or continues after a <c>/</c>. A uri is not folded. Case and accents matter.
/// </para>
/// <para>
/// A canonical is searched as the text that it is. The R4 uri search is exact. A version after <c>|</c> is part of the
/// text. <c>_profile=http://example.org/x</c> does not match a stored <c>http://example.org/x|1.0</c>. The exception is
/// <c>:below</c>. R4 says that it controls whether the version counts. A value with no version also matches each
/// stored version: the stored text that starts with the value and <c>|</c>. A value with a version has no SQL. R4 does
/// not say where a version prefix ends (whether <c>|1</c> matches <c>|10</c>). <c>:above</c> on a canonical has no SQL
/// because R4 does not define it.
/// </para>
/// <para>
/// In <c>_filter</c>, <c>eq</c> is the plain search. <c>ne</c> is <c>&lt;column&gt; &lt;&gt; &lt;value&gt;</c> on each
/// item. A record with no value does not match. The <c>_filter</c> page has no column for uris. Its other operators
/// have no SQL (R243).
/// </para>
/// </remarks>
internal static class UriSql
{
    /// <summary>True for the types of a choice that this writer searches.</summary>
    internal static bool Searches(string type) => type is "uri" or "url" or "canonical";

    /// <summary>Writes the condition for one column path.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        if (criterion.Modifier is not (null or Modifier.Above or Modifier.Below))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:{ModifierName(criterion.Modifier.Value)} has no SQL.");
        }

        var name = criterion.Modifier is null ? criterion.Code : $"{criterion.Code}:{ModifierName(criterion.Modifier.Value)}";
        return Write(context, row, path, criterion, criterion.Modifier, false, name, sql);
    }

    /// <summary>Writes a <c>_filter</c> <c>eq</c> or <c>ne</c>.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteFilter(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, FilterOperator op, SqlText sql) =>
        op is FilterOperator.Eq or FilterOperator.Ne
            ? Write(context, row, path, criterion, null, op == FilterOperator.Ne, criterion.Code, sql)
            : context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL.");

    // Writes the condition with a modifier or as unequal. The name is the parameter and modifier that the messages name.
    private static bool Write(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, Modifier? modifier, bool unequal, string name, SqlText sql)
    {
        if (!Searches(path.Type))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. SQL cannot search its {path.Type} values.");
        }

        if (criterion.Values.Count == 0 || criterion.Values.Any(v => v is not TextValue { Text.Length: > 0 }))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. It needs a text value.");
        }

        var values = criterion.Values.Select(v => ((TextValue)v).Text).ToList();
        if (path.Type == "canonical" && (criterion.Modifier == Modifier.Above || (criterion.Modifier == Modifier.Below && values.Any(v => v.Contains('|')))))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. A canonical has versions.");
        }

        var versions = path.Type == "canonical";
        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
            PathWalk.Alternatives(sql, values, v => Test(context, sql, leafRow, field, modifier, unequal, v, versions)));
        return true;
    }

    private static void Test(WriterContext context, SqlText sql, string row, string field, Modifier? modifier, bool unequal, string value, bool versions)
    {
        void Column() => context.Column(sql, row, field);
        switch (modifier)
        {
            case null when unequal:
                Column();
                sql.Sql(" <> ").Value(value, SqlType.String);
                break;
            case null:
                Column();
                sql.Sql(" = ").Value(value, SqlType.String);
                break;
            case Modifier.Below when value.EndsWith('/'):
                sql.Sql("STARTS_WITH(");
                Column();
                sql.Sql(", ").Value(value, SqlType.String).Sql(")");
                break;
            case Modifier.Below:
                sql.Sql("(");
                Column();
                sql.Sql(" = ").Value(value, SqlType.String).Sql(" OR STARTS_WITH(");
                Column();
                sql.Sql(", CONCAT(").Value(value, SqlType.String).Sql(", '/'))");
                if (versions)
                {
                    sql.Sql(" OR STARTS_WITH(");
                    Column();
                    sql.Sql(", CONCAT(").Value(value, SqlType.String).Sql(", '|'))");
                }

                sql.Sql(")");
                break;
            default:
                // The stored uri is a prefix of the value. A stored uri that ends with / is a boundary already.
                sql.Sql("(");
                Column();
                sql.Sql(" = ").Value(value, SqlType.String).Sql(" OR STARTS_WITH(").Value(value, SqlType.String).Sql(", IF(ENDS_WITH(");
                Column();
                sql.Sql(", '/'), ");
                Column();
                sql.Sql(", CONCAT(");
                Column();
                sql.Sql(", '/'))))");
                break;
        }
    }

    private static string ModifierName(Modifier modifier) => modifier switch
    {
        Modifier.Above => "above",
        Modifier.Below => "below",
        Modifier.Exact => "exact",
        Modifier.Contains => "contains",
        Modifier.Text => "text",
        Modifier.Not => "not",
        _ => "this modifier",
    };
}
