using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// The value and the unit of the measures of a breakdown, such as the average of value-quantity.
/// <see cref="BreakdownSql"/> writes them in an inner query that has one row for each record and group.
/// </summary>
/// <remarks>
/// <para>
/// A measure takes single numbers only (R240). An integer, a positiveInt, an unsignedInt and a decimal are the column.
/// A Quantity, an Age, a Count, a Distance, a Duration and a SimpleQuantity are its value. Where the column has a
/// comparator, a value with one is NULL: <c>IF(q.comparator IS NULL, q.value, NULL)</c>. A value such as less than 5
/// is not a single number. Money is its value. A Range, a Ratio, a SampledData and any other type are left out. A note,
/// <c>not-a-single-number</c>, says what is left out. The paths of one choice element are one value. It is the
/// <c>COALESCE</c> of each, as for a group (R238). A step condition makes a value <c>IF(..., value, NULL)</c>.
/// </para>
/// <para>
/// A quantity measure is grouped by unit: the system, the code and the unit text as they are stored. They are never
/// merged. Money is grouped by currency. A number has no unit. A unit named in the measure keeps only the values in
/// that unit. Its condition goes in the WHERE of the inner query. It compares the unit as a quantity search does: a
/// system and a code compare <c>q.system</c> and <c>q.code</c>. A code alone compares <c>q.code</c> or
/// <c>q.unit</c>. Money compares the currency. There is then no unit group.
/// </para>
/// <para>
/// A path with a repeating step, such as <c>component.value.quantity</c>, can give several values for one record. It is
/// measured only on the parts that a condition on the same part picks out (R241). The part is the steps of the path up
/// to its first repeating step, such as <c>component</c>. A condition picks out a part when it is a parameter with no
/// chain, <c>_has</c> or modifier whose paths all start with those steps, such as <c>component-code</c>. The inner
/// query joins the parts: <c>CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part</c>. The position
/// <c>m1_part</c> is in its <c>SELECT DISTINCT</c>. Two picked parts with the same value then both count. The value and
/// the unit are read below <c>m1</c>. The picking condition is written again on <c>m1</c> with its paths below the
/// part. It stays a condition on the record too. With no picking condition the measure is an error,
/// <c>measure-needs-part</c>. Its message names a parameter on the part and never a value. A condition with a modifier
/// picks out no part. Its message says so. Several conditions on the part have no SQL. They would all have to hold on
/// one part. A panel with one component of each code would then give no rows. One condition with several values picks
/// out each part that has any of them. A group on the measured part, such as by component-code, has no SQL for now. It
/// would group each record by the values of all its parts.
/// </para>
/// <para>
/// A part with a repeating step below it can give several values. So can paths that are not one choice element. Paths
/// that mix a value of the record with values of its parts, such as <c>combo-value-quantity</c>, are not one part.
/// None of these has SQL as a measure. The measures of a breakdown other than a count measure one parameter in one
/// unit.
/// </para>
/// </remarks>
internal static class MeasureSql
{
    /// <summary>The alias of the part that a measure reads, such as one component of an observation.</summary>
    internal const string PartRow = "m1";

    /// <summary>The alias of the position of that part in its array.</summary>
    internal const string PartOffset = "m1_part";

    private const string Iso4217 = "urn:iso:std:iso:4217";
    private const string QuantitySuffix = "-quantity";

    /// <summary>A condition on the parts to measure, with what writes it.</summary>
    /// <param name="Criterion">The condition, as it is on the record.</param>
    /// <param name="Type">The type of its parameter.</param>
    /// <param name="Paths">The paths of its parameter from the table. Each starts with the steps of the part.</param>
    internal sealed record Pick(ParameterCriterion Criterion, ParameterType Type, IReadOnlyList<ColumnPath> Paths);

    /// <summary>The parts of a record that a measure reads.</summary>
    /// <param name="Steps">The steps from the table row to each part. The last one repeats.</param>
    /// <param name="Pick">The condition that picks out the parts to measure.</param>
    internal sealed record Part(IReadOnlyList<ColumnStep> Steps, Pick Pick);

