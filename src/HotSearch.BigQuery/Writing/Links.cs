using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes chains, reverse chains (<c>_has</c>) and compartments. Each link to another table is an EXISTS on that
/// table, joined on a typed id such as <c>subject.patientId</c>. The rest of the criterion is written on the new row by
/// <see cref="RequestWriter.TryWriteCriterion"/>. Links nest that way.
/// </summary>
/// <remarks>
/// <para>
/// A chain through a single reference is <c>EXISTS (SELECT 1 FROM &lt;target table&gt; AS tN WHERE tN.id = &lt;typed
/// id&gt; AND &lt;rest&gt;)</c>. A chain through a reference whose path has a repeating step is a semi-join on the
/// row's id: <c>t.id IN (SELECT t2.id FROM &lt;row's table&gt; AS t2, UNNEST(t2.performer) AS c1, &lt;target table&gt;
/// AS t3 WHERE t3.id = c1.practitionerId AND &lt;rest&gt;)</c>. Each repeating step is an UNNEST in its FROM. Step
/// conditions go first in its WHERE. A chain with no type through a reference that allows several types is an OR of
/// one link for each type that has the next parameter. Types without it are skipped.
/// </para>
/// <para>
/// A <c>_has</c> is <c>EXISTS (SELECT 1 FROM &lt;source table&gt; AS tN WHERE &lt;its typed id for this type&gt; =
/// t.id AND &lt;rest&gt;)</c>. Paths of the source parameter that cannot refer to this type are skipped. Two
/// <c>_has</c> criteria are two EXISTS, as in FHIR.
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
        var name = $"A chain through {step.Code}";
        if (ReferencePaths(context, context.TableOf(row), step.Code, name) is not { } paths)
        {
            return false;
        }

        var links = new List<(ColumnPath Path, string Target)>();
        var allowed = false;
        foreach (var path in paths)
        {
            foreach (var target in path.Targets.Where(t => step.TargetType is null || t == step.TargetType))
            {
                allowed = true;
                if (Continues(context, target, rest))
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
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. No type that it can refer to has {NextCode(rest)}.");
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
    /// Writes one link of a chain: the UNNEST of each repeating step and the target table in one FROM. The step
    /// conditions and the join on the typed id start the WHERE. The rest of the criterion follows on the new row.
    /// </summary>
    private static bool TryWriteLink(WriterContext context, string row, ColumnPath path, string target, ParameterCriterion rest, SqlText sql)
    {
        if (path.Steps.Any(s => s.Repeats))
        {
            // BigQuery refuses another table inside a correlated UNNEST once the rest nests arrays, such as given inside
            // name. It cannot de-correlate it. A semi-join on the row's id is correlated to nothing outside. The row is
            // a table row: the search's own or one that a link joined.
            var table = context.TableOf(row);
            var self = context.NextTableAlias(table);
            context.Column(sql, row, "id").Sql(" IN (SELECT ");
            context.Column(sql, self, "id").Sql(" FROM ").Table(context.Dataset, table).Sql($" AS {self}, ");
            row = self;
        }
        else
        {
            sql.Sql("EXISTS (SELECT 1 FROM ");
        }

        var conditions = new List<(string Row, string Field, string Value)>();
        var field = string.Empty;
        foreach (var step in path.Steps)
        {
            field = PathWalk.Join(field, step.Name);
            if (step.Repeats)
            {
                var alias = context.NextUnnestAlias(row, field);
                context.Column(sql.Sql("UNNEST("), row, field).Sql($") AS {alias}, ");
                (row, field) = (alias, string.Empty);
            }

            // A condition on a repeating step tests its element. One on a single step tests that field.
            if (step.Where is { } where)
            {
                conditions.Add((row, PathWalk.Join(field, where.Path), where.EqualsValue));
            }
        }

        var inner = context.NextTableAlias(target);
        sql.Table(context.Dataset, target).Sql($" AS {inner} WHERE ");
        foreach (var condition in conditions)
        {
            context.Column(sql, condition.Row, condition.Field).Sql(" = ").Value(condition.Value, SqlType.String).Sql(" AND ");
        }

        context.Column(sql, inner, "id").Sql(" = ");
        context.Column(sql, row, PathWalk.Join(field, ReferenceSql.TypedId(target))).Sql(" AND ");
        var written = TryWriteRest(context, inner, rest, sql);
        sql.Sql(")");
        return written;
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

        var inner = context.NextTableAlias(step.SourceType);
        sql.Sql("EXISTS (SELECT 1 FROM ").Table(context.Dataset, step.SourceType).Sql($" AS {inner} WHERE ");
        PathWalk.Alternatives(sql, joins, path =>
            PathWalk.Write(context, sql, inner, path.Steps, (leafRow, field) =>
            {
                context.Column(sql, leafRow, PathWalk.Join(field, ReferenceSql.TypedId(type))).Sql(" = ");
                context.Column(sql, row, "id");
            }));
        sql.Sql(" AND ");
        if (!TryWriteRest(context, inner, rest, sql))
        {
            return false;
        }

        sql.Sql(")");
        return true;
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
