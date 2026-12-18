using System.Diagnostics;
using System.Globalization;
using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes the SELECT of a breakdown: one row for each group with its measures. <see cref="GroupSql"/> writes the values
/// of each group. <see cref="MeasureSql"/> writes the value and the unit of a measure.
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
/// by the first measure, largest first. The groups come next. LIMIT keeps the first N as a value.
/// </para>
/// <para>
/// An average, a smallest and a largest value read an inner query <c>r</c> (R240). It has one row for each record and
/// group: <c>SELECT DISTINCT</c> the id, the groups, the value and its unit. A record with two equal values of a
/// group then counts once in it. Its lines are indented. The outer query groups the rows of <c>r</c>. A quantity
/// measure is also grouped by its unit after the named groups. The measures are <c>AVG</c>, <c>MIN</c> and
/// <c>MAX</c> of the value. A count is <c>COUNT(DISTINCT r.id)</c>. A unit named in a measure keeps only the records
/// with a value in that unit. A count next to that measure counts only those. A top N over unit groups ranks the rows
/// of every unit together. A note, <c>ranked-across-units</c>, says so. A measure of a kind that is not known has no
/// SQL.
/// </para>
/// <para>
/// A measure of a part, such as a component of an observation, joins the parts after the table as <c>m1</c> (R241).
/// The inner query then has one row for each record, picked part and group. The position of the part is in its
/// <c>SELECT DISTINCT</c>. The condition that picks out the parts is written again on <c>m1</c> after the WHERE of the
/// request. A count next to that measure counts only the records with a picked part. A group on the measured part has
/// no SQL.
/// </para>
/// </remarks>
internal static class BreakdownSql
{
    // The alias of the inner query of the measures.
    private const string Inner = "r";

    // One output column: what writes its value and its name.
    private sealed record Column(Action Write, string Name);

    /// <summary>Writes the statement of a breakdown on the table of a type.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, SearchRequest request, string type, Breakdown breakdown, SqlText sql)
    {
        var row = context.MainTableAlias(type);
        var names = new OutputNames();
        var groups = new List<Column>();
        var joins = new List<(GroupSql.Group Group, string Alias)>();
        var read = new List<GroupSql.Group>();
        foreach (var grouping in breakdown.Groups)
        {
            if (GroupSql.Read(context, row, grouping) is not { } group)
            {
                continue;
            }

            read.Add(group);

            string? join = null;
            if (group.Form == GroupSql.Form.Join)
            {
                join = "g" + (joins.Count + 1).ToString(CultureInfo.InvariantCulture);
                joins.Add((group, join));
            }

            for (var i = 0; i < group.Parts.Count; i++)
            {
                var part = i;
                groups.Add(new Column(() => GroupSql.WriteColumn(context, row, group, part, join, sql), names.Add(group.Code, group.Parts[i].Suffix)));
            }
        }

        // After an error in the measures the counts are still written. The messages of the WHERE are then added too.
        var measures = breakdown.Measures.Where(m => m.Kind != MeasureKind.Count).ToList();
        var unknown = measures.Exists(m => !Enum.IsDefined(m.Kind));
        if (unknown)
        {
            context.Error(BigQueryMessageCodes.NotInSql, "A measure of a kind that is not known has no SQL.");
        }

        if (!unknown && measures.Count > 0 && MeasureSql.Read(context, row, measures, request.Criteria) is { } measured
            && MeasureSql.TryCheckGroups(context, measured, read))
        {
            WriteMeasures(context, request, type, row, breakdown, measured, groups, joins, names, sql);
        }
        else
        {
            WriteCounts(context, request, type, row, breakdown, groups, joins, names, sql);
        }

        return !context.HasErrors;
    }

    // The statement of counts alone: the groups and COUNT(DISTINCT t.id) on the table.
    private static void WriteCounts(
        WriterContext context, SearchRequest request, string type, string row, Breakdown breakdown, List<Column> groups,
        List<(GroupSql.Group Group, string Alias)> joins, OutputNames names, SqlText sql)
    {
        var columns = new List<Column>(groups);
        foreach (var measure in breakdown.Measures)
        {
            if (measure.Kind != MeasureKind.Count)
            {
                continue;
            }

            columns.Add(new Column(() => context.Column(sql.Sql("COUNT(DISTINCT "), row, "id").Sql(")"), names.Add("count")));
        }

        WriteSelect("SELECT", columns, sql);
        WriteFrom(context, request, type, row, null, joins, sql);
        WriteOrder(breakdown, groups.Count, columns.Count > groups.Count, sql);
    }

