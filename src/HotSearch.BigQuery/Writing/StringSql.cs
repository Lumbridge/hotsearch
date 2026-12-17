using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// SQL for string matches. A string search ignores case and accents. It matches the start of the text.
/// </summary>
internal static class StringSql
{
    /// <summary>
    /// Writes a test that the column starts with the value. Both sides lose their accents and their case first. The
    /// value goes in as a literal or a parameter.
    /// </summary>
    /// <param name="sql">The text to write to.</param>
    /// <param name="column">Writes the column. It writes one term and records the column's use.</param>
    /// <param name="value">The text that the column must start with.</param>
    internal static void StartsWithFolded(SqlText sql, Action<SqlText> column, string value)
    {
        sql.Sql("STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(");
        column(sql);
        sql.Sql(@", NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE(");
        sql.Value(value, SqlType.String);
        sql.Sql(@", NFD), r'\pM', '')))");
    }
}