    /// <summary>The parameter of a breakdown's measures and the paths of its single numbers.</summary>
    /// <param name="Code">The parameter.</param>
    /// <param name="Paths">The paths that are measured. Several are the types of one choice element.</param>
    /// <param name="Kind">What each path holds: a number, a quantity or money.</param>
    /// <param name="UnitSystem">The system of the unit named in the measures. Null when it has none.</param>
    /// <param name="Unit">The unit named in the measures. Null when none is named.</param>
    /// <param name="Part">The parts that the paths are on. Null when a record has one value.</param>
    internal sealed record Measured(
        string Code, IReadOnlyList<ColumnPath> Paths, NumberSql.Kind Kind, string? UnitSystem, string? Unit, Part? Part)
    {
        /// <summary>The parameter's name in the names of the measures: the code with no -quantity at its end.</summary>
        public string Name => Code.Length > QuantitySuffix.Length && Code.EndsWith(QuantitySuffix, StringComparison.Ordinal)
            ? Code[..^QuantitySuffix.Length]
            : Code;

        /// <summary>
        /// The unit groups: the name of each output column and its field under the value. None for a number and for a
        /// unit named in the measures.
        /// </summary>
        public IReadOnlyList<(string Name, string Field)> Units => (Kind, Unit) switch
        {
            (NumberSql.Kind.Quantity, null) => [("unit_system", "system"), ("unit_code", "code"), ("unit", "unit")],
            (NumberSql.Kind.Money, null) => [("currency", "currency")],
            _ => [],
        };
    }