    // The statement of measures: the groups and units of the inner query r and the measures of its values.
    private static void WriteMeasures(
        WriterContext context, SearchRequest request, string type, string row, Breakdown breakdown, MeasureSql.Measured measured,
        List<Column> groups, List<(GroupSql.Group Group, string Alias)> joins, OutputNames names, SqlText sql)
    {
        // The names of the groups come first. Then come the units, the measures and the inner columns of the record.
        var units = measured.Units.Select(u => (u.Field, Name: names.Add(u.Name))).ToList();
        var measures = breakdown.Measures.Select(m => (m.Kind, Name: names.Add(MeasureName(m.Kind, measured)))).ToList();
        var id = names.Add("id");
        var value = names.Add("value");
        var part = measured.Part is null ? null : names.Add("part");
        if (breakdown.Top is not null && units.Count > 0)
        {
            context.Note(BigQueryMessageCodes.RankedAcrossUnits,
                "The top rows are ranked by their numbers whatever their unit. A unit named in the measure ranks one unit only.");
        }

        var keys = groups.Select(g => g.Name).Concat(units.Select(u => u.Name)).ToList();
        var columns = keys.Select(k => new Column(() => sql.Sql(Inner + ".").Field(k), k)).ToList();
        foreach (var (kind, name) in measures)
        {
            columns.Add(new Column(() => sql.Sql(Aggregate(kind) + Inner + ".").Field(kind == MeasureKind.Count ? id : value).Sql(")"), name));
        }

        WriteSelect("SELECT", columns, sql);
        sql.Sql("\nFROM (");
        sql.Indent += 2;
        sql.Sql("\n");
        // The position of a part keeps apart two parts of a record with the same value.
        List<Column> inner = [new(() => context.Column(sql, row, "id"), id)];
        if (part is not null)
        {
            inner.Add(new(() => sql.Sql(MeasureSql.PartOffset), part));
        }

        inner.AddRange(groups);
        inner.Add(new(() => MeasureSql.WriteValue(context, row, measured, sql), value));
        inner.AddRange(units.Select(u => new Column(() => MeasureSql.WriteUnit(context, row, measured, u.Field, sql), u.Name)));
        WriteSelect("SELECT DISTINCT", inner, sql);
        var where = WriteFrom(context, request, type, row, measured, joins, sql);
        if (measured.Part is not null)
        {
            MeasureSql.WritePick(context, measured, where, sql);
            where = true;
        }

        if (measured.Unit is not null)
        {
            sql.Sql(where ? "\n  AND " : "\nWHERE ");
            MeasureSql.WriteUnitCondition(context, row, measured, sql);
        }

        sql.Indent -= 2;
        sql.Sql($"\n) AS {Inner}");
        WriteOrder(breakdown, keys.Count, measures.Count > 0, sql);
    }

    private static void WriteSelect(string select, List<Column> columns, SqlText sql)
    {
        sql.Sql(select);
        for (var i = 0; i < columns.Count; i++)
        {
            sql.Sql(i == 0 ? "\n  " : ",\n  ");
            columns[i].Write();
            sql.Sql(" AS ").Field(columns[i].Name);
        }
    }

    // FROM the table, the join of the measured parts, the joins of the groups and the WHERE of the request. True when
    // there is a WHERE.
    private static bool WriteFrom(
        WriterContext context, SearchRequest request, string type, string row, MeasureSql.Measured? measured,
        List<(GroupSql.Group Group, string Alias)> joins, SqlText sql)
    {
        sql.Sql("\nFROM ").Table(context.Dataset, context.TableName(type)).Sql($" AS {row}");
        if (measured?.Part is not null)
        {
            MeasureSql.WriteJoin(context, row, measured, sql);
        }

        foreach (var (group, alias) in joins)
        {
            sql.Sql("\nLEFT JOIN UNNEST(");
            GroupSql.WriteValues(context, row, group, sql);
            sql.Sql($") AS {alias}");
        }

        // Each alias of the joins is inside a subquery that has ended. The WHERE then reads as it does with no breakdown.
        context.RestartUnnestAliases();
        var before = sql.Mark();
        RequestWriter.WriteWhere(context, request, type, row, sql);
        return sql.Mark() != before;
    }

    // GROUP BY and ORDER BY the positions of the keys, the first measure first with a top N. Then the LIMIT of a top N.
    private static void WriteOrder(Breakdown breakdown, int keys, bool measures, SqlText sql)
    {
        var positions = Enumerable.Range(1, keys).Select(p => p.ToString(CultureInfo.InvariantCulture)).ToList();
        if (positions.Count > 0)
        {
            sql.Sql("\nGROUP BY " + string.Join(", ", positions));
            sql.Sql("\nORDER BY ");
            if (breakdown.Top is not null && measures)
            {
                sql.Sql((keys + 1).ToString(CultureInfo.InvariantCulture) + " DESC, ");
            }

            sql.Sql(string.Join(", ", positions.Select(p => p + " ASC NULLS LAST")));
        }

        if (breakdown.Top is { } top)
        {
            sql.Sql("\nLIMIT ").Value(top.ToString(CultureInfo.InvariantCulture), SqlType.Int64);
        }
    }

    // The name of a measure, such as average_value for the average of value-quantity. TryWrite has refused a kind that
    // is not known.
    private static string MeasureName(MeasureKind kind, MeasureSql.Measured measured) => kind switch
    {
        MeasureKind.Count => "count",
        MeasureKind.Average => "average_" + measured.Name,
        MeasureKind.Smallest => "smallest_" + measured.Name,
        MeasureKind.Largest => "largest_" + measured.Name,
        _ => throw new UnreachableException("A measure of a kind that is not known reached the SQL."),
    };

    private static string Aggregate(MeasureKind kind) => kind switch
    {
        MeasureKind.Count => "COUNT(DISTINCT ",
        MeasureKind.Average => "AVG(",
        MeasureKind.Smallest => "MIN(",
        MeasureKind.Largest => "MAX(",
        _ => throw new UnreachableException("A measure of a kind that is not known reached the SQL."),
    };
}
