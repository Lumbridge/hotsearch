using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Walks the steps of a column path for a writer. A repeating step becomes
/// <c>EXISTS (SELECT 1 FROM UNNEST(...) AS cN WHERE ...)</c>. Repeating steps nest. A step condition is one more AND.
/// The writer for the type writes the value test at the end.
/// </summary>
internal static class PathWalk
{
    /// <summary>
    /// Writes the steps. <paramref name="leaf"/> writes the test for the value. It gets the row and the field path
    /// from that row. The field path is empty when the row is the value itself (an UNNEST of strings).
    /// </summary>
    internal static void Write(WriterContext context, SqlText sql, string row, IReadOnlyList<ColumnStep> steps, Action<string, string> leaf) =>
        From(context, sql, row, string.Empty, steps, 0, leaf);

    /// <summary>Joins a field path and a name.</summary>
    internal static string Join(string field, string name) => field.Length == 0 ? name : field + "." + name;

    /// <summary>
    /// A path from a row that stands for an element, such as c1 for one of Observation.component. The first
    /// <paramref name="element"/> steps of the path lead to the element. They are left out. The single fields of
    /// <paramref name="field"/> lead from the row to the element. They come first. A component's path starts at the
    /// composite's element already. The path of a measured part starts at the table.
    /// </summary>
    internal static ColumnPath Below(string field, ColumnPath path, int element = 0)
    {
        if (field.Length == 0 && element == 0)
        {
            return path;
        }

        IEnumerable<ColumnStep> leading = field.Length == 0 ? [] : field.Split('.').Select(n => new ColumnStep(n, false, null));
        return path with { Steps = [.. leading, .. path.Steps.Skip(element)] };
    }

    private static void From(WriterContext context, SqlText sql, string row, string field, IReadOnlyList<ColumnStep> steps, int i, Action<string, string> leaf)
    {
        var guards = new List<(string Field, StepCondition Condition)>();
        for (; i < steps.Count; i++)
        {
            var step = steps[i];
            field = Join(field, step.Name);
            if (step.Repeats)
            {
                var alias = context.NextUnnestAlias(row, field);
                sql.Sql("EXISTS (SELECT 1 FROM UNNEST(");
                context.Column(sql, row, field).Sql($") AS {alias} WHERE ");
                if (context.HasGoogleTags(alias))
                {
                    context.OwnTag(sql, alias).Sql(" AND ");
                }

                foreach (var (guardField, condition) in guards)
                {
                    Compare(context, sql, row, Join(guardField, condition.Path), condition.EqualsValue);
                    sql.Sql(" AND ");
                }

                if (step.Where is { } where)
                {
                    Compare(context, sql, alias, where.Path, where.EqualsValue);
                    sql.Sql(" AND ");
                }

                From(context, sql, alias, string.Empty, steps, i + 1, leaf);
                sql.Sql(")");
                return;
            }

            if (step.Where is { } stepCondition)
            {
                guards.Add((field, stepCondition));
            }
        }

        foreach (var (guardField, condition) in guards)
        {
            Compare(context, sql, row, Join(guardField, condition.Path), condition.EqualsValue);
            sql.Sql(" AND ");
        }

        leaf(row, field);
    }

    private static void Compare(WriterContext context, SqlText sql, string row, string field, string value) =>
        context.Column(sql, row, field).Sql(" = ").Value(value, SqlType.String);

    /// <summary>Writes the values as alternatives. Several are in brackets so that an AND around them keeps its meaning.</summary>
    internal static void Alternatives<T>(SqlText sql, IReadOnlyList<T> values, Action<T> write)
    {
        if (values.Count > 1)
        {
            sql.Sql("(");
        }

        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                sql.Sql(" OR ");
            }

            write(values[i]);
        }

        if (values.Count > 1)
        {
            sql.Sql(")");
        }
    }
}