    /// <summary>
    /// Reads the parameter of the measures other than a count. Null after adding an error. Its notes are added here.
    /// A measured part gets its row, <see cref="PartRow"/>.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="row">The row of the table.</param>
    /// <param name="measures">The measures other than a count. There is at least one.</param>
    /// <param name="criteria">The conditions of the request. Those on the measured part pick it out.</param>
    internal static Measured? Read(WriterContext context, string row, IReadOnlyList<Measure> measures, IReadOnlyList<Criterion> criteria)
    {
        var measure = measures[0];
        if (measures.Any(m => m.Code != measure.Code || m.UnitSystem != measure.UnitSystem || m.Unit != measure.Unit))
        {
            return Fail(context, "A breakdown has SQL only for measures of one parameter in one unit.");
        }

        if (measure.Code is not { } code)
        {
            return Fail(context, "An average, a smallest or a largest value has no SQL without a parameter to measure.");
        }

        var type = context.TableOf(row);
        if (context.Definition(type, code) is not { } definition)
        {
            return Fail(context, $"A measure of {code} has no SQL.");
        }

        if (definition.Type is not (ParameterType.Number or ParameterType.Quantity))
        {
            return Fail(context, $"A measure of {code} has no SQL. It is not a number or a quantity.");
        }

        if (measure.UnitSystem is not null && measure.Unit is null)
        {
            return Fail(context, $"A measure of {code} has no SQL. A unit with a system needs a code.");
        }

        var columns = context.Paths(type, code);
        if (columns is { Paths: null, Unresolved: null })
        {
            // The extension columns of the parameter gave their own error.
            return null;
        }

        if (columns?.Paths is not { Count: > 0 } paths)
        {
            return Fail(context, columns?.Unresolved is { } part
                ? $"A measure of {code} has no SQL. Google's tables have no column for {part}."
                : $"A measure of {code} has no SQL. It has no column in Google's tables.");
        }

        var kept = new List<ColumnPath>();
        var kinds = new HashSet<NumberSql.Kind>();
        var leftOut = new List<string>();
        foreach (var path in paths)
        {
            if (NumberSql.KindOf(path.Type) is not { } kind || kind == NumberSql.Kind.Range)
            {
                if (!leftOut.Contains(path.Type))
                {
                    leftOut.Add(path.Type);
                }

                continue;
            }

            if (path.Steps.Count == 0)
            {
                return Fail(context, $"A measure of {code} has no SQL.");
            }

            kept.Add(path);
            kinds.Add(kind);
        }

        if (kept.Count == 0)
        {
            return Fail(context, $"A measure of {code} has no SQL. Its {RequestWriter.NaturalList(leftOut)} values are not single numbers.");
        }

        // The part of each path: its steps up to its first repeating step. Every path must be on the same part or on
        // none. Below the part each path must give one value.
        var leads = kept.Select(Lead).ToList();
        var steps = leads[0];
        if (leads.Exists(l => (l is null) != (steps is null)))
        {
            return Fail(context, $"A measure of {code} has no SQL. It mixes a value of the record with values of its parts.");
        }

        if (steps is not null && steps.Exists(s => s.Where is not null))
        {
            return Fail(context, $"A measure of {code} has no SQL.");
        }

        List<ColumnPath> below = steps is null ? kept : [.. kept.Select(p => PathWalk.Below(string.Empty, p, steps.Count))];
        if (leads.Exists(l => l is not null && !l.SequenceEqual(steps!)) || Repeats(below))
        {
            return Fail(context, $"A measure of {code} has no SQL. A record can have several of its values.");
        }

        if (kinds.Count > 1)
        {
            return Fail(context, $"A measure of {code} has no SQL. Its values are of kinds that cannot share a column.");
        }

        var only = kinds.Single();
        if (measure.Unit is not null && only == NumberSql.Kind.Number)
        {
            return Fail(context, $"A measure of {code} has no SQL in a unit. A number has no unit.");
        }

        if (measure.UnitSystem is not (null or Iso4217) && only == NumberSql.Kind.Money)
        {
            return Fail(context, $"A measure of {code} has no SQL. A money amount has the currency system {Iso4217} only.");
        }

        Part? picked = null;
        if (steps is not null)
        {
            var conditions = OnPart(context, type, steps, criteria);
            var picks = conditions.Where(c => c.Criterion.Modifier is null).ToList();
            if (picks.Count == 0)
            {
                var modified = conditions.Count > 0 ? " A condition with a modifier picks out no part." : string.Empty;
                var other = Other(context, type, code, steps) is { } name ? $", such as with {name.Replace('-', ' ')}" : string.Empty;
                context.Error(BigQueryMessageCodes.MeasureNeedsPart,
                    $"A record can have several values of {code}.{modified} Add a condition that picks out the part to measure{other}.");
                return null;
            }

            // Several conditions would all have to hold on one part. Parts with one code each would give no rows.
            if (picks.Count > 1)
            {
                return Fail(context, $"A measure of {code} has no SQL with several conditions on its parts. Only one condition may pick out the parts. "
                    + "To measure the parts with any of several codes, join the codes with \"or\" in one condition.");
            }

            picked = new Part(steps, picks[0]);
            context.NamedAlias(PartRow, row, FieldOf(steps));
        }

        if (leftOut.Count > 0)
        {
            context.Note(BigQueryMessageCodes.NotASingleNumber,
                $"A measure of {code} leaves out its {RequestWriter.NaturalList(leftOut)} values. They are not single numbers.");
        }

        if (only == NumberSql.Kind.Quantity && kept.Exists(p => NumberSql.HasComparator(context, row, FieldOf(p.Steps))))
        {
            context.Note(BigQueryMessageCodes.NotASingleNumber,
                $"A measure of {code} leaves out a value with a comparator. Such a value is not a single number.");
        }

        return new Measured(code, kept, only, measure.UnitSystem, measure.Unit, picked);
    }

    // The conditions on a part: a parameter on the subject whose paths all start with the steps of the part. A chain
    // and a _has are on other records. Only a condition with no modifier picks out the part.
    private static List<Pick> OnPart(WriterContext context, string type, List<ColumnStep> steps, IReadOnlyList<Criterion> criteria)
    {
        var conditions = new List<Pick>();
        foreach (var criterion in criteria)
        {
            if (criterion is ParameterCriterion { Steps.Count: 0 } parameter
                && context.Definition(type, parameter.Code) is { Type: not ParameterType.Special } definition
                && context.Paths(type, parameter.Code)?.Paths is { Count: > 0 } paths
                && paths.All(p => On(p, steps)))
            {
                conditions.Add(new Pick(parameter, definition.Type, paths));
            }
        }

        return conditions;
    }

