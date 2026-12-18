using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>Writes a condition on a row, such as the rest of a chain on its target's table row.</summary>
/// <returns>False after adding an error.</returns>
internal delegate bool RowCondition(WriterContext context, string row, SqlText sql);

/// <summary>
/// Writes chains, reverse chains (<c>_has</c>) and compartments. Each link to another table is a semi-join:
/// <c>&lt;column&gt; IN (SELECT &lt;column&gt; FROM ...)</c>. The rest of the criterion is written on the new row by
/// <see cref="RequestWriter.TryWriteCriterion"/>. Links nest that way.
/// </summary>
/// <remarks>
/// <para>
/// Nothing inside a link refers to a row outside it. BigQuery refuses another table inside a correlated subquery when
/// it cannot de-correlate it, such as a table inside an UNNEST of the outer row once the rest nests arrays. An
/// uncorrelated link never meets that. Any nesting of links is then safe. There are four forms.
/// </para>
/// <para>
/// A chain through a path of single steps tests the typed id against the target's id:
/// <c>t.subject.patientId IN (SELECT t2.id FROM &lt;target table&gt; AS t2 WHERE &lt;rest&gt;)</c>. A step condition
/// on one of its fields is ANDed in front, outside the semi-join.
/// </para>
/// <para>
/// A chain through a path with a repeating step tests the row's id. It reads the row's table again:
/// <c>t.id IN (SELECT t2.id FROM &lt;row's table&gt; AS t2, UNNEST(t2.performer) AS c1, &lt;target table&gt; AS t3
/// WHERE t3.id = c1.practitionerId AND &lt;rest&gt;)</c>. Each repeating step is an UNNEST before the target table.
/// Step conditions come first in its WHERE, before the join on the typed id.
/// </para>
/// <para>
/// A <c>_has</c> through a path of single steps tests the row's id against the source's typed id:
/// <c>t.id IN (SELECT t2.subject.patientId FROM &lt;source table&gt; AS t2 WHERE t2.subject.patientId IS NOT NULL AND
/// &lt;rest&gt;)</c>. Step conditions come first in its WHERE.
/// </para>
/// <para>
/// A <c>_has</c> through a path with a repeating step selects the typed id from its UNNEST:
/// <c>t.id IN (SELECT c1.patientId FROM &lt;source table&gt; AS t2, UNNEST(t2.performer) AS c1 WHERE c1.patientId IS
/// NOT NULL AND &lt;rest&gt;)</c>. Step conditions come first in its WHERE.
/// </para>
/// <para>
/// IS NOT NULL keeps a miss FALSE: a NULL in the list of an IN turns FALSE into NULL. The chain forms select an id,
/// which is never NULL. A chain with no type through a reference that allows several types is an OR of one link for
/// each type that has the next parameter. Types without it are skipped. A <c>_has</c> whose parameter has several
/// paths is an OR of one link for each path that can refer to this type. Two <c>_has</c> criteria are two links, as in
/// FHIR.
/// </para>
/// <para>
/// A link through a Reference to any type has no SQL. How Google stores such a reference is not checked. Nor does a
/// link through a canonical, which SQL cannot follow to a resource.
/// </para>
/// </remarks>
internal static class Links
{
    /// <summary>Writes a criterion whose first step is a chain, such as <c>patient.family=Smith</c>.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteChain(WriterContext context, string row, ParameterCriterion criterion, SqlText sql)
    {
        var step = (ChainStep)criterion.Steps[0];
        var rest = criterion with { Steps = [.. criterion.Steps.Skip(1)] };
        return TryWriteChainTo(
            context, row, step.Code, step.TargetType, target => Continues(context, target, rest),
            (c, r, s) => TryWriteRest(c, r, rest, s), sql, NextCode(rest));
    }

