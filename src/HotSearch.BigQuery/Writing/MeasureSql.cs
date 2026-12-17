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
/// that unit. Its condition goes in the WHERE of the inner query: <c>q.system = ...</c> when it has a system and
/// <c>(q.code = ... OR q.unit = ...)</c>. Money compares the currency. There is then no unit group.
/// </para>
/// <para>
/// A path with a repeating step, such as <c>component.value.quantity</c>, can give several values for one record. So
/// can paths that are not one choice element. Neither has SQL as a measure. The measures of a breakdown other than a
/// count measure one parameter in one unit.
/// </para>
/// </remarks>
internal static class MeasureSql
{
    private const string Iso4217 = "urn:iso:std:iso:4217";
    private const string QuantitySuffix = "-quantity";

    /// <summary>The parameter of a breakdown's measures and the paths of its single numbers.</summary>
    /// <param name="Code">The parameter.</param>
    /// <param name="Paths">The paths that are measured. Several are the types of one choice element.</param>
    /// <param name="Kind">What each path holds: a number, a quantity or money.</param>
    /// <param name="UnitSystem">The system of the unit named in the measures. Null when it has none.</param>
    /// <param name="Unit">The unit named in the measures. Null when none is named.</param>
    internal sealed record Measured(
        string Code, IReadOnlyList<ColumnPath> Paths, NumberSql.Kind Kind, string? UnitSystem, string? Unit)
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
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="row">The row of the table.</param>
    /// <param name="measures">The measures other than a count. There is at least one.</param>
    internal static Measured? Read(WriterContext context, string row, IReadOnlyList<Measure> measures)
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

        if (Repeats(kept))
        {
            return Fail(context, $"A measure of {code} has no SQL. A record can have several of its values.");
        }

        if (kinds.Count > 1)
        {
            return Fail(context, $"A measure of {code} has no SQL. Its values are of kinds that cannot share a column.");
        }

        var measured = new Measured(code, kept, kinds.Single(), measure.UnitSystem, measure.Unit);
        if (measured.Unit is not null && measured.Kind == NumberSql.Kind.Number)
        {
            return Fail(context, $"A measure of {code} has no SQL in a unit. A number has no unit.");
        }

        if (measured.UnitSystem is not (null or Iso4217) && measured.Kind == NumberSql.Kind.Money)
        {
            return Fail(context, $"A measure of {code} has no SQL. A money amount has the currency system {Iso4217} only.");
        }

        if (leftOut.Count > 0)
        {
            context.Note(BigQueryMessageCodes.NotASingleNumber,
                $"A measure of {code} leaves out its {RequestWriter.NaturalList(leftOut)} values. They are not single numbers.");
        }

        if (measured.Kind == NumberSql.Kind.Quantity && kept.Exists(p => NumberSql.HasComparator(context, row, FieldOf(p))))
        {
            context.Note(BigQueryMessageCodes.NotASingleNumber,
                $"A measure of {code} leaves out a value with a comparator. Such a value is not a single number.");
        }

        return measured;
    }

    /// <summary>Writes the value of a record: one number or NULL.</summary>
    internal static void WriteValue(WriterContext context, string row, Measured measured, SqlText sql) =>
        OverPaths(context, row, measured, sql, field =>
        {
            switch (measured.Kind)
            {
                case NumberSql.Kind.Number:
                    context.Column(sql, row, field);
                    break;
                case NumberSql.Kind.Quantity when NumberSql.HasComparator(context, row, field):
                    context.Column(sql.Sql("IF("), row, PathWalk.Join(field, "comparator")).Sql(" IS NULL, ");
                    context.Column(sql, row, PathWalk.Join(field, "value")).Sql(", NULL)");
                    break;
                default:
                    context.Column(sql, row, PathWalk.Join(field, "value"));
                    break;
            }
        });

    /// <summary>Writes a field of the stored unit of a record, such as system. See <see cref="Measured.Units"/>.</summary>
    internal static void WriteUnit(WriterContext context, string row, Measured measured, string field, SqlText sql) =>
        OverPaths(context, row, measured, sql, value => context.Column(sql, row, PathWalk.Join(value, field)));

    /// <summary>Writes the condition of the unit named in the measures. Call it only when one is named.</summary>
    internal static void WriteUnitCondition(WriterContext context, string row, Measured measured, SqlText sql)
    {
        var unit = measured.Unit!;
        if (measured.Kind == NumberSql.Kind.Money)
        {
            WriteUnit(context, row, measured, "currency", sql);
            sql.Sql(" = ").Value(unit, SqlType.String);
            return;
        }

        if (measured.UnitSystem is { } system)
        {
            WriteUnit(context, row, measured, "system", sql);
            sql.Sql(" = ").Value(system, SqlType.String).Sql(" AND ");
        }

        sql.Sql("(");
        WriteUnit(context, row, measured, "code", sql);
        sql.Sql(" = ").Value(unit, SqlType.String).Sql(" OR ");
        WriteUnit(context, row, measured, "unit", sql);
        sql.Sql(" = ").Value(unit, SqlType.String).Sql(")");
    }

    // True when a record can have several values: a path has a repeating step or the paths are not one choice element.
    private static bool Repeats(List<ColumnPath> paths) =>
        paths.Exists(p => p.Steps.Any(s => s.Repeats)) || (paths.Count > 1 && !GroupSql.OneChoice(paths));

    // One expression over the paths: what is under the one path or the COALESCE of what is under each. A record has
    // one of them. The action gets the field path of the value from the row.
    private static void OverPaths(WriterContext context, string row, Measured measured, SqlText sql, Action<string> under)
    {
        var paths = measured.Paths;
        if (paths.Count > 1)
        {
            sql.Sql("COALESCE(");
        }

        for (var i = 0; i < paths.Count; i++)
        {
            sql.Sql(i == 0 ? string.Empty : ", ");
            Guarded(context, row, paths[i], sql, under);
        }

        if (paths.Count > 1)
        {
            sql.Sql(")");
        }
    }

    // What is under a path with no repeating step. A step condition makes it IF(<conditions>, ..., NULL).
    private static void Guarded(WriterContext context, string row, ColumnPath path, SqlText sql, Action<string> under)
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
            under(field);
            return;
        }

        sql.Sql("IF(");
        for (var i = 0; i < conditions.Count; i++)
        {
            context.Column(sql.Sql(i == 0 ? string.Empty : " AND "), row, conditions[i].Field).Sql(" = ").Value(conditions[i].Value, SqlType.String);
        }

        sql.Sql(", ");
        under(field);
        sql.Sql(", NULL)");
    }

    private static string FieldOf(ColumnPath path) => string.Join('.', path.Steps.Select(s => s.Name));

    private static Measured? Fail(WriterContext context, string text)
    {
        context.Error(BigQueryMessageCodes.NotInSql, text);
        return null;
    }
}