    // Another parameter of the type on the part, for the message of a measure with no condition on its part. A token
    // comes first. A composite has a value of several parts. Null when there is none.
    private static string? Other(WriterContext context, string type, string code, List<ColumnStep> steps) =>
        context.Definitions.ParametersFor(type)
            .Where(d => d.Code != code && d.Type is not (ParameterType.Composite or ParameterType.Special)
                && context.Layout.Parameter(type, d.Code)?.Paths is { Count: > 0 } paths
                && paths.All(p => On(p, steps)))
            .OrderBy(d => d.Type == ParameterType.Token ? 0 : 1)
            .FirstOrDefault()?.Code;

    // True when a path starts with the steps of a part.
    private static bool On(ColumnPath path, IReadOnlyList<ColumnStep> steps) =>
        path.Steps.Count >= steps.Count && path.Steps.Take(steps.Count).SequenceEqual(steps);

    /// <summary>Writes the value of a record or of a part: one number or NULL.</summary>
    internal static void WriteValue(WriterContext context, string row, Measured measured, SqlText sql) =>
        OverPaths(context, row, measured, sql, (from, field) =>
        {
            switch (measured.Kind)
            {
                case NumberSql.Kind.Number:
                    context.Column(sql, from, field);
                    break;
                case NumberSql.Kind.Quantity when NumberSql.HasComparator(context, from, field):
                    context.Column(sql.Sql("IF("), from, PathWalk.Join(field, "comparator")).Sql(" IS NULL, ");
                    context.Column(sql, from, PathWalk.Join(field, "value")).Sql(", NULL)");
                    break;
                default:
                    context.Column(sql, from, PathWalk.Join(field, "value"));
                    break;
            }
        });

    /// <summary>
    /// Writes a field of the stored unit of a record or of a part, such as system. See <see cref="Measured.Units"/>.
    /// </summary>
    internal static void WriteUnit(WriterContext context, string row, Measured measured, string field, SqlText sql) =>
        OverPaths(context, row, measured, sql, (from, value) => context.Column(sql, from, PathWalk.Join(value, field)));

    /// <summary>
    /// Writes the condition of the unit named in the measures, as a quantity search compares a unit. Call it only when
    /// one is named.
    /// </summary>
    internal static void WriteUnitCondition(WriterContext context, string row, Measured measured, SqlText sql) =>
        NumberSql.UnitCondition(sql, measured.Kind, measured.UnitSystem, measured.Unit!, brackets: false, field => WriteUnit(context, row, measured, field, sql));

    /// <summary>
    /// Checks that no group is on the measured part. Such a group would group each record by the values of all its
    /// parts and not of the picked one. A group with one path on the part, such as combo-code, is on it too.
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryCheckGroups(WriterContext context, Measured measured, IReadOnlyList<GroupSql.Group> groups)
    {
        var off = true;
        foreach (var group in groups)
        {
            if (measured.Part is { } part && group.Values.Any(v => On(v.Path, part.Steps)))
            {
                off = context.Error(BigQueryMessageCodes.NotInSql,
                    $"A group by {group.Code} on the measured part of {measured.Code} has no SQL. It would group by every part of a record.");
            }
        }

        return off;
    }

    /// <summary>
    /// Writes the join of the parts after the table, such as
    /// <c>CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part</c>. Call it only when the measure has a part.
    /// </summary>
    internal static void WriteJoin(WriterContext context, string row, Measured measured, SqlText sql)
    {
        sql.Sql("\nCROSS JOIN UNNEST(");
        context.Column(sql, row, FieldOf(measured.Part!.Steps)).Sql($") AS {PartRow} WITH OFFSET AS {PartOffset}");
    }

