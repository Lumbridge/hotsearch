using System.Globalization;
using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// What the writers of one request share: the layout and the options, the aliases given so far, the columns used and
/// the messages. <see cref="RequestWriter"/> makes one for each request. It is not safe to share between threads.
/// </summary>
/// <remarks>
/// An alias is a row: <c>t</c> for the table of the search, <c>t2</c>, <c>t3</c> and so on for inner tables,
/// <c>c1</c>, <c>c2</c> and so on for the elements of an <c>UNNEST</c>. <c>m1</c> is the part that a measure reads.
/// Each stands for a table and a field path in it. A table row's field path is empty. <c>c1</c> for
/// <c>UNNEST(t.code.coding)</c> stands for <c>code.coding</c> of t's table.
/// </remarks>
internal sealed class WriterContext
{
    /// <summary>The alias of the table of the search.</summary>
    public const string MainRow = "t";

    private readonly BigQueryOptions _options;
    private readonly IReadOnlyDictionary<(string Resource, string Code), ParameterColumns>? _mapped;
    private readonly Dictionary<string, (string Table, string FieldPath)> _rows = new(StringComparer.Ordinal);
    private readonly List<(string Table, string FieldPath)> _used = [];
    private readonly HashSet<(string Table, string FieldPath)> _usedSet = [];
    private readonly Dictionary<(string, string), (ParameterColumns Columns, List<Message> Messages)> _extensionPaths = [];
    private readonly List<Message> _messages = [];
    private readonly HashSet<(Severity, string, string)> _messageSet = [];
    private int _tables = 1;
    private int _unnests;
    private bool _leftOut;

    /// <summary>Makes the context of one request.</summary>
    /// <param name="layout">Google's tables for the request's FHIR version.</param>
    /// <param name="definitions">The definitions of that version with the options' extra parameters.</param>
    /// <param name="options">The options.</param>
    /// <param name="clock">The clock, for dates relative to today.</param>
    /// <param name="mapped">The columns of the mapped parameters by resource type and code. Null for none.</param>
    public WriterContext(
        Layout layout, FhirDefinitions definitions, BigQueryOptions options, TimeProvider clock,
        IReadOnlyDictionary<(string Resource, string Code), ParameterColumns>? mapped = null)
    {
        _mapped = mapped;
        Layout = layout;
        Definitions = definitions;
        _options = options;
        Clock = clock;
    }

    /// <summary>Google's tables for the request's FHIR version.</summary>
    public Layout Layout { get; }

    /// <summary>The search parameters of the version, with the options' extra parameters.</summary>
    public FhirDefinitions Definitions { get; }

    /// <summary>The columns of the dataset. Null when the options give none.</summary>
    public ColumnList? Columns => _options.Columns;

    /// <summary>The dataset of the tables. Null to write each table name alone.</summary>
    public string? Dataset => _options.Dataset;

    /// <summary>The clock, for dates relative to today.</summary>
    public TimeProvider Clock { get; }

    /// <summary>Which tables the SQL reads: an export's tables or a stream's views.</summary>
    public BigQuerySource Source => _options.Source;

    /// <summary>
    /// The name of the table that the SQL reads for a resource type. It is the type for an export. It is the type
    /// followed by View for a stream, such as PatientView (R247). Every table that the SQL reads goes through it.
    /// </summary>
    public string TableName(string resourceType) =>
        Source == BigQuerySource.Stream ? resourceType + "View" : resourceType;

    /// <summary>
    /// True when an alias of <see cref="NextUnnestAlias"/> stands for the tags of a stream's view. Google adds a tag
    /// to each version there. Its own tags are then left out (R248).
    /// </summary>
    public bool HasGoogleTags(string alias) =>
        Source == BigQuerySource.Stream && _rows[alias].FieldPath == "meta.tag";

    /// <summary>
    /// Writes the test that a tag under an alias is not one of Google's: it has a system or its code is not CREATE,
    /// UPDATE or DELETE (R248). The codes are constants of the code. They are fixed text and never values. The test
    /// is TRUE or FALSE and never NULL.
    /// </summary>
    public SqlText OwnTag(SqlText sql, string alias)
    {
        Column(sql.Sql("NOT ("), alias, "system").Sql(" IS NULL AND IFNULL(");
        return Column(sql, alias, "code").Sql(" IN ('CREATE', 'UPDATE', 'DELETE'), FALSE))");
    }

