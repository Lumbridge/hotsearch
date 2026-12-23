using HotSearch.BigQuery;
using HotSearch.Servers;

namespace HotSearch.Demo;

/// <summary>Which side a person writes.</summary>
public enum Direction
{
    /// <summary>English in, a query out.</summary>
    ToQuery,

    /// <summary>A query in, English out.</summary>
    ToEnglish,
}

/// <summary>How the query is written.</summary>
public enum QueryForm
{
    /// <summary>For people to read.</summary>
    Readable,

    /// <summary>Percent-encoded, ready to send.</summary>
    Encoded,

    /// <summary>A POST: the path followed by the form body.</summary>
    Post,

    /// <summary>BigQuery SQL for Google's FHIR export tables.</summary>
    Sql,
}

/// <summary>What the text gave.</summary>
public enum ResultKind
{
    /// <summary>There is no text yet.</summary>
    Empty,

    /// <summary>One result.</summary>
    Done,

    /// <summary>The text has more than one meaning.</summary>
    Ambiguous,

    /// <summary>No result. The messages say why.</summary>
    Failed,
}

/// <summary>A suggestion that can be applied.</summary>
/// <param name="Label">The words that go in.</param>
/// <param name="Text">The whole text with those words in it.</param>
public sealed record Fix(string Label, string Text);

/// <summary>A message with the words it is about and with the suggestions that work.</summary>
public sealed record ShownMessage(Message Message, string Quote, IReadOnlyList<Fix> Fixes);

/// <summary>One meaning of a text.</summary>
public sealed record ShownReading(string English, string Query, IReadOnlyList<ShownMessage> Messages)
{
    /// <summary>Where the English has the colours of the query.</summary>
    public IReadOnlyList<ColourSpan> EnglishColours { get; init; } = [];

    /// <summary>The SQL of this meaning when both are chosen. Else null.</summary>
    public string? Sql { get; init; }
}

/// <summary>Everything that the page shows about a text.</summary>
/// <param name="Kind">What the text gave.</param>
/// <param name="Query">The query in the form that was chosen, when English gave one.</param>
/// <param name="English">
/// The English of a query. When the text is English, the same search in other words. Null when the words are the same.
/// </param>
/// <param name="Messages">The messages about the text.</param>
/// <param name="Readings">Each meaning, when there are several.</param>
/// <param name="Marks">The text in parts, each with the most serious message about it.</param>
/// <param name="ServerChecked">
/// True when the query was checked against the user's server, the Google Cloud Healthcare API or both.
/// </param>
/// <param name="ServerMessages">What that check found.</param>
public sealed record Result(
    ResultKind Kind,
    string? Query,
    string? English,
    IReadOnlyList<ShownMessage> Messages,
    IReadOnlyList<ShownReading> Readings,
    IReadOnlyList<Mark> Marks,
    bool ServerChecked,
    IReadOnlyList<Message> ServerMessages)
{
    /// <summary>What <see cref="Workbench.Turn"/> puts in the other side. Null when there is nothing to turn.</summary>
    internal string? Other { get; init; }

    /// <summary>The query in all its forms, when English gave one.</summary>
    public SearchQuery? Search { get; init; }

    /// <summary>The resource type of the search or of its first meaning. Null when there is none.</summary>
    public string? ResourceType { get; init; }

    /// <summary>
    /// Where the text has the colours of its query: each word of English that gives a part, or each part of a query.
    /// Empty when English gave no search.
    /// </summary>
    public IReadOnlyList<ColourSpan> Colours { get; init; } = [];

    /// <summary>Where <see cref="English"/> has the colours of the query. Empty when there is no English.</summary>
    public IReadOnlyList<ColourSpan> EnglishColours { get; init; } = [];

    /// <summary>
    /// The SQL when both are chosen: it follows the FHIR query or the English of a query. Null when they are not chosen
    /// or when there is no SQL, and then <see cref="SqlMessages"/> says why.
    /// </summary>
    public string? Sql { get; init; }

    /// <summary>The messages about the SQL when both are chosen that the answer does not have already.</summary>
    public IReadOnlyList<ShownMessage> SqlMessages { get; init; } = [];
}

