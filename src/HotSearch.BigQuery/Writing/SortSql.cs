using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// SQL for one key of <c>_sort</c>: the expression of an ORDER BY term on the columns of the parameter.
/// <see cref="RequestWriter"/> adds the direction with <c>NULLS LAST</c>. A record with no value sorts last either way.
/// </summary>
/// <remarks>
/// <para>
/// FHIR R4 sorts a resource with several values by its lowest value going up and by its highest going down. A path
/// that repeats is a subquery over the UNNEST of the row's own arrays: <c>MIN</c> going up and <c>MAX</c> going down.
/// A step condition goes in the WHERE of that subquery. Several paths are one array of their values:
/// <c>(SELECT MIN(v) FROM UNNEST([...]) AS v)</c>. MIN and MAX pass over NULL. Every value of the array must have the
/// same type. Paths of different types have no SQL.
/// </para>
/// <para>
/// A date, a dateTime, an instant and a Period sort as a TIMESTAMP: the start of the stored range going up and its end
/// going down. A partial date is a range: 1975 sorts before 1975-06-15 going up and after it going down. A Period with
/// a start and no end is ongoing. Going down it sorts by the last TIMESTAMP that BigQuery holds. A Period with an end
/// and no start sorts by the first going up. A Period with neither has no value.
/// </para>
/// <para>
/// A number sorts by its value. A Quantity and Money sort by <c>value</c>. A Range sorts by <c>low</c> going up and by
/// <c>high</c> going down. A string sorts by its text. A HumanName sorts by <c>family</c> and an Address by
/// <c>text</c>. A Coding and a CodeableConcept sort by <c>code</c>. An Identifier and a ContactPoint sort by
/// <c>value</c>. A code, a boolean, a string and a uri sort by the value.
/// </para>
/// <para>
/// A path that the parameter's search leaves out, such as a Timing for a date, is left out of the sort with a warning.
/// A reference, a composite and any other path that SQL cannot sort exactly have no SQL.
/// </para>
/// </remarks>
internal static class SortSql
{
    private static readonly ColumnStep[] Value = [new("value", false, null)];
    private static readonly ColumnStep[] Code = [new("code", false, null)];
    private static readonly ColumnStep[] CodingCode = [new("coding", true, null), new("code", false, null)];

    // The first and the last TIMESTAMP that BigQuery holds: the open ends of a Period.
    private const string FirstTimestamp = "TIMESTAMP '0001-01-01 00:00:00 UTC'";
    private const string LastTimestamp = "TIMESTAMP '9999-12-31 23:59:59.999999 UTC'";

    // The fields from the path's value to the value that it sorts by and the BigQuery type of that value. Point is the
    // FHIR type of a text that is read as a TIMESTAMP: date or dateTime. Other is the other end of a Period. With no
    // value at the end that it sorts by and a value at the other, the Period is open at that end.
    private sealed record Leaf(ColumnStep[] Steps, string Type, string? Point = null, string? Other = null);

    /// <summary>Writes the expression that a sort key sorts by.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, SortKey key, SqlText sql)
    {
        var code = key.Code;
        if (key.Modifier is not null)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL with a modifier.");
        }

