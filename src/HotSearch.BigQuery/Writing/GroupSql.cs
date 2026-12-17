using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// The values of one group of a breakdown and its output columns. <see cref="BreakdownSql"/> writes the statement.
/// </summary>
/// <remarks>
/// <para>
/// A group has one of three forms. One path with no repeating step and no step condition is the column itself, such as
/// <c>t.gender</c>. Paths with no repeating step that start with the same step are the types of one choice element.
/// A record has one of them. The column is the <c>COALESCE</c> of each. Any other group is a <c>LEFT JOIN UNNEST</c>
/// of an array of its values as <c>gN</c>. A path with a repeating step gives
/// <c>ARRAY(SELECT ... FROM UNNEST(...) AS cN ...)</c> with its step conditions in the WHERE. A path with none gives
/// <c>IF(... IS NULL, [], [...])</c>. Several paths are joined with <c>ARRAY_CONCAT</c>. A value that is NULL is left
/// out. A record with no value has one row in which the group is NULL. A note says that a record counts once in each
/// of its groups.
/// </para>
/// <para>
/// A token gives one column for a code, a boolean, a string, an id and a uri. A Coding and a CodeableConcept give its
/// system and code. An Identifier and a ContactPoint give its system and value. With a code system only the codings of
/// that system count. The one column then holds the code. A string and a markdown give the text. A HumanName, an
/// Address and the other types of a string have no SQL. A uri gives the value as it is stored. So do a canonical and
/// a uri of a reference. A Reference gives the typed id of the record that it refers to. With several types it gives
/// the type and the id (R237). A reference that is not to a record in the dataset, such as an absolute URL, is in the
/// row with no value. A note says so. A Reference to any type has no SQL. A date has no SQL. Paths whose values are of
/// different kinds have no SQL. A path of a type that FHIR does not search for the parameter is left out (R229).
/// </para>
/// </remarks>
internal static class GroupSql
{
    /// <summary>How the columns of a group are written.</summary>
    internal enum Form
    {
        /// <summary>The column itself.</summary>
        Column,

        /// <summary>The COALESCE of the columns of the types of one choice element.</summary>
        Coalesce,

        /// <summary>A field of the join of the group's values.</summary>
        Join,
    }

    /// <summary>One output column of a group.</summary>
    /// <param name="Suffix">
    /// What follows the group's name, such as system. Empty for the one column of a plain value.
    /// </param>
    /// <param name="Field">
    /// The field under the element that holds the value. Empty for the element itself. Null with a value.
    /// </param>
    /// <param name="Value">
    /// The value of every element of the path, such as the type of a typed id. Null with a field.
    /// </param>
    internal sealed record Part(string Suffix, string? Field, string? Value = null);

    /// <summary>The values of a path below its end.</summary>
    /// <param name="Steps">
    /// The steps from the end of the path to each element, such as coding in a CodeableConcept.
    /// </param>
    /// <param name="Parts">The output columns.</param>
    /// <param name="Test">
    /// The field under the element that is NULL when the element has no value. Empty for the element itself.
    /// </param>
    /// <param name="Kind">What the values are, such as STRING or Coding. The paths of one group must agree.</param>
    /// <param name="System">A code system. Only the elements of that system count. Null for every element.</param>
    internal sealed record Leaf(
        IReadOnlyList<ColumnStep> Steps, IReadOnlyList<Part> Parts, string Test, string Kind, string? System = null);

    /// <summary>A group read from the columns of its parameter.</summary>
    /// <param name="Code">The parameter.</param>
    /// <param name="Values">Each path that holds its values, with what they are.</param>
    /// <param name="Form">How its columns are written.</param>
    internal sealed record Group(string Code, IReadOnlyList<(ColumnPath Path, Leaf Leaf)> Values, Form Form)
    {
        /// <summary>The output columns. Every path has the same.</summary>
        public IReadOnlyList<Part> Parts => Values[0].Leaf.Parts;
    }