    /// <summary>
    /// Writes the condition that picks out a part again on the part, with its paths below the part. It is one more
    /// condition of the WHERE. Call it only when the measure has a part.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="measured">The measured parameter.</param>
    /// <param name="where">True when the WHERE has a condition already.</param>
    /// <param name="sql">The text to write to.</param>
    internal static void WritePick(WriterContext context, Measured measured, bool where, SqlText sql)
    {
        var steps = measured.Part!.Steps.Count;
        var (criterion, type, paths) = measured.Part.Pick;

        // A composite finds its components by its own path. It walks below the part itself.
        PathWriter write = type == ParameterType.Composite
            ? (c, r, p, k, s) => CompositeSql.TryWrite(c, r, p, k, s, steps)
            : (c, r, p, k, s) => RequestWriter.TryWritePath(c, r, PathWalk.Below(string.Empty, p, steps), type, k, s);
        sql.Sql(where ? "\n  AND " : "\nWHERE ");
        RequestWriter.TryWritePaths(context, PartRow, paths, type, criterion, sql, write);
    }

    // The steps of a path up to its first repeating step. Null when no step repeats.
    private static List<ColumnStep>? Lead(ColumnPath path)
    {
        for (var i = 0; i < path.Steps.Count; i++)
        {
            if (path.Steps[i].Repeats)
            {
                return [.. path.Steps.Take(i + 1)];
            }
        }

        return null;
    }

    // True when a record can have several values: a path has a repeating step or the paths are not one choice element.
    // A path that is the part itself is not a choice element.
    private static bool Repeats(List<ColumnPath> paths) =>
        paths.Exists(p => p.Steps.Any(s => s.Repeats))
        || (paths.Count > 1 && (paths.Exists(p => p.Steps.Count == 0) || !GroupSql.OneChoice(paths)));

    // One expression over the paths: what is under the one path or the COALESCE of what is under each. A record has
    // one of them. A part is read below its own row. The action gets that row and the field path of the value from it.
    private static void OverPaths(WriterContext context, string row, Measured measured, SqlText sql, Action<string, string> under)
    {
        var (from, paths) = measured.Part is { } part
            ? (PartRow, [.. measured.Paths.Select(p => PathWalk.Below(string.Empty, p, part.Steps.Count))])
            : (row, measured.Paths);
        if (paths.Count > 1)
        {
            sql.Sql("COALESCE(");
        }

        for (var i = 0; i < paths.Count; i++)
        {
            sql.Sql(i == 0 ? string.Empty : ", ");
            Guarded(context, from, paths[i], sql, under);
        }

        if (paths.Count > 1)
        {
            sql.Sql(")");
        }
    }

    // What is under a path with no repeating step. A step condition makes it IF(<conditions>, ..., NULL).
    private static void Guarded(WriterContext context, string row, ColumnPath path, SqlText sql, Action<string, string> under)
    {
        var field = string.Empty;
        var conditions = new List<(string Field, string Value)>();
        foreach (var step in path.Steps)
        {
            field = PathWalk.Join(field, step.Name);
            if (step.Where is { } where)
            {
                conditions.Add((PathWalk.Join(field, where.Path), where.EqualsValue));
            }
        }

        if (conditions.Count == 0)
        {
            under(row, field);
            return;
        }

        sql.Sql("IF(");
        for (var i = 0; i < conditions.Count; i++)
        {
            context.Column(sql.Sql(i == 0 ? string.Empty : " AND "), row, conditions[i].Field).Sql(" = ").Value(conditions[i].Value, SqlType.String);
        }

        sql.Sql(", ");
        under(row, field);
        sql.Sql(", NULL)");
    }

    private static string FieldOf(IEnumerable<ColumnStep> steps) => string.Join('.', steps.Select(s => s.Name));

    private static Measured? Fail(WriterContext context, string text)
    {
        context.Error(BigQueryMessageCodes.NotInSql, text);
        return null;
    }
}