    /// <summary>
    /// Writes a chain through a reference parameter whose rest is a delegate, such as a <c>_filter</c> chain step. It
    /// writes the same semi-joins as <see cref="TryWriteChain"/> and gives the same errors.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="row">The row that the chain starts at.</param>
    /// <param name="referenceCode">The reference parameter of the row's type.</param>
    /// <param name="targetType">The one type to follow, or null for each type that the reference allows.</param>
    /// <param name="fits">Whether a target type takes the rest. A type that does not is skipped.</param>
    /// <param name="rest">Writes the rest on the target's table row. It returns false after adding an error.</param>
    /// <param name="sql">The text to write to.</param>
    /// <param name="next">The name that the rest starts with, for a message. Null when there is none to give.</param>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteChainTo(
        WriterContext context, string row, string referenceCode, string? targetType, Func<string, bool> fits, RowCondition rest, SqlText sql,
        string? next = null)
    {
        var name = $"A chain through {referenceCode}";
        if (ReferencePaths(context, context.TableOf(row), referenceCode, name) is not { } paths)
        {
            return false;
        }

        var links = new List<(ColumnPath Path, string Target)>();
        var allowed = false;
        foreach (var path in paths)
        {
            foreach (var target in path.Targets.Where(t => targetType is null || t == targetType))
            {
                allowed = true;
                if (context.Layout.ResourceTypes.Contains(target) && fits(target))
                {
                    links.Add((path, target));
                }
            }
        }

        if (!allowed)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL for a type that it cannot refer to.");
        }

        if (links.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, next is null
                ? $"{name} has no SQL. No type that it can refer to takes the rest."
                : $"{name} has no SQL. No type that it can refer to has {next}.");
        }

        // A semi-join on the id needs a table row. Chains start from one.
        if (context.FieldPath(row, string.Empty).Length > 0 && links.Exists(l => l.Path.Steps.Any(s => s.Repeats)))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL here.");
        }

        var written = true;
        PathWalk.Alternatives(sql, links, link => written &= TryWriteLink(context, row, link.Path, link.Target, rest, sql));
        return written;
    }

    /// <summary>
    /// Writes one link of a chain as a semi-join. Through a single reference it tests the typed id. Through a path with
    /// a repeating step it tests the row's id. The rest of the criterion follows on the target row.
    /// </summary>
    private static bool TryWriteLink(WriterContext context, string row, ColumnPath path, string target, RowCondition rest, SqlText sql)
    {
        string inner;
        if (!path.Steps.Any(s => s.Repeats))
        {
            var single = Walk(context, row, path);
            WriteConditions(context, single, sql);
            context.Column(sql, single.Row, PathWalk.Join(single.Field, ReferenceSql.TypedId(target))).Sql(" IN (SELECT ");
            inner = context.NextTableAlias(target);
            context.Column(sql, inner, "id").Sql(" FROM ").Table(context.Dataset, context.TableName(target)).Sql($" AS {inner} WHERE ");
        }
        else
        {
            // The row is a table row: the search's own or one that a link joined. Its table is read again.
            var table = context.TableOf(row);
            var self = context.NextTableAlias(table);
            context.Column(sql, row, "id").Sql(" IN (SELECT ");
            context.Column(sql, self, "id").Sql(" FROM ").Table(context.Dataset, context.TableName(table)).Sql($" AS {self}");
            var walk = Walk(context, self, path);
            WriteUnnests(context, walk, sql);
            inner = context.NextTableAlias(target);
            sql.Sql(", ").Table(context.Dataset, context.TableName(target)).Sql($" AS {inner} WHERE ");
            WriteConditions(context, walk, sql);
            context.Column(sql, inner, "id").Sql(" = ");
            context.Column(sql, walk.Row, PathWalk.Join(walk.Field, ReferenceSql.TypedId(target))).Sql(" AND ");
        }

        var written = rest(context, inner, sql);
        sql.Sql(")");
        return written;
    }

    // The UNNEST of each repeating step of a path from a row, the step conditions and the row and field at the end.
    private sealed record PathRows(
        List<(string Row, string Field, string Alias)> Unnests, List<(string Row, string Field, string Value)> Conditions, string Row, string Field);

    // Takes the aliases of the UNNESTs. Nothing is written yet: a select list may name the last alias first.
    private static PathRows Walk(WriterContext context, string row, ColumnPath path)
    {
        var unnests = new List<(string Row, string Field, string Alias)>();
        var conditions = new List<(string Row, string Field, string Value)>();
        var field = string.Empty;
        foreach (var step in path.Steps)
        {
            field = PathWalk.Join(field, step.Name);
            if (step.Repeats)
            {
                var alias = context.NextUnnestAlias(row, field);
                unnests.Add((row, field, alias));
                (row, field) = (alias, string.Empty);
            }

            // A condition on a repeating step tests its element. One on a single step tests that field.
            if (step.Where is { } where)
            {
                conditions.Add((row, PathWalk.Join(field, where.Path), where.EqualsValue));
            }
        }

        return new(unnests, conditions, row, field);
    }

    private static void WriteUnnests(WriterContext context, PathRows walk, SqlText sql)
    {
        foreach (var (row, field, alias) in walk.Unnests)
        {
            context.Column(sql.Sql(", UNNEST("), row, field).Sql($") AS {alias}");
        }
    }

    private static void WriteConditions(WriterContext context, PathRows walk, SqlText sql)
    {
        foreach (var (row, field, value) in walk.Conditions)
        {
            context.Column(sql, row, field).Sql(" = ").Value(value, SqlType.String).Sql(" AND ");
        }
    }

    /// <summary>
    /// Writes a criterion whose first step is a reverse chain, such as <c>_has:Observation:patient:code=X</c>. The row
    /// must be a table row.
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteHas(WriterContext context, string row, ParameterCriterion criterion, SqlText sql)
    {
        var step = (HasStep)criterion.Steps[0];
        var rest = criterion with { Steps = [.. criterion.Steps.Skip(1)] };
        var type = context.TableOf(row);
        var name = $"_has:{step.SourceType}:{step.ReferenceCode}";
        if (context.FieldPath(row, string.Empty).Length > 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL here.");
        }

        if (!context.Layout.ResourceTypes.Contains(step.SourceType))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. Google's export has no table for {step.SourceType}.");
        }

        if (ReferencePaths(context, step.SourceType, step.ReferenceCode, name) is not { } paths)
        {
            return false;
        }

        var joins = paths.Where(p => p.Targets.Contains(type)).ToList();
        if (joins.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. {step.ReferenceCode} on {step.SourceType} cannot refer to {type}.");
        }

        var written = true;
        PathWalk.Alternatives(sql, joins, path =>
        {
            var inner = context.NextTableAlias(step.SourceType);
            var walk = Walk(context, inner, path);
            var id = PathWalk.Join(walk.Field, ReferenceSql.TypedId(type));
            context.Column(sql, row, "id").Sql(" IN (SELECT ");
            context.Column(sql, walk.Row, id).Sql(" FROM ").Table(context.Dataset, context.TableName(step.SourceType)).Sql($" AS {inner}");
            WriteUnnests(context, walk, sql);
            sql.Sql(" WHERE ");
            WriteConditions(context, walk, sql);
            context.Column(sql, walk.Row, id).Sql(" IS NOT NULL AND ");
            written &= TryWriteRest(context, inner, rest, sql);
            sql.Sql(")");
        });
        return written;
    }

    /// <summary>
    /// Writes the condition of a compartment, such as <c>Patient/23/Observation</c>: the compartment's parameters for
    /// the row's type, each as a reference to the compartment resource, joined with OR. <c>{def}</c> is the resource
    /// itself: its id. A parameter with no SQL is left out with a warning. The row is the table row of the search.
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteCompartment(WriterContext context, string row, CompartmentScope scope, SqlText sql)
    {
        var type = context.TableOf(row);
        var compartment = scope.Compartment;
        var codes = context.Layout.CompartmentParameters(compartment, type);
        if (codes.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{type} in the {compartment} compartment has no SQL. It is not in that compartment.");
        }

        var terms = new List<(string Code, ColumnPath? Path)>();
        var leftOut = new List<string>();
        foreach (var code in codes)
        {
            if (code == "{def}")
            {
                if (type == compartment)
                {
                    terms.Add((code, null));
                }

                continue;
            }

            var paths = context.Definition(type, code)?.Type == ParameterType.Reference ? context.Paths(type, code)?.Paths : null;
            if (paths is not { Count: > 0 } || paths.Any(p => p.Type == "Reference" && p.Targets.Count == 0))
            {
                leftOut.Add(code);
                continue;
            }

            // A path that cannot refer to the compartment's type adds nothing. Two parameters on the same field, such
            // as practitioner and participant on Encounter, give the same test once.
            foreach (var path in paths.Where(p => p.Type == "Reference" && p.Targets.Contains(compartment)))
            {
                if (!terms.Exists(t => t.Path is { } other && other.Steps.Equals(path.Steps)))
                {
                    terms.Add((code, path));
                }
            }
        }

        var names = string.Join(" and ", leftOut);
        if (terms.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, leftOut.Count > 0
                ? $"{type} in the {compartment} compartment has no SQL. SQL cannot search {names}."
                : $"{type} in the {compartment} compartment has no SQL.");
        }

        if (leftOut.Count > 0)
        {
            context.Warning(BigQueryMessageCodes.PartNotSearched, $"{type} in the {compartment} compartment is searched without {names}. SQL cannot search {(leftOut.Count == 1 ? "it" : "them")}.");
        }

        // R4's Patient compartment has no {def}. Patient/23/Patient finds the patients that link to patient 23, not
        // patient 23 itself.
        if (type == compartment && !codes.Contains("{def}"))
        {
            context.Note(BigQueryMessageCodes.NotInOwnCompartment, $"{type} in the {compartment} compartment does not find the {type} that names the compartment. In R4 it is not in its own compartment.");
        }

        var written = true;
        PathWalk.Alternatives(sql, terms, term =>
        {
            if (term.Path is not { } path)
            {
                context.Column(sql, row, "id").Sql(" = ").Value(scope.Id, SqlType.String);
                return;
            }

            var reference = new ParameterCriterion([], term.Code, null, [new ReferenceValue(compartment, scope.Id, null)]);
            written &= ReferenceSql.TryWrite(context, row, path, reference, sql);
        });
        return written;
    }

    /// <summary>
    /// The column paths of a reference parameter that a link follows. Null after adding an error. Each path must be
    /// a Reference with typed ids.
    /// </summary>
    private static IReadOnlyList<ColumnPath>? ReferencePaths(WriterContext context, string type, string code, string name)
    {
        if (context.Definition(type, code) is not { } definition)
        {
            context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL.");
            return null;
        }

        if (definition.Type != ParameterType.Reference)
        {
            context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. {code} is not a reference.");
            return null;
        }

        var columns = context.Paths(type, code);
        if (columns?.Paths is not { Count: > 0 } paths)
        {
            context.Error(BigQueryMessageCodes.NotInSql, columns?.Unresolved is { } part
                ? $"{name} has no SQL. Google's tables have no column for {part}."
                : $"{name} has no SQL. It has no column in Google's tables.");
            return null;
        }

        foreach (var path in paths)
        {
            if (path.Type != "Reference")
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. SQL cannot follow its {path.Type} values.");
                return null;
            }

            if (path.Targets.Count == 0)
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. {code} can refer to any type. How Google stores such a reference is not checked.");
                return null;
            }
        }

        return paths;
    }

    /// <summary>True when the rest of a criterion can go on from a resource type: the type has its next parameter.</summary>
    private static bool Continues(WriterContext context, string type, ParameterCriterion rest)
    {
        if (!context.Layout.ResourceTypes.Contains(type))
        {
            return false;
        }

        return rest.Steps.Count == 0
            ? context.Definition(type, rest.Code) is not null
            : rest.Steps[0] switch
            {
                ChainStep chain => context.Definition(type, chain.Code) is not null,

                // A _has needs a source parameter that can refer to the type.
                HasStep has => context.Paths(has.SourceType, has.ReferenceCode)?.Paths?.Any(p => p.Targets.Count == 0 || p.Targets.Contains(type)) ?? true,
                _ => true,
            };
    }

    private static string NextCode(ParameterCriterion rest) => rest.Steps.Count > 0 && rest.Steps[0] is ChainStep chain ? chain.Code : rest.Code;

    // Writes the rest of a criterion on a new row. A writer that fails or writes nothing must say why.
    private static bool TryWriteRest(WriterContext context, string row, ParameterCriterion rest, SqlText sql)
    {
        var before = sql.Mark();
        if (RequestWriter.TryWriteCriterion(context, row, rest, sql) && sql.Mark() != before)
        {
            return true;
        }

        if (!context.HasErrors)
        {
            context.Error(BigQueryMessageCodes.NotInSql, $"{rest.Code} has no SQL.");
        }

        return false;
    }
}
