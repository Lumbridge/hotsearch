using System.Globalization;
using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes the SELECT of a breakdown: one row for each group with its measures. <see cref="GroupSql"/> writes the values
/// of each group.
/// </summary>
/// <remarks>
/// <para>
/// The statement has one clause on each line and one output column on each line of the SELECT list:
/// </para>
/// <code>
/// SELECT
///   t.gender AS gender,
///   COUNT(DISTINCT t.id) AS count
/// FROM `dataset.Patient` AS t
/// LEFT JOIN UNNEST(...) AS g1
/// WHERE ...
/// GROUP BY 1
/// ORDER BY 1 ASC NULLS LAST
/// </code>
/// <para>
/// GROUP BY and ORDER BY use the positions of the columns (R235). An output name never meets a column of the table.
/// The rows go by the groups in order. A group with no value sorts last. A count is <c>COUNT(DISTINCT t.id)</c>
/// (R236). A record with several values in a group counts once in each of their rows and never twice in one. The
/// WHERE is the WHERE of the request with no breakdown. Its UNNEST aliases start at c1 again. With a top N the rows go
/// by the first measure, largest first. The groups come next. LIMIT keeps the first N as a value. Only a count has SQL
/// here.
/// </para>
/// </remarks>
internal static class BreakdownSql
{
    /// <summary>Writes the statement of a breakdown on the table of a type.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, SearchRequest request, string type, Breakdown breakdown, SqlText sql)
    {
        var row = context.MainTableAlias(type);
        var names = new OutputNames();
        var columns = new List<(Action Write, string Name)>();
        var joins = new List<(GroupSql.Group Group, string Alias)>();
        foreach (var grouping in breakdown.Groups)
        {
            if (GroupSql.Read(context, row, grouping) is not { } group)
            {
                continue;
            }

            string? join = null;
            if (group.Form == GroupSql.Form.Join)
            {
                join = "g" + (joins.Count + 1).ToString(CultureInfo.InvariantCulture);
                joins.Add((group, join));
            }

            for (var i = 0; i < group.Parts.Count; i++)
            {
                var part = i;
                columns.Add((() => GroupSql.WriteColumn(context, row, group, part, join, sql), names.Add(group.Code, group.Parts[i].Suffix)));
            }
        }

        var groupColumns = columns.Count;
        foreach (var measure in breakdown.Measures)
        {
            if (measure.Kind != MeasureKind.Count)
            {
                context.Error(BigQueryMessageCodes.NotInSql, "A breakdown has SQL only for a count. An average, a smallest or a largest value has none.");
                continue;
            }

            columns.Add((() => context.Column(sql.Sql("COUNT(DISTINCT "), row, "id").Sql(")"), names.Add("count")));
        }

        sql.Sql("SELECT");
        for (var i = 0; i < columns.Count; i++)
        {
            sql.Sql(i == 0 ? "\n  " : ",\n  ");
            columns[i].Write();
            sql.Sql(" AS ").Field(columns[i].Name);
        }

        sql.Sql("\nFROM ").Table(context.Dataset, type).Sql($" AS {row}");
        foreach (var (group, alias) in joins)
        {
            sql.Sql("\nLEFT JOIN UNNEST(");
            GroupSql.WriteValues(context, row, group, sql);
            sql.Sql($") AS {alias}");
        }

        // Each alias of the joins is inside a subquery that has ended. The WHERE then reads as it does with no breakdown.
        context.RestartUnnestAliases();
        RequestWriter.WriteWhere(context, request, type, row, sql);

        var positions = Enumerable.Range(1, groupColumns).Select(p => p.ToString(CultureInfo.InvariantCulture)).ToList();
        if (positions.Count > 0)
        {
            sql.Sql("\nGROUP BY " + string.Join(", ", positions));
            sql.Sql("\nORDER BY ");
            if (breakdown.Top is not null && columns.Count > groupColumns)
            {
                sql.Sql((groupColumns + 1).ToString(CultureInfo.InvariantCulture) + " DESC, ");
            }

            sql.Sql(string.Join(", ", positions.Select(p => p + " ASC NULLS LAST")));
        }

        if (breakdown.Top is { } top)
        {
            sql.Sql("\nLIMIT ").Value(top.ToString(CultureInfo.InvariantCulture), SqlType.Int64);
        }

        return !context.HasErrors;
    }
}
