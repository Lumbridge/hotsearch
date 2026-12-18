using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes <c>:missing</c> for a parameter of any type from the shape of its column paths. The type writers never see
/// <c>:missing</c>.
/// </summary>
/// <remarks>
/// <para>
/// A single field has no value when it is NULL. A field that repeats has none when it has no element. With a step
/// condition it has none when no element meets the condition: <c>phone:missing=true</c> on Patient means no telecom
/// with the system phone. <c>:missing=true</c> is the AND over the paths of "no value". <c>:missing=false</c> is the OR
/// of "has a value". A path counts when FHIR searches its type for the parameter's type (see
/// <see cref="SearchedTypes"/>). That includes a type that SQL cannot search, such as a Timing for a date. A path of
/// a type that FHIR does not search is left out with no message, such as a string for a date.
/// </para>
/// <para>
/// A Reference path that allows fewer types than its column has a value when the reference is to one of those types.
/// <c>patient:missing=false</c> on Condition does not count a subject that is a Group. Google sets a typed id only for
/// a relative reference. It keeps an absolute URL in <c>reference</c>. So the path has a value when one of the typed
/// ids of its types is set or when <c>reference</c> is a URL that ends in one of its types and an id, as
/// <c>[base]/Patient/23</c> or <c>[base]/Patient/23/_history/2</c>. That is how a URL value is read too. "No value" is
/// the NOT of that. Neither form is ever NULL.
/// </para>
/// </remarks>
internal static class MissingSql
{
    /// <summary>Writes the condition. Several values are joined with OR.</summary>
    /// <returns>False after adding an error.</returns>
    public static bool TryWrite(
        WriterContext context, string row, IReadOnlyList<ColumnPath> allPaths, ParameterType type, ParameterCriterion criterion, SqlText sql)
    {
        if (criterion.Values.Count == 0 || criterion.Values.Any(v => v is not BooleanValue))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:missing has no SQL. It needs true or false.");
        }

        var paths = allPaths.Where(p => SearchedTypes.Of(type, p.Type) != TypeSearch.Not).ToList();
        if (paths.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:missing has no SQL. FHIR searches none of its {RequestWriter.NaturalList([.. allPaths.Select(p => p.Type).Distinct()])} values.");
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
        var targets = ReferenceSql.NarrowedTargets(context, row, path);
        if (steps.All(s => s is { Repeats: false, Where: null }))
        {
            WriteValue(context, row, fields, targets, missing, sql);
        }
        else if (targets is null && steps is [{ Repeats: true, Where: null }])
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

            WriteHasValue(context, row, string.Empty, steps, 0, targets, sql);
        }
    }

    /// <summary>
    /// Writes "has a value" for the steps from <paramref name="from"/> under a row, after the fields in
    /// <paramref name="prefix"/>. The text is one term: <c>x IS NOT NULL</c>, <c>EXISTS (...)</c> or a condition in
    /// brackets. A repeating field that may sit in a NULL struct is read with UNNEST, which gives no element for NULL.
    /// </summary>
    private static void WriteHasValue(WriterContext context, string row, string prefix, IReadOnlyList<ColumnStep> steps,
        int from, IReadOnlyList<string>? targets, SqlText sql)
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

                // Any element has a value, unless more steps follow or only some types count. In a stream's view a
                // tag that Google added is not a value (R248).
                var more = !last || targets is not null;
                var google = context.HasGoogleTags(element);
                if (step.Where is not null || more || google)
                {
                    sql.Sql(" WHERE ");
                    if (google)
                    {
                        context.OwnTag(sql, element);
                        if (step.Where is not null || more)
                        {
                            sql.Sql(" AND ");
                        }
                    }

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
                        WriteHasValue(context, element, string.Empty, steps, i + 1, targets, sql);
                    }
                    else if (targets is not null)
                    {
                        WriteValue(context, element, string.Empty, targets, false, sql);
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
                    WriteHasValue(context, row, fields, steps, i + 1, targets, sql);
                }
                else if (targets is not null)
                {
                    sql.Sql(" AND ");
                    WriteValue(context, row, fields, targets, false, sql);
                }

                sql.Sql(")");
                return;
            }
        }

        WriteValue(context, row, fields, targets, false, sql);
    }

    /// <summary>
    /// Writes "no value" or "has a value" for the field at <paramref name="fields"/> under a row. An empty
    /// <paramref name="fields"/> is the row itself. With the targets of a narrowed reference it is one term: the
    /// reference is to one of them. "No value" is the NOT of that.
    /// </summary>
    private static void WriteValue(
        WriterContext context, string row, string fields, IReadOnlyList<string>? targets, bool missing, SqlText sql)
    {
        if (targets is null)
        {
            context.Column(sql, row, fields).Sql(missing ? " IS NULL" : " IS NOT NULL");
            return;
        }

        sql.Sql(missing ? "NOT (" : "(");
        foreach (var target in targets)
        {
            context.Column(sql, row, PathWalk.Join(fields, ReferenceSql.TypedId(target))).Sql(" IS NOT NULL OR ");
        }

        // The type names come from the layout. They are fixed text. A NULL reference is FALSE.
        context.Column(sql.Sql("IFNULL(REGEXP_CONTAINS("), row, PathWalk.Join(fields, "reference"))
            .Sql($", r'/(?:{string.Join('|', targets)})/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE))");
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