    /// <summary>The messages so far, each once, in the order they were added.</summary>
    public IReadOnlyList<Message> Messages => _messages;

    /// <summary>True when a message is an error. The request then has no SQL.</summary>
    public bool HasErrors { get; private set; }

    /// <summary>
    /// The number of warnings given so far. A warning given again counts again. A writer can compare it before and
    /// after a part of the request, such as a <c>_filter</c> test under a not (R245).
    /// </summary>
    public int Warnings { get; private set; }

    /// <summary>The columns used so far, each once, in the order of first use.</summary>
    public IReadOnlyList<(string Table, string FieldPath)> UsedColumns => _used;

    /// <summary>Starts a SELECT on the table of a resource type. Returns its alias, <see cref="MainRow"/>.</summary>
    public string MainTableAlias(string resourceType)
    {
        _rows[MainRow] = (resourceType, string.Empty);
        return MainRow;
    }

    /// <summary>The alias of a new inner table of a resource type: t2, t3 and so on, in the order of writing.</summary>
    public string NextTableAlias(string resourceType)
    {
        var alias = "t" + (++_tables).ToString(CultureInfo.InvariantCulture);
        _rows[alias] = (resourceType, string.Empty);
        return alias;
    }

    /// <summary>
    /// The alias of the elements of a new <c>UNNEST</c>: c1, c2 and so on, in the order of writing. It stands for
    /// <paramref name="fieldPath"/> under <paramref name="row"/>, such as code.coding under t.
    /// </summary>
    public string NextUnnestAlias(string row, string fieldPath)
    {
        var alias = "c" + (++_unnests).ToString(CultureInfo.InvariantCulture);
        _rows[alias] = (TableOf(row), FieldPath(row, fieldPath));
        return alias;
    }

    /// <summary>
    /// Gives a field path under a row a fixed alias, such as m1 for the parts of a measure under t. It is never one of
    /// the aliases of <see cref="NextTableAlias"/> and <see cref="NextUnnestAlias"/>. Returns the alias.
    /// </summary>
    public string NamedAlias(string alias, string row, string fieldPath)
    {
        _rows[alias] = (TableOf(row), FieldPath(row, fieldPath));
        return alias;
    }

    /// <summary>
    /// Starts the aliases of <see cref="NextUnnestAlias"/> at c1 again. Call it only where no later text can see the
    /// aliases given so far, such as the WHERE after the joins of a breakdown. Each of those aliases is inside a
    /// subquery that has ended.
    /// </summary>
    public void RestartUnnestAliases() => _unnests = 0;

    /// <summary>The resource type of the table that a row is in.</summary>
    /// <exception cref="KeyNotFoundException">This context did not give the alias.</exception>
    public string TableOf(string row) => _rows[row].Table;

    /// <summary>
    /// The field path from the table to a field under a row, such as code.coding.system for system under c1. An
    /// empty <paramref name="fieldPath"/> gives the row's own path.
    /// </summary>
    public string FieldPath(string row, string fieldPath)
    {
        var path = _rows[row].FieldPath;
        return path.Length == 0 ? fieldPath : fieldPath.Length == 0 ? path : path + "." + fieldPath;
    }

    /// <summary>
    /// Writes a column under a row, such as <c>t.subject.patientId</c>. It records its use. Each name is checked.
    /// A reserved word gets backticks. An empty <paramref name="fieldPath"/> writes the row alone.
    /// </summary>
    public SqlText Column(SqlText sql, string row, string fieldPath)
    {
        var table = TableOf(row);
        sql.Sql(row);
        if (fieldPath.Length > 0)
        {
            foreach (var name in fieldPath.Split('.'))
            {
                sql.Sql(".").Field(name);
            }
        }

        Use(table, FieldPath(row, fieldPath));
        return sql;
    }