    private static readonly ColumnStep[] Coding = [new("coding", true, null)];

    /// <summary>Reads a group. Null after adding an error. Its notes are added here.</summary>
    internal static Group? Read(WriterContext context, string row, Grouping grouping)
    {
        var code = grouping.Code;
        var type = context.TableOf(row);
        if (context.Definition(type, code) is not { } definition)
        {
            return Fail(context, $"A group by {code} has no SQL.");
        }

        if (grouping.Part is not null || definition.Type == ParameterType.Date)
        {
            return Fail(context, $"A group by {code} has no SQL. SQL does not group by a date.");
        }

        if (definition.Type is not (ParameterType.Token or ParameterType.String or ParameterType.Uri or ParameterType.Reference))
        {
            return Fail(context, $"A group by {code} has no SQL.");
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
                ? $"A group by {code} has no SQL. Google's tables have no column for {part}."
                : $"A group by {code} has no SQL. It has no column in Google's tables.");
        }

        // A reference to only one type gives its id alone. Every Reference path of the group agrees.
        var typed = paths.Where(p => p.Type == "Reference").SelectMany(p => p.Targets).Distinct(StringComparer.Ordinal).Count() > 1;
        var values = new List<(ColumnPath Path, Leaf Leaf)>();
        foreach (var path in paths)
        {
            if (SearchedTypes.Of(definition.Type, path.Type) == TypeSearch.Not)
            {
                continue;
            }

            if (path.Steps.Count == 0)
            {
                return Fail(context, $"A group by {code} has no SQL.");
            }

            var (leaves, problem) = Leaves(context, type, definition.Type, path, grouping.System, typed);
            if (leaves is null)
            {
                return Fail(context, $"A group by {code} has no SQL. {problem}");
            }

            values.AddRange(leaves.Select(l => (path, l)));
        }

        if (values.Count == 0)
        {
            return Fail(context, $"A group by {code} has no SQL. SQL cannot group its values.");
        }

        if (values.Select(v => v.Leaf.Kind).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            return Fail(context, $"A group by {code} has no SQL. Its values are of kinds that cannot share a column.");
        }

        var form = FormOf(values);
        if (form == Form.Join)
        {
            context.Note(BigQueryMessageCodes.CountsInEachGroup,
                $"A record with several values of {code} counts once in each of their groups. A record with none is in the row where {code} is empty.");
        }

        if (values.Any(v => v.Path.Type == "Reference"))
        {
            context.Note(BigQueryMessageCodes.ReferenceNotGrouped,
                $"The groups of {code} are the ids of the records that it refers to. A reference that is not to a record in the dataset, such as an absolute URL, is in the row where {code} is empty.");
        }

