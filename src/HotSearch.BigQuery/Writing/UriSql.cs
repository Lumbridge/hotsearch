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
/// text. <c>_profile=http://example.org/x</c> does not match a stored <c>http://example.org/x|1.0</c>.
/// </para>
/// </remarks>
internal static class UriSql
{
    /// <summary>Writes the condition for one column path.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        if (criterion.Modifier is not (null or Modifier.Above or Modifier.Below))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:{ModifierName(criterion.Modifier.Value)} has no SQL.");
        }

        var name = criterion.Modifier is null ? criterion.Code : $"{criterion.Code}:{ModifierName(criterion.Modifier.Value)}";
        if (path.Type is not ("uri" or "url" or "canonical"))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. SQL cannot search its {path.Type} values.");
        }

        if (criterion.Values.Count == 0 || criterion.Values.Any(v => v is not TextValue { Text.Length: > 0 }))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. It needs a text value.");
        }

        var values = criterion.Values.Select(v => ((TextValue)v).Text).ToList();
        var modifier = criterion.Modifier;
        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
            PathWalk.Alternatives(sql, values, v => Test(context, sql, leafRow, field, modifier, v)));
        return true;
    }

    private static void Test(WriterContext context, SqlText sql, string row, string field, Modifier? modifier, string value)
    {
        void Column() => context.Column(sql, row, field);
        switch (modifier)
        {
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
                sql.Sql(", CONCAT(").Value(value, SqlType.String).Sql(", '/')))");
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
