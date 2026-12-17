using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// SQL for composite parameters. A value has one part for each component. Each part is written by the writer of its
/// component's type on the composite's element, with the component's path below that element. The parts are joined
/// with AND.
/// </summary>
/// <remarks>
/// <para>
/// The element is the end of one of the composite's paths, such as Observation.component or the resource itself. When
/// the path repeats, all the parts go inside one <c>EXISTS</c> over its elements. They must hold for the same element:
/// <c>EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE &lt;code part on c1&gt; AND &lt;value part on c1&gt;)</c>.
/// On the resource itself the parts are joined on the table row. A composite with several paths, such as
/// <c>Observation | Observation.component</c>, is the OR of them. Each path takes all the parts. Several values are
/// the OR of their parts. A component with several paths, such as <c>value.as(Quantity) | value.as(Range)</c>, is the
/// OR of those paths for its part. A path that the part's writer leaves out is taken out of that OR with a warning.
/// </para>
/// <para>
/// A component with no column below the element gives the composite no SQL. So does a component type with no writer
/// and a part that its writer refuses. A part is never written on another element. Messages name the composite and
/// never a value. <c>:missing</c> is written from the composite's own paths by <see cref="MissingSql"/>. A composite
/// takes no other modifier. A composite adds no table. It never holds a link.
/// </para>
/// </remarks>
internal static class CompositeSql
{
    /// <summary>Writes the condition for one path of the composite: its element.</summary>
    /// <param name="context">The context.</param>
    /// <param name="row">The row that the path starts at.</param>
    /// <param name="path">One of the composite's paths from the table.</param>
    /// <param name="criterion">The criterion.</param>
    /// <param name="sql">The text to write to.</param>
    /// <param name="element">
    /// The number of the path's first steps that lead to the element that <paramref name="row"/> stands for, such as
    /// one for the part of a measure. The walk starts below them. Zero when the row is a table row.
    /// </param>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql, int element = 0)
    {
        var code = criterion.Code;
        if (criterion.Modifier is not null)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL with a modifier other than :missing.");
        }

        var type = context.TableOf(row);
        if (context.Definition(type, code) is not { Type: ParameterType.Composite } definition
            || context.Paths(type, code) is not { Paths: { } paths } columns
            || IndexOf(paths, path) is not (>= 0 and var index)
            || index >= columns.Components.Count
            || columns.Components[index] is not { } components
            || components.Count == 0
            || components.Count != definition.Components.Count)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
        }

        // Each component's type and paths. They are checked before anything is written.
        var parts = new List<(ParameterType Type, IReadOnlyList<ColumnPath> Paths)>(components.Count);
        for (var i = 0; i < components.Count; i++)
        {
            var component = components[i];
            if (component.Paths is not { Count: > 0 } componentPaths)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, component.Unresolved is { } part
                    ? $"{code} has no SQL. Google's tables have no column for {part}."
                    : $"{code} has no SQL.");
            }

            if (component.Code != definition.Components[i].Code
                || context.Definition(type, component.Code) is not { Type: var partType }
                || !HasWriter(partType))
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
            }

            parts.Add((partType, componentPaths));
        }

        if (criterion.Values.Count == 0 || criterion.Values.Any(v => v is not CompositeValue value || value.Parts.Count != parts.Count))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. It needs a value with one part for each component.");
        }

        // The parts of a value are in brackets when an OR sits next to them: another value or another path of the
        // composite that is not inside an EXISTS of its own.
        var values = criterion.Values.Cast<CompositeValue>().ToList();
        var walk = PathWalk.Below(string.Empty, path, element).Steps;
        var brackets = values.Count > 1 || (paths.Count > 1 && !walk.Any(s => s.Repeats));
        var written = true;
        PathWalk.Write(context, sql, row, walk, (end, field) =>
            PathWalk.Alternatives(sql, values, value =>
                written = written && TryWriteParts(context, end, field, code, parts, value, brackets, sql)));
        return written;
    }

    // The writers that a part can use. A composite inside a composite and a special parameter have none.
    private static bool HasWriter(ParameterType type) => type is ParameterType.Token or ParameterType.String
        or ParameterType.Uri or ParameterType.Date or ParameterType.Number or ParameterType.Quantity or ParameterType.Reference;

    private static int IndexOf(IReadOnlyList<ColumnPath> paths, ColumnPath path)
    {
        for (var i = 0; i < paths.Count; i++)
        {
            if (ReferenceEquals(paths[i], path) || paths[i] == path)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Writes the parts of one value on the element: the row and the single fields below it that end at the element.
    /// Each part has the composite's code so that its messages name the composite.
    /// </summary>
    private static bool TryWriteParts(WriterContext context, string row, string field, string code,
        List<(ParameterType Type, IReadOnlyList<ColumnPath> Paths)> parts, CompositeValue value, bool brackets, SqlText sql)
    {
        if (brackets)
        {
            sql.Sql("(");
        }

        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                sql.Sql(" AND ");
            }

            // A component's path from the row: the single fields that lead from the row to the element and after them
            // the component's own steps. The walk has written the conditions of those fields already.
            var (type, paths) = parts[i];
            var below = paths.Select(p => PathWalk.Below(field, p)).ToList();
            var part = new ParameterCriterion([], code, null, [value.Parts[i]]);
            if (!RequestWriter.TryWritePaths(context, row, below, type, part, sql, (c, r, p, k, s) => RequestWriter.TryWritePath(c, r, p, type, k, s)))
            {
                return false;
            }
        }

        if (brackets)
        {
            sql.Sql(")");
        }

        return true;
    }
}
