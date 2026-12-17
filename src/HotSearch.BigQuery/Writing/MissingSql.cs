using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes <c>:missing</c> for a parameter of any type from the shape of its column paths. The type writers never see
/// <c>:missing</c>.
/// </summary>
/// <remarks>
/// A single field has no value when it is NULL. A field that repeats has none when it has no element. With a step
/// condition it has none when no element meets the condition: <c>phone:missing=true</c> on Patient means no telecom
/// with the system phone. A Reference path that allows fewer types than its column has a value when one of the typed
/// ids of those types is set: <c>patient:missing=false</c> on Condition tests <c>subject.patientId</c>, because a
/// subject may be a Group. <c>:missing=true</c> is the AND over the paths of "no value". <c>:missing=false</c> is the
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
            Join(sql, paths.Count, missing ? " AND " : " OR ", j => WritePath(context, row, paths[j], missing, sql));
        });
        return true;
    }

    // Writes "no value" or "has a value" for one path. Each form is TRUE or FALSE and never NULL.
    private static void WritePath(WriterContext context, string row, ColumnPath path, bool missing, SqlText sql)
    {
        var steps = path.Steps;
        var fields = string.Join('.', steps.Select(s => s.Name));
        var ids = TypedIds(context, row, path, fields);
        if (steps.All(s => s is { Repeats: false, Where: null }))
        {
            WriteValue(context, row, fields, ids, missing, sql);
        }
        else if (ids is null && steps is [{ Repeats: true, Where: null }])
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

            WriteHasValue(context, row, string.Empty, steps, 0, ids, sql);
        }
    }

    /// <summary>
    /// The typed ids to test for a Reference path that allows fewer types than its column has, such as patientId for
    /// Condition.subject.where(resolve() is Patient). Null to test the value itself.
    /// </summary>
    /// <remarks>
    /// Google sets a typed id only for a relative reference. A reference written as an absolute URL counts as missing
    /// here. That is narrower than the FHIR search, never wider.
    /// </remarks>
    private static List<string>? TypedIds(WriterContext context, string row, ColumnPath path, string fields)
    {
        if (path.Type != "Reference" || path.Targets.Count == 0)
        {
            return null;
        }

        var all = context.Layout.TypedIds(context.TableOf(row), context.FieldPath(row, fields));
        var ids = path.Targets.Select(t => char.ToLowerInvariant(t[0]) + t[1..] + "Id").ToList();
        return ids.Count == all.Count && ids.All(all.Contains) ? null : ids;
    }

    /// <summary>
    /// Writes "has a value" for the steps from <paramref name="from"/> under a row, after the fields in
    /// <paramref name="prefix"/>. The text is one term: <c>x IS NOT NULL</c>, <c>EXISTS (...)</c> or a condition in
    /// brackets. A repeating field that may sit in a NULL struct is read with UNNEST, which gives no element for NULL.
    /// </summary>
    private static void WriteHasValue(WriterContext context, string row, string prefix, IReadOnlyList<ColumnStep> steps,
        int from, List<string>? ids, SqlText sql)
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

                // Any element has a value, unless more steps follow or only some typed ids count.
                var more = !last || ids is not null;
                if (step.Where is not null || more)
                {
                    sql.Sql(" WHERE ");
                    if (step.Where is { } where)
                    {
                        context.Column(sql, element, where.Path).Sql(" = ").Value(where.EqualsValue, SqlType.String);
                        if (more)
                        {
                            sql.Sql(" AND ");
                        }
                    }

                    if (!last)
                    {
                        WriteHasValue(context, element, string.Empty, steps, i + 1, ids, sql);
                    }
                    else if (ids is not null)
                    {
                        WriteValue(context, element, string.Empty, ids, false, sql);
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
                    WriteHasValue(context, row, fields, steps, i + 1, ids, sql);
                }
                else if (ids is not null)
                {
                    sql.Sql(" AND ");
                    WriteValue(context, row, fields, ids, false, sql);
                }

                sql.Sql(")");
                return;
            }
        }

        WriteValue(context, row, fields, ids, false, sql);
    }

    /// <summary>
    /// Writes "no value" or "has a value" for the field at <paramref name="fields"/> under a row. An empty
    /// <paramref name="fields"/> is the row itself. With typed ids it is one term about them: one of them is set, or
    /// none is.
    /// </summary>
    private static void WriteValue(
        WriterContext context, string row, string fields, List<string>? ids, bool missing, SqlText sql)
    {
        var test = missing ? " IS NULL" : " IS NOT NULL";
        if (ids is null)
        {
            context.Column(sql, row, fields).Sql(test);
            return;
        }

        Join(sql, ids.Count, missing ? " AND " : " OR ", k =>
            context.Column(sql, row, fields.Length == 0 ? ids[k] : fields + "." + ids[k]).Sql(test));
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