        var type = context.TableOf(row);
        if (context.Definition(type, code) is not { } definition)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL.");
        }

        switch (definition.Type)
        {
            case ParameterType.Reference:
                return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL. SQL cannot sort by a reference.");
            case ParameterType.Composite:
                return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL. SQL cannot sort by a composite.");
            case not (ParameterType.Date or ParameterType.Number or ParameterType.Quantity or ParameterType.String or ParameterType.Token or ParameterType.Uri):
                return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL.");
            case ParameterType.String when code == "phonetic":
                // Its order is the order of how the names sound. SQL has no sounds-like key.
                return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL. It needs a sounds-like match.");
        }

        var columns = context.Paths(type, code);
        if (columns?.Paths is not { Count: > 0 } paths)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, columns?.Unresolved is { } part
                ? $"_sort by {code} has no SQL. Google's tables have no column for {part}."
                : $"_sort by {code} has no SQL. It has no column in Google's tables.");
        }

        var keys = new List<(ColumnPath Path, Leaf Leaf)>();
        var leftOut = new List<string>();
        foreach (var path in paths)
        {
            var leaf = LeafOf(definition.Type, path.Type, key.Descending, out var leave);
            if (leave)
            {
                if (!leftOut.Contains(path.Type))
                {
                    leftOut.Add(path.Type);
                }

                continue;
            }

            if (leaf is null || path.Steps.Count == 0)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL. SQL cannot sort by its {path.Type} values.");
            }

            keys.Add((path, leaf));
        }

        var types = string.Join(" and ", leftOut);
        if (keys.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL. SQL cannot sort by its {types} values.");
        }

        if (keys.Select(k => k.Leaf.Type).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {code} has no SQL. Its columns have different types.");
        }

        if (leftOut.Count > 0)
        {
            context.Warning(BigQueryMessageCodes.PartNotSearched,
                $"_sort by {code} leaves out its {types} values. SQL cannot sort by them. A record with only those sorts last.");
        }

        var aggregate = key.Descending ? "MAX" : "MIN";
        if (keys.Count > 1)
        {
            sql.Sql($"(SELECT {aggregate}(v) FROM UNNEST([");
        }

        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0)
            {
                sql.Sql(", ");
            }

            var leaf = keys[i].Leaf;
            WritePath(context, sql, row, [.. keys[i].Path.Steps, .. leaf.Steps], aggregate, (leafRow, field) =>
            {
                void Column() => context.Column(sql, leafRow, field);
                if (leaf.Other is { } other)
                {
                    var dot = field.LastIndexOf('.');
                    sql.Sql("IF(");
                    Column();
                    sql.Sql(" IS NULL AND ");
                    context.Column(sql, leafRow, PathWalk.Join(dot < 0 ? string.Empty : field[..dot], other));
                    sql.Sql($" IS NOT NULL, {(key.Descending ? LastTimestamp : FirstTimestamp)}, ");
                }

                if (leaf.Point is { } point)
                {
                    DateSql.Point(sql, Column, point, DateSql.Scale.Micros, last: key.Descending);
                }
                else
                {
                    Column();
                }

                if (leaf.Other is not null)
                {
                    sql.Sql(")");
                }
            });
        }

        if (keys.Count > 1)
        {
            sql.Sql("]) AS v)");
        }

        return true;
    }

    // How a path of a parameter type sorts. Null when it cannot. Leave is true for a path that the parameter's search
    // leaves out too.
    private static Leaf? LeafOf(ParameterType type, string pathType, bool descending, out bool leave)
    {
        leave = false;
        switch (type)
        {
            case ParameterType.Date:
                switch (pathType)
                {
                    case "date" or "dateTime":
                        return new([], "TIMESTAMP", Point: pathType);
                    case "instant":
                        return new([], "TIMESTAMP");
                    case "Period":
                        var (own, other) = descending ? ("end", "start") : ("start", "end");
                        return new([new(own, false, null)], "TIMESTAMP", Point: "dateTime", Other: other);
                }

                break;
            case ParameterType.Number or ParameterType.Quantity:
                switch (pathType)
                {
                    case "integer" or "positiveInt" or "unsignedInt":
                        return new([], "INT64");
                    case "decimal":
                        return new([], "FLOAT64");
                    case "Quantity" or "Age" or "Count" or "Distance" or "Duration" or "SimpleQuantity" or "Money":
                        return new(Value, "FLOAT64");
                    case "Range":
                        return new([new(descending ? "high" : "low", false, null), .. Value], "FLOAT64");
                }

                break;
            case ParameterType.String:
                return pathType switch
                {
                    "string" or "markdown" => new([], "STRING"),
                    "HumanName" => new([new("family", false, null)], "STRING"),
                    "Address" => new([new("text", false, null)], "STRING"),
                    _ => null,
                };
            case ParameterType.Token:
                switch (pathType)
                {
                    case "Coding":
                        return new(Code, "STRING");
                    case "CodeableConcept":
                        return new(CodingCode, "STRING");
                    case "Identifier" or "ContactPoint":
                        return new(Value, "STRING");
                    case "code" or "id" or "string" or "uri":
                        return new([], "STRING");
                    case "boolean":
                        return new([], "BOOL");
                }

                break;
            case ParameterType.Uri:
                return pathType is "uri" or "url" or "canonical" ? new([], "STRING") : null;
            default:
                return null;
        }

        // The search of a date, a number, a quantity and a token leaves out the other types of its paths.
        leave = true;
        return null;
    }

    /// <summary>
    /// Writes the value of one path for a row. A path with no repeating step is the column itself. A step condition
    /// then makes it an IF. A path with repeating steps is a subquery over their UNNESTs, one after the other. Each
    /// UNNEST is of the row's own array. The step conditions go in its WHERE.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="sql">The text to write to.</param>
    /// <param name="row">The row of the path.</param>
    /// <param name="steps">The steps from the row to the value.</param>
    /// <param name="aggregate">MIN or MAX: the value of a subquery.</param>
    /// <param name="value">Writes the value at a row and a field path from it.</param>
    internal static void WritePath(WriterContext context, SqlText sql, string row, IReadOnlyList<ColumnStep> steps, string aggregate, Action<string, string> value)
    {
        var unnests = new List<(string Row, string Field, string Alias)>();
        var conditions = new List<(string Row, string Field, string Value)>();
        var field = string.Empty;
        foreach (var step in steps)
        {
            field = PathWalk.Join(field, step.Name);
            if (step.Repeats)
            {
                var alias = context.NextUnnestAlias(row, field);
                unnests.Add((row, field, alias));
                (row, field) = (alias, string.Empty);
            }

            if (step.Where is { } where)
            {
                conditions.Add((row, PathWalk.Join(field, where.Path), where.EqualsValue));
            }
        }

        if (unnests.Count == 0)
        {
            if (conditions.Count == 0)
            {
                value(row, field);
                return;
            }

            sql.Sql("IF(");
            Conditions(context, sql, conditions);
            sql.Sql(", ");
            value(row, field);
            sql.Sql(", NULL)");
            return;
        }

        sql.Sql($"(SELECT {aggregate}(");
        value(row, field);
        sql.Sql(") FROM ");
        for (var i = 0; i < unnests.Count; i++)
        {
            sql.Sql(i == 0 ? "UNNEST(" : ", UNNEST(");
            context.Column(sql, unnests[i].Row, unnests[i].Field).Sql($") AS {unnests[i].Alias}");
        }

        // In a stream's view a tag that Google added is not a value (R248).
        var google = unnests.Where(u => context.HasGoogleTags(u.Alias)).Select(u => u.Alias).ToList();
        if (google.Count > 0 || conditions.Count > 0)
        {
            sql.Sql(" WHERE ");
            for (var i = 0; i < google.Count; i++)
            {
                context.OwnTag(sql.Sql(i == 0 ? string.Empty : " AND "), google[i]);
            }

            if (conditions.Count > 0)
            {
                sql.Sql(google.Count > 0 ? " AND " : string.Empty);
                Conditions(context, sql, conditions);
            }
        }

        sql.Sql(")");
    }

    private static void Conditions(WriterContext context, SqlText sql, List<(string Row, string Field, string Value)> conditions)
    {
        for (var i = 0; i < conditions.Count; i++)
        {
            if (i > 0)
            {
                sql.Sql(" AND ");
            }

            context.Column(sql, conditions[i].Row, conditions[i].Field).Sql(" = ").Value(conditions[i].Value, SqlType.String);
        }
    }
}