        return new Group(code, values, form);
    }

    /// <summary>Writes the value of one output column in the SELECT list.</summary>
    /// <param name="context">The context.</param>
    /// <param name="row">The row of the table.</param>
    /// <param name="group">The group.</param>
    /// <param name="part">The position of the column in <see cref="Group.Parts"/>.</param>
    /// <param name="join">The alias of the group's join, such as g1. Null when the form is not a join.</param>
    /// <param name="sql">The text to write to.</param>
    internal static void WriteColumn(WriterContext context, string row, Group group, int part, string? join, SqlText sql)
    {
        switch (group.Form)
        {
            case Form.Join:
                // The values are one value or a struct with a field for each column.
                sql.Sql(join!);
                if (group.Parts[part].Suffix is { Length: > 0 } suffix)
                {
                    sql.Sql(".").Field(suffix);
                }

                break;
            case Form.Column:
                Column(group.Values[0]);
                break;
            default:
                sql.Sql("COALESCE(");
                for (var i = 0; i < group.Values.Count; i++)
                {
                    sql.Sql(i == 0 ? string.Empty : ", ");
                    Column(group.Values[i]);
                }

                sql.Sql(")");
                break;
        }

        void Column((ColumnPath Path, Leaf Leaf) value) => context.Column(
            sql, row, Under(string.Join('.', value.Path.Steps.Concat(value.Leaf.Steps).Select(s => s.Name)), value.Leaf.Parts[part].Field!));
    }

    /// <summary>Writes the array of a group's values, for <c>LEFT JOIN UNNEST</c>.</summary>
    internal static void WriteValues(WriterContext context, string row, Group group, SqlText sql)
    {
        if (group.Values.Count > 1)
        {
            sql.Sql("ARRAY_CONCAT(");
        }

        for (var i = 0; i < group.Values.Count; i++)
        {
            sql.Sql(i == 0 ? string.Empty : ", ");
            WriteValues(context, row, group.Values[i].Path, group.Values[i].Leaf, sql);
        }

        if (group.Values.Count > 1)
        {
            sql.Sql(")");
        }
    }

    // The values of one path. Each repeating step is an UNNEST of the row before it, one after the other. Its step
    // condition, the code system and the test that the value is not NULL go in the WHERE. An element of an array is
    // never NULL. A field below it can be.
    private static void WriteValues(WriterContext context, string row, ColumnPath path, Leaf leaf, SqlText sql)
    {
        var unnests = new List<(string Row, string Field, string Alias)>();
        var conditions = new List<(string Row, string Field, string Value)>();
        var field = string.Empty;
        foreach (var step in path.Steps.Concat(leaf.Steps))
        {
            field = PathWalk.Join(field, step.Name);
            if (step.Repeats)
            {
                var alias = context.NextUnnestAlias(row, field);
                unnests.Add((row, field, alias));
                (row, field) = (alias, string.Empty);
            }

            if (step.Where is { } where)
            {
                conditions.Add((row, PathWalk.Join(field, where.Path), where.EqualsValue));
            }
        }

        if (leaf.System is { } system)
        {
            conditions.Add((row, PathWalk.Join(field, "system"), system));
        }

        var test = Under(field, leaf.Test);
        if (unnests.Count == 0)
        {
            sql.Sql("IF(");
            if (conditions.Count == 0)
            {
                context.Column(sql, row, test).Sql(" IS NULL, [], [");
                Element(constructor: true);
                sql.Sql("])");
            }
            else
            {
                Conditions();
                context.Column(sql.Sql(" AND "), row, test).Sql(" IS NOT NULL, [");
                Element(constructor: true);
                sql.Sql("], [])");
            }

            return;
        }

        sql.Sql("ARRAY(SELECT ");
        Element(constructor: false);
        sql.Sql(" FROM ");
        for (var i = 0; i < unnests.Count; i++)
        {
            context.Column(sql.Sql(i == 0 ? "UNNEST(" : ", UNNEST("), unnests[i].Row, unnests[i].Field).Sql($") AS {unnests[i].Alias}");
        }

        if (conditions.Count > 0 || test.Length > 0)
        {
            sql.Sql(" WHERE ");
            Conditions();
            if (test.Length > 0)
            {
                context.Column(sql.Sql(conditions.Count > 0 ? " AND " : string.Empty), row, test).Sql(" IS NOT NULL");
            }
        }

        sql.Sql(")");

        // One value, a STRUCT(... AS name) in brackets or the AS STRUCT list of a SELECT.
        void Element(bool constructor)
        {
            if (leaf.Parts is [{ Suffix.Length: 0, Field: { } only }])
            {
                context.Column(sql, row, Under(field, only));
                return;
            }

            sql.Sql(constructor ? "STRUCT(" : "AS STRUCT ");
            for (var i = 0; i < leaf.Parts.Count; i++)
            {
                var part = leaf.Parts[i];
                sql.Sql(i == 0 ? string.Empty : ", ");
                if (part.Value is { } value)
                {
                    sql.Value(value, SqlType.String);
                }
                else
                {
                    context.Column(sql, row, Under(field, part.Field!));
                }

                // A field of a SELECT is named after the last name of its path.
                if (constructor || part.Value is not null || part.Field!.Split('.')[^1] != part.Suffix)
                {
                    sql.Sql(" AS ").Field(part.Suffix);
                }
            }

            sql.Sql(constructor ? ")" : string.Empty);
        }

        void Conditions()
        {
            for (var i = 0; i < conditions.Count; i++)
            {
                context.Column(sql.Sql(i == 0 ? string.Empty : " AND "), conditions[i].Row, conditions[i].Field).Sql(" = ").Value(conditions[i].Value, SqlType.String);
            }
        }
    }

    // What the values of a path are. Null with the reason when SQL cannot group them.
    private static (IReadOnlyList<Leaf>? Leaves, string? Problem) Leaves(
        WriterContext context, string type, ParameterType parameter, ColumnPath path, string? system, bool typed)
    {
        switch (parameter, path.Type)
        {
            case (ParameterType.Token, "Coding" or "CodeableConcept") when system is not null:
                return One(new Leaf(path.Type == "Coding" ? [] : Coding, [new("", "code")], "code", "STRING", system));
            case (ParameterType.Token, _) when system is not null:
                return (null, $"Its {path.Type} values have no code system.");
            case (ParameterType.Token, "Coding" or "CodeableConcept"):
                return One(new Leaf(path.Type == "Coding" ? [] : Coding, [new("system", "system"), new("code", "code")], string.Empty, "Coding"));
            case (ParameterType.Token, "Identifier" or "ContactPoint"):
                return One(new Leaf([], [new("system", "system"), new("value", "value")], string.Empty, "Identifier"));
            case (ParameterType.Token, "boolean"):
                return One(new Leaf([], [new("", string.Empty)], string.Empty, "BOOL"));
            case (ParameterType.Token or ParameterType.Uri, _) or (ParameterType.String, "string" or "markdown") or (ParameterType.Reference, not "Reference"):
                return One(new Leaf([], [new("", string.Empty)], string.Empty, "STRING"));
            case (ParameterType.String, _):
                var part = path.Type switch { "HumanName" => "family", "Address" => "address-city", _ => null };
                var suggestion = part is not null && context.Definition(type, part) is not null ? $" Group by a part such as {part}." : string.Empty;
                return (null, $"Its {path.Type} values have several parts.{suggestion}");
            case (ParameterType.Reference, _) when path.Targets.Count == 0:
                return (null, "It can refer to any type. Google's tables keep no typed id for it.");
            case (ParameterType.Reference, _) when !typed:
                var id = ReferenceSql.TypedId(path.Targets[0]);
                return One(new Leaf([], [new("", id)], id, "id"));
            case (ParameterType.Reference, _):
                return ([.. path.Targets.Select(t => new Leaf([], [new("type", null, t), new("id", ReferenceSql.TypedId(t))], ReferenceSql.TypedId(t), "type,id"))], null);
            default:
                return (null, $"Its {path.Type} values cannot be grouped.");
        }

        static (IReadOnlyList<Leaf>?, string?) One(Leaf leaf) => ([leaf], null);
    }

    // The form of a group. A path with a repeating step, a step condition, a code system or a fixed value is joined.
    private static Form FormOf(List<(ColumnPath Path, Leaf Leaf)> values)
    {
        var plain = values.All(v => v.Leaf.System is null
            && v.Leaf.Parts.All(p => p.Value is null)
            && v.Path.Steps.Concat(v.Leaf.Steps).All(s => s is { Repeats: false, Where: null }));
        if (!plain)
        {
            return Form.Join;
        }

        if (values.Count == 1)
        {
            return Form.Column;
        }

        var first = values[0].Path.Steps[0].Name;
        return values.All(v => v.Path.Steps[0].Name == first) ? Form.Coalesce : Form.Join;
    }

    // A field path and a field below it. Either can be empty.
    private static string Under(string field, string name) => name.Length == 0 ? field : PathWalk.Join(field, name);

    private static Group? Fail(WriterContext context, string text)
    {
        context.Error(BigQueryMessageCodes.NotInSql, text);
        return null;
    }
}
