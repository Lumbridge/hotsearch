using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes <c>:missing</c> for a parameter of any type from the shape of its column paths. The type writers never see
/// <c>:missing</c>.
/// </summary>
/// <remarks>
/// A single field has no value when it is NULL. A field that repeats has none when it has no element. With a step
/// condition it has none when no element meets the condition: <c>phone:missing=true</c> on Patient means no telecom
/// with the system phone. <c>:missing=true</c> is the AND over the paths of "no value". <c>:missing=false</c> is the
/// OR of "has a value". Every path counts, also one that a type writer would leave out, such as a Timing.
/// </remarks>
internal static class MissingSql
{
    /// <summary>Writes the condition. Several values are joined with OR.</summary>
    /// <returns>False after adding an error.</returns>
    public static bool TryWrite(
        WriterContext context, string row, IReadOnlyList<ColumnPath> paths, ParameterCriterion criterion, SqlText sql)
    {
        if (criterion.Values.Count == 0 || criterion.Values.Any(v => v is not BooleanValue))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:missing has no SQL. It needs true or false.");
        }

        // A path with no steps is the resource itself, such as a composite of two of its elements.
        if (paths.Any(p => p.Steps.Count == 0))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:missing has no SQL. Its column is the whole resource.");
        }

        var values = criterion.Values.Cast<BooleanValue>().Select(v => v.Value).Distinct().ToList();
        Join(sql, values.Count, " OR ", i =>
        {
            var missing = values[i];
            Join(sql, paths.Count, missing ? " AND " : " OR ", j => WritePath(context, row, paths[j].Steps, missing, sql));
        });
        return true;
    }

    // Writes "no value" or "has a value" for one path. Each form is TRUE or FALSE and never NULL.
    private static void WritePath(WriterContext context, string row, IReadOnlyList<ColumnStep> steps, bool missing, SqlText sql)
    {
        var fields = string.Join('.', steps.Select(s => s.Name));
        if (steps.All(s => s is { Repeats: false, Where: null }))
        {
            context.Column(sql, row, fields).Sql(missing ? " IS NULL" : " IS NOT NULL");
        }
        else if (steps is [{ Repeats: true, Where: null }])
        {
            // A field of the row that repeats is an empty array when it has no element, never NULL.
            sql.Sql("ARRAY_LENGTH(");
            context.Column(sql, row, fields).Sql(missing ? ") = 0" : ") > 0");
        }
        else
        {
            if (missing)
            {
                sql.Sql("NOT ");
            }

            WriteHasValue(context, row, string.Empty, steps, 0, sql);
        }
    }

    /// <summary>
    /// Writes "has a value" for the steps from <paramref name="from"/> under a row, after the fields in
    /// <paramref name="prefix"/>. The text is one term: <c>x IS NOT NULL</c>, <c>EXISTS (...)</c> or a condition in
    /// brackets. A repeating field that may sit in a NULL struct is read with UNNEST, which gives no element for NULL.
    /// </summary>
    private static void WriteHasValue(
        WriterContext context, string row, string prefix, IReadOnlyList<ColumnStep> steps, int from, SqlText sql)
    {
        var fields = prefix;
        for (var i = from; i < steps.Count; i++)
        {
            var step = steps[i];
            fields = fields.Length == 0 ? step.Name : fields + "." + step.Name;
            var last = i == steps.Count - 1;
            if (step.Repeats)
            {
                var element = context.NextUnnestAlias(row, fields);
                sql.Sql("EXISTS (SELECT 1 FROM UNNEST(");
                context.Column(sql, row, fields).Sql($") AS {element}");
                if (step.Where is not null || !last)
                {
                    sql.Sql(" WHERE ");
                    if (step.Where is { } where)
                    {
                        context.Column(sql, element, where.Path).Sql(" = ").Value(where.EqualsValue, SqlType.String);
                        if (!last)
                        {
                            sql.Sql(" AND ");
                        }
                    }

                    if (!last)
                    {
                        WriteHasValue(context, element, string.Empty, steps, i + 1, sql);
                    }
                }

                sql.Sql(")");
                return;
            }

            if (step.Where is { } condition)
            {
                // A single field that must meet a condition. A NULL field does not.
                sql.Sql("(IFNULL(");
                context.Column(sql, row, fields + "." + condition.Path).Sql(" = ").Value(condition.EqualsValue, SqlType.String);
                sql.Sql(", FALSE)");
                if (!last)
                {
                    sql.Sql(" AND ");
                    WriteHasValue(context, row, fields, steps, i + 1, sql);
                }

                sql.Sql(")");
                return;
            }
        }

        context.Column(sql, row, fields).Sql(" IS NOT NULL");
    }

    private static void Join(SqlText sql, int count, string joiner, Action<int> write)
    {
        if (count > 1)
        {
            sql.Sql("(");
        }

        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sql.Sql(joiner);
            }

            write(i);
        }

        if (count > 1)
        {
            sql.Sql(")");
        }
    }
}
