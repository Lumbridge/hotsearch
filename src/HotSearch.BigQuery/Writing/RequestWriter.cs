using System.Globalization;
using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>The SQL of one request, its messages and the columns it uses.</summary>
/// <param name="Sql">The SQL. Null when a message is an error.</param>
/// <param name="Messages">The messages about the SQL, each once.</param>
/// <param name="UsedColumns">The columns and struct fields the SQL uses, each once, in the order of first use.</param>
internal sealed record WriteResult(
    SqlQuery? Sql, IReadOnlyList<Message> Messages, IReadOnlyList<(string Table, string FieldPath)> UsedColumns);

/// <summary>
/// The shape of a parameter type's writer: <c>&lt;Kind&gt;Sql.TryWrite</c>. It writes the condition of one column path
/// under a row. It returns false after adding an error.
/// </summary>
internal delegate bool PathWriter(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql);

/// <summary>
/// Turns a <see cref="SearchRequest"/> into one SELECT on Google's tables. Each parameter type has its writer in its
/// own file. <see cref="TryWritePath"/> is the one place that picks it. Instances do not change and are safe to share
/// between threads.
/// </summary>
/// <remarks>
/// <para>
/// The text has one clause on each line: SELECT, FROM, WHERE (each later condition starts <c>  AND </c>), ORDER BY and
/// LIMIT. A count of the types in <c>_type</c> is one SELECT for each type, joined with <c>UNION ALL</c>. Each type
/// has a row with its name and its count. Records of several types have no SQL. Nor has a search of all types: which
/// tables there are depends on the data. A request with a breakdown goes to <see cref="BreakdownSql"/>.
/// </para>
/// <para>
/// Messages have position 0 and length 0. They name parameters, modifiers and options, never a value. They come in
/// the order of the parts of the request: the scope, each condition, the includes and the result options. The groups
/// of a breakdown come before the compartment and the conditions. Their values are written first.
/// </para>
/// </remarks>
internal sealed class RequestWriter
{
    private readonly Layout _layout;
    private readonly BigQueryOptions _options;
    private readonly TimeProvider _clock;
    private readonly FhirDefinitions _definitions;
    private readonly IReadOnlyDictionary<(string Resource, string Code), ParameterColumns>? _mapped;

    /// <summary>Makes a writer.</summary>
    /// <param name="layout">Google's tables for the FHIR version of the requests.</param>
    /// <param name="options">The options. The dataset must be checked already.</param>
    /// <param name="clock">The clock, for dates relative to today.</param>
    /// <param name="mapped">The columns of the mapped parameters by resource type and code. Null for none.</param>
    public RequestWriter(
        Layout layout, BigQueryOptions options, TimeProvider clock,
        IReadOnlyDictionary<(string Resource, string Code), ParameterColumns>? mapped = null)
    {
        _mapped = mapped;
        // The extra parameters are copied so that the definitions and the contexts always see the same list.
        ParameterDefinition[] extra = [.. options.Translator.ExtraParameters];
        _layout = layout;
        _options = options with { Translator = options.Translator with { ExtraParameters = extra } };
        _clock = clock;
        var definitions = FhirDefinitions.For(layout.Version);
        _definitions = extra.Length > 0 ? definitions.WithParameters(extra) : definitions;
    }

    /// <summary>Writes the SQL of a request. It never throws for a request of the layout's version.</summary>
    /// <exception cref="ArgumentException">The request is for another FHIR version.</exception>
    public WriteResult Write(SearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Version != _layout.Version)
        {
            throw new ArgumentException("The request is for another FHIR version than the layout.", nameof(request));
        }

        var context = new WriterContext(_layout, _definitions, _options, _clock, _mapped);
        var sql = new SqlText();
        var breakdown = request.Options.Breakdown;
        var count = request.Options.Summary == "count";

