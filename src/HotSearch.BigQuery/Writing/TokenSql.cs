using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes token parameters for one column path. The path says which element type the value has. Each type follows the
/// token rules of the FHIR search page.
/// </summary>
/// <remarks>
/// <para>
/// A repeating step becomes <c>EXISTS (SELECT 1 FROM UNNEST(...) AS cN WHERE ...)</c>. Repeating steps nest. A step
/// condition is one more AND inside the UNNEST of its step. The values are alternatives: OR.
/// </para>
/// <para>
/// A code, an id, a string and a uri have no system. A boolean takes true or false. A Coding compares system and code.
/// A CodeableConcept looks in each coding. An Identifier and a ContactPoint compare system and value. A system that
/// is not stated matches any system. An empty system matches only a missing system. A missing code matches any code in
/// the system. Anything else that the SQL cannot write exactly gives an error. It never gives a wider match. A path to
/// a type that a token does not search, such as a Quantity, is left out.
/// </para>
/// <para>
/// <c>:not</c> is the complement of the match. A record with no value at the path passes.
/// </para>
/// <para>
/// In <c>_filter</c>, <c>eq</c> and <c>ne</c> ignore case in every code, value and system (R243). The id of the
/// resource keeps its case. <c>ne</c> is "an item has an unequal value". Each item is
/// <c>NOT IFNULL(&lt;its eq test&gt;, FALSE)</c>. Each column that the eq test compares also needs a value. In a
/// CodeableConcept the item is a coding.
/// </para>
/// </remarks>
internal static class TokenSql
{
    private enum Mode
    {
        Plain,
        Not,
        Text,
        OfType,
        FilterEqual,
        FilterNotEqual,
    }

