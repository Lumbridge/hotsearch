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
/// The text has one clause on each line: SELECT, FROM, WHERE (each later condition starts <c>  AND </c>). Messages have
/// position 0 and length 0. They name parameters, modifiers and options, never a value. They come in the order of
/// the parts of the request: the scope, each condition, the includes and the result options.
/// </remarks>
internal sealed class RequestWriter
{
    private readonly Layout _layout;
    private readonly BigQueryOptions _options;
    private readonly TimeProvider _clock;
    private readonly FhirDefinitions _definitions;

    /// <summary>Makes a writer.</summary>
    /// <param name="layout">Google's tables for the FHIR version of the requests.</param>
    /// <param name="options">The options. The dataset must be checked already.</param>
    /// <param name="clock">The clock, for dates relative to today.</param>
    public RequestWriter(Layout layout, BigQueryOptions options, TimeProvider clock)
    {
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

        var context = new WriterContext(_layout, _definitions, _options, _clock);
        var sql = new SqlText();
        var count = request.Options.Summary == "count";
        if (ScopeTable(context, request.Scope) is { } type)
        {
            var row = context.MainTableAlias(type);
            sql.Sql(count ? "SELECT COUNT(*) AS count" : $"SELECT {row}.*")
                .Sql("\nFROM ").Table(_options.Dataset, type).Sql($" AS {row}");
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

        CheckIncludes(context, request.Includes, count);
        CheckOptions(context, request.Options);
        return new WriteResult(context.HasErrors ? null : sql.ToQuery(), context.Messages, context.UsedColumns);
    }

    /// <summary>
    /// Writes a parameter criterion as a condition on a table row from its column paths. <c>:missing</c> is written
    /// here from the shape of the paths. A chain or a _has goes to <see cref="Links"/>. It writes a semi-join on a new
    /// table row and calls this again with the remaining steps on that row.
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWriteCriterion(WriterContext context, string row, ParameterCriterion criterion, SqlText sql)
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
        if (columns?.Paths is not { Count: > 0 } paths)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, columns?.Unresolved is { } part
                ? $"{code} has no SQL. Google's tables have no column for {part}."
                : $"{code} has no SQL. It has no column in Google's tables.");
        }

        if (criterion.Modifier == Modifier.Missing)
        {
            return MissingSql.TryWrite(context, row, paths, criterion, sql);
        }

        return IsPlainId(criterion, paths)
            ? WriteId(context, row, criterion, sql)
            : TryWritePaths(context, row, paths, criterion, sql, (c, r, p, k, s) => TryWritePath(c, r, p, definition.Type, k, s));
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
    /// the writer leaves out is taken out of the text again with a warning. Under <c>:not</c> that is an error,
    /// because the NOT needs every path.
    /// </summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWritePaths(
        WriterContext context, string row, IReadOnlyList<ColumnPath> paths, ParameterCriterion criterion, SqlText sql, PathWriter write)
    {
        var not = criterion.Modifier == Modifier.Not;
        if (paths.Count > 1)
        {
            sql.Sql("(");
        }

        var written = 0;
        var leftOut = new List<string>();
        foreach (var path in paths)
        {
            var start = sql.Mark();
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

                sql.Reset(start);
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

        var types = string.Join(" and ", leftOut);
        if (written == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{criterion.Code} has no SQL. SQL cannot search its {types} values.");
        }

        if (leftOut.Count > 0)
        {
            context.Warning(BigQueryMessageCodes.PartNotSearched, $"{criterion.Code} is searched without its {types} values. SQL cannot search them.");
        }

        return true;
    }

    /// <summary>The reason a criterion has no SQL whatever its columns. Null when there is none.</summary>
    private static string? NoSqlReason(ParameterCriterion criterion, ParameterDefinition definition) => (criterion.Code, definition.Type, criterion.Modifier) switch
    {
        ("_content", _, _) => "_content has no SQL. It needs a search of the text of the whole resource.",
        ("_text", _, _) => "_text has no SQL. It needs a search of the text of the narrative.",
        ("_list", _, _) => "_list has no SQL. Search the List resource for its entries instead.",
        ("_query", _, _) => "_query has no SQL. Only the server knows what a named query does.",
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
            case FilterCriterion:
                context.Error(BigQueryMessageCodes.NotInSql, "_filter has no SQL.");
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

    private static void CheckOptions(WriterContext context, ResultOptions options)
    {
        if (options.Summary is not (null or "count"))
        {
            context.Error(BigQueryMessageCodes.NotInSql, "_summary has no SQL other than _summary=count.");
        }

        NoSql(options.Elements.Count > 0, "_elements");
        NoSql(options.Sort.Count > 0, "_sort");
        NoSql(options.Count is not null, "_count");
        NoSql(options.MaxResults is not null, "_maxresults");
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
    }
}