    /// <summary>
    /// Records that the SQL uses a column or struct field, such as (Observation, code.coding.system).
    /// </summary>
    public void Use(string table, string fieldPath)
    {
        if (fieldPath.Length > 0 && _usedSet.Add((table, fieldPath)))
        {
            _used.Add((table, fieldPath));
        }
    }

    /// <summary>The number of columns used so far, for <see cref="ResetUsed"/>.</summary>
    public int UsedMark() => _used.Count;

    /// <summary>
    /// Forgets the columns used after the mark. A writer calls it with the text it takes out. Then
    /// <see cref="UsedColumns"/> lists only the columns of the SQL that is kept.
    /// </summary>
    public void ResetUsed(int mark)
    {
        for (var i = _used.Count - 1; i >= mark; i--)
        {
            _usedSet.Remove(_used[i]);
        }

        _used.RemoveRange(mark, _used.Count - mark);
    }

    /// <summary>The definition of a search parameter of a resource type. Null when it has none.</summary>
    public ParameterDefinition? Definition(string resourceType, string code) => Definitions.Find(resourceType, code);

    /// <summary>
    /// The columns of a search parameter of a resource type. Null when none are known. It is the one place that finds
    /// them. The layout has the columns of a built-in parameter. An extra parameter of the options has its own
    /// expression. <see cref="ExtensionPaths"/> reads it for extension columns and adds the messages that it gives. A
    /// mapping of the options wins over both.
    /// </summary>
    public ParameterColumns? Paths(string resourceType, string code)
    {
        if (Definition(resourceType, code) is not { } definition)
        {
            return null;
        }

        // A mapping wins over the layout and over the extension columns.
        if (_mapped is not null && _mapped.TryGetValue((resourceType, code), out var mapped))
        {
            return mapped;
        }

        if (!_options.Translator.ExtraParameters.Contains(definition))
        {
            return Layout.Parameter(resourceType, code);
        }

        if (!_extensionPaths.TryGetValue((resourceType, code), out var resolved))
        {
            var messages = new List<Message>();
            resolved = (ExtensionPaths.Resolve(definition, Columns, resourceType, Layout, messages), messages);
            _extensionPaths[(resourceType, code)] = resolved;
        }

        // The messages are given at each use. A warning then counts for each part that reads the columns.
        foreach (var message in resolved.Messages)
        {
            Add(message);
        }

        return resolved.Columns;
    }

    /// <summary>
    /// Adds a message, unless the same one is there already. A writer's message has position 0 and length 0. Its text
    /// names parameters, modifiers and options, never a value of the request.
    /// </summary>
    public void Add(Message message)
    {
        if (message.Severity == Severity.Warning)
        {
            Warnings++;
        }

        if (_messageSet.Add((message.Severity, message.Code, message.Text)))
        {
            _messages.Add(message);
            HasErrors |= message.Severity == Severity.Error;
        }
    }

    /// <summary>Adds an error about the whole request. Returns false, for a writer to return.</summary>
    public bool Error(string code, string text)
    {
        Add(new Message(Severity.Error, code, text, 0, 0, []));
        return false;
    }

    /// <summary>Adds a warning about the whole request.</summary>
    public void Warning(string code, string text) => Add(new Message(Severity.Warning, code, text, 0, 0, []));

    /// <summary>Adds a note about the whole request.</summary>
    public void Note(string code, string text) => Add(new Message(Severity.Note, code, text, 0, 0, []));

    /// <summary>
    /// Says that SQL cannot search the column path, such as a Timing for a date. A writer calls it before it writes
    /// anything and returns its result, true. The path is then left out of the parameter's OR with a
    /// <see cref="BigQueryMessageCodes.PartNotSearched"/> warning. Under <c>:not</c> a path left out is a
    /// <see cref="BigQueryMessageCodes.NotInSql"/> error. So is a parameter with no other path that is written.
    /// </summary>
    public bool LeaveOut()
    {
        _leftOut = true;
        return true;
    }

    /// <summary>For <see cref="RequestWriter"/>: true when the last path written was left out. Clears it.</summary>
    public bool TakeLeftOut()
    {
        var leftOut = _leftOut;
        _leftOut = false;
        return leftOut;
    }
}
