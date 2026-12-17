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
public sealed record ShownReading(string English, string Query, IReadOnlyList<ShownMessage> Messages);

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

    private readonly Dictionary<FhirVersion, SearchTranslator> _translators = [];
    private Result? _result;

    /// <summary>Which side the text is.</summary>
    public Direction Direction { get; set => Set(ref field, value); }

    /// <summary>What a person wrote: English or a query, as <see cref="Direction"/> says.</summary>
    public string Text { get; set => Set(ref field, value); } = "";

    /// <summary>The FHIR version of the search.</summary>
    public FhirVersion Version { get; set => Set(ref field, value); } = FhirVersion.R4;

    /// <summary>How the query is written.</summary>
    public QueryForm Form { get; set => Set(ref field, value); }

    /// <summary>True to check the query against the Google Cloud Healthcare API.</summary>
    public bool CheckGoogle { get; set => Set(ref field, value); }

    /// <summary>A server to check the query against, from its capability statement. Null when there is none.</summary>
    public ServerProfile? Server { get; set => Set(ref field, value); }

    /// <summary>The result of the text. It is worked out when it is first read after a change.</summary>
    public Result Result => _result ??= Work();

    private SearchTranslator Translator =>
        _translators.TryGetValue(Version, out var translator)
            ? translator
            : _translators[Version] = new SearchTranslator(
                Version, new TranslatorOptions { Clock = clock ?? TimeProvider.System, MaxTextLength = MaxTextLength });

    /// <summary>Puts an example in the translator. The form of the query stays as it is.</summary>
    public void Load(GuideExample example)
    {
        ArgumentNullException.ThrowIfNull(example);
        Direction = example.Direction;
        Version = example.Version;
        CheckGoogle = example.CheckGoogle;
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

    /// <summary>
    /// Changes the direction. Takes the result along when there is one and starts empty when there is none.
    /// </summary>
    public void Face(Direction direction)
    {
        if (direction == Direction)
        {
            return;
        }

        Turn();
        if (direction != Direction)
        {
            Direction = direction;
            Text = "";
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

        return Direction == Direction.ToQuery ? Translate() : Explain();
    }

    private Result Translate()
    {
        var translation = Translator.Translate(Text);
        var marks = Marks.Split(Text, translation.Messages.Concat(translation.Readings.SelectMany(r => r.Messages)));
        switch (translation.Outcome)
        {
            case Outcome.Success:
                var query = translation.Query!;
                var english = translation.Readings[0].English;
                var (isChecked, found) = Check(translation.Request!, Form == QueryForm.Post);
                return new Result(ResultKind.Done, Write(query), SaysTheSame(english) ? null : english, Shown(translation.Messages), [], marks, isChecked, found)
                {
                    Other = Reads(query.Readable, query) ? query.Readable : query.Encoded,
                    Search = query,
                    ResourceType = TypeOf(translation.Request!),
                };

            case Outcome.Ambiguous:
                var readings = translation.Readings.Select(r => new ShownReading(r.English, Write(r.Query), Shown(r.Messages)));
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
            return new Result(ResultKind.Failed, null, null, messages, [], marks, false, []);
        }

        var (isChecked, found) = Check(explanation.Request, false);
        return new Result(ResultKind.Done, null, explanation.English, messages, [], marks, isChecked, found)
        {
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

    private bool SaysTheSame(string english) =>
        english.Length == 0 || english.Equals(Text.Trim(), StringComparison.OrdinalIgnoreCase);

    // A readable query is for people. A value can have a character that has another meaning when the query is read again.
    private bool Reads(string readable, SearchQuery query) =>
        Translator.Explain(readable).Request is { } request && Query.QueryWriter.Write(request).Encoded == query.Encoded;
}