        // The table whose records the SQL returns. Null for a count, a breakdown and when there is no table.
        string? records = null;
        if (request.Scope is AllTypesScope { Types: var named })
        {
            var types = named.Distinct(StringComparer.Ordinal).ToList();
            if (types.Count == 0)
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"A {(count ? "count" : "search")} of all types has no SQL. Which tables there are depends on the data.");
            }
            else if (breakdown is not null && types.Count > 1)
            {
                context.Error(BigQueryMessageCodes.NotInSql, "A breakdown of several types has no SQL. Count each type on its own.");
            }
            else if (count && breakdown is null)
            {
                WriteCounts(context, request, types, sql);
            }
            else if (types.Count > 1)
            {
                context.Error(BigQueryMessageCodes.NotInSql, "Records of several types have no SQL. Only a count can be of several types.");
            }
            else if (Table(context, types[0]) is { } type)
            {
                records = WriteOne(context, request, type, breakdown, count, sql);
            }
        }
        else if (ScopeTable(context, request.Scope) is { } type)
        {
            records = WriteOne(context, request, type, breakdown, count, sql);
        }

        // An include and the options that do not change a count do not change the counts of a breakdown either.
        CheckIncludes(context, request.Includes, count || breakdown is not null);
        CheckOptions(context, request.Options, count || breakdown is not null, records, sql);
        CheckColumns(context);
        return new WriteResult(context.HasErrors ? null : sql.ToQuery(), context.Messages, context.UsedColumns);
    }

    // With a column list every column of the SQL must be in it. A request that has an error has no SQL to check.
    private void CheckColumns(WriterContext context)
    {
        if (_options.Columns is not { } columns || context.HasErrors)
        {
            return;
        }

        foreach (var (table, fieldPath) in context.UsedColumns.ToList())
        {
            if (!columns.Has(table, fieldPath))
            {
                context.Error(BigQueryMessageCodes.MissingColumn, $"The column list has no {fieldPath} in the {context.TableName(table)} table.");
            }
        }
    }

    // Writes the SELECT of one table: a breakdown, a count or the records. Returns the table of a record search.
    private string? WriteOne(WriterContext context, SearchRequest request, string type, Breakdown? breakdown, bool count, SqlText sql)
    {
        if (breakdown is not null)
        {
            BreakdownSql.TryWrite(context, request, type, breakdown, sql);
            return null;
        }

        WriteSelect(context, request, type, count ? Select.Count : Select.Records, sql);
        return count ? null : type;
    }

    // What a SELECT returns: the records, their count or a row with the type's name and its count.
    private enum Select
    {
        Records,
        Count,
        TypeCount,
    }

    /// <summary>
    /// Writes one SELECT on the table of a type: its columns, the table and the conditions of the request. A record
    /// search with <c>_elements</c> selects the id and the named columns. A column that is not there is reported with
    /// the options.
    /// </summary>
    private void WriteSelect(WriterContext context, SearchRequest request, string type, Select select, SqlText sql)
    {
        var row = context.MainTableAlias(type);
        switch (select)
        {
            case Select.TypeCount:
                // The name comes from the layout. It is a name like the table's, not a value of the request.
                sql.Sql($"SELECT '{type}' AS type, COUNT(*) AS count");
                break;
            case Select.Count:
                sql.Sql("SELECT COUNT(*) AS count");
                break;
            default:
                SelectColumns(context, row, request.Options.Elements, sql);
                break;
        }

        sql.Sql("\nFROM ").Table(_options.Dataset, context.TableName(type)).Sql($" AS {row}");
        WriteWhere(context, request, type, row, sql);
    }

    /// <summary>
    /// Writes the WHERE of a request on the table of a type: the compartment and then each condition. It writes
    /// nothing when there are none.
    /// </summary>
    internal static void WriteWhere(WriterContext context, SearchRequest request, string type, string row, SqlText sql)
    {
        var conditions = 0;
        if (request.Scope is CompartmentScope compartment)
        {
            sql.Sql("\nWHERE ");
            conditions++;
            var before = sql.Mark();
            if ((!Links.TryWriteCompartment(context, row, compartment, sql) || sql.Mark() == before) && !context.HasErrors)
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"{type} in the {compartment.Compartment} compartment has no SQL.");
            }
        }

        foreach (var criterion in request.Criteria)
        {
            sql.Sql(conditions++ == 0 ? "\nWHERE " : "\n  AND ");
            WriteCondition(context, row, criterion, sql);
        }
    }

    /// <summary>
    /// Writes a count of each type: one SELECT for each, in the order of <c>_type</c>, joined with UNION ALL. Each
    /// has the conditions of the request for its own type. A condition with no SQL for one type fails the whole
    /// request.
    /// </summary>
    private void WriteCounts(WriterContext context, SearchRequest request, IReadOnlyList<string> types, SqlText sql)
    {
        var written = 0;
        foreach (var name in types)
        {
            if (Table(context, name) is not { } type)
            {
                continue;
            }

            if (written++ > 0)
            {
                sql.Sql("\nUNION ALL\n");
            }

            WriteSelect(context, request, type, Select.TypeCount, sql);
        }
    }

    /// <summary>The type's name as the layout has it. Null after adding an error when it has no table.</summary>
    private string? Table(WriterContext context, string type)
    {
        if (_layout.ResourceTypes.FirstOrDefault(t => t == type) is { } table)
        {
            return table;
        }

        context.Error(BigQueryMessageCodes.NotInSql, $"Google's export has no table for {type}.");
        return null;
    }

    // SELECT t.* or, for _elements, the id and each named column once.
    private static void SelectColumns(WriterContext context, string row, ValueList<string> elements, SqlText sql)
    {
        if (elements.Count == 0)
        {
            sql.Sql($"SELECT {row}.*");
            return;
        }

        sql.Sql("SELECT ");
        context.Column(sql, row, "id");
        var type = context.TableOf(row);
        var columns = elements.Select(e => ElementColumn(context, type, e)).OfType<string>().Distinct(StringComparer.Ordinal);
        foreach (var column in columns.Where(c => c != "id"))
        {
            sql.Sql(", ");
            context.Column(sql, row, column);
        }
    }

    /// <summary>
    /// The column of an <c>_elements</c> name: a root element of the type, alone or after the type and a dot. A choice
    /// element is its struct column. Null when the type has no such element or Google's table has no column for it,
    /// such as extension.
    /// </summary>
    private static string? ElementColumn(WriterContext context, string type, string element)
    {
        var dot = element.IndexOf('.', StringComparison.Ordinal);
        var name = dot < 0 ? element : string.Equals(element[..dot], type, StringComparison.Ordinal) ? element[(dot + 1)..] : null;
        return name is not null
            && context.Definitions.RootElements(type).FirstOrDefault(e => e == name) is { } root
            && context.Layout.Shape(type, root) is not null
            ? root
            : null;
    }

    /// <summary>
    /// Writes a parameter criterion as a condition on a table row from its column paths. <c>:missing</c> is written
    /// here from the shape of the paths. A chain or a _has goes to <see cref="Links"/>. It writes a semi-join on a new
    /// table row and calls this again with the remaining steps on that row.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="row">The row.</param>
    /// <param name="criterion">The criterion.</param>
    /// <param name="sql">The text to write to.</param>
    /// <param name="write">
    /// The writer of each path in place of the type's own, such as one for a <c>_filter</c> operator that no search
    /// has. Null for the type's own.
    /// </param>
    /// <param name="negated">True for a <c>_filter</c> test under an odd number of NOTs (R245).</param>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteCriterion(
        WriterContext context, string row, ParameterCriterion criterion, SqlText sql, PathWriter? write = null, bool negated = false)
    {
        if (criterion.Steps.Count > 0)
        {
            return criterion.Steps[0] switch
            {
                ChainStep => Links.TryWriteChain(context, row, criterion, sql),
                HasStep => Links.TryWriteHas(context, row, criterion, sql),
                _ => context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL."),
            };
        }

        var type = context.TableOf(row);
        var code = criterion.Code;
        if (context.Definition(type, code) is not { } definition)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
        }

        if (NoSqlReason(criterion, definition) is { } reason)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, reason);
        }

        var columns = context.Paths(type, code);
        if (columns is { Paths: null, Unresolved: null })
        {
            // The extension columns of the parameter gave their own error.
            return false;
        }

        if (columns?.Paths is not { Count: > 0 } paths)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, columns?.Unresolved is { } part
                ? $"{code} has no SQL. Google's tables have no column for {part}."
                : $"{code} has no SQL. It has no column in Google's tables.");
        }

        if (criterion.Modifier == Modifier.Missing)
        {
            return MissingSql.TryWrite(context, row, paths, definition.Type, criterion, sql);
        }

        if (write is not null)
        {
            return TryWritePaths(context, row, paths, definition.Type, criterion, sql, write, negated);
        }

        return IsPlainId(criterion, paths)
            ? WriteId(context, row, criterion, sql)
            : TryWritePaths(context, row, paths, definition.Type, criterion, sql, (c, r, p, k, s) => TryWritePath(c, r, p, definition.Type, k, s), negated);
    }

    /// <summary>
    /// The one place that picks the writer for a parameter type. Each writer is a <see cref="PathWriter"/>:
    /// <c>static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion,
    /// SqlText sql)</c> in <c>Writing/&lt;Kind&gt;Sql.cs</c>. It writes one column path under the row. The values are
    /// alternatives: it writes their OR. Under <c>:not</c> it writes the NOT of that OR, never the OR of NOTs. A record
    /// with no value at the path also passes the NOT. It never sees <c>:missing</c>. It returns false after adding an
    /// error. It can call <see cref="WriterContext.LeaveOut"/> instead of writing a path that SQL cannot search. A type
    /// with no writer has no SQL.
    /// </summary>
    internal static bool TryWritePath(
        WriterContext context, string row, ColumnPath path, ParameterType type, ParameterCriterion criterion, SqlText sql) =>
        type switch
        {
            ParameterType.Token => TokenSql.TryWrite(context, row, path, criterion, sql),
            ParameterType.String => StringSql.TryWrite(context, row, path, criterion, sql),
            ParameterType.Uri => UriSql.TryWrite(context, row, path, criterion, sql),
            ParameterType.Date => DateSql.TryWrite(context, row, path, criterion, sql),
            ParameterType.Number or ParameterType.Quantity => NumberSql.TryWrite(context, row, path, criterion, sql),
            ParameterType.Reference => ReferenceSql.TryWrite(context, row, path, criterion, sql),
            ParameterType.Composite => CompositeSql.TryWrite(context, row, path, criterion, sql),
            _ => context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL."),
        };

    /// <summary>
    /// Writes each path with <paramref name="write"/> and joins them. The paths are alternatives: OR. Under
    /// <c>:not</c> each path's condition is a NOT already. They are joined with AND: no path matches. A path that
    /// the writer leaves out is taken out of the text again with a warning. Under <c>:not</c> that is an error. The
    /// NOT needs every path. So it is when <paramref name="negated"/>: a <c>_filter</c> test under an odd number of
    /// NOTs (R245). A path of a type that FHIR does not search for the parameter's type is
    /// dropped with no message (see <see cref="SearchedTypes"/>).
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWritePaths(
        WriterContext context, string row, IReadOnlyList<ColumnPath> paths, ParameterType type, ParameterCriterion criterion,
        SqlText sql, PathWriter write, bool negated = false)
    {
        var not = criterion.Modifier == Modifier.Not;
        if (paths.Count > 1)
        {
            sql.Sql("(");
        }

        var written = 0;
        var leftOut = new List<string>();
        var notSearched = new List<string>();
        foreach (var path in paths)
        {
            if (SearchedTypes.Of(type, path.Type) == TypeSearch.Not)
            {
                if (!notSearched.Contains(path.Type))
                {
                    notSearched.Add(path.Type);
                }

                continue;
            }

            var start = sql.Mark();
            var usedStart = context.UsedMark();
            if (written > 0)
            {
                sql.Sql(not ? " AND " : " OR ");
            }

            var before = sql.Mark();
            var wrote = write(context, row, path, criterion, sql);
            var left = context.TakeLeftOut();

            // A writer that fails must say why. Without an error the request would keep SQL that matches more.
            if (!wrote)
            {
                if (!context.HasErrors)
                {
                    context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL.");
                }

                return false;
            }

            if (left)
            {
                if (not)
                {
                    return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code}:not has no SQL. SQL cannot search its {path.Type} values.");
                }

                if (negated)
                {
                    return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {criterion.Code} under not. SQL cannot search its {path.Type} values.");
                }

                sql.Reset(start);
                context.ResetUsed(usedStart);

                // FHIR searches the path. Leaving it out finds fewer records, such as a Period for a _filter eq.
                if (!leftOut.Contains(path.Type))
                {
                    leftOut.Add(path.Type);
                }

                continue;
            }

            if (sql.Mark() == before)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL.");
            }

            written++;
        }

        if (paths.Count > 1)
        {
            sql.Sql(")");
        }

        if (written == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL. SQL cannot search its {NaturalList([.. leftOut, .. notSearched])} values.");
        }

        if (leftOut.Count > 0)
        {
            context.Warning(BigQueryMessageCodes.PartNotSearched, $"{criterion.Code} is searched without its {NaturalList(leftOut)} values. SQL cannot search them.");
        }

        return true;
    }

    /// <summary>Joins names in English: "A", "A and B" or "A, B and C".</summary>
    internal static string NaturalList(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
    };

    /// <summary>The reason a criterion has no SQL whatever its columns. Null when there is none.</summary>
    private static string? NoSqlReason(ParameterCriterion criterion, ParameterDefinition definition) => (criterion.Code, definition.Type, criterion.Modifier) switch
    {
        ("_content", _, _) => "_content has no SQL. It needs a search of the text of the whole resource.",
        ("_text", _, _) => "_text has no SQL. It needs a search of the text of the narrative.",
        ("_list", _, _) => "_list has no SQL. Search the List resource for its entries instead.",
        ("_query", _, _) => "_query has no SQL. Only the server knows what a named query does.",
        // R5's _in has the expression Resource.id. Membership is held by the CareTeam, Group or List (R250).
        ("_in", _, _) => "_in has no SQL. Search the CareTeam, Group or List for its members instead.",
        ("near", _, _) => "near has no SQL.",
        (_, ParameterType.Token, Modifier.In or Modifier.NotIn or Modifier.Above or Modifier.Below) =>
            $"{criterion.Code}:{ModifierName(criterion.Modifier.Value)} has no SQL. It needs terminology.",
        (_, ParameterType.Special, _) => $"{criterion.Code} has no SQL.",
        _ => null,
    };

    private static string ModifierName(Modifier modifier) => modifier switch
    {
        Modifier.In => "in",
        Modifier.NotIn => "not-in",
        Modifier.Above => "above",
        _ => "below",
    };

    /// <summary>
    /// True for the plain form of _id, such as <c>_id=23</c>, on its id column. Other forms go to the type's writer.
    /// </summary>
    private static bool IsPlainId(ParameterCriterion criterion, IReadOnlyList<ColumnPath> paths) =>
        criterion is { Code: "_id", Modifier: null }
        && paths is [{ Steps: [{ Name: "id", Repeats: false, Where: null }] }]
        && criterion.Values.All(v => v is TokenValue { System: null, Code: not null });

    private static bool WriteId(WriterContext context, string row, ParameterCriterion criterion, SqlText sql)
    {
        var values = criterion.Values;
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

            context.Column(sql, row, "id").Sql(" = ").Value(((TokenValue)values[i]).Code!, SqlType.String);
        }

        if (values.Count > 1)
        {
            sql.Sql(")");
        }

        return true;
    }

    /// <summary>The table of the scope. Null after adding an error.</summary>
    private string? ScopeTable(WriterContext context, SearchScope scope)
    {
        switch (scope)
        {
            case TypeScope { ResourceType: var type } when _layout.ResourceTypes.Contains(type):
                return type;
            case TypeScope { ResourceType: var type }:
                context.Error(BigQueryMessageCodes.NotInSql, $"Google's export has no table for {type}.");
                return null;
            case CompartmentScope { ResourceType: null }:
                context.Error(BigQueryMessageCodes.NotInSql, "A search of every type in a compartment has no SQL.");
                return null;
            case CompartmentScope { ResourceType: var type } when _layout.ResourceTypes.Contains(type):
                return type;
            case CompartmentScope { ResourceType: var type }:
                context.Error(BigQueryMessageCodes.NotInSql, $"Google's export has no table for {type}.");
                return null;
            default:
                context.Error(BigQueryMessageCodes.NotInSql, "A search of several types or of all types has no SQL.");
                return null;
        }
    }

    private static void WriteCondition(WriterContext context, string row, Criterion criterion, SqlText sql)
    {
        switch (criterion)
        {
            case ParameterCriterion parameter:
                // A writer that fails or writes nothing must say why. Without an error the SQL could match more.
                var before = sql.Mark();
                if ((!TryWriteCriterion(context, row, parameter, sql) || sql.Mark() == before) && !context.HasErrors)
                {
                    context.Error(BigQueryMessageCodes.NotInSql, $"{parameter.Code} has no SQL.");
                }

                break;
            case FilterCriterion filter:
                var start = sql.Mark();
                if ((!FilterSql.TryWrite(context, row, filter.Expression, sql) || sql.Mark() == start) && !context.HasErrors)
                {
                    context.Error(BigQueryMessageCodes.NotInSql, "_filter has no SQL.");
                }

                break;
            default:
                context.Error(BigQueryMessageCodes.NotInSql, "A parameter that is passed on as it is has no SQL.");
                break;
        }
    }

    // A count returns no resources. An include then brings in nothing and the count is the same without it.
    private static void CheckIncludes(WriterContext context, IReadOnlyList<Include> includes, bool count)
    {
        foreach (var (reverse, name) in new[] { (false, "_include"), (true, "_revinclude") })
        {
            if (!includes.Any(i => i.Reverse == reverse))
            {
                continue;
            }

            if (count)
            {
                context.Note(BigQueryMessageCodes.LeftOut, $"{name} does not change a count. It is left out of the SQL.");
            }
            else
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"{name} has no SQL. Search for the included resources on their own.");
            }
        }
    }

    /// <summary>
    /// Checks the result options and writes ORDER BY and LIMIT for a record search. A count is the same whatever
    /// _elements, _sort, _count and _maxresults say. They are left out of it with a note.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="options">The options.</param>
    /// <param name="count">True for <c>_summary=count</c>.</param>
    /// <param name="records">The table of a record search. Null for a count and when there is no table.</param>
    /// <param name="sql">The text to write to.</param>
    private static void CheckOptions(WriterContext context, ResultOptions options, bool count, string? records, SqlText sql)
    {
        if (options.Summary is not (null or "count"))
        {
            context.Error(BigQueryMessageCodes.NotInSql, "_summary has no SQL other than _summary=count.");
        }

        if (count)
        {
            LeftOutOfCount(options.Elements.Count > 0, "_elements");
            LeftOutOfCount(options.Sort.Count > 0, "_sort");
            LeftOutOfCount(options.Count is not null, "_count");
            LeftOutOfCount(options.MaxResults is not null, "_maxresults");
        }
        else if (records is not null)
        {
            if (options.Elements.Any(e => ElementColumn(context, records, e) is null))
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"_elements has no SQL. It names an element with no column in Google's {records} table.");
            }

            WriteSort(context, options.Sort, sql);
            WriteLimit(context, options, sql);
        }

        if (options.Contained is not null)
        {
            context.Error(BigQueryMessageCodes.NotInSql, "_contained has no SQL. Google's tables keep contained resources as JSON text.");
        }

        if (options.ContainedType is not null)
        {
            context.Error(BigQueryMessageCodes.NotInSql, "_containedType has no SQL. Google's tables keep contained resources as JSON text.");
        }

        NoSql(options.Graph is not null, "_graph");
        NoSql(options.Score is not null, "_score");
        LeftOut(options.Total is not null, "_total");
        LeftOut(options.Format is not null, "_format");
        LeftOut(options.Pretty is not null, "_pretty");

        void NoSql(bool given, string option)
        {
            if (given)
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"{option} has no SQL.");
            }
        }

        void LeftOut(bool given, string option)
        {
            if (given)
            {
                context.Note(BigQueryMessageCodes.LeftOut, $"{option} does not change which records match. It is left out of the SQL.");
            }
        }

        void LeftOutOfCount(bool given, string option)
        {
            if (given)
            {
                context.Note(BigQueryMessageCodes.LeftOut, $"{option} does not change a count. It is left out of the SQL.");
            }
        }
    }

    // ORDER BY the sort keys in order. A record with no value sorts last either way.
    private static void WriteSort(WriterContext context, ValueList<SortKey> keys, SqlText sql)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            sql.Sql(i == 0 ? "\nORDER BY " : ", ");

            // A writer that fails or writes nothing must say why.
            var before = sql.Mark();
            if ((!SortSql.TryWrite(context, WriterContext.MainRow, keys[i], sql) || sql.Mark() == before) && !context.HasErrors)
            {
                context.Error(BigQueryMessageCodes.NotInSql, $"_sort by {keys[i].Code} has no SQL.");
            }

            sql.Sql(keys[i].Descending ? " DESC NULLS LAST" : " ASC NULLS LAST");
        }
    }

    // LIMIT the smaller of _count and _maxresults. _count is a page size in FHIR. LIMIT keeps only the first page.
    private static void WriteLimit(WriterContext context, ResultOptions options, SqlText sql)
    {
        var negative = false;
        foreach (var (value, option) in new[] { (options.Count, "_count"), (options.MaxResults, "_maxresults") })
        {
            if (value < 0)
            {
                negative = true;
                context.Error(BigQueryMessageCodes.NotInSql, $"{option} has no SQL. It cannot be negative.");
            }
        }

        if (negative)
        {
            return;
        }

        if ((options.Count, options.MaxResults) switch { ({ } page, { } max) => Math.Min(page, max), var (page, max) => page ?? max } is { } limit)
        {
            sql.Sql("\nLIMIT ").Value(limit.ToString(CultureInfo.InvariantCulture), SqlType.Int64);
        }

        if (options.Count is not null)
        {
            context.Note(BigQueryMessageCodes.LimitNotPage, "LIMIT keeps only the first rows. FHIR's _count is a page size.");
        }
    }
}