    /// <summary>Writes the condition for one column path.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        var mode = criterion.Modifier switch
        {
            null => Mode.Plain,
            Modifier.Not => Mode.Not,
            Modifier.Text => Mode.Text,
            Modifier.OfType => Mode.OfType,
            _ => (Mode?)null,
        };
        if (mode is null)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:{ModifierName(criterion.Modifier!.Value)} has no SQL.");
        }

        var name = criterion.Modifier is null ? criterion.Code : criterion.Code + ":" + ModifierName(criterion.Modifier.Value);
        return Write(context, row, path, criterion, mode.Value, name, sql);
    }

    /// <summary>Writes a <c>_filter</c> <c>eq</c> or <c>ne</c>. Both ignore case.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteFilter(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, FilterOperator op, SqlText sql)
    {
        Mode? mode = op switch
        {
            FilterOperator.Eq => Mode.FilterEqual,
            FilterOperator.Ne => Mode.FilterNotEqual,
            _ => null,
        };
        return mode is null
            ? context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL.")
            : Write(context, row, path, criterion, mode.Value, criterion.Code, sql);
    }

    /// <summary>
    /// Writes <c>:identifier</c> on a Reference path: the reference's own identifier, by the rules of an Identifier.
    /// The values are token values: system|value.
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteIdentifier(WriterContext context, string row, ColumnPath reference, ParameterCriterion criterion, SqlText sql)
    {
        var identifier = new ColumnPath([.. reference.Steps, new ColumnStep("identifier", false, null)], "Identifier", []);
        return Write(context, row, identifier, criterion, Mode.Plain, criterion.Code + ":identifier", sql);
    }

    // Writes the condition in a mode. The name is the parameter and modifier that the messages name.
    private static bool Write(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, Mode mode, string name, SqlText sql)
    {
        // A token searches only these types. A component of a composite can reach other types of a choice, such as
        // the Quantity of Group.characteristic.value.
        if (SearchedTypes.Of(ParameterType.Token, path.Type) != TypeSearch.Sql)
        {
            return context.LeaveOut();
        }

        if (Problem(path.Type, mode, criterion) is { } problem)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL.{(problem.Length > 0 ? " " + problem : string.Empty)}");
        }

        var steps = path.Steps;
        // The id of the resource is always case sensitive. The other strings are not (R4, token search). In _filter
        // no code, value or system is (R243).
        var exactId = steps is [{ Name: "id", Repeats: false }];
        var filter = mode is Mode.FilterEqual or Mode.FilterNotEqual;
        var ignoreCase = !exactId && (filter ? path.Type != "boolean" : path.Type == "string");
        var writer = new Writer(context, path.Type, mode, criterion.Values, sql, ignoreCase);

        // An EXISTS on its own is TRUE or FALSE. Any other form can be NULL for a record with no value. A step
        // condition outside an UNNEST is written before the EXISTS. The text is then no longer one term.
        var never = steps.Any(s => s.Repeats) || (path.Type == "CodeableConcept" && mode != Mode.Text && steps.All(s => s.Where is null));
        if (mode == Mode.Not)
        {
            sql.Sql(never ? "NOT " : "NOT IFNULL(");
        }

        writer.From(row, string.Empty, steps, 0);
        if (mode == Mode.Not && !never)
        {
            sql.Sql(", FALSE)");
        }

        return true;
    }

    // The reason that the SQL cannot write this combination. Null when it can. It never repeats a value.
    private static string? Problem(string type, Mode mode, ParameterCriterion criterion)
    {
        var values = criterion.Values;
        if (values.Count == 0)
        {
            return "It has no value.";
        }

        switch (mode)
        {
            case Mode.Text:
                if (type is not ("Coding" or "CodeableConcept"))
                {
                    return string.Empty;
                }

                if (values.Any(v => v is not TextValue))
                {
                    return "It takes text.";
                }

                return values.Any(v => StringSql.IsOnlyMarks(((TextValue)v).Text)) ? "It has an empty value." : null;
            case Mode.OfType:
                if (type != "Identifier")
                {
                    return $"Its {type} value has no identifier type.";
                }

                return values.All(v => v is TypedIdentifierValue { System.Length: > 0, Code.Length: > 0, Value.Length: > 0 })
                    ? null
                    : "It needs a system, a code and a value.";
        }

        if (values.Any(v => v is not TokenValue { System: not null } and not TokenValue { Code: not null }))
        {
            return "It needs a code or a system.";
        }

        if (IsComposite(type))
        {
            return null;
        }

        // The other types are single values. They have no system.
        if (values.Any(v => v is TokenValue { System: not null }))
        {
            return $"Its {type} value has no system.";
        }

        if (values.Any(v => v is not TokenValue { Code: not null }))
        {
            return "It needs a code.";
        }

        return type == "boolean" && values.Any(v => v is TokenValue { Code: not ("true" or "false") })
            ? "A boolean takes true or false."
            : null;
    }

    private static bool IsComposite(string type) =>
        type is "Coding" or "CodeableConcept" or "Identifier" or "ContactPoint";

    internal static bool Searches(string type) =>
        IsComposite(type) || type is "code" or "id" or "string" or "uri" or "boolean";

    private static string ModifierName(Modifier modifier) => modifier switch
    {
        Modifier.Exact => "exact",
        Modifier.Contains => "contains",
        Modifier.Identifier => "identifier",
        Modifier.CodeText => "code-text",
        Modifier.TextAdvanced => "text-advanced",
        Modifier.OfType => "of-type",
        Modifier.Text => "text",
        Modifier.Not => "not",
        _ => "this modifier",
    };

    private static string Join(string field, string name) => field.Length == 0 ? name : field + "." + name;

    private sealed class Writer(WriterContext context, string type, Mode mode, IReadOnlyList<SearchValue> values, SqlText sql, bool ignoreCase)
    {
        // Writes the steps from index i. A repeating step opens an UNNEST. The rest goes inside it.
        public void From(string row, string field, IReadOnlyList<ColumnStep> steps, int i)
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
                        Compare(row, Join(guardField, condition.Path), condition.EqualsValue);
                        sql.Sql(" AND ");
                    }

                    if (step.Where is { } where)
                    {
                        Compare(alias, where.Path, where.EqualsValue);
                        sql.Sql(" AND ");
                    }

                    From(alias, string.Empty, steps, i + 1);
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
                Compare(row, Join(guardField, condition.Path), condition.EqualsValue);
                sql.Sql(" AND ");
            }

            Leaf(row, field);
        }

        private void Compare(string row, string field, string value) =>
            context.Column(sql, row, field).Sql(" = ").Value(value, SqlType.String);

        private void Leaf(string row, string field)
        {
            switch (mode, type)
            {
                case (Mode.Text, "Coding"):
                    Alternatives(v => Folded(row, Join(field, "display"), v));
                    break;
                case (Mode.Text, _):
                    TextOfConcept(row, field);
                    break;
                case (Mode.OfType, _):
                    Alternatives(v => OfType(row, field, (TypedIdentifierValue)v));
                    break;
                case (_, "CodeableConcept"):
                    Concept(row, field, (r, f) => Item(r, Compared(f, "code"), () => Coding(r, f)));
                    break;
                case (_, "Coding"):
                    Item(row, Compared(field, "code"), () => Alternatives(v => SystemAndCode(row, field, "system", "code", (TokenValue)v)));
                    break;
                case (_, "Identifier" or "ContactPoint"):
                    Item(row, Compared(field, "value"), () => Alternatives(v => SystemAndCode(row, field, "system", "value", (TokenValue)v)));
                    break;
                case (_, "boolean"):
                    Item(row, Single(field), () => Alternatives(v => context.Column(sql, row, field).Sql(((TokenValue)v).Code == "true" ? " = TRUE" : " = FALSE")));
                    break;
                default:
                    Item(row, Single(field), () => Alternatives(v => Equal(row, field, ((TokenValue)v).Code!)));
                    break;
            }
        }

        // One item: its eq test. For a filter ne it is NOT IFNULL(eq, FALSE) with a value in each column that the eq
        // test compares. An item with no value there is not unequal (R243).
        private void Item(string row, IReadOnlyList<string> compared, Action eq)
        {
            if (mode != Mode.FilterNotEqual)
            {
                eq();
                return;
            }

            if (compared.Count > 0)
            {
                sql.Sql("(");
                foreach (var column in compared)
                {
                    context.Column(sql, row, column).Sql(" IS NOT NULL AND ");
                }
            }

            sql.Sql("NOT IFNULL(");
            eq();
            sql.Sql(", FALSE)");
            if (compared.Count > 0)
            {
                sql.Sql(")");
            }
        }

        // The column of a single value. An item of an UNNEST of single values always has one.
        private static string[] Single(string field) => field.Length == 0 ? [] : [field];

        // The columns of a system and a code that the values compare. An empty system is a test for no system.
        private List<string> Compared(string field, string codeName)
        {
            var compared = new List<string>();
            if (values.Any(v => v is TokenValue { System.Length: > 0 }))
            {
                compared.Add(Join(field, "system"));
            }

            if (values.Any(v => v is TokenValue { Code: not null }))
            {
                compared.Add(Join(field, codeName));
            }

            return compared;
        }

        // A column equals a value. Both sides are in lower case when case is ignored.
        private void Equal(string row, string field, string value)
        {
            if (ignoreCase)
            {
                context.Column(sql.Sql("LOWER("), row, field).Sql(") = LOWER(").Value(value, SqlType.String).Sql(")");
            }
            else
            {
                context.Column(sql, row, field).Sql(" = ").Value(value, SqlType.String);
            }
        }

        private void Coding(string row, string field)
        {
            Alternatives(v => SystemAndCode(row, field, "system", "code", (TokenValue)v));
        }

        // EXISTS over the codings of a CodeableConcept. The alternatives go inside it.
        private void Concept(string row, string field, Action<string, string> write)
        {
            var alias = context.NextUnnestAlias(row, Join(field, "coding"));
            sql.Sql("EXISTS (SELECT 1 FROM UNNEST(");
            context.Column(sql, row, Join(field, "coding")).Sql($") AS {alias} WHERE ");
            write(alias, string.Empty);
            sql.Sql(")");
        }

        // :text on a CodeableConcept: the text or the display of any coding.
        private void TextOfConcept(string row, string field)
        {
            sql.Sql("(");
            foreach (var value in values)
            {
                Folded(row, Join(field, "text"), value);
                sql.Sql(" OR ");
            }

            Concept(row, field, (alias, _) => Alternatives(v => Folded(alias, "display", v)));
            sql.Sql(")");
        }

        private void Folded(string row, string field, SearchValue value) =>
            StringSql.StartsWithFolded(sql, s => context.Column(s, row, field), ((TextValue)value).Text);

        private void OfType(string row, string field, TypedIdentifierValue value)
        {
            context.Column(sql, row, Join(field, "value")).Sql(" = ").Value(value.Value, SqlType.String).Sql(" AND ");
            var typeField = Join(field, "type");
            var alias = context.NextUnnestAlias(row, Join(typeField, "coding"));
            sql.Sql("EXISTS (SELECT 1 FROM UNNEST(");
            context.Column(sql, row, Join(typeField, "coding")).Sql($") AS {alias} WHERE ");
            context.Column(sql, alias, "system").Sql(" = ").Value(value.System, SqlType.String).Sql(" AND ");
            context.Column(sql, alias, "code").Sql(" = ").Value(value.Code, SqlType.String).Sql(")");
        }

        // The system as written: not stated is any, empty is none. The code as written: missing is any.
        private void SystemAndCode(string row, string field, string systemName, string codeName, TokenValue value)
        {
            var wrote = false;
            if (value.System is { } system)
            {
                var column = Join(field, systemName);
                if (system.Length == 0)
                {
                    // On its own an empty system must not match a record with no value at all.
                    if (value.Code is null && field.Length > 0)
                    {
                        context.Column(sql, row, field).Sql(" IS NOT NULL AND ");
                    }

                    context.Column(sql, row, column).Sql(" IS NULL");
                }
                else
                {
                    Equal(row, column, system);
                }

                wrote = true;
            }

            if (value.Code is { } code)
            {
                if (wrote)
                {
                    sql.Sql(" AND ");
                }

                Equal(row, Join(field, codeName), code);
            }
        }

        // The values are alternatives. Several are in brackets so that an AND around them keeps its meaning.
        private void Alternatives(Action<SearchValue> write)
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
}