/// <summary>
/// The state of the translator on the page: the result and what a person chose and wrote. Because it does not know
/// about the browser, tests can use it.
/// </summary>
public sealed class Workbench(TimeProvider? clock = null)
{
    /// <summary>
    /// The longest text. Because the translation runs in the page, a very long text would make the page stop.
    /// </summary>
    public const int MaxTextLength = 500;

    /// <summary>An example of a dataset, for the box that takes one. The SQL never uses it.</summary>
    public const string ExampleDataset = "my-project.fhir_export";

    // The code of the message that says why there is no SQL.
    private const string NoSql = "no-sql";

    private readonly Dictionary<FhirVersion, SearchTranslator> _translators = [];
    private Result? _result;
    private BigQueryTranslator? _sqlTranslator;
    private string? _setupProblem;
    private bool _setupChecked;

    /// <summary>Which side the text is.</summary>
    public Direction Direction { get; set => Set(ref field, value); }

    /// <summary>What a person wrote: English or a query, as <see cref="Direction"/> says.</summary>
    public string Text { get; set => Set(ref field, value); } = "";

    /// <summary>The FHIR version of the search.</summary>
    public FhirVersion Version { get; set => SetSetup(ref field, value); } = FhirVersion.R4;

    /// <summary>How the query is written.</summary>
    public QueryForm Form { get; set => Set(ref field, value); }

    /// <summary>
    /// True to show the SQL after the FHIR query, or after the English of a query. It counts only while
    /// <see cref="Form"/> is a form of a FHIR query.
    /// </summary>
    public bool AlsoSql { get; set => Set(ref field, value); }

    /// <summary>True when the answer has SQL, alone or after another answer. The BigQuery setup counts only then.</summary>
    public bool ShowsSql => Form == QueryForm.Sql || AlsoSql;

    /// <summary>The BigQuery dataset of the SQL, as project.dataset. Empty for bare table names, for a job with a default dataset.</summary>
    public string Dataset { get; set => SetSetup(ref field, value); } = "";

    /// <summary>True to read the views of a stream (current versions) and not the tables of an export.</summary>
    public bool Stream { get; set => SetSetup(ref field, value); }

    /// <summary>The JSON of the column mappings. Empty for none.</summary>
    public string MappingsJson { get; set => SetSetup(ref field, value); } = "";

    /// <summary>The text of the column list of the dataset. Empty for none.</summary>
    public string ColumnsText { get; set => SetSetup(ref field, value); } = "";

    /// <summary>
    /// What is wrong with the dataset, the mappings or the column list, as the library says it. Null when they are good.
    /// It never has the text of a request.
    /// </summary>
    public string? SetupProblem
    {
        get
        {
            EnsureSql();
            return _setupProblem;
        }
    }

    /// <summary>True to check the query against the Google Cloud Healthcare API.</summary>
    public bool CheckGoogle { get; set => Set(ref field, value); }

    /// <summary>A server to check the query against, from its capability statement. Null when there is none.</summary>
    public ServerProfile? Server { get; set => Set(ref field, value); }

    /// <summary>The result of the text. It is worked out when it is first read after a change.</summary>
    public Result Result => _result ??= Work();

    /// <summary>
    /// True when the text asks for a breakdown and the form is not SQL. A query cannot answer it. The SQL can.
    /// </summary>
    public bool NeedsSql => Result.Messages.Any(m => m.Message.Code == MessageCodes.BreakdownNeedsSql);

    private SearchTranslator Translator =>
        _translators.TryGetValue(Version, out var translator)
            ? translator
            : _translators[Version] = new SearchTranslator(
                Version, new TranslatorOptions { Clock = clock ?? TimeProvider.System, MaxTextLength = MaxTextLength });

    /// <summary>
    /// Puts an example in the translator. It sets the version or turns on the Google check only when the example needs
    /// it. The other choices stay as a person made them.
    /// </summary>
    public void Load(GuideExample example)
    {
        ArgumentNullException.ThrowIfNull(example);
        Direction = example.Direction;
        if (example.Version != FhirVersion.R4)
        {
            Version = example.Version;
        }

        if (example.CheckGoogle)
        {
            CheckGoogle = true;
        }

        Text = example.Text;
    }

    /// <summary>
    /// Moves the result to the other side so that it becomes the text. Does nothing without a result.
    /// </summary>
    public void Turn()
    {
        if (Result.Other is { } other)
        {
            Direction = Direction == Direction.ToQuery ? Direction.ToEnglish : Direction.ToQuery;
            Text = other;
        }
    }

    /// <summary>The words that a message is about. An empty string when it is about no part of the text.</summary>
    internal string QuoteOf(Message message) => HasPlace(message) ? Text.Substring(message.Start, message.Length) : "";

    /// <summary>The suggestions of a message that give a result when they are applied.</summary>
    internal IReadOnlyList<Fix> FixesOf(Message message)
    {
        if (!HasPlace(message))
        {
            return [];
        }

        var before = Text[..message.Start];
        var after = Text[(message.Start + message.Length)..];
        return [.. message.Suggestions.Select(s => new Fix(s, before + s + after)).Where(f => f.Text != Text && Works(f.Text))];
    }

    private bool HasPlace(Message message) =>
        message.Length > 0 && message.Start >= 0 && message.Start < Text.Length && message.Length <= Text.Length - message.Start;

    private bool Works(string text) =>
        Direction == Direction.ToQuery ? Translator.Translate(text).Outcome != Outcome.Failed : Translator.Explain(text).Request is not null;

    // The SQL translator is made again when what it is made from changes.
    private void SetSetup<T>(ref T field, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            _setupChecked = false;
        }

        Set(ref field, value);
    }

    // Reads the files and makes the translator. A file that is not good leaves no translator and says why.
    private void EnsureSql()
    {
        if (_setupChecked)
        {
            return;
        }

        _setupChecked = true;
        _sqlTranslator = null;
        _setupProblem = null;
        try
        {
            var options = new BigQueryOptions
            {
                Dataset = string.IsNullOrWhiteSpace(Dataset) ? null : Dataset.Trim(),
                Mappings = string.IsNullOrWhiteSpace(MappingsJson) ? null : ColumnMappings.Parse(MappingsJson),
                Columns = string.IsNullOrWhiteSpace(ColumnsText) ? null : ColumnList.Parse(ColumnsText),
                Source = Stream ? BigQuerySource.Stream : BigQuerySource.Export,
                Translator = new TranslatorOptions { Clock = clock ?? TimeProvider.System, MaxTextLength = MaxTextLength },
            };
            _sqlTranslator = new BigQueryTranslator(Version, options);
        }
        catch (ArgumentException e)
        {
            _setupProblem = Reason(e);
        }
    }

    // The message of an exception with a parameter name ends with that name: "(Parameter 'options')". The reason is the
    // sentence before it.
    private static string Reason(ArgumentException e)
    {
        var text = e.Message;
        if (e.ParamName is null)
        {
            return text;
        }

        var at = text.LastIndexOf(e.ParamName, StringComparison.Ordinal);
        var end = at > 0 ? text.LastIndexOf('.', at - 1) : -1;
        return end > 0 ? text[..(end + 1)] : text;
    }

    private void Set<T>(ref T field, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            _result = null;
        }
    }

    private Result Work()
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return new Result(ResultKind.Empty, null, null, [], [], [], false, []);
        }

        if (Form == QueryForm.Sql && Direction == Direction.ToEnglish && SetupProblem is { } problem)
        {
            return ExplainWithoutSql(problem);
        }

        if (Form == QueryForm.Sql)
        {
            return WriteSql();
        }

        var result = Direction == Direction.ToQuery ? Translate() : Explain();
        return AlsoSql ? WithSql(result) : result;
    }

    // Both: the answer, with the SQL after it. The SQL's messages that the answer has already are said once.
    private Result WithSql(Result result)
    {
        var sql = WriteSql();
        var said = result.Messages.Select(m => (m.Message.Code, m.Message.Text)).ToHashSet();
        var readings = sql.Readings.Count == result.Readings.Count
            ? result.Readings.Zip(sql.Readings, (r, s) => r with { Sql = s.Query.Length > 0 ? s.Query : null }).ToList()
            : result.Readings;
        return result with
        {
            Sql = sql.Kind == ResultKind.Done ? sql.Query : null,
            SqlMessages = [.. sql.Messages.Where(m => !said.Contains((m.Message.Code, m.Message.Text)))],
            Readings = readings,
        };
    }

    // A bad setup stops the SQL but not the English of a query. The setup problem is a warning among its messages.
    private Result ExplainWithoutSql(string problem)
    {
        var result = Explain();
        var warning = new ShownMessage(new Message(Severity.Warning, NoSql, problem, 0, 0, []), "", []);
        return result with { Messages = [.. result.Messages.Append(warning).OrderByDescending(m => m.Message.Severity)] };
    }

    // The same result as for a query, with the SQL in the place of the query.
    private Result WriteSql()
    {
        EnsureSql();
        if (_sqlTranslator is null)
        {
            var text = _setupProblem ?? string.Empty;
            var message = new Message(Severity.Error, NoSql, text, 0, 0, []);
            return new Result(ResultKind.Failed, null, null, [new ShownMessage(message, "", [])], [], Marks.Split(Text, []), false, []);
        }

        var toQuery = Direction == Direction.ToQuery;
        var translation = toQuery ? _sqlTranslator.Translate(Text) : _sqlTranslator.TranslateQuery(Text.Trim());
        var shown = toQuery ? translation.Messages : Moved(translation.Messages);
        var marks = Marks.Split(Text, shown.Concat(translation.Readings.SelectMany(r => r.Messages)));
        var colours = toQuery ? Colours.OfWords(translation.Words) : Colours.OfQuery(Text);
        return Written() with { Colours = colours };

        Result Written()
        {
            switch (translation.Outcome)
            {
                case Outcome.Success:
                    var request = translation.Request!;
                    var reading = translation.Readings[0];
                    var (isChecked, found) = Check(request, false);
                    var query = Query.QueryWriter.Write(request);
                    var english = toQuery ? (SaysTheSame(reading.English) ? null : reading.English) : reading.English;
                    return new Result(ResultKind.Done, translation.Sql!.Readable, english, Shown(shown.Concat(reading.Messages)), [], marks, isChecked, found)
                    {
                        EnglishColours = english is null ? [] : Colours.OfWords(reading.Words),
                        Other = toQuery ? (Reads(query.Readable, query) ? query.Readable : query.Encoded) : reading.English,
                        ResourceType = TypeOf(request),
                    };

                case Outcome.Ambiguous:
                    var readings = translation.Readings.Select(r => new ShownReading(r.English, r.Sql?.Readable ?? "", Shown(r.Messages))
                    {
                        EnglishColours = Colours.OfWords(r.Words),
                    });
                    return new Result(ResultKind.Ambiguous, null, null, Shown(shown), [.. readings], marks, false, [])
                    {
                        ResourceType = TypeOf(translation.Readings[0].Request),
                    };

                default:
                    return new Result(ResultKind.Failed, null, null, Shown(shown), [], marks, false, []);
            }
        }
    }

    private Result Translate()
    {
        var translation = Translator.Translate(Text);
        return Translated(translation) with { Colours = Colours.OfWords(translation.Words) };
    }

    private Result Translated(Translation translation)
    {
        var marks = Marks.Split(Text, translation.Messages.Concat(translation.Readings.SelectMany(r => r.Messages)));
        switch (translation.Outcome)
        {
            case Outcome.Success:
                var query = translation.Query!;
                var english = translation.Readings[0].English;
                var (isChecked, found) = Check(translation.Request!, Form == QueryForm.Post);
                var otherWords = SaysTheSame(english) ? null : english;
                return new Result(ResultKind.Done, Write(query), otherWords, Shown(translation.Messages), [], marks, isChecked, found)
                {
                    EnglishColours = otherWords is null ? [] : Colours.OfWords(translation.Readings[0].Words),
                    Other = Reads(query.Readable, query) ? query.Readable : query.Encoded,
                    Search = query,
                    ResourceType = TypeOf(translation.Request!),
                };

            case Outcome.Ambiguous:
                var readings = translation.Readings.Select(r => new ShownReading(r.English, Write(r.Query), Shown(r.Messages))
                {
                    EnglishColours = Colours.OfWords(r.Words),
                });
                return new Result(ResultKind.Ambiguous, null, null, Shown(translation.Messages), [.. readings], marks, false, [])
                {
                    ResourceType = TypeOf(translation.Readings[0].Request),
                };

            default:
                return new Result(ResultKind.Failed, null, null, Shown(translation.Messages), [], marks, false, []);
        }
    }

    private Result Explain()
    {
        var explanation = Translator.Explain(Text.Trim());
        var messages = Shown(Moved(explanation.Messages));
        var marks = Marks.Split(Text, messages.Select(m => m.Message));
        if (explanation.Request is null)
        {
            return new Result(ResultKind.Failed, null, null, messages, [], marks, false, []) { Colours = Colours.OfQuery(Text) };
        }

        var (isChecked, found) = Check(explanation.Request, false);
        return new Result(ResultKind.Done, null, explanation.English, messages, [], marks, isChecked, found)
        {
            Colours = Colours.OfQuery(Text),
            EnglishColours = Colours.OfWords(explanation.Words),
            Other = explanation.English,
            ResourceType = TypeOf(explanation.Request),
        };
    }

    // Because the query is explained without the spaces around it, the positions are moved back to the text as written.
    private IEnumerable<Message> Moved(IReadOnlyList<Message> messages)
    {
        var spaces = Text.Length - Text.TrimStart().Length;
        return messages.Select(m => m.Length > 0 ? m with { Start = m.Start + spaces } : m);
    }

    private (bool IsChecked, IReadOnlyList<Message> Found) Check(SearchRequest request, bool asPost)
    {
        var profile = Server;
        if (CheckGoogle)
        {
            var google = ServerProfile.GoogleCloudHealthcare(Version);
            profile = profile?.With(google) ?? google;
        }

        return profile is null ? (false, []) : (true, profile.Check(request, asPost));
    }

    private static string? TypeOf(SearchRequest request) => request.Scope switch
    {
        TypeScope type => type.ResourceType,
        CompartmentScope compartment => compartment.ResourceType,
        _ => null,
    };

    private IReadOnlyList<ShownMessage> Shown(IEnumerable<Message> messages) =>
        [.. messages.OrderByDescending(m => m.Severity).Select(m => new ShownMessage(m, QuoteOf(m), FixesOf(m)))];

    private string Write(SearchQuery query) => Form switch
    {
        QueryForm.Encoded => query.Encoded,
        QueryForm.Post => $"POST {query.PostPath}\n{query.PostBody}",
        _ => query.Readable,
    };

    // The English joins its parts with "and". An "and" or a comma that the text has or leaves out says nothing else.
    private bool SaysTheSame(string english) =>
        english.Length == 0 || Words(english).SequenceEqual(Words(Text), StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Words(string text) =>
        text.Split([' ', '\t', '\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.TrimEnd('.'))
            .Where(word => word.Length > 0 && !word.Equals("and", StringComparison.OrdinalIgnoreCase));

    // A readable query is for people. A value can have a character that has another meaning when the query is read again.
    private bool Reads(string readable, SearchQuery query) =>
        Translator.Explain(readable).Request is { } request && Query.QueryWriter.Write(request).Encoded == query.Encoded;
}
